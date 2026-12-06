using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>
/// What a position-monitor turn decided to tell the user. <see cref="Publish"/>: none (stay quiet; the usual answer),
/// prepared (a research review), signal (something significant now, with <see cref="Severity"/>), decision (a
/// recommended action with 2-10 options). <see cref="NextCheck"/> is the agent's own note on when to look next.
/// </summary>
public sealed record MonitorEnvelope(string Publish, string Title, string Body, string Severity,
    IReadOnlyList<ScheduledJobRules.Option> Options, string? Recommended, string Rationale, string Urgency, string NextCheck,
    IReadOnlyList<(string Title, string Url)> Sources)
{
    private static readonly Regex OptionId = new("^[A-Za-z0-9._:\\-]{1,64}$", RegexOptions.CultureInvariant);
    private static readonly Regex MdLink = new(@"\[([^\]\n]{1,200})\]\((https?://[^\s)]{1,2000})\)", RegexOptions.CultureInvariant);

    /// <summary>
    /// Reads {publish, title, body, severity?, options?, recommended?, rationale?, urgency?, nextCheck?, sources?}.
    /// Missing or broken JSON is "none" (the monitor stays quiet rather than publishing a half answer); a decision with
    /// fewer than two options becomes prepared; an unknown severity is "warning" for signals.
    /// </summary>
    public static MonitorEnvelope Parse(string? reply, string fallbackTitle)
    {
        reply = (reply ?? "").Trim();
        JsonObject? o = null;
        var start = reply.IndexOf('{');
        var end = reply.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            try { o = JsonNode.Parse(reply[start..(end + 1)]) as JsonObject; }
            catch (JsonException) { }
        }
        if (o is null) return None(fallbackTitle, "");
        var publish = (S(o, "publish") ?? S(o, "kind") ?? "none").Trim().ToLowerInvariant();
        if (publish is not ("none" or "prepared" or "signal" or "decision")) publish = "none";
        var nextCheck = ScheduledJobRules.Short((S(o, "nextCheck") ?? "").Trim(), 300);
        var title = S(o, "title") is { Length: > 0 } t ? ScheduledJobRules.Short(t.Trim(), 200) : fallbackTitle;
        var body = (S(o, "body") ?? "").Trim();
        if (publish != "none" && body.Length == 0) publish = "none";
        if (publish == "none") return None(title, nextCheck);

        var severity = S(o, "severity")?.Trim().ToLowerInvariant() is { } sv && sv is "info" or "warning" or "error" or "critical" ? sv : "warning";
        var urgency = S(o, "urgency")?.Trim().ToLowerInvariant() is { } u && u is "low" or "medium" or "high" or "critical" ? u
            : severity switch { "critical" => "high", "error" => "high", "info" => "low", _ => "medium" };
        var options = new List<ScheduledJobRules.Option>();
        foreach (var n in o["options"] as JsonArray ?? [])
        {
            string label, id, desc = "";
            if (n is JsonValue v && v.TryGetValue<string>(out var ls)) { label = ls; id = ""; }
            else if (n is JsonObject oo) { label = S(oo, "label") ?? S(oo, "title") ?? ""; id = S(oo, "id") ?? ""; desc = S(oo, "description") ?? ""; }
            else continue;
            if (label.Trim().Length == 0) continue;
            if (!OptionId.IsMatch(id) || options.Any(x => x.Id == id)) id = $"opt{options.Count + 1}";
            options.Add(new ScheduledJobRules.Option(id, ScheduledJobRules.Short(label.Trim(), 200), ScheduledJobRules.Short(desc.Trim(), 1000)));
            if (options.Count == 10) break;
        }
        var rationale = (S(o, "rationale") ?? "").Trim();
        if (publish == "decision" && options.Count < 2)
        {
            publish = "prepared";
            if (options.Count > 0) body += "\n\n" + string.Join("\n", options.Select(x => $"- {x.Label}" + (x.Description.Length > 0 ? $": {x.Description}" : "")));
        }
        string? recommended = null;
        if (publish == "decision" && S(o, "recommended") is { Length: > 0 } rec)
            recommended = options.FirstOrDefault(x => x.Id == rec || string.Equals(x.Label, rec, StringComparison.OrdinalIgnoreCase))?.Id;
        var sources = new List<(string, string)>();
        foreach (var n in o["sources"] as JsonArray ?? [])
        {
            if (n is JsonObject so && S(so, "url") is { } url && IsWeb(url)) sources.Add((S(so, "title") is { Length: > 0 } st ? ScheduledJobRules.Short(st, 200) : new Uri(url).Host, url));
            else if (n is JsonValue v && v.TryGetValue<string>(out var su) && IsWeb(su)) sources.Add((new Uri(su).Host, su));
        }
        if (sources.Count == 0) sources.AddRange(MdLink.Matches(body).Select(m => (m.Groups[1].Value, m.Groups[2].Value)).DistinctBy(l => l.Item2).Take(10));
        return new MonitorEnvelope(publish, title, body, severity, publish == "decision" ? options : [], recommended, rationale, urgency, nextCheck,
            sources.DistinctBy(x => x.Item2).Take(10).ToList());
    }

    private static MonitorEnvelope None(string title, string nextCheck) => new("none", title, "", "info", [], null, "", "low", nextCheck, []);

    private static string? S(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static bool IsWeb(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";
}

/// <summary>
/// Keeps the account totals out of Workstream cards (unit tested). The agent's tools never hand it total values, but it
/// could work one out (shares × price): any dollar figure in a card that lands within 1.5% of one of the amounts the
/// kiosk passes in (the total across portfolios and each portfolio's value) is masked as "$•••". Gains / losses,
/// today's change and per-holding values are allowed in cards and aren't passed in.
/// Company figures (revenue, a share price) are left alone unless they happen to match.
/// </summary>
public static class MonitorPrivacy
{
    public const string Mask = "$•••";
    private static readonly Regex Dollar = new(
        @"(?<![\w$])-?\$\s?(?<n>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)\s?(?<s>thousand|million|billion|mm|k|m|b)?\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex Plain = new(@"(?<![\w$.,])(?<n>\d{1,3}(?:,\d{3})+(?:\.\d+)?)(?![\w%])", RegexOptions.CultureInvariant);

    /// <summary>Masks dollar amounts close to any of <paramref name="sensitive"/> (amounts under $100 are ignored as
    /// too likely to be share prices). Plain numbers with thousands separators are masked too when within 0.5%.</summary>
    public static string Redact(string text, IEnumerable<decimal> sensitive)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var amounts = sensitive.Select(Math.Abs).Where(a => a >= 100).Distinct().ToList();
        if (amounts.Count == 0) return text;
        bool Near(decimal v, decimal tolerance) => amounts.Any(a => Math.Abs(v - a) <= a * tolerance);
        text = Dollar.Replace(text, m =>
        {
            if (!decimal.TryParse(m.Groups["n"].Value.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) return m.Value;
            var mult = m.Groups["s"].Value.ToLowerInvariant() switch
            {
                "k" or "thousand" => 1_000m, "m" or "mm" or "million" => 1_000_000m, "b" or "billion" => 1_000_000_000m, _ => 1m,
            };
            // A rounded figure ("$1.2M") gets a tolerance that matches its rounding.
            var tol = mult > 1 ? 0.05m : 0.015m;
            return Near(v * mult, tol) ? Mask : m.Value;
        });
        return Plain.Replace(text, m =>
            decimal.TryParse(m.Groups["n"].Value.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && Near(v, 0.005m) ? "•••" : m.Value);
    }
}
