using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

public class StockMathTests
{
    private static PriceInput? Prices(string s) => s switch
    {
        "AAA" => new PriceInput(110m, 100m),   // +10%
        "BBB" => new PriceInput(45m, 50m),     // -10%
        "CCC" => new PriceInput(20m, 20m),     // flat
        "NOPC" => new PriceInput(10m, null),   // no previous close
        _ => null,
    };

    [Fact]
    public void Holding_value_day_change_gain_and_weight()
    {
        var f = StockMath.Holding(new HoldingInput("AAA", 10m, 80m), new PriceInput(110m, 100m), portfolioValue: 2200m);
        Assert.Equal(1100m, f.Value);
        Assert.Equal(100m, f.DayChange);
        Assert.Equal(10m, f.DayChangePercent);
        Assert.Equal(800m, f.Cost);
        Assert.Equal(300m, f.Gain);
        Assert.Equal(37.5m, f.GainPercent);
        Assert.Equal(50m, f.Weight);
    }

    [Fact]
    public void Holding_without_quote_or_cost_leaves_nulls()
    {
        var f = StockMath.Holding(new HoldingInput("ZZZ", 3m), default);
        Assert.Null(f.Value);
        Assert.Null(f.DayChange);
        Assert.Null(f.Gain);
        Assert.Null(f.Weight);
        var g = StockMath.Holding(new HoldingInput("AAA", 3m), new PriceInput(110m, 100m));
        Assert.Equal(330m, g.Value);
        Assert.Null(g.Gain);
    }

    [Fact]
    public void Fractional_shares_work()
    {
        var f = StockMath.Holding(new HoldingInput("AAA", 0.5m, 100m), new PriceInput(110m, 100m));
        Assert.Equal(55m, f.Value);
        Assert.Equal(5m, f.DayChange);
        Assert.Equal(5m, f.Gain);
    }

    [Fact]
    public void Portfolio_totals_cover_priced_holdings_and_known_costs()
    {
        var p = StockMath.Portfolio([
            new("AAA", 10m, 100m),   // value 1100, day +100, cost 1000
            new("BBB", 20m),         // value 900, day -100, cost unknown
            new("ZZZ", 5m, 10m),     // no quote
        ], Prices);
        Assert.Equal(2000m, p.Value);
        Assert.Equal(0m, p.DayChange);
        Assert.Equal(0m, p.DayChangePercent);
        Assert.Equal(2, p.Priced);
        Assert.Equal(1, p.Unpriced);
        Assert.Equal(1000m, p.Cost);
        Assert.Equal(100m, p.Gain);
        Assert.Equal(10m, p.GainPercent);
        Assert.Equal(1, p.CostCovered);
        Assert.Equal(55m, p.Holdings[0].Weight);
        Assert.Equal(45m, p.Holdings[1].Weight);
        Assert.Null(p.Holdings[2].Weight);
    }

    [Fact]
    public void Portfolio_day_percent_is_against_yesterdays_value()
    {
        var p = StockMath.Portfolio([new("AAA", 10m), new("CCC", 50m)], Prices); // yesterday 1000 + 1000, today 1100 + 1000
        Assert.Equal(100m, p.DayChange);
        Assert.Equal(5m, p.DayChangePercent);
    }

    [Fact]
    public void Holding_without_previous_close_counts_in_value_not_day_change()
    {
        var p = StockMath.Portfolio([new("NOPC", 10m), new("AAA", 10m)], Prices);
        Assert.Equal(1200m, p.Value);
        Assert.Equal(100m, p.DayChange);
        Assert.Equal(10m, p.DayChangePercent);
    }

    [Fact]
    public void Empty_portfolio_is_zero_without_percentages()
    {
        var p = StockMath.Portfolio([], Prices);
        Assert.Equal(0m, p.Value);
        Assert.Null(p.DayChangePercent);
        Assert.Null(p.Gain);
    }

    [Fact]
    public void Total_merges_the_same_symbol_across_portfolios()
    {
        var t = StockMath.Total([[new("AAA", 10m, 100m)], [new("aaa", 10m, 80m), new("BBB", 10m)]], Prices);
        Assert.Equal(2, t.Holdings.Count);
        Assert.Equal(20m, t.Holdings[0].Shares);
        Assert.Equal(90m, t.Holdings[0].CostPerShare);
        Assert.Equal(2200m + 450m, t.Value);
    }

