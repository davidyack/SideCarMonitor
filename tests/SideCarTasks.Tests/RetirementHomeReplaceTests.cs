using System.Text.Json;
using SideCarTasks.Retirement;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>Selling a property and buying the next home (<see cref="OutsideAsset.ReplaceWith"/>): the new home stays a
/// property, the purchase comes out of the proceeds (then savings), a new mortgage amortizes, and the downsizing lever uses it.</summary>
public class RetirementHomeReplaceTests
{
    private static readonly DateOnly Today = RetirementFixtures.Today; // Dec 6, 2026

    private static ReturnPath Flat(int years, double inflation = 0)
    {
        var p = new ReturnPath(years);
        for (var t = 0; t < years; t++) { for (var k = 0; k < 4; k++) p.R[t * 4 + k] = 0; p.Inflation[t] = inflation; }
        return p;
    }

    /// <summary>Single, retired, Roth only, no taxes or healthcare; a $500k home (basis = price, no growth) sold in 2028.</summary>
    private static RetirementProfile Retiree(HomePurchase? next = null, int saleYear = 2028)
    {
        var p = new RetirementProfile
        {
            Filing = "single", Spouse = null, EssentialSpending = 40000, DiscretionarySpending = 0, DiscretionaryDeclineAfter75 = 0,
            Primary = new PersonProfile { BirthDate = new DateOnly(1976, 1, 1), RetireAge = 40, LifeExpectancy = 60, NoSocialSecurity = true },
            Healthcare = new HealthcareProfile { Pre65PerPerson = 0, MedicareExtrasPerPerson = 0 },
            Strategy = new StrategyProfile { BucketYears = 0, RothConversion = "none" },
        };
        p.OutsideAssets.Add(new OutsideAsset { Id = "oa_roth", Name = "Roth", Type = TaxTypes.Roth, Value = 1_000_000 });
        p.OutsideAssets.Add(new OutsideAsset
        {
            Id = "oa_home", Name = "Home", Type = "realEstate", Value = 500_000, CostBasis = 500_000, Growth = 0, Spendable = false,
            SaleYear = saleYear, ReplaceWith = next,
        });
        p.Normalize();
        return p;
    }

    private static (List<YearRow> Rows, PathResult Res) Run(RetirementProfile p, double inflation = 0)
    {
        var h = Household.Compile(p, [], Today);
        var r = Projection.Run(h, Flat(h.Years, inflation), record: true);
        return (r.Rows!, r);
    }

    [Fact]
    public void Replacement_StaysInNetWorthAfterTheSale()
    {
        var (rent, rentRes) = Run(Retiree());
        var (buy, buyRes) = Run(Retiree(new HomePurchase { Price = 300_000 }));
        var sale = buy.First(y => y.Year == 2028);
        Assert.Equal(300_000, sale.HomePurchase, 6);
        Assert.Equal(0, sale.HomeLoan, 6);
        Assert.Equal(0, sale.HomeFromSavings, 6);
        Assert.Equal(200_000, sale.SaleProceeds, 6);      // the rest of the price, after the next home
        Assert.Equal(300_000, sale.EndIlliquid, 6);       // the next home is a property now
        Assert.All(buy.Where(y => y.Year > 2028), y => Assert.Equal(300_000, y.EndIlliquid, 6));
        Assert.Equal(500_000, rent.First(y => y.Year == 2028).SaleProceeds, 6);
        Assert.Equal(0, rent.First(y => y.Year == 2028).EndIlliquid, 6);
        // Same money either way (no growth, no inflation): the house simply replaces savings in net worth and legacy.
        Assert.InRange(buyRes.EndNetWorthReal - rentRes.EndNetWorthReal, -5_000, 5_000);
        Assert.InRange(buyRes.LegacyAfterTaxReal - rentRes.LegacyAfterTaxReal, -5_000, 5_000);
    }

    [Fact]
    public void CashPurchase_ReducesTaxableByTheInflatedPrice()
    {
        const double infl = 0.03;
        var (rent, _) = Run(Retiree(), infl);
        var (buy, _) = Run(Retiree(new HomePurchase { Price = 300_000 }), infl);
        var r = rent.First(y => y.Year == 2028);
        var b = buy.First(y => y.Year == 2028);
        Assert.True(b.Index > 1.03);                                    // priced in 2028 dollars, like a goal
        Assert.Equal(300_000 * b.Index, b.HomePurchase, 4);
        Assert.Equal(300_000 * b.Index, r.EndTaxable - b.EndTaxable, 4);
        Assert.Equal(300_000 * b.Index, b.EndIlliquid, 4);              // basis = price; the old home is gone
    }

