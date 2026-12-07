using SideCarTasks.Retirement;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>Loans on a property: amortization, equity, payoff from a sale, and the "Any mortgage?" checklist item.</summary>
public class RetirementLoanTests
{
    private static readonly DateOnly Today = RetirementFixtures.Today; // Dec 6, 2026
    private static PlanOptions Fast => new() { Paths = 500, ComparePaths = 200, Quick = true };

    private static ReturnPath Flat(int years)
    {
        var p = new ReturnPath(years);
        for (var t = 0; t < years; t++) { for (var k = 0; k < 4; k++) p.R[t * 4 + k] = 0; p.Inflation[t] = 0; }
        return p;
    }

    /// <summary>Single, retired, Roth only, no taxes or healthcare: every dollar of the year's need is spending + debt.</summary>
    private static RetirementProfile Retiree(double home = 500_000, int saleYear = 0)
    {
        var p = new RetirementProfile
        {
            Filing = "single", Spouse = null, EssentialSpending = 40000, DiscretionarySpending = 0, DiscretionaryDeclineAfter75 = 0,
            Primary = new PersonProfile { BirthDate = new DateOnly(1976, 1, 1), RetireAge = 40, LifeExpectancy = 60, NoSocialSecurity = true },
            Healthcare = new HealthcareProfile { Pre65PerPerson = 0, MedicareExtrasPerPerson = 0 },
            Strategy = new StrategyProfile { BucketYears = 0, RothConversion = "none" },
        };
        p.OutsideAssets.Add(new OutsideAsset { Id = "oa_roth", Name = "Roth", Type = TaxTypes.Roth, Value = 1_000_000 });
        p.OutsideAssets.Add(new OutsideAsset { Id = "oa_home", Name = "Home", Type = "realEstate", Value = home, CostBasis = home, Growth = 0, Spendable = false, SaleYear = saleYear });
        return p;
    }

    [Fact]
    public void Amortization_StandardMortgageFigures()
    {
        // $200k at 6% over 30 years: $1,199.10 a month.
        Assert.Equal(1199.10, Loans.Payment(200_000, 0.06, 360), 2);
        Assert.Equal(360, Loans.MonthsToPayoff(200_000, 0.06, 1199.10));
        Assert.Equal(200_000, Loans.Balance(1199.10, 0.06, 360), 0);
        Assert.Equal(100, Loans.MonthsToPayoff(100_000, 0, 1000));
        // A payment that doesn't cover the interest never pays off.
        Assert.Null(Loans.MonthsToPayoff(200_000, 0.06, 1000));
        Assert.Null(Loans.MonthsToPayoff(200_000, 0.06, 0));
    }

    [Fact]
    public void Resolve_AnyTwoGiveTheThird()
    {
        // Balance + payoff year → payment (Dec 2026 through Dec 2036 = 121 payments).
        Assert.Equal(121, Loans.MonthsUntil(2036, Today));
        var a = Loans.Resolve(new Liability { Balance = 150_000, Rate = 0.05, PayoffYear = 2036 }, Today);
        Assert.Equal("payment", a.Derived);
        Assert.Equal(Loans.Payment(150_000, 0.05, 121), a.Monthly, 6);
        Assert.Equal(2036, a.PayoffYear);
        // Payment + payoff year → balance.
        var b = Loans.Resolve(new Liability { MonthlyPayment = 2000, Rate = 0.04, PayoffYear = 2036 }, Today);
        Assert.Equal("balance", b.Derived);
        Assert.Equal(Loans.Balance(2000, 0.04, 121), b.Balance, 6);
        // Balance + payment → payoff year (24 payments from Dec 2026: the last is Nov 2028).
        var c = Loans.Resolve(new Liability { Balance = 24_000, Rate = 0, MonthlyPayment = 1000 }, Today);
        Assert.Equal("payoff", c.Derived);
        Assert.Equal(24, c.Months);
        Assert.Equal(2028, c.PayoffYear);
        // A payment entered wins over the payoff year.
        var d = Loans.Resolve(new Liability { Balance = 24_000, Rate = 0, MonthlyPayment = 1000, PayoffYear = 2040 }, Today);
        Assert.Equal(1000, d.Monthly);
        Assert.Contains("Paid off in 2028", Loans.Describe(new Liability { Balance = 24_000, MonthlyPayment = 1000 }, Today));
        Assert.Contains("doesn't cover the interest", Loans.Describe(new Liability { Balance = 200_000, Rate = 0.06, MonthlyPayment = 500 }, Today));
    }

