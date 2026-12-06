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
/// Keeps the account totals out of Workstream cards, position files and reports (unit tested). The agent's tools never
/// hand it total values, but it could work one out (shares × price) or round one ("$1M", "over $1 million", "1.3
/// million"): any figure that could be one of the amounts the kiosk passes in (the total across portfolios and each
/// portfolio's value) at the precision it's written is masked. Gains / losses, today's change and per-holding values
/// are allowed and aren't passed in; company figures (revenue, a share price) are left alone unless they happen to match.
/// </summary>
public static class MonitorPrivacy
{
    public const string Mask = "$•••";
    public const string PlainMask = "•••";
    /// <summary>A precisely written figure still matches within this share of an amount (worked out at a slightly different price).</summary>
    public const decimal RelativeTolerance = 0.015m;
    /// <summary>Rounding never stretches the match beyond this share of an amount ("$1M" isn't a $512K portfolio).</summary>
    public const decimal MaxRoundingShare = 0.4m;

    private const string Num = @"(?<n>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)";
    private const string Words = "thousand|million|billion|trillion|mln|mn|bn";
    // "$1.26M", "$1 million", "-$48,210", "$ 1.3mm".
    private static readonly Regex Dollar = new(
        @"(?<![\w$])-?\$\s?" + Num + @"(?:\s?(?<s>" + Words + @"|mm|k|m|b)\b)?(?![\w]|[.,]\d)",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    // No "$": a scaled figure ("1.3 million", "1.26M", "1.3 mn dollars") or one with thousands separators ("48,250").
    private static readonly Regex Bare = new(
        @"(?<![\w$.,])(?<!\$\s)" + Num + @"(?:\s?(?<s>(?i:" + Words + @")|MM|K|M|B)\b|(?![\w%]|[.,]\d))",
        RegexOptions.CultureInvariant);

    /// <summary>Masks figures that could be any of <paramref name="sensitive"/> (amounts under $100 are ignored as too
    /// likely to be share prices): "$•••" for dollar figures, "•••" for bare ones.</summary>
    public static string Redact(string text, IEnumerable<decimal> sensitive)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var amounts = sensitive.Select(Math.Abs).Where(a => a >= 100).Distinct().ToList();
        if (amounts.Count == 0) return text;
        text = Dollar.Replace(text, m => Matches(m, amounts) ? Mask : m.Value);
        return Bare.Replace(text, m =>
            // A bare number needs a scale word or thousands separators to count as an amount (not a year, a count...).
            (m.Groups["s"].Success || m.Groups["n"].Value.Contains(',')) && Matches(m, amounts) ? PlainMask : m.Value);
    }

    private static bool Matches(Match m, List<decimal> amounts)
    {
        var digits = m.Groups["n"].Value.Replace(",", "");
        if (!decimal.TryParse(digits, NumberStyles.Number, CultureInfo.InvariantCulture, out var v)) return false;
        var mult = Multiplier(m.Groups["s"].Value);
        var value = v * mult;
        var precision = PrecisionTolerance(digits, mult);
        return amounts.Any(a => Math.Abs(value - a) <= Math.Max(a * RelativeTolerance, Math.Min(precision, a * MaxRoundingShare)));
    }

    private static decimal Multiplier(string scale) => scale.ToLowerInvariant() switch
    {
        "k" or "thousand" => 1_000m,
        "m" or "mm" or "mn" or "mln" or "million" => 1_000_000m,
        "b" or "bn" or "billion" => 1_000_000_000m,
        "trillion" => 1_000_000_000_000m,
        _ => 1m,
    };

    /// <summary>
    /// How far off a figure written this way can be from what it stands for: one unit of its last shown digit (so a
    /// truncated "$1.2M" for $1.26M still matches), or half a unit when it shows a single significant digit ("$1M" =
    /// $0.5M-1.5M). Trailing zeros of a whole number count as rounding ("$1,300,000" is to the nearest $100,000).
    /// </summary>
    public static decimal PrecisionTolerance(string digits, decimal multiplier)
    {
        decimal unit;
        int significant;
        var dot = digits.IndexOf('.');
        if (dot >= 0)
        {
            unit = Pow10(-(digits.Length - dot - 1));
            significant = digits.Replace(".", "").TrimStart('0').Length;
        }
        else
        {
            var core = digits.TrimStart('0');
            var trailing = core.Length - core.TrimEnd('0').Length;
            unit = Pow10(core.Length == 0 ? 0 : trailing);
            significant = core.TrimEnd('0').Length;
        }
        return (significant >= 2 ? 1m : 0.5m) * unit * multiplier;
    }

    private static decimal Pow10(int e)
    {
        var r = 1m;
        for (var i = 0; i < Math.Abs(e); i++) r = e > 0 ? r * 10 : r / 10;
        return r;
    }
}
