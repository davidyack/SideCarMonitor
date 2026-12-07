using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

public class PortfolioAnalyticsTests
{
    private static HoldingFigures H(string sym, decimal shares, decimal price, decimal prev, string kind = HoldingKinds.Stock) =>
        StockMath.Holding(new HoldingInput(sym, shares, null, kind, kind == HoldingKinds.Stock ? null : price), new PriceInput(price, prev));

    [Fact]
    public void Today_attribution_in_dollars_and_points()
    {
        // Yesterday: AAA 1000, BBB 1000, cash 2000 = 4000. Today AAA +100, BBB -50.
        var holdings = new[] { H("AAA", 10, 110, 100), H("BBB", 10, 95, 100), H("CASH", 2000, 1, 1, HoldingKinds.Cash) };
        var a = PortfolioAnalytics.Today(holdings);
        Assert.Equal(1.25m, a.PortfolioPercent);
        var c = Assert.Single(a.Contributors);
        Assert.Equal("AAA", c.Symbol);
        Assert.Equal(100m, c.Dollars);
        Assert.Equal(2.5m, c.Points);
        Assert.Equal(25m, c.Weight);
        Assert.Equal(10m, c.ReturnPercent);
        var d = Assert.Single(a.Detractors);
        Assert.Equal(-1.25m, d.Points);
    }

    [Fact]
    public void Today_attribution_empty_without_values()
    {
        var a = PortfolioAnalytics.Today([]);
        Assert.Null(a.PortfolioPercent);
        Assert.Empty(a.Contributors);
    }

    private static IReadOnlyList<(DateOnly, decimal)> Closes(DateOnly start, params decimal[] values) =>
        values.Select((v, i) => (start.AddDays(i), v)).ToList();

    [Fact]
    public void Period_attribution_uses_the_close_before_the_start()
    {
        var closes = new Dictionary<string, IReadOnlyList<(DateOnly, decimal)>>
        {
            ["AAA"] = Closes(new DateOnly(2026, 11, 29), 50, 100, 105, 110), // Nov 30 close 100 is the last before Dec 1
            ["BBB"] = Closes(new DateOnly(2026, 11, 29), 200, 200, 190, 180),
        };
        var holdings = new[] { H("AAA", 10, 110, 105), H("BBB", 5, 180, 190), H("CASH", 1000, 1, 1, HoldingKinds.Cash) };
        var a = PortfolioAnalytics.Period(holdings, closes, new DateOnly(2026, 12, 1));
        // Base: 1000 + 1000 + 1000 = 3000; AAA +100, BBB -100.
        Assert.Equal(0m, a.PortfolioPercent);
        Assert.Equal("AAA", a.Contributors[0].Symbol);
        Assert.Equal(100m, a.Contributors[0].Dollars);
        Assert.Equal(-100m / 3000m * 100m, a.Detractors[0].Points);
    }

    [Fact]
    public void StartClose_falls_back_to_first_close_after()
    {
        var bars = Closes(new DateOnly(2026, 3, 1), 10, 11);
        Assert.Equal(10m, PortfolioAnalytics.StartClose(bars, new DateOnly(2026, 1, 1)));
        Assert.Equal(11m, PortfolioAnalytics.StartClose(bars, new DateOnly(2026, 3, 5)));
        Assert.Null(PortfolioAnalytics.StartClose([], new DateOnly(2026, 1, 1)));
    }

    [Fact]
    public void Returns_for_standard_periods()
    {
        var today = new DateOnly(2026, 12, 6);
        var series = new List<(DateOnly, decimal)>
        {
            (today.AddYears(-1), 80m), (new DateOnly(2025, 12, 31), 100m), (new DateOnly(2026, 11, 30), 120m), (today, 126m),
        };
        var r = PortfolioAnalytics.Returns(series, today, 0.5m);
        Assert.Equal(0.5m, r.Today);
        Assert.Equal(5m, r.MonthToDate);
        Assert.Equal(26m, r.YearToDate);
        Assert.Equal(57.5m, r.OneYear);
    }

    [Fact]
    public void Return_since_is_null_when_history_starts_late()
    {
        var series = new List<(DateOnly, decimal)> { (new DateOnly(2026, 6, 1), 10m), (new DateOnly(2026, 12, 1), 12m) };
        Assert.Null(PortfolioAnalytics.ReturnSince(series, new DateOnly(2026, 1, 1)));
        Assert.Null(PortfolioAnalytics.Returns(series, new DateOnly(2026, 12, 6), null).OneYear);
    }

    private static List<(DateOnly, decimal)> Walk(int n, Func<int, double> ret, decimal start = 100m)
    {
        var list = new List<(DateOnly, decimal)>();
        var v = (double)start;
        var d = new DateOnly(2026, 1, 1);
        for (var i = 0; i < n; i++) { list.Add((d.AddDays(i), (decimal)v)); v *= 1 + ret(i); }
        return list;
    }

