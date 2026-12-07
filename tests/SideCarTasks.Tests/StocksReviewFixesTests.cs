using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>Dividend frequency / specials, CD coupons, story retries, re-import matching and US fund names.</summary>
public class StocksReviewFixesTests
{
    private static readonly DateOnly Today = new(2026, 12, 6);

    private static List<DividendRecord> Every(int days, int count, decimal amount = 0.25m) =>
        Enumerable.Range(0, count).Select(i => new DividendRecord(Today.AddDays(-days * (count - i) + days / 2), null, amount)).ToList();

    [Theory]
    [InlineData(30, 12, 12)]
    [InlineData(91, 8, 4)]
    [InlineData(182, 4, 2)]
    [InlineData(365, 2, 1)]
    public void Frequency_from_the_median_gap(int days, int count, int expected) =>
        Assert.Equal(expected, PortfolioAnalytics.InferFrequency(Every(days, count), Today));

    [Fact]
    public void Frequency_ignores_a_stray_extra_date_and_needs_a_recent_payment()
    {
        // Quarterly for two years plus one extra date in between: the count-based rule said monthly, the median says quarterly.
        var q = Every(91, 8);
        q.Add(new DividendRecord(q[5].ExDate.AddDays(20), null, 0.25m));
        Assert.Equal(4, PortfolioAnalytics.InferFrequency(q, Today));
        Assert.Equal(1, PortfolioAnalytics.InferFrequency([new(Today.AddDays(-100), null, 1m)], Today));
        Assert.Null(PortfolioAnalytics.InferFrequency([new(Today.AddDays(-500), null, 1m), new(Today.AddDays(-410), null, 1m)], Today));
        Assert.Null(PortfolioAnalytics.InferFrequency([], Today));
    }

    [Fact]
    public void Specials_dont_set_the_forward_rate()
    {
        var history = new List<DividendRecord>
        {
            new(new DateOnly(2026, 3, 1), null, 0.50m), new(new DateOnly(2026, 6, 1), null, 0.50m),
            new(new DateOnly(2026, 9, 1), null, 0.50m),
            new(new DateOnly(2026, 9, 20), null, 3.00m, Special: true), // marked special by the source
        };
        Assert.Equal(2.00m, PortfolioAnalytics.AnnualDividend(history, Today));
        var inc = PortfolioAnalytics.Income([new DividendHolding("ABC", 100, history)], [], 10_000m, Today);
        Assert.Equal(200m, inc.ForwardAnnual);
        Assert.Equal((1.50m + 3.00m) * 100m, inc.Trailing12); // it was paid, so it counts in the trailing 12 months
        // Unmarked: an amount far above the usual one is left out of the pattern too.
        var unmarked = history.Take(3).Append(new DividendRecord(new DateOnly(2026, 9, 20), null, 3.00m)).ToList();
        Assert.Equal(3, PortfolioAnalytics.Regular(unmarked).Count);
        Assert.Equal(2.00m, PortfolioAnalytics.AnnualDividend(unmarked, Today));
        Assert.Equal(new DateOnly(2026, 12, 1), PortfolioAnalytics.NextExDividend(unmarked, new DateOnly(2026, 11, 1))!.Value.Date);
    }

    [Fact]
    public void Coupons_count_in_the_next_30_and_90_days()
    {
        var inc = PortfolioAnalytics.Income([], [
            new FixedHolding("CD1", 20_000, 5m, new DateOnly(2026, 12, 20)),   // a short CD: a year of interest at maturity in 14 days
            new FixedHolding("CD2", 10_000, 4m, new DateOnly(2027, 8, 15), CouponFrequency.Semiannual), // semiannual: Feb 15 within 90 days
            new FixedHolding("CD3", 10_000, 4m, new DateOnly(2026, 11, 1)),    // matured: nothing
            new FixedHolding("CD4", 10_000, null, new DateOnly(2027, 1, 10)),  // no rate: principal only
        ], 0m, Today);
        Assert.Equal(1_000m, inc.Next30);
        Assert.Equal(1_000m + 200m, inc.Next90);
        Assert.Equal(20_000m + 10_000m, inc.MaturingNext90);
        Assert.Equal(1_000m + 400m, inc.ForwardAnnual);
        Assert.Equal(2, inc.Upcoming.Count(i => i.Kind == "coupon"));
    }