    [Fact]
    public void PurchaseBeyondTheProceeds_IsDrawnLikeAGoal()
    {
        // A $650k home after a $500k sale: the $150k gap comes out of savings (the Roth here) that year.
        var (rent, _) = Run(Retiree());
        var (buy, _) = Run(Retiree(new HomePurchase { Price = 650_000 }));
        var b = buy.First(y => y.Year == 2028);
        var r = rent.First(y => y.Year == 2028);
        Assert.Equal(0, b.SaleProceeds, 6);
        Assert.Equal(150_000, b.HomeFromSavings, 6);
        Assert.Equal(r.Goals + 150_000, b.Goals, 6);
        Assert.Equal(r.WdRoth + 150_000, b.WdRoth, 2);
    }

    [Fact]
    public void NewMortgage_PaymentsAmortizeToZero()
    {
        var next = new HomePurchase { Price = 300_000, LoanAmount = 200_000, LoanRate = 0.06, LoanYears = 5 };
        var (rent, _) = Run(Retiree());
        var (buy, _) = Run(Retiree(next));
        var sale = buy.First(y => y.Year == 2028);
        Assert.Equal(200_000, sale.HomeLoan, 6);
        Assert.Equal(400_000, sale.SaleProceeds, 6);      // only the down payment came out of the proceeds
        Assert.Equal(200_000, sale.EndDebt, 6);           // payments start the next year
        Assert.Equal(0, sale.Debt, 6);
        var pay = Loans.Payment(200_000, 0.06, 60);
        Assert.Equal(next.MonthlyPayment, pay, 6);
        var y2029 = buy.First(y => y.Year == 2029);
        Assert.Equal(pay * 12, y2029.Debt, 4);
        // The payments are spending: the year's draw is that much bigger than renting's.
        var r2029 = rent.First(y => y.Year == 2029);
        Assert.Equal(r2029.WdTaxable + r2029.WdRoth + pay * 12, y2029.WdTaxable + y2029.WdRoth, 0);
        Assert.True(y2029.EndDebt > 0 && y2029.EndDebt < 200_000);
        Assert.Equal(0, buy.First(y => y.Year == 2033).EndDebt, 2);
        Assert.Equal(0, buy.First(y => y.Year == 2034).Debt, 6);
        Assert.Equal(pay * 60, buy.Sum(y => y.Debt), 0);
        // Equity, not the full value, at the start of the mortgage.
        Assert.Equal(300_000 - 200_000, sale.EndIlliquid - sale.EndDebt, 6);
    }

    [Fact]
    public void Rent_IsUnchanged_AndABlankPriceMeansRent()
    {
        var plain = Run(Retiree()).Rows.First(y => y.Year == 2028);
        var blank = Retiree(new HomePurchase { Price = 0, LoanAmount = 100_000 });
        Assert.Null(blank.OutsideAssets[1].ReplaceWith);
        var b = Run(blank).Rows.First(y => y.Year == 2028);
        Assert.Equal(plain.SaleProceeds, b.SaleProceeds, 6);
        Assert.Equal(0, b.HomePurchase, 6);
        Assert.Equal(0, b.EndIlliquid, 6);
        // No sale year: the purchase never happens.
        var never = Run(Retiree(new HomePurchase { Price = 300_000 }, saleYear: 0)).Rows;
        Assert.All(never, y => { Assert.Equal(0, y.HomePurchase, 6); Assert.Equal(500_000, y.EndIlliquid, 6); });
    }

    [Fact]
    public void Normalize_ClampsTheLoan_AndDropsItOffRealEstate()
    {
        var p = Retiree(new HomePurchase { Price = 300_000, LoanAmount = 400_000, LoanYears = 90, LoanRate = 2 });
        var r = p.OutsideAssets[1].ReplaceWith!;
        Assert.Equal(300_000, r.LoanAmount);
        Assert.Equal(40, r.LoanYears);
        Assert.Equal(0.5, r.LoanRate);
        var q = new RetirementProfile();
        q.OutsideAssets.Add(new OutsideAsset { Type = "business", SaleYear = 2030, ReplaceWith = new HomePurchase { Price = 1 } });
        q.Normalize();
        Assert.Null(q.OutsideAssets[0].ReplaceWith);
    }