    private static double Noise(int i) => Math.Sin(i * 1.7) * 0.01 + Math.Cos(i * 0.37) * 0.004;

    [Fact]
    public void Beta_of_a_double_leveraged_series_is_two()
    {
        var bench = Walk(120, Noise);
        var lev = Walk(120, i => 2 * Noise(i));
        Assert.Equal(2.0, PortfolioAnalytics.Beta(lev, bench)!.Value, 2);
        Assert.Equal(1.0, PortfolioAnalytics.Correlation(lev, bench)!.Value, 3);
        Assert.Null(PortfolioAnalytics.Beta(lev.Take(30).ToList(), bench));
    }

    [Fact]
    public void Volatility_and_drawdown()
    {
        var flat = Walk(60, _ => 0);
        Assert.Equal(0.0, PortfolioAnalytics.AnnualVolatility(flat)!.Value, 6);
        var series = new List<(DateOnly, decimal)> { (new DateOnly(2026, 1, 1), 100m), (new DateOnly(2026, 6, 1), 125m), (new DateOnly(2026, 12, 1), 100m) };
        var dd = PortfolioAnalytics.Drawdown(series)!.Value;
        Assert.Equal(-20m, dd.Percent);
        Assert.Equal(new DateOnly(2026, 6, 1), dd.HighDate);
        Assert.Equal(0m, PortfolioAnalytics.Drawdown([(new DateOnly(2026, 1, 1), 5m)])!.Value.Percent);
    }

    [Fact]
    public void Top_weight_and_breakdown()
    {
        var p = StockMath.Portfolio([new("A", 1, null, HoldingKinds.Other, 60), new("B", 1, null, HoldingKinds.Other, 30), new("C", 1, null, HoldingKinds.Other, 10)], _ => null);
        Assert.Equal(90m, PortfolioAnalytics.TopWeight(p.Holdings, 2));
        var b = PortfolioAnalytics.Breakdown(p.Holdings, h => h.Symbol == "A" ? "X" : "Y");
        Assert.Equal(("X", 60m), b[0]);
        Assert.Equal(("Y", 40m), b[1]);
    }

    [Fact]
    public void Clusters_group_correlated_holdings()
    {
        var a = Walk(120, Noise);
        var b = Walk(120, i => Noise(i) * 1.3);
        var c = Walk(120, i => Math.Sin(i * 0.9 + 2) * 0.012); // unrelated
        var series = new Dictionary<string, IReadOnlyList<(DateOnly, decimal)>> { ["WES"] = a, ["AMLP"] = b, ["MSFT"] = c };
        var clusters = PortfolioAnalytics.Clusters([("WES", 12m), ("AMLP", 10m), ("MSFT", 30m)], series,
            syms => SectorMap.ClusterLabel(syms.Select(s => (s, 1m, SectorMap.SectorFor(s, null, null))).ToList()));
        var cl = Assert.Single(clusters);
        Assert.Equal(["WES", "AMLP"], cl.Symbols);
        Assert.Equal(22m, cl.Weight);
        Assert.Equal("Energy: Midstream / MLPs", cl.Label);
    }

    [Fact]
    public void Small_clusters_are_dropped()
    {
        var a = Walk(120, Noise);
        var series = new Dictionary<string, IReadOnlyList<(DateOnly, decimal)>> { ["X"] = a, ["Y"] = a };
        Assert.Empty(PortfolioAnalytics.Clusters([("X", 2m), ("Y", 2m)], series, _ => "x"));
    }

    [Fact]
    public void Income_declared_projected_and_cd()
    {
        var today = new DateOnly(2026, 12, 6);
        var history = new List<DividendRecord>
        {
            new(new DateOnly(2026, 2, 10), new DateOnly(2026, 2, 24), 0.50m),
            new(new DateOnly(2026, 5, 10), new DateOnly(2026, 5, 24), 0.50m),
            new(new DateOnly(2026, 8, 10), new DateOnly(2026, 8, 24), 0.50m),
            new(new DateOnly(2026, 11, 28), new DateOnly(2026, 12, 12), 0.55m), // declared, pays in 6 days
        };
        var inc = PortfolioAnalytics.Income(
            [new DividendHolding("ABC", 100, history)],
            [new FixedHolding("CD1", 10_000, 4.5m, new DateOnly(2027, 1, 15))],
            100_000m, today);
        Assert.Equal(55m, inc.Next30);
        // Next projected: ex Feb 28 → pay Mar 14, beyond 90 days (Mar 6), so only the declared one, plus the CD's
        // interest at maturity Jan 15 (a short CD pays at maturity by default: a year of 10,000 × 4.5%).
        Assert.Equal(55m + 450m, inc.Next90);
        Assert.Contains(inc.Upcoming, i => i.Kind == "coupon" && i.Symbol == "CD1" && i.Amount == 450m && i.Estimated);
        Assert.Equal((0.50m * 3 + 0.55m) * 100m, inc.Trailing12);
        Assert.Equal(0.55m * 4 * 100m + 450m, inc.ForwardAnnual);
        Assert.Equal(10_000m, inc.MaturingNext90);
        Assert.Equal(0.67m, inc.ForwardYieldPercent);
        Assert.Contains(inc.Upcoming, i => i.Kind == "maturity" && i.Symbol == "CD1");
    }

