using System.Globalization;
using System.Text.Json.Nodes;
using SideCarTasks.Retirement;

namespace SideCarTasks;

// Plain inputs for the brief's fact builders (the kiosk fills them from its services).

/// <summary>A Workstream card as the brief sees it: <see cref="Group"/> is needs-you, review or watch.</summary>
public sealed record BriefCard(string Id, string Title, string Group, bool Alert, DateTime Created);

/// <summary>A holding's move, percent only.</summary>
public sealed record BriefMover(string Symbol, decimal? ChangePct);

/// <summary>A Stocks Insights concern (title already masked or not: the builder masks again).</summary>
public sealed record BriefConcern(string Title, string Severity);

/// <summary>A position-monitor run that published something.</summary>
public sealed record BriefFinding(DateTime At, string Title, IReadOnlyList<string> Symbols);

/// <summary>A CD / bond maturity on one holding (its own face/value, never an account total).</summary>
public sealed record BriefMaturity(string Symbol, string? Name, DateOnly Date, decimal? Amount);

/// <summary>An earnings date for a held symbol.</summary>
public sealed record BriefEarnings(string Symbol, DateOnly Date);

public sealed class StocksBriefInput
{
    public bool Morning { get; init; }
    public DateTime Now { get; init; }
    /// <summary>When the last brief was made (findings after it are "since the last brief").</summary>
    public DateTime? LastBrief { get; init; }
    public string? Problem { get; init; }
    public string? MarketState { get; init; }
    public string? MarketDescription { get; init; }
    public string? NextState { get; init; }
    public string? NextChange { get; init; }
    public DateTime? QuotesAt { get; init; }
    public decimal? PortfolioPct { get; init; }
    public decimal? SpyPct { get; init; }
    public decimal? VsSpyPts { get; init; }
    /// <summary>"ahead of" / "behind" / "in line with" (from PortfolioAnalytics.VersusBenchmark).</summary>
    public string? VsSpyVerdict { get; init; }
    public IReadOnlyList<BriefMover> Gainers { get; init; } = [];
    public IReadOnlyList<BriefMover> Losers { get; init; } = [];
    public IReadOnlyList<BriefConcern> Concerns { get; init; } = [];
    public string? InsightsVerdict { get; init; }
    public IReadOnlyList<BriefFinding> Findings { get; init; } = [];
    public IReadOnlyList<BriefMaturity> Maturities { get; init; } = [];
    public IReadOnlyList<BriefEarnings> Earnings { get; init; } = [];
    /// <summary>Account totals (the total across portfolios, each portfolio, retirement wealth totals): masked out of every text.</summary>
    public IReadOnlyList<decimal> Sensitive { get; init; } = [];
}

/// <summary>
/// The pure fact builders for the morning / evening brief's newer sections (unit tested): Workstream, Stocks,
/// Retirement and Scheduled jobs. Privacy rule: no account or portfolio totals and no wealth totals ever go in;
/// percentages, per-holding amounts and line items are fine, and every text is run through <see cref="MonitorPrivacy"/>.
/// Titles are data from other agents and feeds (the brief prompt says so). A section with nothing in it returns null
/// so the brief leaves it out.
/// </summary>
public static class BriefFacts
{
    /// <summary>The facts node the kiosk uses to hand state to BriefService (removed before the agent sees the facts).</summary>
    public const string MarksKey = "_marks";
    public const string WorkstreamMark = "workstreamIds";
    public const int MaxTitle = 140;

    private static readonly CultureInfo Us = CultureInfo.InvariantCulture;

    public static string Trim(string? s, int max = MaxTitle)
    {
        s = (s ?? "").ReplaceLineEndings(" ").Trim();
        return s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
    }

    private static decimal? R(decimal? v, int digits = 2) => v is { } x ? Math.Round(x, digits) : null;

    // ---- Workstream ----

    /// <summary>
    /// {waiting, needsYou, top3, newSinceLastBrief, resolvedSinceLastBrief?}: top3 = the most urgent titles (alerts,
    /// then needs-you, then newest); new = created after the last brief; resolved = ids waiting at the last brief that
    /// aren't any more (only when the last brief recorded them). Null when nothing is waiting and nothing changed.
    /// </summary>
    public static JsonObject? Workstream(IReadOnlyList<BriefCard> cards, DateTime? lastBrief, IReadOnlyCollection<string>? idsAtLastBrief)
    {
        var top = cards.OrderByDescending(c => c.Alert).ThenByDescending(c => c.Group == "needs-you").ThenByDescending(c => c.Created)
            .Take(3).Select(c => (JsonNode)Trim(c.Title)).ToArray();
        var fresh = lastBrief is { } lb ? cards.Count(c => c.Created > lb) : cards.Count;
        int? resolved = idsAtLastBrief is null ? null : idsAtLastBrief.Count(id => cards.All(c => c.Id != id));
        if (cards.Count == 0 && (resolved ?? 0) == 0) return null;
        var o = new JsonObject
        {
            ["waiting"] = cards.Count,
            ["needsYou"] = cards.Count(c => c.Group == "needs-you"),
            ["top3"] = new JsonArray(top),
            ["newSinceLastBrief"] = fresh,
        };
        if (resolved is not null) o["resolvedSinceLastBrief"] = resolved;
        return o;
    }

