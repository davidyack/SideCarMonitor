using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>Cash yields: stated vs assumed sweep vs unknown, the cash-drag rule, the rate data card, income and imports.
/// Synthetic data only.</summary>
public class CashRatesTests
{
    private static readonly DateOnly Today = new(2026, 12, 6);

    private static ConcernHolding Cash(string sym, decimal value, string? name = null, decimal? rate = null) => new()
    {
        Symbol = sym, Name = name, Kind = HoldingKinds.Cash, Shares = value, Price = 1, Value = value, Sector = SectorMap.Cash, Class = ConcentrationClass.None, Rate = rate,
    };

    private static ConcernHolding Fund(string sym, decimal value) => new()
    {
        Symbol = sym, Kind = HoldingKinds.Stock, Shares = value / 100m, Price = 100m, Value = value, Cost = value,
        Sector = SectorMap.SectorFor(sym, HoldingKinds.Stock, null), Class = SectorMap.ConcentrationOf(sym, HoldingKinds.Stock),
    };

    private static ConcernInput In(params ConcernHolding[] h) =>
        new() { Today = Today, Accounts = [new ConcernAccount("b", "Brokerage", "taxable", h)], CashYield = 4.0m, CashYieldMeasured = true };

    [Theory]
    [InlineData("CASH", "Bank Deposit Sweep Program", null, CashRateSource.AssumedSweep)]
    [InlineData("CASH-1A2B", "Morgan Stanley Bank Deposit Program", null, CashRateSource.AssumedSweep)]
    [InlineData("CASH", "FDIC Insured Deposit", null, CashRateSource.AssumedSweep)]
    [InlineData("CASH", "Cash", null, CashRateSource.AssumedSweep)]
    [InlineData("CASH", null, null, CashRateSource.AssumedSweep)]
    [InlineData("FCASH", "Core position", null, CashRateSource.AssumedSweep)]
    [InlineData("CASH-9F", "Wells Fargo BDP", null, CashRateSource.AssumedSweep)]
    [InlineData("CASH-77", "MSPBNA PREFERRED SAVINGS- QC", null, CashRateSource.Unknown)]
    [InlineData("CASH-77", "Premier Savings Sweep", null, CashRateSource.Unknown)]
    [InlineData("CASH-12", "High Yield Cash Account", null, CashRateSource.Unknown)]
    [InlineData("CASH-12", "Brokerage Advantage Account", null, CashRateSource.Unknown)]
    [InlineData("CASH-12", "Something Else Entirely", null, CashRateSource.Unknown)]
    [InlineData("SWVXX", null, null, CashRateSource.MarketFund)]
    [InlineData("CASH-3", "Treasury Obligations Fund", null, CashRateSource.MarketFund)]
    [InlineData("CASH", "Bank sweep", 0.01, CashRateSource.Stated)]
    [InlineData("CASH-77", "MSPBNA PREFERRED SAVINGS- QC", 4.1, CashRateSource.Stated)]
    public void Classifies_cash_yield(string sym, string? name, double? rate, CashRateSource expected) =>
        Assert.Equal(expected, CashRates.Classify(sym, name, rate is { } r ? (decimal)r : null).Source);

    [Fact]
    public void Labels_say_where_the_rate_came_from()
    {
        Assert.Equal("0.5% assumed", CashRates.Classify("CASH", "Bank sweep", null).Label);
        Assert.Equal("0.01% stated", CashRates.Classify("CASH", "Bank sweep", 0.01m).Label);
        Assert.Equal("rate unknown", CashRates.Classify("CASH-7", "Preferred Savings", null).Label);
        Assert.Equal("4.10% APY", CashRates.ApyLabel(4.1m));
    }

    [Theory]
    [InlineData("Preferred Savings 4.10% APY", 4.10)]
    [InlineData("PREFERRED SAVINGS APY 3.75%", 3.75)]
    [InlineData("Savings (Annual Percentage Yield: 4.05%)", 4.05)]
    [InlineData("Bank deposit, interest rate 0.01%", 0.01)]
    [InlineData("BANK OF X 4.15% CD", null)]
    [InlineData("Cash", null)]
    public void Reads_a_rate_from_a_description(string text, double? expected) =>
        Assert.Equal(expected is { } e ? (decimal)e : null, CashRates.ParseRate(text));

    [Fact]
    public void A_savings_account_without_a_rate_is_not_cash_drag_but_asks_for_its_rate()
    {
        var list = PortfolioConcerns.Evaluate(In(Cash("CASH-77", 277_000, "MSPBNA PREFERRED SAVINGS- QC"), Fund("VTI", 700_000)));
        Assert.DoesNotContain(list, c => c.Id == "cash-drag");
        var data = Assert.Single(list, c => c.Id == "data-cash-rate");
        Assert.Equal("low", data.Severity);
        Assert.Equal("data", data.Category);
        Assert.Contains("1 cash holding", data.Title);
        Assert.Contains("PREFERRED SAVINGS", data.Detail);
        Assert.Contains(data.Holdings, h => h.Symbol == "CASH-77" && h.PortfolioId == "b");
    }

