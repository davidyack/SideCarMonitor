using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>
/// The Stocks Insights narrative ("Today's story", unit tested): the agent's reply
/// <c>{"story": "2-4 sentences", "watch": ["...", ...], "sources": [{"title","url"}]}</c> read into plain text with the
/// account totals masked (<see cref="MonitorPrivacy"/>), and when the scheduled refreshes are due. The same reply also
/// carries the advisor's view: a one-line <c>"verdict"</c> on the whole portfolio and <c>"changes"</c>, 3-6 ranked,
/// opinionated recommendations (<see cref="InsightChange"/>), shown under Concerns &amp; recommended actions.
/// </summary>
public sealed record InsightStory(string Story, IReadOnlyList<string> Watch, IReadOnlyList<(string Title, string Url)> Sources,
    string? Verdict = null, IReadOnlyList<InsightChange>? Changes = null)
{
    private static readonly Regex MdLink = new(@"\[([^\]\n]{1,200})\]\((https?://[^\s)]{1,2000})\)", RegexOptions.CultureInvariant);

    /// <summary>Reads the reply; a reply that isn't JSON is taken as the story itself (trimmed). Null when empty.
    /// Every text is passed through <see cref="MonitorPrivacy.Redact"/> with <paramref name="sensitive"/> (the total
    /// across portfolios and each portfolio's value).</summary>
    public static InsightStory? Parse(string? reply, IEnumerable<decimal> sensitive)
    {
        var amounts = sensitive.ToList();
        string Clean(string s) => MonitorPrivacy.Redact(Plain(s), amounts);
        reply = (reply ?? "").Trim();
        if (reply.Length == 0) return null;
        JsonObject? o = null;
        var start = reply.IndexOf('{');
        var end = reply.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            try { o = JsonNode.Parse(reply[start..(end + 1)]) as JsonObject; }
            catch (JsonException) { }
        }
        if (o is null)
        {
            var text = Clean(reply.Trim('`').Trim());
            return text.Length == 0 ? null : new InsightStory(ScheduledJobRules.Short(text, 1200), [], []);
        }
        var story = Clean(S(o, "story") ?? S(o, "text") ?? "");
        if (story.Length == 0) return null;
        var watch = new List<string>();
        foreach (var n in o["watch"] as JsonArray ?? [])
            if (n is JsonValue v && v.TryGetValue<string>(out var w) && Clean(w) is { Length: > 0 } cw) { watch.Add(ScheduledJobRules.Short(cw, 240)); if (watch.Count == 4) break; }
        var sources = new List<(string, string)>();
        foreach (var n in o["sources"] as JsonArray ?? [])
            if (n is JsonObject so && S(so, "url") is { } url && IsWeb(url))
                sources.Add((S(so, "title") is { Length: > 0 } t ? ScheduledJobRules.Short(t, 120) : new Uri(url).Host, url));
        if (sources.Count == 0) sources.AddRange(MdLink.Matches(S(o, "story") ?? "").Select(m => (m.Groups[1].Value, m.Groups[2].Value)));
        var verdict = S(o, "verdict") is { } vt && Clean(vt) is { Length: > 0 } cv ? ScheduledJobRules.Short(cv, 300) : null;
        var changes = new List<InsightChange>();
        foreach (var n in o["changes"] as JsonArray ?? [])
        {
            if (n is not JsonObject c || S(c, "title") is not { } t0 || Clean(t0) is not { Length: > 0 } title) continue;
            string F(string key, int max) => S(c, key) is { } v ? ScheduledJobRules.Short(Clean(v), max) : "";
            var conf = (S(c, "confidence") ?? "").Trim().ToLowerInvariant();
            changes.Add(new InsightChange(ScheduledJobRules.Short(title, 200), F("why", 700), F("tradeoff", 400), F("ask", 300),
                conf is "high" or "medium" or "low" ? conf : "medium", F("changeMyMind", 300)));
            if (changes.Count == 6) break;
        }
        return new InsightStory(ScheduledJobRules.Short(story, 1200), watch, sources.DistinctBy(s => s.Item2).Take(6).ToList(), verdict, changes);
    }

    /// <summary>Markdown links become their text; stray emphasis marks go.</summary>
    public static string Plain(string s) => MdLink.Replace(s ?? "", m => m.Groups[1].Value).Replace("**", "").Replace("__", "").Trim();

    private static string? S(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static bool IsWeb(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";

    /// <summary>"10:00,12:30,16:30" → times (bad entries skipped, sorted).</summary>
    public static IReadOnlyList<TimeOnly> ParseTimes(string? text) =>
        (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => TimeOnly.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out var x) ? x : (TimeOnly?)null)
            .OfType<TimeOnly>().Distinct().Order().ToList();

    /// <summary>
    /// The scheduled slot that's due now (Eastern), or null: the latest slot time at or before <paramref name="nowEastern"/>
    /// on a trading day, when the story wasn't already written at or after it today. A slot is skipped once it's more than
    /// <paramref name="graceHours"/> old (the kiosk was off), except the last one of the day. An attempt that started
    /// at or after the slot (<paramref name="lastStartedEastern"/>, even one that failed) counts as that slot's turn, so a
    /// failing story is tried once per slot instead of burning the day's budget, and nothing is due within
    /// <paramref name="minGapMinutes"/> of the last attempt.
    /// </summary>
    public static TimeOnly? DueSlot(IReadOnlyList<TimeOnly> slots, DateTime nowEastern, bool tradingDay, DateTime? lastWrittenEastern, double graceHours = 3,
        DateTime? lastStartedEastern = null, int minGapMinutes = 15)
    {
        if (!tradingDay || slots.Count == 0) return null;
        var now = TimeOnly.FromDateTime(nowEastern);
        var due = slots.Where(s => s <= now).Cast<TimeOnly?>().LastOrDefault();
        if (due is not { } slot) return null;
        var slotAt = nowEastern.Date + slot.ToTimeSpan();
        if (lastStartedEastern is { } started && (started >= slotAt || nowEastern - started < TimeSpan.FromMinutes(minGapMinutes))) return null;
        if (lastWrittenEastern is { } last && last >= slotAt) return null;
        if (slot != slots[^1] && nowEastern - slotAt > TimeSpan.FromHours(graceHours)) return null;
        return slot;
    }

    /// <summary>Whether an on-demand refresh may run: not while one is running, not within
    /// <paramref name="minMinutes"/> of the last start, and only while the day's budget has room.</summary>
    public static string? RefreshRefusal(DateTime now, DateTime? lastStarted, bool running, int turnsToday, int dailyTurns, int minMinutes = 15)
    {
        if (running) return "Already writing";
        if (turnsToday >= dailyTurns) return $"Today's {dailyTurns} insight refreshes are used up";
        if (lastStarted is { } l && now - l < TimeSpan.FromMinutes(minMinutes))
            return $"Refreshed {(int)(now - l).TotalMinutes} min ago; try again after {l.AddMinutes(minMinutes):h:mm tt}";
        return null;
    }
}

/// <summary>One "What I'd change" recommendation (in priority order): the action, why (with the numbers), the trade-off,
/// what to ask a CPA / advisor, confidence (high, medium, low) and what would change the view.</summary>
public sealed record InsightChange(string Title, string Why, string Tradeoff, string Ask, string Confidence, string ChangeMyMind);