    // ---- Stocks ----

    /// <summary>
    /// Market state and next change, the day move (percent: portfolio, S&amp;P, versus; top movers), the top 3 concerns,
    /// the insights verdict, monitor findings since the last brief, CD/bond maturities in the next 7 days (count and
    /// their own amount), earnings on holdings in the next 7 days. The day move is "today" when the quotes are from
    /// today, else "lastSession" (a morning brief, a weekend). Null when there's nothing at all.
    /// </summary>
    public static JsonObject? Stocks(StocksBriefInput i)
    {
        var amounts = i.Sensitive;
        string Clean(string? s) => MonitorPrivacy.Redact(Trim(s), amounts);
        var today = DateOnly.FromDateTime(i.Now);
        var o = new JsonObject();

        if (i.Problem is { Length: > 0 } p) o["problem"] = Clean(p);
        if (i.MarketState is { Length: > 0 } ms)
        {
            var market = new JsonObject { ["state"] = ms };
            if (i.MarketDescription is { Length: > 0 } md) market["description"] = Trim(md);
            if (i.NextState is { Length: > 0 } ns) market["next"] = ns + (i.NextChange is { Length: > 0 } nc ? " at " + nc + " ET" : "");
            o["market"] = market;
        }

        if (i.PortfolioPct is not null || i.Gainers.Count > 0 || i.Losers.Count > 0)
        {
            static JsonArray Movers(IEnumerable<BriefMover> ms) => new(ms.Where(m => m.ChangePct is not null).Take(3)
                .Select(m => (JsonNode)new JsonObject { ["symbol"] = m.Symbol, ["pct"] = Math.Round(m.ChangePct!.Value, 2) }).ToArray());
            var move = new JsonObject
            {
                ["portfolioPct"] = R(i.PortfolioPct),
                ["sp500Pct"] = R(i.SpyPct),
                ["vsSp500Pts"] = R(i.VsSpyPts),
                ["vsSp500"] = i.VsSpyVerdict,
                ["topGainers"] = Movers(i.Gainers.Where(m => m.ChangePct > 0)),
                ["topLosers"] = Movers(i.Losers.Where(m => m.ChangePct < 0)),
            };
            if (i.QuotesAt is { } qa) move["asOf"] = qa.ToString("ddd h:mm tt", Us);
            o[i.QuotesAt?.Date == i.Now.Date ? "today" : "lastSession"] = move;
        }

        var concerns = i.Concerns.OrderBy(c => PortfolioConcerns.SeverityRank(c.Severity)).Take(3)
            .Select(c => (JsonNode)new JsonObject { ["title"] = Clean(c.Title), ["severity"] = c.Severity }).ToArray();
        if (concerns.Length > 0) o["topConcerns"] = new JsonArray(concerns);
        if (i.InsightsVerdict is { Length: > 0 } v) o["insightsVerdict"] = MonitorPrivacy.Redact(Trim(v, 240), amounts);

        var since = i.LastBrief ?? i.Now.AddDays(-1);
        var findings = i.Findings.Where(f => f.At > since).OrderByDescending(f => f.At).Take(6)
            .Select(f => (JsonNode)Clean(f.Title)).ToArray();
        if (findings.Length > 0) o["monitorFindingsSinceLastBrief"] = new JsonArray(findings);

        var maturing = i.Maturities.Where(m => m.Date >= today && m.Date <= today.AddDays(7)).OrderBy(m => m.Date).ToList();
        if (maturing.Count > 0)
            o["maturitiesNext7Days"] = new JsonObject
            {
                ["count"] = maturing.Count,
                ["amount"] = maturing.All(m => m.Amount is null) ? null : Math.Round(maturing.Sum(m => m.Amount ?? 0m), 0),
                ["items"] = new JsonArray(maturing.Take(5).Select(m => (JsonNode)$"{m.Date.ToString("ddd MMM d", Us)} {Trim(m.Name ?? m.Symbol, 60)}").ToArray()),
            };

        var earnings = i.Earnings.Where(e => e.Date >= today && e.Date <= today.AddDays(7)).OrderBy(e => e.Date)
            .DistinctBy(e => e.Symbol, StringComparer.OrdinalIgnoreCase).Take(8)
            .Select(e => (JsonNode)$"{e.Symbol} {e.Date.ToString("ddd MMM d", Us)}").ToArray();
        if (earnings.Length > 0) o["earningsThisWeek"] = new JsonArray(earnings);

        return o.Count == 0 ? null : o;
    }

