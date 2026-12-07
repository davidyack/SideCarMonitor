using System.Text.Json.Nodes;
using SideCarTasks;
using SideCarTasks.Retirement;

namespace SideCarTasks.Tests;

public class BriefFactsTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 8, 5, 0);

    [Fact]
    public void Workstream_counts_ranks_and_tracks_changes()
    {
        var last = Now.AddHours(-12);
        var cards = new List<BriefCard>
        {
            new("a", "Old draft", "review", false, last.AddDays(-2)),
            new("b", "Approve the vendor", "needs-you", true, last.AddHours(1)),
            new("c", "Signal: disk", "watch", false, last.AddHours(2)),
            new("d", "Pick a date", "needs-you", false, last.AddHours(-1)),
        };
        var o = BriefFacts.Workstream(cards, last, ["a", "x", "y"])!;
        Assert.Equal(4, (int)o["waiting"]!);
        Assert.Equal(2, (int)o["needsYou"]!);
        Assert.Equal(["Approve the vendor", "Pick a date", "Signal: disk"], o["top3"]!.AsArray().Select(n => (string)n!).ToArray());
        Assert.Equal(2, (int)o["newSinceLastBrief"]!);
        Assert.Equal(2, (int)o["resolvedSinceLastBrief"]!);
    }

    [Fact]
    public void Workstream_empty_is_null_unless_something_was_resolved()
    {
        Assert.Null(BriefFacts.Workstream([], Now, null));
        Assert.Null(BriefFacts.Workstream([], Now, []));
        var o = BriefFacts.Workstream([], Now, ["gone"])!;
        Assert.Equal(1, (int)o["resolvedSinceLastBrief"]!);
        Assert.False(BriefFacts.Workstream([new("a", "t", "watch", false, Now)], null, null)!.ContainsKey("resolvedSinceLastBrief"));
    }

    [Fact]
    public void Workstream_titles_are_trimmed_to_one_line()
    {
        var o = BriefFacts.Workstream([new("a", "line one\nline two " + new string('x', 300), "watch", false, Now)], null, null)!;
        var t = (string)o["top3"]![0]!;
        Assert.DoesNotContain("\n", t);
        Assert.True(t.Length <= BriefFacts.MaxTitle);
        Assert.EndsWith("…", t);
    }

    private static StocksBriefInput Input(Action<StocksBriefInputBuilder>? edit = null)
    {
        var b = new StocksBriefInputBuilder();
        edit?.Invoke(b);
        return b.Build();
    }

    private sealed class StocksBriefInputBuilder
    {
        public DateTime? QuotesAt = Now.AddDays(-3).Date.AddHours(16);
        public IReadOnlyList<decimal> Sensitive = [1_262_500m, 512_300m];
        public string? Verdict = "Solid, but too much cash for a 60/40 plan; the $1.26M total is mostly bonds.";
        public IReadOnlyList<BriefFinding> Findings = [new(Now.AddHours(-2), "NVDA filed an 8-K", ["NVDA"]), new(Now.AddDays(-1).AddHours(-1), "Older finding", ["X"])];
        public StocksBriefInput Build() => new()
        {
            Morning = true, Now = Now, LastBrief = Now.AddHours(-12), MarketState = "closed", MarketDescription = "Market is closed",
            NextState = "premarket", NextChange = "04:00", QuotesAt = QuotesAt, PortfolioPct = 0.4567m, SpyPct = 0.21m, VsSpyPts = 0.25m,
            VsSpyVerdict = "ahead of",
            Gainers = [new("AAPL", 2.345m), new("MSFT", 1.1m), new("FLAT", 0m)],
            Losers = [new("TSLA", -3.2m), new("UP", 0.5m)],
            Concerns = [new("Low: tidy up", "low"), new("Too much cash", "high"), new("Info only", "info"), new("Single stock 25%", "medium")],
            InsightsVerdict = Verdict, Findings = Findings,
            Maturities = [new("CD1", "Ally 12-mo CD", DateOnly.FromDateTime(Now).AddDays(3), 25_000m), new("CD2", null, DateOnly.FromDateTime(Now).AddDays(5), 10_000m),
                          new("CD3", "Later CD", DateOnly.FromDateTime(Now).AddDays(30), 50_000m)],
            Earnings = [new("ORCL", DateOnly.FromDateTime(Now).AddDays(2)), new("ORCL", DateOnly.FromDateTime(Now).AddDays(2)), new("FDX", DateOnly.FromDateTime(Now).AddDays(12))],
            Sensitive = Sensitive,
        };
    }

    [Fact]
    public void Stocks_morning_shape_uses_last_session_and_percent_only()
    {
        var o = BriefFacts.Stocks(Input())!;
        Assert.Equal("closed", (string)o["market"]!["state"]!);
        Assert.Equal("premarket at 04:00 ET", (string)o["market"]!["next"]!);
        Assert.False(o.ContainsKey("today"));
        var move = o["lastSession"]!.AsObject();
        Assert.Equal(0.46m, (decimal)move["portfolioPct"]!);
        Assert.Equal("ahead of", (string)move["vsSp500"]!);
        Assert.Equal(["AAPL", "MSFT"], move["topGainers"]!.AsArray().Select(n => (string)n!["symbol"]!).ToArray());
        Assert.Equal(["TSLA"], move["topLosers"]!.AsArray().Select(n => (string)n!["symbol"]!).ToArray());
        Assert.Equal(["Too much cash", "Single stock 25%", "Low: tidy up"], o["topConcerns"]!.AsArray().Select(n => (string)n!["title"]!).ToArray());
        Assert.Equal(["NVDA filed an 8-K"], o["monitorFindingsSinceLastBrief"]!.AsArray().Select(n => (string)n!).ToArray());
        Assert.Equal(2, (int)o["maturitiesNext7Days"]!["count"]!);
        Assert.Equal(35_000m, (decimal)o["maturitiesNext7Days"]!["amount"]!);
        Assert.Equal(["ORCL Wed Dec 9"], o["earningsThisWeek"]!.AsArray().Select(n => (string)n!).ToArray());
    }

    [Fact]
    public void Stocks_today_key_when_quotes_are_from_today()
    {
        var o = BriefFacts.Stocks(Input(b => b.QuotesAt = Now.AddMinutes(-5)))!;
        Assert.True(o.ContainsKey("today"));
        Assert.False(o.ContainsKey("lastSession"));
    }

    [Fact]
    public void Stocks_masks_account_totals_in_every_text()
    {
        var o = BriefFacts.Stocks(Input(b =>
        {
            b.Findings = [new(Now.AddHours(-1), "Portfolio now $512,300 after the drop", ["X"])];
        }))!;
        var json = o.ToJsonString();
        Assert.DoesNotContain("1.26M", json);
        Assert.DoesNotContain("512,300", json);
        Assert.Contains(MonitorPrivacy.Mask, (string)o["insightsVerdict"]!);
    }

    [Fact]
    public void Stocks_nothing_is_null()
    {
        Assert.Null(BriefFacts.Stocks(new StocksBriefInput { Now = Now }));
    }

    private static PlanResult Plan(DateOnly today) => new()
    {
        Ready = true,
        Headline = new Headline { Success = 0.873, SuccessLow = 0.81, SuccessHigh = 0.91, Verdict = "On track", RetireAge = 65, NetWorth = 2_400_000 },
        ThisYear = new ThisYearOut { Year = today.Year, RothConversion = 40_000, Rmd = 0 },
        Actions =
        [
            new ActionItem { Date = today.AddDays(-1).ToString("yyyy-MM-dd"), Title = "Past thing" },
            new ActionItem { Date = today.AddDays(10).ToString("yyyy-MM-dd"), Title = "Harvest tax losses" },
            new ActionItem { Date = today.AddDays(20).ToString("yyyy-MM-dd"), Title = "Roth conversion (~$40K)" },
            new ActionItem { Date = today.AddDays(40).ToString("yyyy-MM-dd"), Title = "You: Medicare enrollment window opens" },
            new ActionItem { Date = today.AddDays(80).ToString("yyyy-MM-dd"), Title = "You: apply for Social Security" },
            new ActionItem { Date = today.AddDays(120).ToString("yyyy-MM-dd"), Title = "Spouse: apply for Social Security" },
        ],
    };

    [Fact]
    public void Retirement_ready_shape()
    {
        var today = new DateOnly(2026, 12, 7);
        var o = BriefFacts.Retirement("ready", Plan(today), today, [2_400_000m])!;
        Assert.Equal("ready", (string)o["state"]!);
        Assert.Equal(87, (int)o["success"]!["pct"]!);
        Assert.Equal(81, (int)o["success"]!["low"]!);
        Assert.Equal(91, (int)o["success"]!["high"]!);
        Assert.Equal(["Dec 17: Harvest tax losses", "Dec 27: Roth conversion (~$40K)"], o["actionsDueSoon"]!.AsArray().Select(n => (string)n!).ToArray());
        Assert.Equal(2, o["byDec31"]!.AsArray().Count);
        Assert.Equal(["Jan 16: You: Medicare enrollment window opens", "Feb 25: You: apply for Social Security"],
            o["ssMedicareDeadlines90Days"]!.AsArray().Select(n => (string)n!).ToArray());
        Assert.DoesNotContain("2,400,000", o.ToJsonString());
        Assert.DoesNotContain("netWorth", o.ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Retirement_by_dec31_only_in_november_and_december()
    {
        var today = new DateOnly(2026, 6, 1);
        var o = BriefFacts.Retirement("ready", Plan(today), today, [])!;
        Assert.False(o.ContainsKey("byDec31"));
    }

    [Fact]
    public void Retirement_by_dec31_falls_back_to_this_years_figures()
    {
        var today = new DateOnly(2026, 11, 2);
        var plan = Plan(today);
        plan.Actions.Clear();
        var o = BriefFacts.Retirement("ready", plan, today, [])!;
        Assert.Equal(["Roth conversion ~$40,000 by Dec 31"], o["byDec31"]!.AsArray().Select(n => (string)n!).ToArray());
    }

    [Fact]
    public void Retirement_states()
    {
        var today = new DateOnly(2026, 12, 7);
        Assert.Equal("needsSetup", (string)BriefFacts.Retirement("needsSetup", null, today, [])!["state"]!);
        Assert.Null(BriefFacts.Retirement("computing", null, today, []));
        Assert.Null(BriefFacts.Retirement("error", null, today, []));
    }

    [Fact]
    public void Scheduled_lists_the_users_active_jobs_on_the_day()
    {
        var day = DateOnly.FromDateTime(Now);
        var jobs = new List<ScheduledJob>
        {
            new() { Title = "Check the drive weather", NextRun = Now.Date.AddHours(15), Status = "active" },
            new() { Title = "Earlier today", NextRun = Now.Date.AddHours(7), Status = "active" },
            new() { Title = "Monitor follow-up", NextRun = Now.Date.AddHours(10), Status = "active", Kind = "monitor" },
            new() { Title = "Cancelled", NextRun = Now.Date.AddHours(11), Status = "cancelled" },
            new() { Title = "Tomorrow", NextRun = Now.Date.AddDays(1).AddHours(9), Status = "active" },
        };
        Assert.Equal(["3:00 PM Check the drive weather"], BriefFacts.ScheduledOn(jobs, day, Now)!.Select(n => (string)n!).ToArray());
        Assert.Equal(["9:00 AM Tomorrow"], BriefFacts.ScheduledOn(jobs, day.AddDays(1))!.Select(n => (string)n!).ToArray());
        Assert.Null(BriefFacts.ScheduledOn(jobs, day.AddDays(5)));
    }
}