    [Fact]
    public void Movers_pick_biggest_up_and_down_only()
    {
        var p = StockMath.Portfolio([new("AAA", 1m), new("BBB", 1m), new("CCC", 1m)], Prices);
        Assert.Equal(["AAA"], StockMath.Movers(p.Holdings, 3, gainers: true).Select(h => h.Symbol));
        Assert.Equal(["BBB"], StockMath.Movers(p.Holdings, 3, gainers: false).Select(h => h.Symbol));
    }

    [Fact]
    public void Concentration_flags_over_twenty_percent()
    {
        var p = StockMath.Portfolio([new("AAA", 10m), new("CCC", 1m), new("BBB", 1m)], Prices); // 1100 / 20 / 45
        var c = StockMath.Concentrated(p);
        Assert.Single(c);
        Assert.Equal("AAA", c[0].Symbol);
        Assert.True(c[0].Weight > 90m);
        // A single holding isn't a "warning".
        Assert.Empty(StockMath.Concentrated(StockMath.Portfolio([new("AAA", 1m)], Prices)));
    }

    [Fact]
    public void Merge_adds_shares_and_weights_cost()
    {
        var m = StockMath.Merge([new(" aapl ", 10m, 100m), new("AAPL", 30m, 200m), new("MSFT", 1m)]);
        Assert.Equal(2, m.Count);
        Assert.Equal("AAPL", m[0].Symbol);
        Assert.Equal(40m, m[0].Shares);
        Assert.Equal(175m, m[0].CostPerShare);
        // Unknown cost on one side makes the average unknown.
        Assert.Null(StockMath.Merge([new("X", 1m, 10m), new("X", 1m)])[0].CostPerShare);
        // ...unless that side has no shares.
        Assert.Equal(10m, StockMath.Merge([new("X", 1m, 10m), new("X", 0m)])[0].CostPerShare);
        Assert.Equal("SPAXX", StockMath.NormalizeSymbol("spaxx**"));
    }

    [Fact]
    public void Value_series_carries_closes_forward_and_back()
    {
        var d1 = new DateOnly(2026, 11, 2); var d2 = d1.AddDays(1); var d3 = d1.AddDays(2);
        var closes = new Dictionary<string, IReadOnlyList<(DateOnly, decimal)>>
        {
            ["AAA"] = [(d1, 10m), (d2, 11m), (d3, 12m)],
            ["BBB"] = [(d2, 5m)],           // starts late, ends early
        };
        var s = StockMath.ValueSeries([new("AAA", 2m), new("BBB", 10m), new("NONE", 5m)], closes);
        Assert.Equal([(d1, 70m), (d2, 72m), (d3, 74m)], s);
        Assert.Empty(StockMath.ValueSeries([new("NONE", 1m)], closes));
    }
}

public class TradierPolicyTests
{
    [Theory]
    [InlineData("markets/quotes")]
    [InlineData("/v1/markets/quotes?symbols=AAPL,MSFT&greeks=false")]
    [InlineData("markets/clock")]
    [InlineData("markets/calendar")]
    [InlineData("markets/history")]
    [InlineData("markets/timesales")]
    [InlineData("markets/lookup")]
    [InlineData("markets/search")]
    [InlineData("markets/options/chains")]
    [InlineData("markets/options/expirations")]
    [InlineData("/beta/markets/fundamentals/company")]
    public void Market_data_gets_are_allowed(string path) => Assert.True(TradierPolicy.IsAllowed("GET", path));

    [Theory]
    [InlineData("accounts/123/orders")]
    [InlineData("/v1/accounts/123/balances")]
    [InlineData("accounts/123/positions")]
    [InlineData("user/profile")]
    [InlineData("watchlists")]
    [InlineData("markets/events/session")]
    [InlineData("markets/options")]
    [InlineData("markets/quotes/../../accounts/1/orders")]
    [InlineData("markets/quotes%2F..%2Faccounts")]
    [InlineData("https://api.tradier.com/v1/accounts/1/orders")]
    [InlineData("markets\\quotes")]
    [InlineData("")]
    [InlineData(null)]
    public void Everything_else_is_refused(string? path) => Assert.False(TradierPolicy.IsAllowed("GET", path));

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("get")]
    [InlineData(null)]
    public void Only_get_is_allowed(string? method) => Assert.False(TradierPolicy.IsAllowed(method, "markets/quotes"));
}

public class HoldingsCsvTests
{
    private static HoldingsImportResult Sample(string name) =>
        HoldingsCsv.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", name)));