    [Fact]
    public void Income_projects_monthly_payers()
    {
        var today = new DateOnly(2026, 12, 6);
        var history = Enumerable.Range(0, 12).Select(i => new DividendRecord(new DateOnly(2025, 12, 1).AddMonths(i), null, 0.10m)).ToList();
        var inc = PortfolioAnalytics.Income([new DividendHolding("M", 10, history)], [], 0m, today);
        Assert.Equal(12, PortfolioAnalytics.InferFrequency(history, today));
        Assert.True(inc.Upcoming.Count >= 3);
        Assert.All(inc.Upcoming, i => Assert.True(i.Estimated));
        Assert.Null(inc.ForwardYieldPercent);
    }

    [Fact]
    public void Annual_dividend_next_ex_and_ladder()
    {
        var today = new DateOnly(2026, 12, 6);
        var q = new List<DividendRecord> { new(new DateOnly(2026, 3, 1), null, 0.25m), new(new DateOnly(2026, 6, 1), null, 0.25m), new(new DateOnly(2026, 9, 1), null, 0.30m) };
        Assert.Equal(1.20m, PortfolioAnalytics.AnnualDividend(q, today));
        var next = PortfolioAnalytics.NextExDividend(q, today)!.Value;
        Assert.Equal(new DateOnly(2027, 3, 1), next.Date);
        Assert.True(next.Estimated);
        q.Add(new(new DateOnly(2026, 12, 20), null, 0.30m));
        Assert.Equal((new DateOnly(2026, 12, 20), 0.30m, false), PortfolioAnalytics.NextExDividend(q, today));
        Assert.Null(PortfolioAnalytics.AnnualDividend([new(new DateOnly(2024, 1, 1), null, 1m)], today));

        var ladder = PortfolioAnalytics.Ladder([
            new FixedHolding("A", 10_000, 4m, new DateOnly(2027, 3, 15)),
            new FixedHolding("B", 30_000, 5m, new DateOnly(2027, 3, 1)),
            new FixedHolding("C", 5_000, null, new DateOnly(2026, 11, 1)),
            new FixedHolding("D", 5_000, 4m, null)], today);
        Assert.Equal(["Matured", "2027-03"], ladder.Select(r => r.Bucket));
        Assert.Equal(40_000m, ladder[1].Face);
        Assert.Equal(4.75m, ladder[1].AverageRate);
        Assert.Equal("B", ladder[1].Holdings[0].Symbol);
        var years = PortfolioAnalytics.Ladder([new FixedHolding("Y", 1000, 4m, new DateOnly(2030, 5, 1)), new FixedHolding("Z", 1000, 4m, new DateOnly(2027, 1, 1))], today);
        Assert.Equal(["2027", "2030"], years.Select(r => r.Bucket));
    }

    [Fact]
    public void Versus_benchmark()
    {
        Assert.Equal(("beat", 0.4m), PortfolioAnalytics.VersusBenchmark(1.2m, 0.8m));
        Assert.Equal(("lagged", -0.5m), PortfolioAnalytics.VersusBenchmark(-0.7m, -0.2m));
        Assert.Equal("matched", PortfolioAnalytics.VersusBenchmark(0.51m, 0.5m)!.Value.Verdict);
        Assert.Null(PortfolioAnalytics.VersusBenchmark(null, 1m));
    }
}

public class SectorMapTests
{
    [Fact]
    public void Sector_by_kind_static_map_and_fundamentals()
    {
        Assert.Equal(SectorMap.Cash, SectorMap.SectorFor("SPAXX", HoldingKinds.Cash, null));
        Assert.Equal(SectorMap.FixedIncome, SectorMap.SectorFor("912797XX1", HoldingKinds.Fixed, null));
        Assert.Equal("Energy", SectorMap.SectorFor("xle", null, "Technology"));
        Assert.Equal("Technology", SectorMap.SectorFor("ZZZ", null, "Technology"));
        Assert.Equal(SectorMap.Other, SectorMap.SectorFor("ZZZ", null, null));
        Assert.Equal("Energy", SectorMap.FromMorningstarCode(309));
        Assert.Null(SectorMap.FromMorningstarCode(999));
    }