    [Fact]
    public void A_failed_story_is_tried_once_per_slot()
    {
        var slots = InsightStory.ParseTimes("10:00,12:30,16:30");
        var day = new DateTime(2026, 12, 7);
        // Started at 10:01 and failed (no story written): not retried for the 10:00 slot.
        Assert.Null(InsightStory.DueSlot(slots, day.AddHours(10.5), true, null, lastStartedEastern: day.AddHours(10).AddMinutes(1)));
        Assert.Null(InsightStory.DueSlot(slots, day.AddHours(12.2), true, null, lastStartedEastern: day.AddHours(10).AddMinutes(1)));
        // The next slot is due again.
        Assert.Equal(new TimeOnly(12, 30), InsightStory.DueSlot(slots, day.AddHours(12.6), true, null, lastStartedEastern: day.AddHours(10).AddMinutes(1)));
        // A refresh started just before the slot: not within the minimum gap.
        Assert.Null(InsightStory.DueSlot(slots, day.AddHours(12.5).AddMinutes(5), true, null, lastStartedEastern: day.AddHours(12.5).AddMinutes(-5)));
        Assert.Equal(new TimeOnly(12, 30), InsightStory.DueSlot(slots, day.AddHours(12.5).AddMinutes(20), true, null, lastStartedEastern: day.AddHours(12.5).AddMinutes(-5)));
    }

    [Fact]
    public void Reimport_matches_cash_and_cds_keyed_differently()
    {
        var held = new List<HeldKey>
        {
            new("AAPL", HoldingKinds.Stock, null, 10),
            new("MSFT", HoldingKinds.Stock, null, 5),                                       // sold since
            new("CASH-1A2B3C", HoldingKinds.Cash, "Cash", 1200),                            // screenshot key
            new("FI-ABCDEF", HoldingKinds.Fixed, "BANK OF X 4.15% CD DUE 03/15/27", 10_000, new DateOnly(2027, 3, 15)),
            new("FI-999999", HoldingKinds.Fixed, "OTHER BANK CD", 5_000, new DateOnly(2027, 6, 1)),
        };
        var incoming = new List<HeldKey>
        {
            new("AAPL", HoldingKinds.Stock, null, 12),
            new("SPAXX", HoldingKinds.Cash, "FIDELITY GOVERNMENT MONEY MARKET", 1500),       // CSV key
            new("06051XAB1", HoldingKinds.Fixed, "Bank of X 4.15% CD due 03/15/27", 10_000, new DateOnly(2027, 3, 15)),  // by name
            new("12345ZZZ9", HoldingKinds.Fixed, "OTHER BANK NA CD", 5_000, new DateOnly(2027, 6, 1)),                 // by face + maturity
        };
        var m = StockImportReview.MatchHeld(held, incoming);
        Assert.Equal(["AAPL", "CASH-1A2B3C", "FI-ABCDEF", "FI-999999"], m);
        Assert.Equal(["MSFT"], StockImportReview.NotInImport(held, incoming).Select(h => h.Symbol));
        // Two cash rows on one side: no guessing.
        var twoCash = incoming.Append(new HeldKey("CORE", HoldingKinds.Cash, "Core", 10)).ToList();
        Assert.Null(StockImportReview.MatchHeld(held, twoCash)[1]);
        Assert.Equal("BANK OF X 4 15 CD DUE 03 15 27", StockImportReview.NormName(" Bank of X 4.15% CD  due 03/15/27 "));
    }

    private static HoldingFigures Fig(string symbol, decimal value, decimal weight, string kind = HoldingKinds.Stock) =>
        new(symbol, 1, null, value, value, value, 0, 0, null, null, null, weight, kind);