    [Fact]
    public void Cash_drag_lists_each_holding_with_its_own_rate_and_gap()
    {
        var list = PortfolioConcerns.Evaluate(In(
            Cash("CASH", 50_000, "Bank Deposit Sweep"),                     // assumed 0.5%: gap 3.5% = 1,750
            Cash("CASH-2", 30_000, "Old savings", 0.01m),                   // stated 0.01%: gap 3.99% = 1,197
            Cash("CASH-3", 40_000, "Preferred Savings", 4.1m),              // stated near market: not drag
            Cash("CASH-4", 20_000, "Premier Savings"),                      // unknown: not drag
            Fund("VTI", 400_000)));
        var c = Assert.Single(list, x => x.Id == "cash-drag");
        Assert.Contains("$80K", c.Title);
        Assert.Contains("Bank Deposit Sweep (Brokerage): 0.5% assumed", c.Detail);
        Assert.Contains("Old savings (Brokerage): 0.01% stated", c.Detail);
        Assert.DoesNotContain("Preferred Savings", c.Detail);
        Assert.DoesNotContain("Premier Savings", c.Detail);
        Assert.Contains("assumed", c.Detail);
        Assert.Equal(Math.Round(50_000m * 3.5m / 100m + 30_000m * 3.99m / 100m), c.Magnitude);
        Assert.Equal("medium", c.Confidence); // one rate is assumed
        Assert.DoesNotContain(c.Holdings, h => h.Symbol is "CASH-3" or "CASH-4");
        // Only the unknown one asks for a rate.
        var data = Assert.Single(list, x => x.Id == "data-cash-rate");
        Assert.Contains("Premier Savings", data.Detail);
        Assert.DoesNotContain("Preferred Savings", data.Detail);
    }

    [Fact]
    public void Stated_low_rates_only_give_high_confidence()
    {
        var list = PortfolioConcerns.Evaluate(In(Cash("CASH", 60_000, "Bank sweep", 0.05m), Fund("VTI", 300_000)));
        var c = Assert.Single(list, x => x.Id == "cash-drag");
        Assert.Equal("high", c.Confidence);
        Assert.Contains("0.05% stated", c.Detail);
        Assert.DoesNotContain("\"Assumed\"", c.Detail);
    }

    [Fact]
    public void Income_counts_cash_interest_only_with_a_stated_rate()
    {
        var none = PortfolioAnalytics.Income([], [], 100_000m, Today);
        var inc = PortfolioAnalytics.Income([], [], 100_000m, Today, [new CashHolding("CASH-1", 60_000m, 4m), new CashHolding("CASH-2", 40_000m, null)]);
        Assert.Equal(0m, none.ForwardAnnual);
        Assert.Equal(2_400m, inc.ForwardAnnual);
        Assert.Equal(200m, inc.Next30);
        Assert.Equal(600m, inc.Next90);
        Assert.Equal(2.4m, inc.ForwardYieldPercent);
        Assert.Equal(200m * 12m, inc.CashInterestAnnual);
    }

    [Fact]
    public void Csv_reads_an_apy_column_for_cash_rows()
    {
        var csv = "Symbol,Description,Quantity,Price,Market Value,APY\n" +
                  "CASH,PREFERRED SAVINGS,\"25,000.00\",1.00,\"25,000.00\",4.10%\n" +
                  "AAPL,APPLE INC,10,200.00,\"2,000.00\",--\n";
        var r = HoldingsCsv.Parse(csv);
        var cash = Assert.Single(r.Rows, x => x.EffectiveKind == HoldingKinds.Cash);
        Assert.Equal(4.10m, cash.Rate);
        Assert.Null(Assert.Single(r.Rows, x => x.Symbol == "AAPL").Rate);
    }

    [Fact]
    public void Csv_reads_the_rate_from_a_cash_description()
    {
        var csv = "Symbol,Description,Quantity,Market Value\n" +
                  "CASH,MSPBNA PREFERRED SAVINGS 3.85% APY,\"10,000\",\"10,000\"\n" +
                  "CASH,BANK DEPOSIT SWEEP,\"5,000\",\"5,000\"\n";
        var r = HoldingsCsv.Parse(csv);
        Assert.Equal(3.85m, r.Rows[0].Rate);
        Assert.Null(r.Rows[1].Rate);
    }

    [Fact]
    public void Screenshot_reply_keeps_a_cash_apy()
    {
        var rows = HoldingsCsv.ParseScreenshotReply("""[{"kind":"cash","name":"Preferred Savings","currentValue":12000,"apy":4.05}]""");
        Assert.Equal(4.05m, Assert.Single(rows).Rate);
    }

    [Fact]
    public void Review_keeps_a_cash_rate()
    {
        var reviewed = StockImportReview.Review([new ImportedHolding("CASH", "Preferred Savings", 1000m, null, null, true, Kind: HoldingKinds.Cash, Value: 1000m, Rate: 4.1m)], null, false, Today);
        Assert.Equal(4.1m, Assert.Single(reviewed).Rate);
        var fromText = StockImportReview.Review([new ImportedHolding("CASH", "Savings 3.9% APY", 1000m, null, null, true, Kind: HoldingKinds.Cash, Value: 1000m)], null, false, Today);
        Assert.Equal(3.9m, Assert.Single(fromText).Rate);
    }
}