    [Fact]
    public void Fund_names()
    {
        Assert.Equal(SectorMap.Bonds, SectorMap.FromFundName("Vanguard Intermediate-Term Treasury ETF"));
        Assert.Equal(SectorMap.Bonds, SectorMap.SectorFor("SCHO", null, null, "Schwab Short-Term US Treasury ETF"));
        Assert.Equal(SectorMap.International, SectorMap.FromFundName("SPDR Portfolio Developed World ex-US ETF"));
        Assert.Equal(SectorMap.BroadUs, SectorMap.FromFundName("Vanguard ESG U.S. Stock ETF"));
        Assert.Equal(SectorMap.Commodities, SectorMap.FromFundName("abrdn Gold ETF Trust"));
        Assert.Null(SectorMap.FromFundName("Acme Corp"));
        Assert.Equal("Technology", SectorMap.SectorFor("ZZZ", null, "Technology", "Some Bond Fund"));
    }

    [Fact]
    public void Cluster_labels()
    {
        Assert.Equal("S&P 500", SectorMap.ClusterLabel([("SPY", 10, SectorMap.BroadUs), ("VOO", 10, SectorMap.BroadUs)]));
        Assert.Equal("Technology", SectorMap.ClusterLabel([("MSFT", 10, "Technology"), ("AAPL", 10, "Technology")]));
        Assert.StartsWith("Mixed", SectorMap.ClusterLabel([("A", 10, "Energy"), ("B", 10, "Utilities"), ("C", 10, "Healthcare")]));
    }
}

public class InsightStoryTests
{
    [Fact]
    public void Parses_story_watch_and_masks_totals()
    {
        var reply = "Here: {\"story\":\"Up **$1,234** today; the account is worth $250,000 now. See [Reuters](https://reuters.com/x).\",\"watch\":[\"NVDA earnings Wed\",\"\"]}";
        var s = InsightStory.Parse(reply, [250_100m])!;
        Assert.Contains("$1,234", s.Story);
        Assert.DoesNotContain("250,000", s.Story);
        Assert.Contains(MonitorPrivacy.Mask, s.Story);
        Assert.Contains("Reuters", s.Story);
        Assert.DoesNotContain("https://", s.Story);
        Assert.Equal(["NVDA earnings Wed"], s.Watch);
        Assert.Equal("https://reuters.com/x", Assert.Single(s.Sources).Url);
    }

    [Fact]
    public void Plain_text_reply_and_empty()
    {
        Assert.Equal("Quiet day.", InsightStory.Parse("Quiet day.", [])!.Story);
        Assert.Null(InsightStory.Parse("", []));
        Assert.Null(InsightStory.Parse("{\"story\":\"\"}", []));
    }

    [Fact]
    public void Due_slot_rules()
    {
        var slots = InsightStory.ParseTimes("16:30, 10:00,bad,12:30");
        Assert.Equal([new TimeOnly(10, 0), new TimeOnly(12, 30), new TimeOnly(16, 30)], slots);
        var day = new DateTime(2026, 12, 7);
        Assert.Null(InsightStory.DueSlot(slots, day.AddHours(9), true, null));
        Assert.Equal(new TimeOnly(10, 0), InsightStory.DueSlot(slots, day.AddHours(10.1), true, null));
        Assert.Null(InsightStory.DueSlot(slots, day.AddHours(10.1), false, null));
        Assert.Null(InsightStory.DueSlot(slots, day.AddHours(10.1), true, day.AddHours(10.05)));
        Assert.Equal(new TimeOnly(12, 30), InsightStory.DueSlot(slots, day.AddHours(13), true, day.AddHours(10.05)));
        // 10:00 missed by more than 3 h (kiosk off) is skipped; the last slot of the day isn't.
        Assert.Null(InsightStory.DueSlot([new TimeOnly(10, 0), new TimeOnly(16, 30)], day.AddHours(14), true, null));
        Assert.Equal(new TimeOnly(16, 30), InsightStory.DueSlot(slots, day.AddHours(21), true, day.AddHours(13)));
    }

    [Fact]
    public void Refresh_refusals()
    {
        var now = new DateTime(2026, 12, 7, 11, 0, 0);
        Assert.Null(InsightStory.RefreshRefusal(now, null, false, 0, 6));
        Assert.NotNull(InsightStory.RefreshRefusal(now, null, true, 0, 6));
        Assert.NotNull(InsightStory.RefreshRefusal(now, null, false, 6, 6));
        Assert.NotNull(InsightStory.RefreshRefusal(now, now.AddMinutes(-5), false, 1, 6));
        Assert.Null(InsightStory.RefreshRefusal(now, now.AddMinutes(-20), false, 1, 6));
    }
}
