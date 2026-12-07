using System.Text.Json;
using System.Text.Json.Nodes;

namespace SideCarTasks;

public sealed record AnalystCase(string Name, decimal? Target, double? Probability, string Thesis);
public sealed record AnalystCatalyst(string When, string What);

/// <summary>
/// The analyst's view on one holding (from the <c>scn-</c> background turn): why it's moving (with sources), bull / base
/// / bear cases with 12-month targets and probabilities, catalysts with dates, how it squares with the quant
/// distribution, what would change the view, an opinionated recommendation tied to one of the scenario actions, and
/// confidence. Every text is masked for account totals.
/// </summary>
public sealed record ScenarioAnalysis(string Why, IReadOnlyList<(string Title, string Url)> Sources, IReadOnlyList<AnalystCase> Cases,
    IReadOnlyList<AnalystCatalyst> Catalysts, string QuantView, string ChangeMyMind, string Recommendation, string Action, string Confidence)
{
    public static readonly string[] Actions = ["exit", "trim", "hold", "add50", "double"];

    public static ScenarioAnalysis? Parse(string? reply, IEnumerable<decimal> sensitive)
    {
        var amounts = sensitive.ToList();
        string Clean(string? s) => MonitorPrivacy.Redact(InsightStory.Plain(s ?? ""), amounts);
        reply = (reply ?? "").Trim();
        var start = reply.IndexOf('{');
        var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        JsonObject? o;
        try { o = JsonNode.Parse(reply[start..(end + 1)]) as JsonObject; }
        catch (JsonException) { return null; }
        if (o is null) return null;
        static string? S(JsonObject? x, string k) => x?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        static double? D(JsonObject? x, string k) => x?[k] is JsonValue v
            ? v.TryGetValue<double>(out var d) ? d : v.TryGetValue<string>(out var s) && double.TryParse(s.Trim().TrimStart('$').TrimEnd('%'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p) ? p : null
            : null;
        var why = ScheduledJobRules.Short(Clean(S(o, "why")), 1500);
        var rec = ScheduledJobRules.Short(Clean(S(o, "recommendation")), 900);
        if (why.Length == 0 && rec.Length == 0) return null;
        var sources = new List<(string, string)>();
        foreach (var n in o["sources"] as JsonArray ?? [])
            if (n is JsonObject so && S(so, "url") is { } url && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
                sources.Add((S(so, "title") is { Length: > 0 } t ? ScheduledJobRules.Short(Clean(t), 120) : u.Host, url));
        var cases = new List<AnalystCase>();
        foreach (var name in new[] { "bull", "base", "bear" })
        {
            if (o[name] is not JsonObject c) continue;
            var p = D(c, "probability");
            if (p > 1) p /= 100;
            var target = D(c, "target");
            cases.Add(new AnalystCase(name, target is > 0 and < 1e7 ? Math.Round((decimal)target.Value, 2) : null, p is >= 0 and <= 1 ? Math.Round(p.Value, 2) : null,
                ScheduledJobRules.Short(Clean(S(c, "thesis") ?? S(c, "case")), 500)));
        }
        // Probabilities should add up to ~1; scale when they don't (the cases stay as written).
        var sum = cases.Sum(c => c.Probability ?? 0);
        if (sum > 0 && Math.Abs(sum - 1) > 0.02 && cases.All(c => c.Probability is not null))
            cases = cases.Select(c => c with { Probability = Math.Round(c.Probability!.Value / sum, 2) }).ToList();
        var cats = new List<AnalystCatalyst>();
        foreach (var n in o["catalysts"] as JsonArray ?? [])
            if (n is JsonObject c && Clean(S(c, "what")) is { Length: > 0 } what)
            {
                cats.Add(new AnalystCatalyst(ScheduledJobRules.Short(Clean(S(c, "when")), 40), ScheduledJobRules.Short(what, 240)));
                if (cats.Count == 6) break;
            }
        var action = (S(o, "action") ?? "").Trim().ToLowerInvariant();
        if (!Actions.Contains(action)) action = "hold";
        var conf = (S(o, "confidence") ?? "").Trim().ToLowerInvariant();
        return new ScenarioAnalysis(why, sources.DistinctBy(s => s.Item2).Take(8).ToList(), cases, cats, ScheduledJobRules.Short(Clean(S(o, "quantView")), 600),
            ScheduledJobRules.Short(Clean(S(o, "changeMyMind")), 500), rec, action, conf is "high" or "medium" or "low" ? conf : "medium");
    }
}