    [Fact]
    public void Concentration_is_single_issuer_equity_only()
    {
        var p = new PortfolioFigures([
            Fig("CD1", 30_000, 30m, HoldingKinds.Fixed), Fig("SPAXX", 25_000, 25m, HoldingKinds.Cash),
            Fig("BND", 21_000, 21m), Fig("VGIT", 1_000, 1m), Fig("AAPL", 23_000, 23m),
        ], 100_000, 0, 0, null, null, null, 5, 0, 0);
        var c = StockMath.Concentrated(p);
        Assert.Equal(["AAPL"], c.Select(x => x.Symbol));
        Assert.False(c[0].Fund);
        // A diversified fund: no warning at 30%, a soft note only over 50%.
        var funds = new PortfolioFigures([Fig("VOO", 60_000, 60m), Fig("QQQ", 30_000, 30m), Fig("XYZ", 10_000, 10m)], 100_000, 0, 0, null, null, null, 3, 0, 0);
        var f = StockMath.Concentrated(funds);
        Assert.Equal(["VOO"], f.Select(x => x.Symbol));
        Assert.True(f[0].Fund);
        // Classes: quote types and names refine unknown symbols.
        Assert.Equal(ConcentrationClass.None, SectorMap.ConcentrationOf("ZZBF", null, "etf", "Acme Short-Term Bond ETF"));
        Assert.Equal(ConcentrationClass.Fund, SectorMap.ConcentrationOf("ZZEQ", null, "etf", "Acme Equity ETF"));
        Assert.Equal(ConcentrationClass.Fund, SectorMap.ConcentrationOf("VTSAX", HoldingKinds.Other));
        Assert.Equal(ConcentrationClass.None, SectorMap.ConcentrationOf("FXNAX", HoldingKinds.Other, null, "Fidelity US Bond Index"));
        Assert.Equal(ConcentrationClass.Single, SectorMap.ConcentrationOf("NVDA", null, "stock"));
        Assert.Equal(ConcentrationClass.Single, SectorMap.ConcentrationOf("WES", null));
        Assert.Equal(ConcentrationClass.Fund, SectorMap.ConcentrationOf("XLE", null));
        foreach (var bond in new[] { "BND", "VGIT", "IAGG", "SCHO", "STIP", "VWOB" }) Assert.Equal(ConcentrationClass.None, SectorMap.ConcentrationOf(bond, null, "etf"));
    }

    [Fact]
    public void Maturities_collapse_into_windows()
    {
        var b = PortfolioAnalytics.MaturityBuckets([
            new FixedHolding("A", 25_000, 4m, Today.AddDays(3)),
            new FixedHolding("B", 20_000, 4m, Today.AddDays(12)), new FixedHolding("C", 12_000, 5m, Today.AddDays(30)),
            new FixedHolding("D", 40_000, 4m, Today.AddDays(200)),
            new FixedHolding("E", 5_000, 4m, Today.AddDays(-2)),
            new FixedHolding("F", 5_000, 4m, null),
        ], Today);
        Assert.Equal(["matured", "7d", "30d", "later"], b.Select(x => x.Key));
        Assert.Equal(32_000m, b[2].Face);
        Assert.Equal(["B", "C"], b[2].Holdings.Select(h => h.Symbol));
        Assert.Equal("$5K matured · $25K next 7 days · $32K in 8–30 days · $40K later", PortfolioAnalytics.MaturityLine(b));
        Assert.Equal("$2.5K", PortfolioAnalytics.ShortMoney(2_500m));
        Assert.Equal("$1.2M", PortfolioAnalytics.ShortMoney(1_234_567m));
        Assert.Equal("$950", PortfolioAnalytics.ShortMoney(950m));
        Assert.Empty(PortfolioAnalytics.MaturityBuckets([], Today));
    }

    [Fact]
    public void Us_funds_are_not_international()
    {
        Assert.Equal(SectorMap.BroadUs, SectorMap.SectorFor("SCHA", null, null));
        Assert.Equal(SectorMap.BroadUs, SectorMap.FromFundName("Schwab U.S. Small-Cap ETF"));
        Assert.Equal(SectorMap.BroadUs, SectorMap.FromFundName("iShares Core US Global Leaders"));
        Assert.Equal(SectorMap.International, SectorMap.FromFundName("Vanguard Total World Stock ex US"));
        Assert.Equal(SectorMap.International, SectorMap.SectorFor("SCHF", null, null));
        Assert.Equal("Small caps", SectorMap.ClusterLabel([("SCHA", 10, SectorMap.BroadUs), ("IWM", 10, SectorMap.BroadUs)]));
    }
}