    // ---- Retirement ----

    /// <summary>
    /// {state, success?: {headline, pct, low, high}, actionsDueSoon (next 2 within 60 days), byDec31 (Nov/Dec only: this
    /// year's dated actions and the year-end figures that are line items), deadlines (Social Security and Medicare
    /// within 90 days)}. No wealth totals; texts masked. "needsSetup" alone when there's no plan yet.
    /// </summary>
    public static JsonObject? Retirement(string state, PlanResult? r, DateOnly today, IReadOnlyList<decimal> sensitive)
    {
        string Clean(string? s) => MonitorPrivacy.Redact(Trim(s), sensitive);
        var o = new JsonObject { ["state"] = state };
        if (state != "ready" || r is null || !r.Ready) return state == "needsSetup" ? o : null;

        var h = r.Headline;
        o["success"] = new JsonObject
        {
            ["headline"] = Clean(h.Verdict),
            ["pct"] = (int)Math.Round(h.Success * 100),
            ["low"] = (int)Math.Round(h.SuccessLow * 100),
            ["high"] = (int)Math.Round(h.SuccessHigh * 100),
            ["retireAge"] = Math.Round(h.RetireAge, 1),
        };

        var dated = r.Actions.Select(a => (a, d: DateOnly.TryParseExact(a.Date, "yyyy-MM-dd", Us, DateTimeStyles.None, out var d) ? d : (DateOnly?)null))
            .Where(x => x.d is { } d && d >= today).Select(x => (x.a, d: x.d!.Value)).OrderBy(x => x.d).ToList();
        static JsonNode Line((ActionItem a, DateOnly d) x, Func<string?, string> clean) => $"{x.d.ToString("MMM d", Us)}: {clean(x.a.Title)}";

        var soon = dated.Where(x => x.d <= today.AddDays(60)).Take(2).Select(x => Line(x, Clean)).ToArray();
        if (soon.Length > 0) o["actionsDueSoon"] = new JsonArray(soon);

        if (today.Month >= 11)
        {
            var dec31 = new DateOnly(today.Year, 12, 31);
            var items = dated.Where(x => x.d <= dec31).Select(x => Line(x, Clean)).ToList();
            if (items.Count == 0 && r.ThisYear.Year == today.Year)
            {
                if (r.ThisYear.RothConversion > 0) items.Add(Clean($"Roth conversion ~${r.ThisYear.RothConversion:#,0} by Dec 31"));
                if (r.ThisYear.Rmd > 0) items.Add(Clean($"This year's RMD ~${r.ThisYear.Rmd:#,0} by Dec 31"));
            }
            if (items.Count > 0) o["byDec31"] = new JsonArray(items.Take(5).ToArray());
        }

        var deadlines = dated.Where(x => x.d <= today.AddDays(90) &&
                (x.a.Title.Contains("Social Security", StringComparison.OrdinalIgnoreCase) || x.a.Title.Contains("Medicare", StringComparison.OrdinalIgnoreCase)))
            .Take(4).Select(x => Line(x, Clean)).ToArray();
        if (deadlines.Length > 0) o["ssMedicareDeadlines90Days"] = new JsonArray(deadlines);
        return o;
    }

    // ---- Scheduled jobs ----

    /// <summary>The user's active jobs whose next run falls on <paramref name="day"/> (not the monitor's own follow-ups):
    /// "h:mm tt title". Null when none.</summary>
    public static JsonArray? ScheduledOn(IEnumerable<ScheduledJob> jobs, DateOnly day, DateTime? notBefore = null)
    {
        var list = jobs.Where(j => j.Active && !j.IsMonitorFollowUp && j.NextRun is { } n && DateOnly.FromDateTime(n) == day && (notBefore is null || n >= notBefore))
            .OrderBy(j => j.NextRun).Take(8).Select(j => (JsonNode)$"{j.NextRun!.Value.ToString("h:mm tt", Us)} {Trim(j.Title, 100)}").ToArray();
        return list.Length == 0 ? null : new JsonArray(list);
    }
}
