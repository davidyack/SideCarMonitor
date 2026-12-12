using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

public class StockRatingTests
{
    private static List<(DateOnly, decimal)> Series(int days, double startPrice, double dailyDrift, double wiggle = 0.01, int seed = 1)
    {
        var rnd = new Random(seed);
        var list = new List<(DateOnly, decimal)>();
        var d = new DateOnly(2025, 12, 1);
        var p = startPrice;
        for (var i = 0; i < days; i++)
        {
            d = d.AddDays(d.DayOfWeek == DayOfWeek.Friday ? 3 : 1);
            p *= 1 + dailyDrift + (rnd.NextDouble() - 0.5) * 2 * wiggle;
            list.Add((d, (decimal)Math.Round(p, 2)));
        }
        return list;
    }

    private static RatingPeers Peers()
    {
        // Ten peers with spread-out metrics.
        var sector = new Dictionary<string, double[]>();
        double[] Spread(double lo, double hi) => Enumerable.Range(0, 10).Select(i => lo + (hi - lo) * i / 9).ToArray();
        sector["pe"] = Spread(10, 40);
        sector["ps"] = Spread(1, 10);
        sector["pb"] = Spread(1, 12);
        sector["fcfYield"] = Spread(1, 8);
        sector["peg"] = Spread(0.8, 3);
        sector["revGrowth"] = Spread(-5, 25);
        sector["revCagr3"] = Spread(-2, 20);
        sector["epsGrowth"] = Spread(-20, 40);
        sector["epsCagr3"] = Spread(-5, 25);
        sector["grossMargin"] = Spread(20, 70);
        sector["opMargin"] = Spread(5, 40);
        sector["netMargin"] = Spread(3, 30);
        sector["roe"] = Spread(5, 40);
        sector["roa"] = Spread(2, 20);
        sector["fcfMargin"] = Spread(3, 30);
        return new RatingPeers(sector, sector, 10, "Technology");
    }

    private static Financials Strong() => new()
    {
        FiscalYear = 2025, Revenue = 100_000, RevenuePrior = 80_000, Revenue3y = 55_000, Eps = 5, EpsPrior = 3.8m, Eps3y = 2.2m,
        NetIncome = 30_000, GrossProfit = 70_000, OperatingIncome = 40_000, OperatingCashFlow = 38_000, Capex = 5_000,
        Shares = 6_000, Equity = 80_000, Assets = 160_000,
    };

    [Fact]
    public void Percentile_and_band_basics()
    {
        double[] peers = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        Assert.Equal(97, StockRating.Percentile(100, peers, true));
        Assert.Equal(3, StockRating.Percentile(100, peers, false));
        Assert.Equal(50, StockRating.Percentile(5.5, peers, true));
        Assert.Null(StockRating.Percentile(5, [1, 2, 3], true));
        Assert.Equal(50, StockRating.Band(5, (0, 0), (10, 100)));
        Assert.Equal(100, StockRating.Band(20, (0, 0), (10, 100)));
        Assert.Equal("A+", StockRating.Grade(95));
        Assert.Equal("C", StockRating.Grade(40));
        Assert.Equal("F", StockRating.Grade(5));
    }

    [Fact]
    public void Fundamentals_compute_valuation_growth_and_margins()
    {
        var m = StockRating.Fundamentals(Strong(), 100);
        Assert.Equal(20, m["pe"], 3);
        Assert.Equal(6, m["ps"], 3); // 100 × 6,000 / 100,000
        Assert.Equal(25, m["revGrowth"], 3);
        Assert.Equal(30, m["netMargin"], 3);
        Assert.Equal(37.5, m["roe"], 3);
        Assert.Equal(5.5, m["fcfYield"], 3); // (38,000 − 5,000) / 600,000
        Assert.True(m.ContainsKey("peg"));
        // A loss grades worst on P/E and has no PEG.
        var loss = StockRating.Fundamentals(Strong() with { Eps = -1 }, 100);
        Assert.True(double.IsPositiveInfinity(loss["pe"]));
        Assert.False(loss.ContainsKey("peg"));
        // No filings: Tradier's P/E stands in.
        Assert.Equal(18, StockRating.Fundamentals(null, 100, 18)["pe"]);
    }