    [Fact]
    public void Ensure_CreatesOneLinkedLoan_RemoveDropsIt()
    {
        var p = Retiree();
        var home = p.OutsideAssets[1];
        home.NoLoan = true;
        var l = Loans.Ensure(p, home);
        Assert.Equal("oa_home", l.LinkedAssetId);
        Assert.Equal("mortgage", l.Kind);
        Assert.Equal("Mortgage on Home", l.Name);
        Assert.False(home.NoLoan);
        Assert.Same(l, Loans.Ensure(p, home));
        Assert.Single(p.Liabilities);
        Assert.Same(home, Loans.AssetOf(p, l));
        Assert.Equal("loan", Loans.KindFor("business"));
        Loans.Remove(p, home);
        Assert.Empty(p.Liabilities);
    }

    [Fact]
    public void Normalize_ClearsDanglingAndDuplicateLinks()
    {
        var p = Retiree();
        p.OutsideAssets[1].NoLoan = true;
        p.Liabilities.Add(new Liability { Name = "A", Balance = 1000, LinkedAssetId = "oa_home" });
        p.Liabilities.Add(new Liability { Name = "B", Balance = 1000, LinkedAssetId = "oa_home" });
        p.Liabilities.Add(new Liability { Name = "C", Balance = 1000, LinkedAssetId = "oa_gone" });
        p.Normalize();
        Assert.Equal("oa_home", p.Liabilities[0].LinkedAssetId);
        Assert.Equal("", p.Liabilities[1].LinkedAssetId);
        Assert.Equal("", p.Liabilities[2].LinkedAssetId);
        Assert.Equal(3, p.Liabilities.Count); // nothing vanishes
        Assert.False(p.OutsideAssets[1].NoLoan);
    }

    [Fact]
    public void NetWorthAndEquity_CountTheLoanAgainstTheHome()
    {
        var p = Retiree(home: 700_000);
        var l = Loans.Ensure(p, p.OutsideAssets[1]);
        l.Balance = 200_000; l.Rate = 0.035; l.MonthlyPayment = 1800;
        p.Liabilities.Add(new Liability { Name = "Car", Kind = "auto", Balance = 20_000, Rate = 0.05, MonthlyPayment = 500 });
        var h = Household.Compile(p, [], Today);
        Assert.Equal(500_000, h.IlliquidEquity(), 0);
        var res = Planner.Run(p, [], Today, Fast);
        Assert.Equal(500_000, res.Headline.PropertyEquity);
        Assert.Equal(220_000, res.Headline.Liabilities);
        Assert.Equal(1_000_000 + 700_000 - 220_000, res.Headline.NetWorth);
    }

    [Fact]
    public void Projection_PaysTheLoanMonthly_AndStopsAtPayoff()
    {
        var p = Retiree();
        var l = Loans.Ensure(p, p.OutsideAssets[1]);
        l.Balance = 24_000; l.Rate = 0; l.MonthlyPayment = 1000;
        var h = Household.Compile(p, [], Today);
        var r = Projection.Run(h, Flat(h.Years), record: true);
        var rows = r.Rows!;
        // Dec 2026 (one month), all of 2027, then 11 months of 2028 pay it off; nothing after.
        Assert.Equal(1000, rows[0].Debt, 6);
        Assert.Equal(12000, rows[1].Debt, 6);
        Assert.Equal(11000, rows[2].Debt, 6);
        Assert.Equal(0, rows[2].EndDebt, 6);
        Assert.All(rows.Skip(3), y => Assert.Equal(0, y.Debt, 6));
        // The payments come out of savings on top of spending.
        var spent = (10 + 26 / 365.0) * 40000;
        Assert.Equal(1_000_000 - spent - 24_000, r.EndLiquidReal, 0);

        // With interest the balance amortizes to zero in the year Resolve gives.
        var q = Retiree();
        var m = Loans.Ensure(q, q.OutsideAssets[1]);
        m.Balance = 100_000; m.Rate = 0.06; m.PayoffYear = 2031;
        var terms = Loans.Resolve(m, Today);
        var hq = Household.Compile(q, [], Today);
        var rq = Projection.Run(hq, Flat(hq.Years), record: true).Rows!;
        var y2030 = rq.First(y => y.Year == 2030); var y2031 = rq.First(y => y.Year == 2031); var y2032 = rq.First(y => y.Year == 2032);
        Assert.True(y2030.EndDebt > 1000);
        Assert.Equal(0, y2031.EndDebt, 2);
        Assert.Equal(0, y2032.Debt, 6);
        Assert.Equal(terms.Monthly * 12, y2030.Debt, 2);
        Assert.Equal(terms.Monthly * terms.Months!.Value, rq.Sum(y => y.Debt), 0);
    }