    [Fact]
    public void Fidelity_export()
    {
        var r = Sample("fidelity-positions.csv");
        Assert.Equal("Fidelity", r.Format);
        Assert.Equal(["SPAXX", "AAPL", "FXAIX", "AAPL"], r.Rows.Select(x => x.Symbol));
        Assert.True(r.Rows[0].IsCash);
        Assert.False(r.Rows[1].IsCash);
        Assert.Equal(25m, r.Rows[1].Shares);
        Assert.Equal(3500m, r.Rows[1].TotalCost);
        Assert.Equal(140m, r.Rows[1].AverageCost);
        Assert.Equal(102.345m, r.Rows[2].Shares);
        Assert.Equal(14000m, r.Rows[2].TotalCost);
        Assert.Equal(136.79m, r.Rows[2].CostPerShare);
        Assert.Equal("ROTH IRA", r.Rows[3].Account);
        Assert.Null(r.Rows[3].AverageCost); // "--"
    }

    [Fact]
    public void Schwab_export()
    {
        var r = Sample("schwab-positions.csv");
        Assert.Equal("Schwab", r.Format);
        Assert.Equal(["MSFT", "SCHD", "CASH"], r.Rows.Select(x => x.Symbol));
        Assert.Equal(10m, r.Rows[0].Shares);
        Assert.Equal(3000m, r.Rows[0].TotalCost);
        Assert.Equal(300m, r.Rows[0].AverageCost);
        Assert.Equal(50.5m, r.Rows[1].Shares);
        Assert.Null(r.Rows[1].AverageCost);
        Assert.True(r.Rows[2].IsCash);
        Assert.Null(r.Rows[2].Shares);
    }

    [Fact]
    public void Vanguard_export_stops_before_transactions()
    {
        var r = Sample("vanguard-positions.csv");
        Assert.Equal("Vanguard", r.Format);
        Assert.Equal(["VMFXX", "VTI", "VTIAX"], r.Rows.Select(x => x.Symbol));
        Assert.True(r.Rows[0].IsCash);
        Assert.Equal(40m, r.Rows[1].Shares);
        Assert.Null(r.Rows[1].AverageCost);
        Assert.Contains(r.Warnings, w => w.Contains("cost basis"));
    }

    [Fact]
    public void Generic_csv_with_ticker_and_cost_per_share()
    {
        var r = Sample("generic.csv");
        Assert.Equal("CSV", r.Format);
        Assert.Equal(["NVDA", "QQQ", "TSLA"], r.Rows.Select(x => x.Symbol));
        Assert.Equal(120.50m, r.Rows[0].CostPerShare);
        Assert.Null(r.Rows[1].CostPerShare);
        Assert.Equal(0m, r.Rows[2].Shares);
    }

    [Fact]
    public void No_header_gives_a_clear_warning()
    {
        var r = HoldingsCsv.Parse("hello,world\n1,2\n");
        Assert.Empty(r.Rows);
        Assert.Single(r.Warnings);
    }

    [Theory]
    [InlineData("$1,234.56", 1234.56)]
    [InlineData("+$1.20", 1.20)]
    [InlineData("-$0.50", -0.50)]
    [InlineData("(12.5)", -12.5)]
    [InlineData("35.79%", 35.79)]
    public void Numbers_are_cleaned(string s, double expected) => Assert.Equal((decimal)expected, HoldingsCsv.Number(s));

    [Theory]
    [InlineData("--")]
    [InlineData("")]
    [InlineData("N/A")]
    [InlineData(null)]
    public void Empty_numbers_are_null(string? s) => Assert.Null(HoldingsCsv.Number(s));

    [Fact]
    public void Screenshot_reply_json_in_a_fence()
    {
        var reply = "Here you go:\n```json\n[{\"symbol\":\"aapl\",\"shares\":10,\"costBasisPerShare\":150.5,\"totalCost\":null}," +
                    "{\"symbol\":\"MSFT\",\"shares\":\"2.5\",\"costBasisPerShare\":null,\"totalCost\":\"$1,000\"}," +
                    "{\"symbol\":\"\",\"shares\":1},{\"symbol\":\"SPAXX**\",\"shares\":100}]\n```";
        var rows = HoldingsCsv.ParseScreenshotReply(reply);
        Assert.Equal(["AAPL", "MSFT", "SPAXX"], rows.Select(r => r.Symbol));
        Assert.Equal(150.5m, rows[0].AverageCost);
        Assert.Equal(400m, rows[1].AverageCost);
        Assert.True(rows[2].IsCash);
        Assert.Empty(HoldingsCsv.ParseScreenshotReply("I can't read this picture."));
        Assert.Empty(HoldingsCsv.ParseScreenshotReply("[not json"));
    }
}