    [Fact]
    public void A_strong_cheap_rising_stock_rates_buy_and_a_weak_falling_one_sell()
    {
        var spy = Series(260, 500, 0.0004, 0.008, 7);
        var good = StockRating.Rate(new RatingInput
        {
            Symbol = "GOOD", Price = 100, Financials = Strong() with { Eps = 6.5m }, Sector = "Technology",
            Prices = new PriceFacts(Series(260, 60, 0.002, 0.008, 3), spy),
        }, Peers());
        Assert.Contains(good.Rating, new[] { StockRating.Buy, StockRating.StrongBuy });
        Assert.Contains("Strong:", good.Why);

        var weak = new Financials
        {
            FiscalYear = 2025, Revenue = 100_000, RevenuePrior = 110_000, Revenue3y = 120_000, Eps = 0.5m, EpsPrior = 1.5m, Eps3y = 2m,
            NetIncome = 2_000, GrossProfit = 22_000, OperatingIncome = 4_000, OperatingCashFlow = 3_000, Capex = 4_000,
            Shares = 6_000, Equity = 10_000, Assets = 150_000,
        };
        var bad = StockRating.Rate(new RatingInput
        {
            Symbol = "BAD", Price = 40, Financials = weak, Sector = "Technology",
            Prices = new PriceFacts(Series(260, 100, -0.003, 0.03, 5), spy),
        }, Peers());
        Assert.Contains(bad.Rating, new[] { StockRating.Sell, StockRating.StrongSell });
        Assert.Contains("Weak:", bad.Why);
        Assert.True(good.Score > bad.Score);
        Assert.Contains("2025 annual filings vs 10 Technology peers", good.Basis);
    }

    [Fact]
    public void Funds_use_momentum_and_risk_and_missing_data_is_not_rated()
    {
        var spy = Series(260, 500, 0.0004, 0.008, 7);
        var fund = StockRating.Rate(new RatingInput { Symbol = "XLK", Kind = "fund", Prices = new PriceFacts(Series(260, 200, 0.0008, 0.01, 2), spy) }, null);
        Assert.NotEqual(StockRating.NotRated, fund.Rating);
        Assert.DoesNotContain(fund.Factors, f => f.Key == "valuation");

        var noPrices = StockRating.Rate(new RatingInput { Symbol = "NEW", Price = 10, Financials = Strong() }, Peers());
        Assert.Equal(StockRating.NotRated, noPrices.Rating);
        Assert.Equal("Not enough price history", noPrices.Reason);

        var foreign = StockRating.Rate(new RatingInput { Symbol = "TSM", Price = 100, Prices = new PriceFacts(Series(260, 60, 0.001), spy) }, Peers());
        Assert.Equal(StockRating.NotRated, foreign.Rating);
    }

    [Fact]
    public void Dividend_is_shown_but_does_not_move_the_rating()
    {
        var spy = Series(260, 500, 0.0004, 0.008, 7);
        var input = new RatingInput { Symbol = "KO", Price = 100, Financials = Strong(), Prices = new PriceFacts(Series(260, 90, 0.0005, 0.008, 4), spy) };
        var without = StockRating.Rate(input, Peers());
        var with = StockRating.Rate(input with { Dividend = new DividendFacts(3.1, false, 5) }, Peers());
        Assert.Equal(without.Score, with.Score);
        Assert.Contains(with.Factors, f => f.Key == "dividend");
    }

    [Fact]
    public void Downgrades_worth_raising_and_change_text()
    {
        Assert.True(StockRating.IsDowngradeWorthRaising(StockRating.Hold, StockRating.Sell));
        Assert.True(StockRating.IsDowngradeWorthRaising(StockRating.StrongBuy, StockRating.Hold));
        Assert.False(StockRating.IsDowngradeWorthRaising(StockRating.Buy, StockRating.Hold));
        Assert.False(StockRating.IsDowngradeWorthRaising(StockRating.Sell, StockRating.Buy));
        Assert.False(StockRating.IsDowngradeWorthRaising(StockRating.NotRated, StockRating.Sell));
        Assert.Equal("Buy → Hold", StockRating.ChangeText(StockRating.Buy, StockRating.Hold));
        Assert.Null(StockRating.ChangeText(StockRating.Buy, StockRating.Buy));
    }

    [Fact]
    public void Fit_flags_gaps_and_overlaps()
    {
        Assert.Equal("Good", StockRating.Fit(new(false, null, "Healthcare", -6, null, null, false)).Label);
        Assert.Equal("Poor", StockRating.Fit(new(false, null, "Energy", 14, null, null, false)).Label);
        Assert.Equal("Poor", StockRating.Fit(new(true, 12, "Technology", 2, 1, null, false)).Label);
        Assert.Equal("OK", StockRating.Fit(new(false, null, "Industrials", 1, null, null, false)).Label);
    }