    [Fact]
    public void Sale_PaysTheLinkedLoanOffFromProceeds()
    {
        var p = Retiree(home: 500_000, saleYear: 2028);
        var l = Loans.Ensure(p, p.OutsideAssets[1]);
        l.Balance = 200_000; l.Rate = 0; l.MonthlyPayment = 1000;
        // An unlinked debt isn't touched by the sale.
        p.Liabilities.Add(new Liability { Name = "Car", Kind = "auto", Balance = 50_000, Rate = 0, MonthlyPayment = 1000 });
        var h = Household.Compile(p, [], Today);
        var rows = Projection.Run(h, Flat(h.Years), record: true).Rows!;
        var sale = rows.First(y => y.Year == 2028);
        // 1 + 12 + 12 payments made before the sale; the rest comes out of the price; no gain (basis = price).
        Assert.Equal(175_000, sale.SaleLoanPayoff, 6);
        Assert.Equal(325_000, sale.SaleProceeds, 6);
        Assert.Equal(0, sale.GainsRealized, 6);
        Assert.Equal(0, sale.EndIlliquid, 6);
        Assert.Equal(50_000 - 25_000, sale.EndDebt, 6); // only the car is left
        var next = rows.First(y => y.Year == 2029);
        Assert.Equal(12_000, next.Debt, 6); // the car's payments only
    }

    [Fact]
    public void Sale_UnderwaterLoanKeepsItsRemainder()
    {
        var p = Retiree(home: 100_000, saleYear: 2027);
        var l = Loans.Ensure(p, p.OutsideAssets[1]);
        l.Balance = 150_000; l.Rate = 0; l.MonthlyPayment = 1000;
        var h = Household.Compile(p, [], Today);
        var sale = Projection.Run(h, Flat(h.Years), record: true).Rows!.First(y => y.Year == 2027);
        Assert.Equal(100_000, sale.SaleLoanPayoff, 6);
        Assert.Equal(0, sale.SaleProceeds, 6);
        Assert.Equal(150_000 - 13_000 - 100_000, sale.EndDebt, 6);
    }

    [Fact]
    public void Checklist_AsksAboutAMortgageUntilAddedOrNoLoan()
    {
        ImproveItem? LoanItem(RetirementProfile x) => Planner.Run(x, [], Today, Fast).Accuracy.Items.FirstOrDefault(i => i.Id == Accuracy.Loan);

        var p = Retiree();
        var open = LoanItem(p);
        Assert.NotNull(open);
        Assert.Equal("Any mortgage on Home?", open!.Title);
        Assert.Contains("Any mortgage on Home? Add the balance so the plan counts your equity, not the full value.", open.Detail);
        Assert.Equal("outside", open.Section);

        var noLoan = Retiree(); noLoan.OutsideAssets[1].NoLoan = true;
        Assert.Null(LoanItem(noLoan));

        var linked = Retiree(); var l = Loans.Ensure(linked, linked.OutsideAssets[1]); l.Balance = 100_000; l.MonthlyPayment = 900;
        Assert.Null(LoanItem(linked));

        // A plain mortgage in the debts list counts for one property; a second home still asks.
        var plain = Retiree(); plain.Liabilities.Add(new Liability { Name = "Mortgage", Kind = "mortgage", Balance = 100_000, MonthlyPayment = 900 });
        Assert.Null(LoanItem(plain));
        plain.OutsideAssets.Add(new OutsideAsset { Id = "oa_cabin", Name = "Cabin", Type = "realEstate", Value = 300_000 });
        Assert.Equal(["Cabin"], Accuracy.PropertiesWithoutLoan(plain).Select(a => a.Name));
        // A debt named after the property matches it first.
        plain.Liabilities.Add(new Liability { Name = "Cabin loan", Kind = "other", Balance = 50_000 });
        Assert.Empty(Accuracy.PropertiesWithoutLoan(plain));

        // No real estate, no item.
        var none = Retiree(); none.OutsideAssets.RemoveAt(1);
        Assert.DoesNotContain(Planner.Run(none, [], Today, Fast).Accuracy.Items, i => i.Id == Accuracy.Loan);
    }
}