    [Fact]
    public void Json_OldFilesLoad_AndTheFieldRoundTrips()
    {
        var old = JsonSerializer.Deserialize<RetirementProfile>(
            """{"outsideAssets":[{"id":"oa_h","name":"Home","type":"realEstate","value":500000,"saleYear":2030}]}""", RetirementProfile.Json)!;
        Assert.Null(old.OutsideAssets[0].ReplaceWith);
        Assert.DoesNotContain("replaceWith", JsonSerializer.Serialize(old, RetirementProfile.Json));
        old.OutsideAssets[0].ReplaceWith = new HomePurchase { Price = 350_000, LoanAmount = 150_000, LoanRate = 0.055, LoanYears = 15 };
        var back = old.Clone().OutsideAssets[0].ReplaceWith!;
        Assert.Equal(350_000, back.Price);
        Assert.Equal(150_000, back.LoanAmount);
        Assert.Equal(0.055, back.LoanRate);
        Assert.Equal(15, back.LoanYears);
        Assert.Null(back.Growth);
    }

    [Fact]
    public void DownsizeLever_BuysTheNextHome_AndKeepsItInNetWorth()
    {
        var p = Retiree(saleYear: 0);
        var lever = new ScenarioChanges { SellHomeYear = 2028, DownsizePct = 0.5 };
        var x = lever.Apply(p, new Overrides(), Today.Year);
        var home = x.OutsideAssets.Single(a => a.Id == "oa_home");
        Assert.Equal(2028, home.SaleYear);
        Assert.NotNull(home.ReplaceWith);
        Assert.DoesNotContain(x.Goals, g => g.Id == "g_downsize");
        var price = home.ReplaceWith!.Price;

        // The old method: the same next home as a one-time goal (gone from net worth once paid).
        var old = p.Clone();
        old.OutsideAssets.Single(a => a.Id == "oa_home").SaleYear = 2028;
        old.Goals.Add(new Goal { Id = "g_downsize", Name = "Next home (downsizing)", Kind = "home", Amount = price, Year = 2028, Essential = true });
        old.Normalize();
        var nw = Run(x).Res.EndNetWorthReal - Run(old).Res.EndNetWorthReal;
        Assert.InRange(nw, price * 0.95, price * 1.05);

        // Sell and rent: no purchase.
        var rent = new ScenarioChanges { SellHomeYear = 2028, DownsizePct = 0 }.Apply(p, new Overrides(), Today.Year);
        Assert.Null(rent.OutsideAssets.Single(a => a.Id == "oa_home").ReplaceWith);

        // An older plan that already has a "Next home" goal isn't paid for twice when the lever is tried again.
        var x2 = lever.Apply(old, new Overrides(), Today.Year);
        Assert.DoesNotContain(x2.Goals, g => g.Id == "g_downsize");
        // Without the lever, an old goal is left alone.
        var kept = old.Clone(); kept.Normalize();
        Assert.Contains(kept.Goals, g => g.Id == "g_downsize");
    }

    [Fact]
    public void Planner_YearTableShowsTheNextHome()
    {
        var p = Retiree(new HomePurchase { Price = 300_000, LoanAmount = 100_000, LoanRate = 0.05, LoanYears = 10 });
        var res = Planner.Run(p, [], Today, new PlanOptions { Paths = 300, ComparePaths = 100, Quick = true });
        var y = res.Years.First(r => r.Year == 2028);
        Assert.True(y.HomePurchase > 250_000);
        Assert.True(y.EndProperty > 250_000);
        Assert.True(y.EndDebt > 0);
        Assert.True(res.Years.First(r => r.Year == 2030).Debt > 0);
    }

    [Fact]
    public void MainHomeSale_GetsTheSection121Exclusion_ARentalDoesNot()
    {
        var home = Retiree();
        home.OutsideAssets.Single(a => a.Id == "oa_home").CostBasis = 100_000; // $400k gain
        var (rows, _) = Run(home);
        Assert.Equal(150_000, rows.First(y => y.Year == 2028).GainsRealized, 0); // single: $250k excluded

        var rental = Retiree();
        var r = rental.OutsideAssets.Single(a => a.Id == "oa_home");
        r.CostBasis = 100_000; r.PrimaryHome = false;
        var (rrows, _) = Run(rental);
        Assert.Equal(400_000, rrows.First(y => y.Year == 2028).GainsRealized, 0);

        // Unflagged: the largest property is the main home; a flagged one wins.
        var a = new OutsideAsset { Type = "realEstate", Value = 900_000 };
        var b = new OutsideAsset { Type = "realEstate", Value = 400_000 };
        Assert.True(Section121.IsPrimary(a, [a, b]));
        Assert.False(Section121.IsPrimary(b, [a, b]));
        b.PrimaryHome = true;
        Assert.False(Section121.IsPrimary(a, [a, b]));
        Assert.True(Section121.IsPrimary(b, [a, b]));
        Assert.Equal(500_000, Section121.Exclusion(true));
    }
}