    [Fact]
    public void Sic_codes_map_to_sectors_and_peers_are_listed()
    {
        Assert.Equal("Technology", RatingPeerLists.FromSic(7372));
        Assert.Equal("Healthcare", RatingPeerLists.FromSic(2834));
        Assert.Equal("Energy", RatingPeerLists.FromSic(1311));
        Assert.Equal("Real Estate", RatingPeerLists.FromSic(6798));
        Assert.Equal("Consumer Defensive", RatingPeerLists.FromSic(5331));
        Assert.Equal("Financial Services", RatingPeerLists.FromSic(6022));
        Assert.Null(RatingPeerLists.FromSic(null));
        Assert.Equal("Technology", RatingPeerLists.SectorOf("nvda"));
        Assert.All(RatingPeerLists.Peers.Values, v => Assert.True(v.Length >= 19));
    }

    [Fact]
    public void A_held_stock_rated_sell_is_a_concern()
    {
        var h = new ConcernHolding { Symbol = "BAD", Value = 5_000, Cost = 8_000, Sector = "Technology", Class = ConcentrationClass.Single };
        var other = new ConcernHolding { Symbol = "VTI", Value = 45_000, Sector = SectorMap.BroadUs, Class = ConcentrationClass.Fund };
        var input = new ConcernInput
        {
            Today = new DateOnly(2026, 12, 12),
            Accounts = [new ConcernAccount("a", "Brokerage", "taxable", [h, other])],
            Ratings = new Dictionary<string, RatingMark>(StringComparer.OrdinalIgnoreCase) { ["BAD"] = new(StockRating.StrongSell, 22, "Weak: Momentum F.", StockRating.Hold, new DateOnly(2026, 12, 10)) },
        };
        var c = Assert.Single(PortfolioConcerns.Evaluate(input), x => x.Category == "rating");
        Assert.Equal("high", c.Severity);
        Assert.Contains("It was Hold until Dec 10", c.Detail);
        Assert.Contains("banks a loss", c.Recommendation);
        Assert.Equal("rating-BAD", c.Id);
    }

    [Theory]
    [InlineData("exit", false, "Sell")]
    [InlineData("trim", false, "Hold")]
    [InlineData("hold", false, "Buy")]
    [InlineData("add50", false, "Buy")]
    [InlineData("exit", true, "Sell")]
    [InlineData("trim", true, "Sell")]
    [InlineData("hold", true, "Hold")]
    [InlineData("double", true, "Buy")]
    public void AnalystActionMapsToARating(string action, bool held, string expected) =>
        Assert.Equal(expected, StockRating.AnalystRating(action, held));

    [Fact]
    public void AnalystRatingIsNullWithoutAnAction()
    {
        Assert.Null(StockRating.AnalystRating(null, false));
        Assert.Null(StockRating.AnalystRating("sideways", true));
    }

    [Fact]
    public void DiscoverPageIsAnOpenInSideCarTarget()
    {
        var line = CardLinks.Drill("/api/stocks/discover/NVDA");
        var (body, target) = CardLinks.Split("Pitch text\n\n" + line);
        Assert.Equal("Pitch text", body);
        Assert.NotNull(target);
        Assert.Equal("drill", target!.Kind);
        Assert.Equal("/api/stocks/discover/NVDA", target.Value);
        Assert.Equal("Open NVDA in Discover", target.Label);
        Assert.Null(CardLinks.Parse("drill", "/api/stocks/discover/NV DA"));
    }

    [Theory]
    [InlineData("ExxonMobil Holdings Corp", "Exxon Mobil Corporation")]
    [InlineData("Coca-Cola Co", "COCA COLA CO")]
    [InlineData("JPMorgan Chase & Co.", "JPMORGAN CHASE & CO")]
    public void CompanyKeysMatchAcrossFilerNames(string a, string b) =>
        Assert.Equal(RatingPeerLists.CompanyKey(a), RatingPeerLists.CompanyKey(b));

    [Fact]
    public void CompanyKeysKeepDifferentCompaniesApart()
    {
        Assert.NotEqual(RatingPeerLists.CompanyKey("Exxon Mobil Corporation"), RatingPeerLists.CompanyKey("Chevron Corp"));
        Assert.Equal("", RatingPeerLists.CompanyKey("Holdings Inc"));
    }
}
