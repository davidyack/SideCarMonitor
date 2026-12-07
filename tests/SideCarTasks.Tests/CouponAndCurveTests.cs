using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>Coupon frequency (inference, defaults, payment schedule, income) and the Treasury curve parser.</summary>
public class CouponAndCurveTests
{
    private static readonly DateOnly Today = new(2026, 12, 4);

    [Theory]
    [InlineData("BANK OF X CD 4.5% 03/15/2028 Interest paid monthly", CouponFrequency.Monthly)]
    [InlineData("US TREASURY NOTE semi-annual coupon", CouponFrequency.Semiannual)]
    [InlineData("ALLY BANK CD Pays at maturity", CouponFrequency.AtMaturity)]
    [InlineData("Some CD, interest paid quarterly", CouponFrequency.Quarterly)]
    [InlineData("CD 4.1% 2027 annual interest", CouponFrequency.Annual)]
    [InlineData("BANK OF X 4.15%27CD FDIC INS DUE 03/15/27US", null)]
    public void Infers_frequency_from_descriptions(string description, string? expected) =>
        Assert.Equal(expected, CouponFrequency.Infer(description));

    [Fact]
    public void Defaults_by_term_and_normalizes()
    {
        Assert.Equal(CouponFrequency.AtMaturity, CouponFrequency.Effective(null, Today.AddMonths(9), today: Today));
        Assert.Equal(CouponFrequency.Semiannual, CouponFrequency.Effective(null, Today.AddYears(3), today: Today));
        Assert.Equal(CouponFrequency.AtMaturity, CouponFrequency.Effective(null, new DateOnly(2027, 6, 1), issued: new DateOnly(2026, 6, 1)));
        Assert.Equal(CouponFrequency.Monthly, CouponFrequency.Effective("Monthly", Today.AddYears(3)));
        Assert.Equal(CouponFrequency.AtMaturity, CouponFrequency.Normalize("at maturity"));
        Assert.Null(CouponFrequency.Normalize("sometimes"));
    }

    [Fact]
    public void Payments_follow_the_frequency()
    {
        var monthly = CouponFrequency.Payments(12_000, 5m, new DateOnly(2028, 3, 15), CouponFrequency.Monthly, Today, Today.AddDays(90)).ToList();
        Assert.Equal(3, monthly.Count);
        Assert.All(monthly, p => Assert.Equal(50m, p.Amount));
        var atMat = CouponFrequency.Payments(10_000, 4m, Today.AddDays(60), CouponFrequency.AtMaturity, Today, Today.AddDays(90), issued: Today.AddDays(60).AddYears(-1)).Single();
        Assert.Equal(400, Math.Round(atMat.Amount));
        Assert.Empty(CouponFrequency.Payments(10_000, 4m, Today.AddYears(2), CouponFrequency.AtMaturity, Today, Today.AddDays(90)));
    }

    [Fact]
    public void Income_uses_each_holdings_frequency()
    {
        var monthly = PortfolioAnalytics.Income([], [new FixedHolding("CD1", 12_000, 5m, new DateOnly(2028, 3, 15), CouponFrequency.Monthly)], 100_000, Today);
        Assert.Equal(150m, monthly.Next90);
        Assert.Equal(600m, monthly.ForwardAnnual);
        // No frequency, maturing in 2 months: a short CD pays at maturity, not half the coupon.
        var shortCd = PortfolioAnalytics.Income([], [new FixedHolding("CD2", 10_000, 4m, Today.AddMonths(2))], 100_000, Today);
        Assert.Single(shortCd.Upcoming, i => i.Kind == "coupon");
        Assert.Equal(400m, shortCd.Next90);
    }

    [Fact]
    public void Treasury_csv_newest_row_becomes_the_curve()
    {
        var csv = """
            Date,"1 Mo","1.5 Month","2 Mo","3 Mo","4 Mo","6 Mo","1 Yr","2 Yr","3 Yr","5 Yr","7 Yr","10 Yr","20 Yr","30 Yr"
            12/03/2026,4.30,4.31,4.32,4.34,4.40,4.52,4.71,4.86,4.89,4.92,4.99,5.08,5.30,5.25
            12/02/2026,4.29,4.30,4.31,4.33,4.39,4.50,4.70,4.85,4.88,4.90,4.97,5.06,5.28,5.23
            """;
        var c = LadderPlanner.ParseTreasuryCsv(csv);
        Assert.NotNull(c);
        Assert.Equal(new DateOnly(2026, 12, 3), c!.Value.Date);
        Assert.Equal(14, c.Value.Points.Count);
        Assert.Equal(4.71, LadderPlanner.RateAt(c.Value.Points, 1));
        Assert.Equal(0.125, c.Value.Points.Single(p => p.Yield == 4.31).Years, 3);
        Assert.Null(LadderPlanner.ParseTreasuryCsv("<html>error</html>"));
    }

    [Fact]
    public void Broad_funds_are_not_risk_concentration_findings()
    {
        var risk = new RiskResult(5.8, 0.4, 33, 9.5, 12, 1.3, 3.2,
            [new PositionRisk("SPDW", "International stocks", null, 3, 19, 1.0, 3, 20, 9.4, 12, 18, false, null)], [], [], [], 250, 0.3);
        var input = new ConcernInput
        {
            Today = Today, Risk = risk,
            Accounts = [new ConcernAccount("a", "IRA", "pretax", [new ConcernHolding { Symbol = "SPDW", Value = 3_000, Shares = 100, Price = 30, Sector = SectorMap.International, Class = ConcentrationClass.Fund },
                new ConcernHolding { Symbol = "CASH", Kind = HoldingKinds.Cash, Value = 97_000, Shares = 97_000, Price = 1, Sector = SectorMap.Cash, Class = ConcentrationClass.None }])],
        };
        Assert.DoesNotContain(PortfolioConcerns.Evaluate(input), c => c.Id.StartsWith("riskconc-", StringComparison.Ordinal));
    }
}
