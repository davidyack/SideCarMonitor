using System.Text.Json;
using SideCarTasks.Retirement;

namespace SideCarTasks.Tests;

public class RetirementTablesTests
{
    [Fact]
    public void Federal2026_MatchesRevProc2025_32()
    {
        var f = Tables.Federal(2026);
        Assert.False(f.Projected);
        Assert.Equal(32200, f.StdMfj);
        Assert.Equal(16100, f.StdSingle);
        Assert.Equal(1650, f.Add65Married);
        Assert.Equal(2050, f.Add65Unmarried);
        Assert.Equal(24800, f.OrdinaryMfj[1][0]);
        Assert.Equal(0.37, f.OrdinaryMfj[^1][1]);
        Assert.Equal(768700, f.OrdinaryMfj[^1][0]);
        Assert.Equal(new[] { 98900.0, 613700 }, f.LtcgMfj);
        Assert.Equal(202.90, f.PartB, 2);
        Assert.Equal(218000, f.IrmaaMfj[0]);
        Assert.Equal(24500, f.Limit("deferral401k"));
        Assert.Equal(11250, f.Limit("catchUp60to63"));
        Assert.Equal(111000, f.QcdLimit);
        Assert.Equal(15_000_000, f.EstateExclusion);
        Assert.Contains("rp-25-32", f.Sources["brackets"]);
    }

    [Fact]
    public void Federal2027_IsPublishedAndLaterYearsAreIndexed()
    {
        var f = Tables.Federal(2027);
        Assert.False(f.Projected);
        Assert.Equal(33200, f.StdMfj);
        Assert.Equal(25600, f.OrdinaryMfj[1][0]);
        Assert.Equal(209.40, f.PartB, 2);
        Assert.Equal(0.036, f.Cola, 3);
        Assert.Equal(25500, f.Limit("deferral401k"));
        Assert.Equal(15_480_000, f.EstateExclusion);
        var f30 = Tables.Federal(2030, 0.025);
        Assert.True(f30.Projected);
        Assert.Equal(33200 * Math.Pow(1.025, 3), f30.StdMfj, 0);
        // Not indexed by law: NIIT, Social Security taxation thresholds, the top IRMAA tier.
        Assert.Equal(250000, f30.NiitMfj);
        Assert.Equal(32000, f30.SsTaxMfj[0]);
        // The top IRMAA tier is frozen through 2027, then CPI-indexed (42 U.S.C. 1395r(i)(5)(C)).
        Assert.Equal(750000 * Math.Pow(1.025, 3), f30.IrmaaMfj[^1], 0);
        Assert.Equal(750000, Tables.Federal(2027).IrmaaMfj[^1]);
        Assert.True(f30.IrmaaMfj[0] > 224000);
        // The senior deduction isn't indexed and ends after 2028.
        Assert.Equal(6000, f30.SeniorAmount);
    }

    [Fact]
    public void Colorado_FlatIn2026_GraduatedFrom2027()
    {
        var c26 = Tables.Colorado(2026);
        Assert.Equal(0.044, c26.Rate);
        Assert.Null(c26.Brackets);
        Assert.Equal(20000, c26.Pension55);
        Assert.Equal(24000, c26.Pension65);
        var c27 = Tables.Colorado(2027);
        Assert.NotNull(c27.Brackets);
        Assert.Equal(0.037, c27.Brackets![0][1]);
        Assert.Same(c27, Tables.Colorado(2035));
        Assert.True(Tables.ColoradoLtc.NursingPrivate > 100_000);
    }

    [Fact]
    public void History_HasDamodaranSeries()
    {
        var h = Tables.History;
        Assert.Equal(1928, h[0].Year);
        Assert.Equal(2025, h[^1].Year);
        Assert.Equal(-0.3655, h.Single(x => x.Year == 2008).Stocks, 3);
        Assert.Equal(-0.4384, h.Single(x => x.Year == 1931).Stocks, 3);
    }

    [Fact]
    public void Market_CorrelationIsValid()
    {
        var m = Tables.Market;
        Assert.Equal(4, m.Classes.Count);
        Assert.Equal(4, m.Correlation.Length);
        var l = MonteCarlo.Cholesky(m.Correlation);
        Assert.True(l[3, 3] > 0);
    }
}

public class RmdTests
{
    [Theory]
    [InlineData(1950, 72)]
    [InlineData(1951, 73)]
    [InlineData(1959, 73)]
    [InlineData(1960, 75)]
    [InlineData(1975, 75)]
    public void StartAge_FollowsSecure2(int born, int age) => Assert.Equal(age, Tables.RmdStartAge(born));

    [Theory]
    [InlineData(72, 27.4)]
    [InlineData(73, 26.5)]
    [InlineData(75, 24.6)]
    [InlineData(80, 20.2)]
    [InlineData(90, 12.2)]
    [InlineData(100, 6.4)]
    [InlineData(120, 2.0)]
    [InlineData(125, 2.0)]
    public void UniformLifetimeTable(int age, double divisor) => Assert.Equal(divisor, Tables.RmdDivisor(age));

    [Fact]
    public void Divisor_BelowStartIsZero() => Assert.Equal(0, Tables.RmdDivisor(70));
}

public class SocialSecurityTests
{
    [Theory]
    [InlineData(1954, 792)]
    [InlineData(1955, 794)]
    [InlineData(1959, 802)]
    [InlineData(1960, 804)]
    [InlineData(1970, 804)]
    public void FullRetirementAge(int born, int months) => Assert.Equal(months, SocialSecurity.FraMonths(born));

    [Fact]
    public void EarlyAndDelayed_FactorsMatchSsa()
    {
        Assert.Equal(0.70, SocialSecurity.OwnFactor(1960, 62 * 12), 4);        // 60 months early: 20% + 10%
        Assert.Equal(1.00, SocialSecurity.OwnFactor(1960, 67 * 12), 4);
        Assert.Equal(1.24, SocialSecurity.OwnFactor(1960, 70 * 12), 4);        // 36 months × 2/3%
        Assert.Equal(1 - (20 + 14 * 5.0 / 12) / 100, SocialSecurity.OwnFactor(1955, 62 * 12), 4); // 50 months early
        Assert.Equal(0.80, SocialSecurity.OwnFactor(1960, 64 * 12), 4);        // 36 months × 5/9%
        Assert.Equal(1.24, SocialSecurity.OwnFactor(1960, 72 * 12), 4);        // no credits past 70
    }

    [Fact]
    public void Spousal_ReducedAndNoDelayedCredits()
    {
        Assert.Equal(0.325, SocialSecurity.SpousalFactor(1960, 62 * 12), 4);   // 35% reduction of 50%
        Assert.Equal(0.5, SocialSecurity.SpousalFactor(1960, 67 * 12), 4);
        Assert.Equal(0.5, SocialSecurity.SpousalFactor(1960, 70 * 12), 4);
        // Spouse with a $800 PIA married to a $3,000 PIA worker, both at FRA: $800 own + $700 excess.
        Assert.Equal(1500, SocialSecurity.Benefit(800, 1962, 67 * 12, 3000, 1), 2);
        // Before the worker files, only their own benefit.
        Assert.Equal(800, SocialSecurity.Benefit(800, 1962, 67 * 12, 3000, 0), 2);
    }

    [Fact]
    public void Survivor_StepUpWidowLimitAndEarlyReduction()
    {
        // Deceased claimed at 70 (124%): survivor at FRA gets the full amount.
        Assert.Equal(3720, SocialSecurity.Survivor(3000, 1960, true, 70 * 12, 80 * 12, 1962, 67 * 12), 2);
        // Deceased claimed at 62 (70%): the widow(er)'s limit raises it to 82.5% of PIA.
        Assert.Equal(2475, SocialSecurity.Survivor(3000, 1960, true, 62 * 12, 75 * 12, 1962, 67 * 12), 2);
        // Died before claiming and before FRA: 100% of PIA.
        Assert.Equal(3000, SocialSecurity.Survivor(3000, 1965, false, 67 * 12, 64 * 12, 1966, 67 * 12), 2);
        // Survivor takes it at 60: 71.5%.
        Assert.Equal(3000 * 0.715, SocialSecurity.Survivor(3000, 1965, false, 67 * 12, 64 * 12, 1966, 60 * 12), 2);
    }

    [Fact]
    public void EstimatePia_UsesBendPoints()
    {
        var f = Tables.Federal(2026);
        // $60,000 a year → AIME 5,000: 0.9×1,286 + 0.32×(5,000−1,286).
        Assert.Equal(0.9 * 1286 + 0.32 * (5000 - 1286), SocialSecurity.EstimatePia(60000, f), 2);
        // Capped at the wage base.
        Assert.Equal(SocialSecurity.EstimatePia(184500, f), SocialSecurity.EstimatePia(400000, f), 2);
    }
}

public class TaxTests
{
    private static TaxResult Calc(int year, bool joint, double ordinary, double qualified = 0, double ss = 0, int age1 = 50, int age2 = 50,
        double invest = 0, double pension1 = 0, double pension2 = 0, double ss1Share = 1)
    {
        var x = new TaxInput
        {
            Year = year, Joint = joint, Ordinary = ordinary, Qualified = qualified, SocialSecurity = ss, InvestmentIncome = invest, HasP2 = joint,
            P1 = new TaxPerson { Age = age1, PensionIncome = pension1, SocialSecurity = ss * ss1Share },
            P2 = new TaxPerson { Age = age2, PensionIncome = pension2, SocialSecurity = ss * (1 - ss1Share) },
        };
        return Tax.Compute(x, Tables.Federal(year), Tables.Colorado(year));
    }

    [Fact]
    public void OrdinaryBrackets_2026()
    {
        // MFJ, $100,000 wages: taxable 67,800 → 10% of 24,800 + 12% of 43,000.
        var r = Calc(2026, true, 100000);
        Assert.Equal(67800, r.TaxableIncome);
        Assert.Equal(2480 + 5160, r.Federal, 2);
        Assert.Equal(0.12, r.MarginalRate);
        Assert.Equal(100800 - 67800, r.BracketRoom, 2);
        // Single, $60,000: taxable 43,900.
        Assert.Equal(1240 + 3780, Calc(2026, false, 60000).Federal, 2);
        // Top bracket: single $1M.
        var top = Calc(2026, false, 1_000_000);
        var expected = 1240 + (50400 - 12400) * 0.12 + (105700 - 50400) * 0.22 + (201775 - 105700) * 0.24 + (256225 - 201775) * 0.32
                       + (640600 - 256225) * 0.35 + (1_000_000 - 16100 - 640600) * 0.37;
        Assert.Equal(expected, top.Federal, 2);
    }

    [Fact]
    public void SocialSecurityTaxablePart_Pub915()
    {
        Assert.Equal(0, Tax.TaxableSocialSecurity(30000, 15000, 32000, 44000));     // provisional 30,000
        Assert.Equal(1500, Tax.TaxableSocialSecurity(30000, 20000, 32000, 44000), 2); // provisional 35,000
        Assert.Equal(11100, Tax.TaxableSocialSecurity(40000, 30000, 32000, 44000), 2); // 0.85×6,000 + 6,000
        Assert.Equal(0.85 * 40000, Tax.TaxableSocialSecurity(40000, 200000, 32000, 44000), 2);
        Assert.Equal(9600, Tax.TaxableSocialSecurity(20000, 30000, 25000, 34000), 2);  // single
    }

    [Fact]
    public void CapitalGainsStackOnTopOfOrdinary()
    {
        // MFJ: $80k wages + $50k LTCG → all gains in the 0% band.
        var a = Calc(2026, true, 80000, qualified: 50000);
        Assert.Equal(97800, a.TaxableIncome);
        Assert.Equal(0, a.QualifiedTax);
        Assert.Equal(2480 + 2760, a.Federal, 2);
        // $100k of gains: 51,100 at 0%, 48,900 at 15%.
        var b = Calc(2026, true, 80000, qualified: 100000);
        Assert.Equal(48900 * 0.15, b.QualifiedTax, 2);
        Assert.Equal(0.15, b.LtcgRate);
    }

    [Fact]
    public void Niit_OnInvestmentIncomeAboveThreshold()
    {
        var r = Calc(2026, false, 250000, qualified: 50000, invest: 50000);
        Assert.Equal(1900, r.Niit, 2);
        Assert.Equal(0, Calc(2026, true, 150000, qualified: 50000, invest: 50000).Niit);
    }

    [Fact]
    public void SeniorDeduction_PhasesOutPerPerson()
    {
        var f = Tables.Federal(2026);
        Assert.Equal(12000, Tax.SeniorDeduction(f, true, 2, 140000));
        Assert.Equal(2 * (6000 - 600), Tax.SeniorDeduction(f, true, 2, 160000), 2);
        Assert.Equal(0, Tax.SeniorDeduction(f, false, 1, 200000));
        Assert.Equal(32200 + 2 * 1650 + 10800, Tax.StandardDeduction(f, true, 2, 160000), 2);
        Assert.Equal(0, Tax.SeniorDeduction(Tables.Federal(2029, 0.025), true, 2, 50000));
    }

    [Fact]
    public void Colorado_RetirementSubtractions()
    {
        // Single 66: $30k IRA/pension + $20k SS. Taxable SS 9,600; fed taxable 15,450; CO subtracts all SS + $24k.
        var r = Calc(2026, false, 30000, ss: 20000, age1: 66, pension1: 30000);
        Assert.Equal(9600, r.TaxableSs, 2);
        Assert.Equal(39600 - (16100 + 2050 + 6000), r.TaxableIncome, 2);
        Assert.Equal(0, r.Colorado, 2);
        // Working at 50: no subtraction, 4.4% of federal taxable income.
        var w = Calc(2026, false, 100000);
        Assert.Equal((100000 - 16100) * 0.044, w.Colorado, 2);
        // 58 with a $50k pension, AGI over $75k: capped at $20k.
        var y = Calc(2026, false, 90000, age1: 58, pension1: 50000);
        Assert.Equal((90000 - 16100 - 20000) * 0.044, y.Colorado, 2);
    }

    [Fact]
    public void Colorado_Graduated2027()
    {
        var co = Tables.Colorado(2027);
        var x = new TaxInput { Year = 2027, P1 = new TaxPerson { Age = 40 } };
        var fed = new TaxResult { TaxableIncome = 150000, Agi = 170000 };
        Assert.Equal(25000 * 0.037 + 75000 * 0.042 + 50000 * 0.044, Tax.Colorado(x, fed, co, out _), 2);
    }

    [Fact]
    public void Irmaa_TiersAndPremiums()
    {
        var f = Tables.Federal(2026);
        Assert.Equal(0, Tax.IrmaaTier(f, true, 218000));
        Assert.Equal(1, Tax.IrmaaTier(f, true, 218001));
        Assert.Equal(4, Tax.IrmaaTier(f, true, 749999));
        Assert.Equal(5, Tax.IrmaaTier(f, true, 750000));
        Assert.Equal(5, Tax.IrmaaTier(f, false, 500000));
        Assert.Equal(12 * 202.90, Tax.MedicareAnnual(f, 0), 2);
        Assert.Equal(12 * (284.10 + 14.50), Tax.MedicareAnnual(f, 1), 2);
    }

    [Fact]
    public void PayrollAndSelfEmployment()
    {
        var f = Tables.Federal(2026);
        Assert.Equal(100000 * 0.0765, Tax.Payroll(f, 100000), 2);
        Assert.Equal(184500 * 0.062 + 300000 * 0.0145, Tax.Payroll(f, 300000), 2);
        // Form 8959: the 0.9% additional Medicare tax is on the couple's combined wages over $250,000 (not $200,000 each).
        Assert.Equal(0.009 * 50000, Tax.AdditionalMedicare(f, 180000 + 120000, 0, joint: true), 2);
        Assert.Equal(0, Tax.AdditionalMedicare(f, 180000, 0, joint: true), 2);
        Assert.Equal(0.009 * 100000, Tax.AdditionalMedicare(f, 300000, 0, joint: false), 2);
        // Self-employment earnings use the threshold left after wages: $150k wages + $200k profit (184,700 SE earnings), MFJ:
        // 0.9% × (184,700 − (250,000 − 150,000)).
        Assert.Equal(0.009 * (200000 * 0.9235 - 100000), Tax.AdditionalMedicare(f, 150000, 200000 * 0.9235, joint: true), 2);
        Assert.Equal(100000 * 0.9235 * 0.153, Tax.SelfEmployment(f, 100000, 0), 2);
        // Wages already over the wage base: only the Medicare part.
        Assert.Equal(100000 * 0.9235 * 0.029, Tax.SelfEmployment(f, 100000, 200000), 2);
    }
}

public class ProfileTests
{
    [Theory]
    [InlineData("Roth Contributory IRA", TaxTypes.Roth)]
    [InlineData("Rollover IRA", TaxTypes.PreTax)]
    [InlineData("Fidelity 401(k)", TaxTypes.PreTax)]
    [InlineData("HSA", TaxTypes.Hsa)]
    [InlineData("Joint Brokerage", TaxTypes.Taxable)]
    [InlineData("Emergency savings", TaxTypes.Cash)]
    [InlineData("Growth", null)]
    public void GuessTaxType(string name, string? expected) => Assert.Equal(expected, TaxTypes.Guess(name));

    [Fact]
    public void Normalize_ClampsAndFillsIds()
    {
        var p = new RetirementProfile();
        p.Primary.SsClaimAge = 75; p.Primary.RetireAge = 20;
        p.OutsideAssets.Add(new OutsideAsset { Name = "401k", StockPct = 50, BondPct = 50, CashPct = 50 });
        var problems = p.Normalize();
        Assert.Equal(70, p.Primary.SsClaimAge);
        Assert.Equal(40, p.Primary.RetireAge);
        Assert.StartsWith("oa_", p.OutsideAssets[0].Id);
        Assert.Equal(100, p.OutsideAssets[0].StockPct + p.OutsideAssets[0].BondPct + p.OutsideAssets[0].CashPct, 3);
        Assert.Contains(problems, x => x.Contains("birth date"));
    }

    [Fact]
    public void RoundTripsAsJson()
    {
        var p = RetirementFixtures.Couple();
        var json = JsonSerializer.Serialize(p, RetirementProfile.Json);
        Assert.Contains("\"essentialSpending\"", json);
        var back = JsonSerializer.Deserialize<RetirementProfile>(json, RetirementProfile.Json)!;
        Assert.Equal(p.Primary.BirthDate, back.Primary.BirthDate);
        Assert.Equal(p.OutsideAssets.Count, back.OutsideAssets.Count);
    }

    [Theory]
    [InlineData("VXUS", null, "stock", "intl")]
    [InlineData("BND", null, "stock", "bonds")]
    [InlineData("SPAXX", null, "stock", "cash")]
    [InlineData("AAPL", "Apple", "stock", "us")]
    [InlineData("FI-1", "BANK CD 4.1%", "fixed", "bonds")]
    [InlineData("VTSAX", "Vanguard Total Stock Market", "other", "us")]
    [InlineData("OT-1", "Vanguard Total Bond Market Index", "other", "bonds")]
    public void ClassifiesAssets(string symbol, string? name, string kind, string cls) => Assert.Equal(cls, AssetClassifier.Classify(symbol, name, kind));
}

internal static class RetirementFixtures
{
    public static readonly DateOnly Today = new(2026, 12, 6);

    /// <summary>A married Colorado couple, 58 and 56, a consulting business, IRAs, Roth, taxable and cash.</summary>
    public static RetirementProfile Couple()
    {
        var p = new RetirementProfile
        {
            Filing = "married", EssentialSpending = 70000, DiscretionarySpending = 40000,
            Primary = new PersonProfile { Name = "Dave", BirthDate = new DateOnly(1968, 5, 10), RetireAge = 63, BusinessIncome = 180000, SsPia = 3600, SsClaimAge = 67, LifeExpectancy = 95 },
            Spouse = new PersonProfile { Name = "Sam", BirthDate = new DateOnly(1970, 9, 2), RetireAge = 60, Wages = 60000, SsPia = 1800, SsClaimAge = 67, LifeExpectancy = 95 },
            Giving = new GivingProfile { Annual = 8000 },
        };
        p.OutsideAssets.Add(new OutsideAsset { Name = "Sam 401k", Type = TaxTypes.PreTax, Owner = 1, Value = 400000, StockPct = 60, BondPct = 40, CashPct = 0 });
        p.OutsideAssets.Add(new OutsideAsset { Name = "Home", Type = "realEstate", Value = 700000, CostBasis = 400000, Spendable = false });
        p.Liabilities.Add(new Liability { Name = "Mortgage", Balance = 200000, Rate = 0.035, MonthlyPayment = 1800 });
        return p;
    }

    public static List<AccountBalance> Accounts() =>
    [
        new("pf_ira", "Rollover IRA", TaxTypes.PreTax, 0, 1_100_000, null, 0.5, 0.15, 0.33, 0.02, [], true),
        new("pf_roth", "Roth Contributory IRA", TaxTypes.Roth, 0, 250_000, null, 0.7, 0.2, 0.1, 0, [], true),
        new("pf_tax", "Joint brokerage", TaxTypes.Taxable, 0, 500_000, 300_000, 0.6, 0.2, 0.1, 0.1,
            [new HoldingLot("VTI", "Total stock", "stock", 300_000, 150_000, "us"), new HoldingLot("VXUS", "Intl", "stock", 100_000, 120_000, "intl"),
             new HoldingLot("BND", "Bonds", "stock", 50_000, 55_000, "bonds"), new HoldingLot("CASH", "Cash", "cash", 50_000, 50_000, "cash")], true),
        new("pf_cash", "Savings", TaxTypes.Cash, 0, 80_000, null, 0, 0, 0, 1, [], true),
    ];
}

public class ProjectionTests
{
    private static ReturnPath Flat(int years, double r = 0, double infl = 0)
    {
        var p = new ReturnPath(years);
        for (var t = 0; t < years; t++) { for (var k = 0; k < 4; k++) p.R[t * 4 + k] = r; p.Inflation[t] = infl; }
        return p;
    }

    [Fact]
    public void RothOnly_ZeroReturns_DrawsDownBySpending()
    {
        var p = new RetirementProfile
        {
            Filing = "single", Spouse = null, EssentialSpending = 50000, DiscretionarySpending = 0, DiscretionaryDeclineAfter75 = 0,
            Primary = new PersonProfile { BirthDate = new DateOnly(1976, 1, 1), RetireAge = 40, LifeExpectancy = 60, NoSocialSecurity = true },
            Healthcare = new HealthcareProfile { Pre65PerPerson = 0, MedicareExtrasPerPerson = 0 },
            Strategy = new StrategyProfile { BucketYears = 0, RothConversion = "none" },
        };
        p.OutsideAssets.Add(new OutsideAsset { Name = "Roth", Type = TaxTypes.Roth, Value = 1_000_000 });
        var h = Household.Compile(p, [], RetirementFixtures.Today);
        Assert.Equal(11, h.Years); // ages 50..60 (before Medicare, so no Part B)
        var r = Projection.Run(h, Flat(h.Years), record: true);
        Assert.True(r.Success);
        // The first year is only the rest of 2026 (26 of 365 days from Dec 6).
        Assert.Equal(26 / 365.0, h.FirstYearFraction, 6);
        Assert.Equal(1_000_000 - (10 + 26 / 365.0) * 50000, r.EndLiquidReal, 0);
        Assert.All(r.Rows!, y => Assert.Equal(0, y.TotalTax, 2));
    }

    [Fact]
    public void Underfunded_ReportsRuinAge()
    {
        var p = new RetirementProfile
        {
            Filing = "single", Spouse = null, EssentialSpending = 100000, DiscretionarySpending = 0,
            Primary = new PersonProfile { BirthDate = new DateOnly(1971, 1, 1), RetireAge = 50, LifeExpectancy = 90, NoSocialSecurity = true },
            Healthcare = new HealthcareProfile { Pre65PerPerson = 0, MedicareExtrasPerPerson = 0 },
            Strategy = new StrategyProfile { BucketYears = 0, RothConversion = "none" },
        };
        p.OutsideAssets.Add(new OutsideAsset { Name = "Roth", Type = TaxTypes.Roth, Value = 300_000 });
        var h = Household.Compile(p, [], RetirementFixtures.Today);
        var r = Projection.Run(h, Flat(h.Years));
        Assert.False(r.Success);
        Assert.Equal(58, r.RuinAge); // 55, 56, 57 covered; short at 58
    }

    [Fact]
    public void PreTaxWithdrawals_AreTaxed_AndRmdsStartOnTime()
    {
        var p = new RetirementProfile
        {
            Filing = "single", Spouse = null, EssentialSpending = 40000, DiscretionarySpending = 0,
            Primary = new PersonProfile { BirthDate = new DateOnly(1955, 3, 1), RetireAge = 60, LifeExpectancy = 85, NoSocialSecurity = true },
            Healthcare = new HealthcareProfile { Pre65PerPerson = 0, MedicareExtrasPerPerson = 0 },
            Strategy = new StrategyProfile { BucketYears = 0, RothConversion = "none" },
        };
        p.OutsideAssets.Add(new OutsideAsset { Name = "IRA", Type = TaxTypes.PreTax, Value = 2_000_000 });
        var h = Household.Compile(p, [], RetirementFixtures.Today);
        var r = Projection.Run(h, Flat(h.Years, 0.05, 0.0), record: true);
        var first = r.Rows![0];
        Assert.Equal(71, first.Ages[0]);
        Assert.Equal(0, first.Rmd);                                   // born 1955: RMDs start at 73
        var at73 = r.Rows.Single(y => y.Ages[0] == 73);
        Assert.True(at73.Rmd > 0);
        Assert.True(r.Rows.Where(y => y.WdPretax + y.Rmd > 0).All(y => y.FederalTax > 0));
    }

    [Fact]
    public void ConversionsFillBracket_AndStopAtRmdAge()
    {
        var p = RetirementFixtures.Couple();
        p.Strategy.RothConversion = "bracket"; p.Strategy.ConversionBracket = 0.22;
        var h = Household.Compile(p, RetirementFixtures.Accounts(), RetirementFixtures.Today);
        var r = Projection.Run(h, MonteCarlo.Expected(h), record: true);
        var conv = r.Rows!.Where(y => y.Conversion > 0).ToList();
        Assert.NotEmpty(conv);
        Assert.All(conv, y => Assert.InRange(y.Year, h.ConvStartYear, h.ConvEndYear));
        Assert.All(conv, y => Assert.True(y.Bracket <= 0.22 + 1e-9, $"{y.Year}: bracket {y.Bracket}"));
        var p12 = p.Clone(); p12.Strategy.ConversionBracket = 0.12;
        var h12 = Household.Compile(p12, RetirementFixtures.Accounts(), RetirementFixtures.Today);
        var r12 = Projection.Run(h12, MonteCarlo.Expected(h12), record: true);
        Assert.True(r.Rows!.Sum(y => y.Conversion) > r12.Rows!.Sum(y => y.Conversion));
    }

    [Fact]
    public void IrmaaStrategy_KeepsMagiUnderTier()
    {
        var p = RetirementFixtures.Couple();
        p.Strategy.RothConversion = "irmaa"; p.Strategy.ConversionBracket = 0.32; p.Strategy.IrmaaMaxTier = 0;
        var h = Household.Compile(p, RetirementFixtures.Accounts(), RetirementFixtures.Today);
        var r = Projection.Run(h, MonteCarlo.Expected(h), record: true);
        foreach (var y in r.Rows!.Where(y => y.Conversion > 0 && y.Ages.Max() >= 63))
            Assert.True(y.Magi <= h.Fed[y.Year - h.StartYear].IrmaaMfj[0] + 1, $"{y.Year}: MAGI {y.Magi}");
    }

    [Fact]
    public void Death_SwitchesToSingleAndSurvivorBenefit()
    {
        var p = RetirementFixtures.Couple();
        var h = Household.Compile(p, RetirementFixtures.Accounts(), RetirementFixtures.Today, new Overrides { DeathAge = [75, null] });
        var r = Projection.Run(h, MonteCarlo.Expected(h), record: true);
        var after = r.Rows!.First(y => y.Ages[0] == 76);
        Assert.False(after.Alive[0]);
        Assert.Equal(0, after.SsPrimary);
        // Sam (PIA 1,800) steps up to Dave's benefit (3,600 at FRA), in today's dollars.
        Assert.Equal(3600 * 12, after.SsSpouse / after.Index, 0);
        Assert.True(after.EndRoth > 0);
    }
}

public class MonteCarloTests
{
    [Fact]
    public void SameSeed_SameAnswer()
    {
        var h = Household.Compile(RetirementFixtures.Couple(), RetirementFixtures.Accounts(), RetirementFixtures.Today);
        var a = MonteCarlo.Run(h, 1000, false, 42);
        var b = MonteCarlo.Run(h, 1000, false, 42);
        Assert.Equal(a.Success, b.Success);
        Assert.Equal(a.P50, b.P50);
        var c = MonteCarlo.Run(h, 1000, false, 43);
        Assert.InRange(Math.Abs(a.Success - c.Success), 0, 0.06);
        Assert.True(a.P10[^5] <= a.P50[^5] && a.P50[^5] <= a.P90[^5]);
    }

    [Fact]
    public void Parametric_MatchesAssumptions()
    {
        var h = Household.Compile(RetirementFixtures.Couple(), [], RetirementFixtures.Today);
        h.FatTails = false;
        var chol = MonteCarlo.Cholesky(h.Corr);
        var rng = new Rng(7);
        var path = new ReturnPath(1);
        var us = new List<double>(); var intl = new List<double>();
        for (var i = 0; i < 40000; i++) { MonteCarlo.Parametric(h, ref rng, path, chol); us.Add(path.R[0]); intl.Add(path.R[1]); }
        Assert.InRange(us.Average(), h.Mean[0] - 0.004, h.Mean[0] + 0.004);
        var sd = Math.Sqrt(us.Select(x => (x - us.Average()) * (x - us.Average())).Average());
        Assert.InRange(sd, h.Vol[0] - 0.005, h.Vol[0] + 0.005);
        var cov = us.Zip(intl).Select(z => (z.First - us.Average()) * (z.Second - intl.Average())).Average();
        var corr = cov / sd / Math.Sqrt(intl.Select(x => (x - intl.Average()) * (x - intl.Average())).Average());
        Assert.InRange(corr, 0.75, 0.85);
    }

    [Fact]
    public void Historical_PreservesSequence()
    {
        var h = Household.Compile(RetirementFixtures.Couple(), [], RetirementFixtures.Today);
        var rng = new Rng(1);
        var path = new ReturnPath(3);
        MonteCarlo.Historical(h, ref rng, path, 2007);
        Assert.Equal(Tables.History.Single(x => x.Year == 2008).Stocks, path.R[4], 6);
        Assert.Equal(Tables.History.Single(x => x.Year == 2009).Cpi, path.Inflation[2], 6);
    }

    [Fact]
    public void MoreSpending_LowersSuccess_LaterRetirement_Raises()
    {
        var p = RetirementFixtures.Couple();
        var acc = RetirementFixtures.Accounts();
        double S(RetirementProfile x) => MonteCarlo.SuccessRate(Household.Compile(x, acc, RetirementFixtures.Today), 800, false, 9);
        var base0 = S(p);
        var more = p.Clone(); more.DiscretionarySpending += 60000;
        var later = more.Clone(); later.Primary.RetireAge += 4; later.Spouse!.RetireAge += 4;
        Assert.True(S(more) < base0);
        Assert.True(S(later) > S(more));
    }
}

public class PlannerTests
{
    [Fact]
    public void FullPlan_ProducesEverySection_Quickly()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var res = Planner.Run(RetirementFixtures.Couple(), RetirementFixtures.Accounts(), RetirementFixtures.Today, new PlanOptions { Paths = 2000, ComparePaths = 400 });
        sw.Stop();
        Assert.True(res.Ready);
        Assert.InRange(res.Headline.Success, 0, 1);
        Assert.True(res.Headline.SuccessLow <= res.Headline.Success && res.Headline.Success <= res.Headline.SuccessHigh);
        Assert.NotEmpty(res.Years);
        Assert.Equal(res.Years.Count, res.Fan.P50.Length);
        Assert.Equal(81, res.SocialSecurity.Grid.Count);
        Assert.Equal(8, res.Roth.Strategies.Count);
        Assert.Equal(3, res.Withdrawal.Count);
        Assert.Contains(res.Stress, s => s.Id == "hist1966");
        Assert.Contains(res.Stress, s => s.Id == "death1");
        Assert.NotEmpty(res.BusinessPlans);
        Assert.Contains(res.TaxLoss, t => t.Symbol == "VXUS");
        Assert.NotEmpty(res.Recommendations);
        Assert.NotEmpty(res.Actions);
        Assert.All(res.Actions, a => Assert.True(string.CompareOrdinal(a.Date, "2026-12-06") >= 0));
        Assert.True(res.Headline.SustainableSpending80 >= res.Headline.SustainableSpending90);
        Assert.True(sw.Elapsed.TotalSeconds < 60, $"took {sw.Elapsed.TotalSeconds:0.0}s");
        var json = JsonSerializer.Serialize(res, RetirementProfile.Json);
        Assert.Contains("\"headline\"", json);
    }

    [Fact]
    public void WhatIf_RetireLater_ImprovesSuccess()
    {
        var p = RetirementFixtures.Couple();
        p.DiscretionarySpending = 90000; // tight enough to move
        var later = Planner.WhatIf(p, RetirementFixtures.Accounts(), RetirementFixtures.Today, new ScenarioChanges { RetireAge = 67 }, paths: 600);
        Assert.True(later.SuccessDelta >= 0);
        var spend = Planner.WhatIf(p, RetirementFixtures.Accounts(), RetirementFixtures.Today, new ScenarioChanges { SpendingDelta = 30000 }, paths: 600);
        Assert.True(spend.SuccessDelta <= 0);
        Assert.Contains("spend $30,000 more", spend.Description);
        var conv = Planner.WhatIf(p, RetirementFixtures.Accounts(), RetirementFixtures.Today, new ScenarioChanges { ConvertThisYear = 50000 }, paths: 400);
        Assert.True(conv.ThisYearTaxDelta > 5000);
    }

    [Fact]
    public void ScenarioChanges_ParseFromJson()
    {
        var c = ScenarioChanges.FromJson(System.Text.Json.Nodes.JsonNode.Parse("""{"retireAge":62,"spendingDelta":"10,000","returnAdjust":-1,"ssAge":70}""") as System.Text.Json.Nodes.JsonObject);
        Assert.Equal(62, c.RetireAge);
        Assert.Equal(10000, c.SpendingDelta);
        Assert.Equal(-0.01, c.ReturnAdjust);
        Assert.Equal(70, c.SsAge);
        Assert.False(c.IsEmpty);
        Assert.True(new ScenarioChanges().IsEmpty);
    }

    [Fact]
    public void CashBalanceEstimate_RisesWithAge()
    {
        Assert.True(Advisor.CashBalanceEstimate(58, 290000) > Advisor.CashBalanceEstimate(45, 290000));
    }

    private static PlanResult CardPlan()
    {
        var r = new PlanResult { Ready = true };
        r.Household.Married = true;
        r.Household.People.Add(new PersonInfo { Name = "Dave", Age = 64, BirthYear = 1962, RetireAge = 60, ClaimAge = 67 });
        r.Roth.ThisYearAmount = 42000; r.Roth.ThisYearTax = 9800; r.Roth.Recommended = "bracket22";
        r.Years.Add(new YearOut { Year = 2026, Ages = [64], Magi = 214000 });
        r.Rmds.Add(new RmdOut { Year = 2026, Age = 75, Amount = 30000 });
        r.TaxLoss.Add(new TlhOut { Symbol = "VXUS", Account = "Joint", Loss = 8000, TaxValue = 1200 });
        r.Allocation = new AllocationOut { Us = 70, Intl = 15, Glide = [new GlidePoint { Age = 64, StockPct = 50 }], Note = "drift" };
        return r;
    }

    [Fact]
    public void Cards_SeasonalWindows()
    {
        var p = RetirementFixtures.Couple();
        var dec = RetirementCards.Due(CardPlan(), p, new DateOnly(2026, 12, 6)).Select(c => c.Key).ToList();
        Assert.Contains("roth-2026", dec);
        Assert.Contains("irmaa-2026", dec);   // 214k is within 5% under the 218k tier
        Assert.Contains("rmd-2026", dec);
        Assert.Contains("tlh-2026", dec);
        Assert.Contains("drift-2026-q4", dec);
        Assert.Contains("beneficiaries-2026", dec);
        var june = RetirementCards.Due(CardPlan(), p, new DateOnly(2026, 6, 6)).Select(c => c.Key).ToList();
        Assert.DoesNotContain("roth-2026", june);
        Assert.DoesNotContain("rmd-2026", june);
        Assert.DoesNotContain("tlh-2026", june);
        p.Estate.BeneficiariesReviewed = new DateOnly(2026, 3, 1);
        Assert.DoesNotContain(RetirementCards.Due(CardPlan(), p, new DateOnly(2026, 12, 6)), c => c.Key.StartsWith("beneficiaries"));
        Assert.Empty(RetirementCards.Due(new PlanResult { Ready = false }, p, new DateOnly(2026, 12, 6)));
    }

    [Fact]
    public void Cards_OnceEachAndMonthlyBudget()
    {
        var due = RetirementCards.Due(CardPlan(), RetirementFixtures.Couple(), new DateOnly(2026, 12, 6));
        var sent = new HashSet<string> { "roth-2026" };
        var send = RetirementCards.ToSend(due, sent, 0);
        Assert.DoesNotContain(send, c => c.Key == "roth-2026");
        Assert.True(send.Count <= RetirementCards.MaxPerMonth);
        Assert.Equal(2, RetirementCards.ToSend(due, sent, RetirementCards.MaxPerMonth - 2).Count);
        Assert.Empty(RetirementCards.ToSend(due, sent, RetirementCards.MaxPerMonth));
        // Line items only: no card mentions a wealth total, every one says it's a recommendation.
        Assert.All(due, c => Assert.Contains("ecommendation", c.Body));
    }

    /// <summary>Set RETIREMENT_DUMP to a file path to write the fixture's full plan (for eyeballing the numbers).</summary>
    [Fact]
    public void DumpWhenAsked()
    {
        var path = Environment.GetEnvironmentVariable("RETIREMENT_DUMP");
        if (string.IsNullOrEmpty(path)) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var res = Planner.Run(RetirementFixtures.Couple(), RetirementFixtures.Accounts(), RetirementFixtures.Today);
        File.WriteAllText(path, $"// {sw.Elapsed.TotalSeconds:0.00}s\n" + JsonSerializer.Serialize(res, RetirementProfile.Json));
    }
}

/// <summary>Worked examples for the CFP review fixes (each cites the rule it checks).</summary>
public class RetirementReviewTests
{
    private static readonly FederalYear F26 = Tables.Federal(2026);
    private static readonly ColoradoYear C26 = Tables.Colorado(2026);

    private static ReturnPath Flat(int years, double r = 0, double infl = 0)
    {
        var p = new ReturnPath(years);
        for (var t = 0; t < years; t++) { for (var k = 0; k < 4; k++) p.R[t * 4 + k] = r; p.Inflation[t] = infl; }
        return p;
    }

    /// <summary>Single, 67 in 2026: $40,000 Social Security and a $20,000 IRA distribution.</summary>
    private static TaxInput Retiree67() => new()
    {
        Year = 2026, Joint = false, Ordinary = 20000, SocialSecurity = 40000,
        P1 = new TaxPerson { Age = 67, PensionIncome = 20000, SocialSecurity = 40000 },
    };

    // ---- (1) Conversions and 0% gains on the full calculation ----

    [Fact]
    public void Conversion_SolvedOnFullTax_DoesNotOvershootTheBracket()
    {
        // Pub. 915: provisional 40,000 → taxable SS 9,600; AGI 29,600; deduction 16,100 + 2,050 + 6,000 senior = 24,150;
        // taxable income 5,450. The old shortcut "12% top − taxable income" = 44,950 of conversion.
        var x = Retiree67();
        var r0 = Tax.Compute(x, F26, C26);
        Assert.Equal(9600, r0.TaxableSs, 2);
        Assert.Equal(5450, r0.TaxableIncome, 2);
        var top = Tax.BracketTop(F26.OrdinarySingle, 0.12);
        var naive = top - r0.OrdinaryTaxable;
        Assert.Equal(44950, naive, 2);
        // That conversion makes 85% of Social Security taxable and phases out part of the senior deduction: way past 12%.
        var over = Tax.Compute(Projection.WithConversion(x, naive, 1, true, false), F26, C26);
        Assert.True(over.OrdinaryTaxable > top + 20000, $"{over.OrdinaryTaxable}");
        // Solved on the full calculation: lands on the bracket top, never over it.
        var c = Tax.MaxWithin(v => Tax.Compute(Projection.WithConversion(x, v, 1, true, false), F26, C26).OrdinaryTaxable - top, 1_000_000);
        var solved = Tax.Compute(Projection.WithConversion(x, c, 1, true, false), F26, C26);
        Assert.InRange(solved.OrdinaryTaxable, top - 2, top);
        Assert.True(c < naive - 10000, $"{c}");
        // True marginal cost: the torpedo makes each converted dollar cost far more than 12% (federal + Colorado).
        var tax = solved.Total - r0.Total;
        Assert.True(tax / c > 0.20, $"{tax / c:P1}");
    }

    [Fact]
    public void GainHarvestRoom_CountsTheSocialSecurityTorpedo()
    {
        // Same retiree: "0% band top − taxable income" says 44,000 of free gains, but each gain dollar also makes more
        // Social Security taxable (ordinary income), so the federal-tax-free room is much smaller.
        var x = Retiree67();
        var naive = F26.LtcgSingle[0] - Tax.Compute(x, F26, null).TaxableIncome;
        Assert.Equal(44000, naive, 2);
        var room = Advisor.GainHarvestRoom(x, F26, null);
        Assert.True(room < naive - 5000, $"{room}");
        double Cost(double g) { var y = x; y.Qualified += g; y.InvestmentIncome += g; return Tax.Compute(y, F26, null).Federal - Tax.Compute(x, F26, null).Federal; }
        Assert.True(Cost(room) <= 1.01);
        Assert.True(Cost(room + 2000) > 1);
    }

    [Fact]
    public void Projection_ConversionYears_StayWithinTheBracketAfterSocialSecurity()
    {
        var p = RetirementFixtures.Couple();
        p.Strategy.RothConversion = "bracket"; p.Strategy.ConversionBracket = 0.12;
        var h = Household.Compile(p, RetirementFixtures.Accounts(), RetirementFixtures.Today);
        var r = Projection.Run(h, MonteCarlo.Expected(h), record: true);
        var conv = r.Rows!.Where(y => y.Conversion > 100).ToList();
        Assert.NotEmpty(conv);
        foreach (var y in conv)
        {
            var top = Tax.BracketTop(y.Fed!.Ordinary(y.TaxIn.Joint), 0.12);
            Assert.True(Tax.Compute(y.TaxIn, y.Fed, h.Co[y.Year - h.StartYear]).OrdinaryTaxable <= top + 1, $"{y.Year}");
            Assert.True(y.ConversionTax > 0);
        }
    }

    [Fact]
    public void ConversionWindow_RunsPastRmdAge_UnlessLimited()
    {
        var p = RetirementFixtures.Couple();
        p.Strategy.RothConversion = "bracket"; p.Strategy.ConversionBracket = 0.24;
        var h = Household.Compile(p, RetirementFixtures.Accounts(), RetirementFixtures.Today);
        Assert.Equal(2030, h.ConvStartYear);                    // Sam stops working at 60 in 2030
        // Through life expectancy by default (both spouses' IRAs, after RMDs too); the strategy comparison decides.
        Assert.Equal(h.StartYear + h.Years - 1, h.ConvEndYear);
        p.Strategy.ConversionEnd = "rmd";
        var h2 = Household.Compile(p, RetirementFixtures.Accounts(), RetirementFixtures.Today);
        Assert.Equal(1968 + 75 - 1, h2.ConvEndYear);           // the year before the first RMD (Dave, 75 in 2043)
        var rmdOnly = Projection.Run(h2, MonteCarlo.Expected(h2), record: true);
        Assert.DoesNotContain(rmdOnly.Rows!, y => y.Year > h2.ConvEndYear && y.Conversion > 0);
        // The strategy comparison has "until RMDs" variants beside the through-life ones and picks between them.
        var q = RetirementFixtures.Couple();
        var plan = Planner.Run(q, RetirementFixtures.Accounts(), RetirementFixtures.Today, new PlanOptions { Paths = 500, ComparePaths = 200, Quick = true });
        Assert.Contains(plan.Roth.Strategies, s => s.Id == "bracket22rmd");
    }

    // ---- (2)(3)(7)(16) Social Security ----

    [Fact]
    public void Spousal_NoWorkRecord_GetsHalfTheWorkersPia()
    {
        var p = RetirementFixtures.Couple();
        p.Spouse!.Wages = 0; p.Spouse.SsPia = 0;          // Sam has no work record
        var h = Household.Compile(p, RetirementFixtures.Accounts(), RetirementFixtures.Today);
        Assert.Equal(0, h.Pia[1]);
        var r = Projection.Run(h, MonteCarlo.Expected(h), record: true);
        // Dave files at 67 (May 2035); Sam files at 67 (Sept 2037, her FRA): a full year of 50% × 3,600 in 2038.
        var y = r.Rows!.Single(x => x.Year == 2038);
        Assert.Equal(1800 * 12, y.SsSpouse / y.Index, 0);
        Assert.Equal(0, r.Rows!.Single(x => x.Year == 2036).SsSpouse);
    }

    [Fact]
    public void Spousal_ReducedForTheLaterOfTheTwoFilings()
    {
        // POMS RS 00615.202: the spousal reduction runs from when the spousal benefit starts. Own PIA $800 at 62 (70%);
        // the worker files when she's 65, so the $700 excess is reduced 24 months × 25/36% = 16.67%, not 35%.
        var own = 800 * 0.70;
        Assert.Equal(own + 700 * (1 - 24 * 25.0 / 36 / 100), SocialSecurity.Benefit(800, 1962, 62 * 12, 3000, 1, 65 * 12), 2);
        Assert.Equal(own + 700 * 0.65, SocialSecurity.Benefit(800, 1962, 62 * 12, 3000, 1), 2);
        // No work record: the spousal benefit alone.
        Assert.Equal(1500, SocialSecurity.Benefit(0, 1962, 67 * 12, 3000, 1), 2);
    }

    [Fact]
    public void Survivor_AgeReductionFirst_ThenWidowsLimit_PomsRs00615320()
    {
        // Deceased PIA $3,000 claimed at 62 ($2,100). Survivor (born 1962, survivor FRA 67) takes it at 60:
        // 100% PIA × 71.5% = $2,145, below the limit max($2,100, 82.5% × 3,000 = $2,475), so $2,145 (not 2,475 × 71.5%).
        Assert.Equal(2145, SocialSecurity.Survivor(3000, 1960, true, 62 * 12, 75 * 12, 1962, 60 * 12), 2);
        // At 64: 3,000 × (1 − 0.285 × 36/84) = 2,633.57 → capped by the limit at 2,475.
        Assert.Equal(2475, SocialSecurity.Survivor(3000, 1960, true, 62 * 12, 75 * 12, 1962, 64 * 12), 2);
        // At survivor FRA: the limit, 2,475.
        Assert.Equal(2475, SocialSecurity.Survivor(3000, 1960, true, 62 * 12, 75 * 12, 1962, 67 * 12), 2);
        // Deceased claimed at 70 ($3,720 with delayed credits): survivor at 60 gets 71.5% of that, no limit.
        Assert.Equal(3720 * 0.715, SocialSecurity.Survivor(3000, 1960, true, 70 * 12, 80 * 12, 1962, 60 * 12), 2);
    }

    [Fact]
    public void EarningsTest_2026Limits()
    {
        var f = F26;
        Assert.Equal(new[] { 24480.0, 65160 }, f.EarningsTest);
        // Before the FRA year: $1 per $2 over $24,480. $50,000 of wages → $12,760 withheld from $24,000 of benefits.
        Assert.Equal(12760, SocialSecurity.EarningsTestWithholding(50000, 2000, 12, 12, false, 24480, 65160), 2);
        // FRA in July: only January-June earnings count, $1 per $3 over $65,160. $150,000 a year → (75,000 − 65,160)/3.
        Assert.Equal(3280, SocialSecurity.EarningsTestWithholding(150000, 2000, 12, 6, true, 24480, 65160), 2);
        Assert.Equal(0, SocialSecurity.EarningsTestWithholding(120000, 2000, 12, 6, true, 24480, 65160), 2);
        // Grace year (20 CFR 404.435): claimed July, stopped working end of June: no service months, nothing withheld.
        Assert.Equal(0, SocialSecurity.EarningsTestWithholding(80000, 2000, 6, 12, false, 24480, 65160, graceServiceMonths: 0), 2);
        // Withholding can't exceed the benefits paid before FRA.
        Assert.Equal(6000, SocialSecurity.EarningsTestWithholding(500000, 1000, 6, 12, false, 24480, 65160), 2);
    }

    [Fact]
    public void EarningsTest_InProjection_WithholdsThenRecomputesAtFra()
    {
        RetirementProfile P(double wages) => new()
        {
            Filing = "single", Spouse = null, EssentialSpending = 30000, DiscretionarySpending = 0,
            Primary = new PersonProfile { BirthDate = new DateOnly(1963, 1, 1), RetireAge = 66, Wages = wages, SsPia = 2000, SsClaimAge = 63, LifeExpectancy = 80 },
            Healthcare = new HealthcareProfile { Pre65PerPerson = 0, MedicareExtrasPerPerson = 0 },
            Strategy = new StrategyProfile { BucketYears = 0, RothConversion = "none" },
            OutsideAssets = [new OutsideAsset { Name = "Roth", Type = TaxTypes.Roth, Value = 2_000_000 }],
        };
        var hw = Household.Compile(P(80000), [], RetirementFixtures.Today);
        var hn = Household.Compile(P(0), [], RetirementFixtures.Today);
        var rw = Projection.Run(hw, Flat(hw.Years), record: true);
        var rn = Projection.Run(hn, Flat(hn.Years), record: true);
        // 2027 (64, working): (80,000 − 24,480) / 2 = 27,760 to withhold, more than the year's benefits (claimed at 63,
        // 48 months early: 75% × 2,000 × 12 = 18,000), so all of it is withheld.
        var y27 = rw.Rows!.Single(y => y.Year == 2027);
        Assert.Equal(0, y27.SsPrimary, 0);
        Assert.Equal(18000, y27.SsWithheld, 0);
        // After FRA (67 in 2030) the withheld months raise the benefit: higher than claiming at 63 without working.
        var w31 = rw.Rows!.Single(y => y.Year == 2031).SsPrimary;
        var n31 = rn.Rows!.Single(y => y.Year == 2031).SsPrimary;
        Assert.True(w31 > n31 + 2000, $"{w31} vs {n31}");
        // 2026-2028 fully withheld (36 months; retired at 66), so at FRA the benefit is refigured as if claimed at 66:
        // 12 months early, 93.33% of PIA (the reduction factor is adjusted for months withheld, 20 CFR 404.412).
        Assert.Equal(2000 * (1 - 12 * 5.0 / 9 / 100) * 12, w31, 0);
    }

    // ---- (4)(15)(19) Indexing ----

    [Fact]
    public void TaxTables_IndexedByThePathsOwnInflation()
    {
        var h = Household.Compile(RetirementFixtures.Couple(), RetirementFixtures.Accounts(), RetirementFixtures.Today);
        var r = Projection.Run(h, Flat(h.Years, 0.03, 0.06), record: true);
        var y30 = r.Rows!.Single(y => y.Year == 2030).Fed!;
        // 2027 is published; 2028-2030 carry the path's 6% CPI, not the 2.5% mean.
        Assert.Equal(33200 * Math.Pow(1.06, 3), y30.StdMfj, 0);
        Assert.Equal(750000 * Math.Pow(1.06, 3), y30.IrmaaMfj[^1], 0);  // top tier indexed from 2028
        Assert.Equal(250000, y30.NiitMfj);                                // not indexed by law
        Assert.Equal(32000, y30.SsTaxMfj[0]);
        Assert.Equal(6000, y30.SeniorAmount);
        // The base case uses the mean.
        var b = Projection.Run(h, MonteCarlo.Expected(h), record: true).Rows!.Single(y => y.Year == 2030).Fed!;
        Assert.Equal(33200 * Math.Pow(1.025, 3), b.StdMfj, 0);
    }

    [Fact]
    public void GiftExclusion_IndexedInThousands()
    {
        Assert.Equal(19000, F26.GiftExclusion);
        Assert.Equal(20000, Tables.Federal(2027).GiftExclusion);
        Assert.Equal(21000, Tables.Federal(2030, 0.025).GiftExclusion);   // 20,000 × 1.0769 rounded down to $1,000
    }

    // ---- (5) IRMAA lookback ----

    [Fact]
    public void Irmaa_UsesTheProfilesPriorReturns_AndTheirFilingStatus()
    {
        var p = new RetirementProfile
        {
            Filing = "single", Spouse = null, EssentialSpending = 40000, DiscretionarySpending = 0,
            Primary = new PersonProfile { BirthDate = new DateOnly(1956, 3, 1), RetireAge = 65, SsPia = 2500, SsClaimAge = 67, LifeExpectancy = 85 },
            Strategy = new StrategyProfile { BucketYears = 0, RothConversion = "none" },
            OutsideAssets = [new OutsideAsset { Name = "Roth", Type = TaxTypes.Roth, Value = 1_500_000 }],
            PriorMagi = [new MagiYear { Year = 2024, Magi = 150000, Filing = "single" }, new MagiYear { Year = 2025, Magi = 230000, Filing = "married" }],
        };
        var h = Household.Compile(p, [], RetirementFixtures.Today);
        var r = Projection.Run(h, MonteCarlo.Expected(h), record: true);
        // 2026 premiums: 2024 return, single, $150,000 → tier 2 (over 137,000). 2027: 2025 joint return, $230,000 → tier 1
        // on the joint table (over 224,000), though it would be tier 4 on the single one.
        Assert.Equal(2, r.Rows![0].IrmaaTier);
        Assert.Equal(1, r.Rows![1].IrmaaTier);
        // Missing prior returns are flagged with the headline.
        p.PriorMagi.Clear();
        var w = Planner.DataWarnings(p, p, [], Household.Compile(p, [], RetirementFixtures.Today), RetirementFixtures.Today);
        Assert.Contains(w, s => s.Contains("IRMAA"));
    }

    [Fact]
    public void Irmaa_AfterADeath_UsesTheLookbackReturnsStatus()
    {
        var p = RetirementFixtures.Couple();
        var h = Household.Compile(p, RetirementFixtures.Accounts(), RetirementFixtures.Today, new Overrides { DeathAge = [75, null] });
        var r = Projection.Run(h, MonteCarlo.Expected(h), record: true);
        // Dave dies at the end of 2043 (75). 2045 premiums look at 2043 — a joint return — so the joint table applies;
        // 2046 looks at 2044, Sam's single return.
        var y43 = r.Rows!.Single(y => y.Year == 2043); var y44 = r.Rows!.Single(y => y.Year == 2044);
        var y45 = r.Rows!.Single(y => y.Year == 2045); var y46 = r.Rows!.Single(y => y.Year == 2046);
        Assert.True(y43.TaxIn.Joint); Assert.False(y44.TaxIn.Joint);
        Assert.Equal(Tax.IrmaaTier(y45.Fed!, true, y43.Magi), y45.IrmaaTier);
        Assert.Equal(Tax.IrmaaTier(y46.Fed!, false, y44.Magi), y46.IrmaaTier);
    }

    // ---- (6) QBI ----

    [Fact]
    public void Qbi_BelowThreshold_IsTwentyPercentWithinTheTaxableIncomeLimit()
    {
        // Single, $92,935 of QBI (net profit after half SE tax), no other income. Taxable income before QBI 76,835;
        // 20% of QBI = 18,587 but limited to 20% of taxable income = 15,367 (IRC 199A(a)).
        var x = new TaxInput { Year = 2026, Ordinary = 92935, P1 = new TaxPerson { Age = 50, Qbi = 92935 } };
        var r = Tax.Compute(x, F26, C26);
        Assert.Equal(0.2 * (92935 - 16100), r.QbiDeduction, 2);
        Assert.Equal(92935 - 16100 - r.QbiDeduction, r.TaxableIncome, 2);
        // Colorado starts from federal taxable income, so the deduction flows through below the $500k addback line.
        Assert.Equal(r.TaxableIncome * 0.044, r.Colorado, 2);
    }

    [Fact]
    public void Qbi_SstbAndWageLimitPhaseIn_RevProc2025_32()
    {
        // 2026 single threshold $201,750, OBBBA phase-in $75,000 (Rev. Proc. 2025-32 sec. 4.26).
        Assert.Equal(201750, F26.QbiThresholdSingle);
        Assert.Equal(403500, F26.QbiThresholdJoint);
        Assert.Equal(75000, F26.QbiRangeSingle);
        // Halfway through the range (239,250): an SSTB keeps 50% of QBI and wages; 20% of $100k = 20,000 with no wage
        // limit, reduced by half the excess over the (zero) wage limit → 10,000. Non-SSTB: 40,000 − 0.5 × 40,000 = 20,000.
        Assert.Equal(10000, Tax.QbiComponent(200000, 0, true, 239250, 201750, 75000), 2);
        Assert.Equal(20000, Tax.QbiComponent(200000, 0, false, 239250, 201750, 75000), 2);
        // Above the range: an SSTB gets nothing; a non-SSTB is limited to 50% of W-2 wages.
        Assert.Equal(0, Tax.QbiComponent(200000, 50000, true, 300000, 201750, 75000), 2);
        Assert.Equal(25000, Tax.QbiComponent(200000, 50000, false, 300000, 201750, 75000), 2);
        // The $400 minimum for at least $1,000 of active QBI (IRC 199A(i)).
        var small = Tax.Compute(new TaxInput { Year = 2026, Ordinary = 40000, P1 = new TaxPerson { Age = 50, Qbi = 1500 } }, F26, null);
        Assert.Equal(400, small.QbiDeduction, 2);
    }

    [Fact]
    public void Colorado_AddsBackQbiAboveTheAgiLine_Hb25B1001()
    {
        // Single, $600,000 AGI with $100,000 QBI from a non-SSTB paying $200,000 of wages: federal deduction 20,000;
        // AGI over $500,000, so Colorado adds the whole deduction back (C.R.S. 39-22-104(3)(o)).
        var x = new TaxInput { Year = 2026, Ordinary = 600000, P1 = new TaxPerson { Age = 50, Qbi = 100000, W2Wages = 200000 } };
        var r = Tax.Compute(x, F26, C26);
        Assert.Equal(20000, r.QbiDeduction, 2);
        Assert.Equal(r.TaxableIncome + 20000, r.ColoradoTaxable, 2);
    }

    // ---- (14) Charity, OBBBA ----

    [Fact]
    public void Charity_Obbba2026Rules()
    {
        // Non-itemizer MFJ: up to $2,000 of direct cash gifts on top of the standard deduction (IRC 170(p))...
        var x = new TaxInput { Year = 2026, Joint = true, HasP2 = true, Ordinary = 100000, Charitable = 5000, P1 = new() { Age = 50 }, P2 = new() { Age = 50 } };
        Assert.Equal(32200 + 2000, Tax.Compute(x, F26, null).Deduction, 2);
        // ...but not for donor-advised-fund gifts.
        var daf = x; daf.CharityViaDaf = true;
        Assert.Equal(32200, Tax.Compute(daf, F26, null).Deduction, 2);
        // Itemizer: gifts count only above 0.5% of AGI (IRC 170(b)(1)(I)). AGI 200,000: 30,000 other + (10,000 − 1,000).
        var it = new TaxInput { Year = 2026, Joint = true, HasP2 = true, Ordinary = 200000, Itemized = 30000, Charitable = 10000, P1 = new() { Age = 50 }, P2 = new() { Age = 50 } };
        var ri = Tax.Compute(it, F26, null);
        Assert.True(ri.Itemizing);
        Assert.Equal(39000, ri.Deduction, 2);
        // 37% bracket: itemized deductions reduced by 2/37 of the lesser of them or income over the bracket start (§68).
        var hi = new TaxInput { Year = 2026, Ordinary = 1_000_000, Itemized = 50000, P1 = new() { Age = 50 } };
        Assert.Equal(50000 - 2.0 / 37 * 50000, Tax.Compute(hi, F26, null).Deduction, 2);
    }

    // ---- (8)(20) Return models ----

    [Fact]
    public void HistoricalBootstrap_IsBlockedAndNeverWraps()
    {
        var h = Household.Compile(RetirementFixtures.Couple(), [], RetirementFixtures.Today);
        var hist = Tables.History;
        var byStocks = hist.ToDictionary(x => x.Stocks, x => x.Year);
        int runs = 0, years = 0, from2025 = 0, wrap = 0;
        for (var i = 0; i < 400; i++)
        {
            var rng = new Rng((ulong)i + 1);
            var path = new ReturnPath(40);
            MonteCarlo.Historical(h, ref rng, path);
            var prev = -1;
            for (var t = 0; t < 40; t++)
            {
                var y = byStocks[path.R[t * 4]];
                Assert.Equal(hist.Single(x => x.Year == y).Cpi, path.Inflation[t], 9);   // a year's series stay together
                if (prev != y - 1) runs++;
                if (prev == 2025) { from2025++; if (y == 1928) wrap++; }
                prev = y; years++;
            }
        }
        var meanBlock = years / (double)runs;
        Assert.InRange(meanBlock, 4.5, 8);
        // After 2025 a new block starts at a random year: 1928 only by chance (~1%), never as a "continuation".
        Assert.True(from2025 == 0 || wrap / (double)from2025 < 0.1, $"{wrap}/{from2025}");
    }

    [Fact]
    public void RollingPeriods_AreEveryActualStartYear()
    {
        var h = Household.Compile(RetirementFixtures.Couple(), RetirementFixtures.Accounts(), RetirementFixtures.Today);
        var runs = MonteCarlo.Rolling(h);
        Assert.Equal(1928, runs[0].Start);
        Assert.Equal(2025 - 30 + 1, runs[^1].Start);
        Assert.Equal(69, runs.Count);
        // 1966 retirement sees 1966's actual sequence, not a wrapped one.
        var p = MonteCarlo.HistoricalFromRetirement(h, 2000);
        var fromT = h.PrimaryRetireYear - h.StartYear;
        Assert.Equal(hist(2000).Stocks, p.R[fromT * 4], 9);
        Assert.Equal(MonteCarlo.Expected(h).R[(fromT + 26) * 4], p.R[(fromT + 26) * 4], 9);   // 2026+: base case, no wrap
        static HistoryYear hist(int y) => Tables.History.Single(x => x.Year == y);
    }

    [Fact]
    public void FatTailShocks_AreCapped()
    {
        var h = Household.Compile(RetirementFixtures.Couple(), [], RetirementFixtures.Today);
        h.FatTails = true;
        var chol = MonteCarlo.Cholesky(h.Corr);
        var rng = new Rng(11);
        var path = new ReturnPath(1);
        var sl = Math.Sqrt(Math.Log(1 + h.Vol[0] * h.Vol[0] / ((1 + h.Mean[0]) * (1 + h.Mean[0]))));
        var mu = Math.Log(1 + h.Mean[0]) - sl * sl / 2;
        double max = double.MinValue, min = double.MaxValue;
        for (var i = 0; i < 200000; i++) { MonteCarlo.Parametric(h, ref rng, path, chol); max = Math.Max(max, path.R[0]); min = Math.Min(min, path.R[0]); }
        Assert.True(max <= Math.Exp(mu + MonteCarlo.MaxShock * sl) - 1 + 1e-9);
        Assert.True(min >= Math.Exp(mu - MonteCarlo.MaxShock * sl) - 1 - 1e-9);
    }

    // ---- (10)(11) Data quality and this year ----

    [Fact]
    public void DataWarnings_FlagSilentDefaults()
    {
        var p = RetirementFixtures.Couple();
        p.Primary.BirthDate = null; p.Spouse!.SsPia = 0;
        var acc = RetirementFixtures.Accounts().Select(a => a with { CostBasis = null }).ToList();
        var h = Household.Compile(p, acc, RetirementFixtures.Today);
        var w = Planner.DataWarnings(p, p, acc, h, RetirementFixtures.Today);
        Assert.Contains(w, s => s.Contains("birth date is missing") && s.Contains("55"));
        Assert.Contains(w, s => s.Contains("Social Security benefit is a rough estimate"));
        Assert.Contains(w, s => s.Contains("No cost basis") && s.Contains("Joint brokerage"));
    }

    [Fact]
    public void ThisYear_UsesTheWholeYearsIncome_WhileFlowsAreProrated()
    {
        var res = Planner.Run(RetirementFixtures.Couple(), RetirementFixtures.Accounts(), RetirementFixtures.Today, new PlanOptions { Paths = 500, ComparePaths = 200, Quick = true });
        Assert.Equal(2026, res.ThisYear.Year);
        Assert.Equal(26, res.ThisYear.DaysLeft);
        // Dave's $180k business and Sam's $60k wages: the year's taxable income is the full year's, not 26 days' worth.
        Assert.True(res.ThisYear.TaxableIncome > 150000, $"{res.ThisYear.TaxableIncome}");
        Assert.True(res.Years[0].Business < 20000);           // the cash flow is the stub
        Assert.InRange(res.ThisYear.MarginalRate, 0.2, 0.6);
        Assert.NotEmpty(res.ThisYear.Notes);
    }

    // ---- (12)(13) HSA ----

    [Fact]
    public void Hsa_ContributionsStopWithMedicare()
    {
        var p = RetirementFixtures.Couple();
        var h = Household.Compile(p, [], RetirementFixtures.Today);
        Assert.Equal(65, h.HsaStopAge[0]);
        // Working to 70 on an employer plan, claiming at 67: Part A starts with Social Security at 67, so HSA
        // contributions stop at 66.5; premiums wait until work ends.
        p.Primary.EmployerCoverage = true; p.Primary.RetireAge = 70; p.Primary.SsClaimAge = 67;
        h = Household.Compile(p, [], RetirementFixtures.Today);
        Assert.Equal(66.5, h.HsaStopAge[0]);
        Assert.Equal(70, h.MedicareStartAge[0]);
    }

    [Fact]
    public void Hsa_PaysOnlyQualifiedCosts()
    {
        var p = new RetirementProfile
        {
            Filing = "single", Spouse = null, EssentialSpending = 20000, DiscretionarySpending = 0,
            Primary = new PersonProfile { BirthDate = new DateOnly(1966, 1, 1), RetireAge = 55, LifeExpectancy = 70, NoSocialSecurity = true },
            Healthcare = new HealthcareProfile { Pre65PerPerson = 12000, MedicareExtrasPerPerson = 0, Inflation = 0 },
            Assumptions = new AssumptionsProfile { Inflation = 0 },
            Strategy = new StrategyProfile { BucketYears = 0, RothConversion = "none" },
            OutsideAssets = [new OutsideAsset { Name = "Roth", Type = TaxTypes.Roth, Value = 1_000_000 }, new OutsideAsset { Name = "HSA", Type = TaxTypes.Hsa, Value = 100_000 }],
        };
        var h = Household.Compile(p, [], RetirementFixtures.Today);
        var r = Projection.Run(h, Flat(h.Years), record: true);
        // 60 in 2027, individual coverage: only the 30% out-of-pocket part ($3,600) is a qualified expense; the premium
        // ($8,400) can't come from the HSA tax-free (IRC 223(d)(2)(C)).
        Assert.Equal(3600, r.Rows!.Single(y => y.Year == 2027).WdHsa, 0);
        // Retiring at 61 (January 2027) with 18 months of COBRA: the premium qualifies too in 2027, and for half of 2028.
        p.Primary.RetireAge = 61; p.Healthcare.CobraMonths = 18;
        var h2 = Household.Compile(p, [], RetirementFixtures.Today);
        var r2 = Projection.Run(h2, Flat(h2.Years), record: true);
        Assert.Equal(12000, r2.Rows!.Single(y => y.Year == 2027).WdHsa, 0);
        Assert.Equal(3600 + 8400 * 0.5, r2.Rows!.Single(y => y.Year == 2028).WdHsa, 0);
    }

    // ---- (18) Step-up ----

    [Fact]
    public void FirstDeath_StepsUpHalfTheJointBasis()
    {
        var p = new RetirementProfile
        {
            Filing = "married", EssentialSpending = 60000, DiscretionarySpending = 0,
            Primary = new PersonProfile { BirthDate = new DateOnly(1950, 1, 1), RetireAge = 60, NoSocialSecurity = true, LifeExpectancy = 95 },
            Spouse = new PersonProfile { BirthDate = new DateOnly(1950, 1, 1), RetireAge = 60, NoSocialSecurity = true, LifeExpectancy = 95 },
            Healthcare = new HealthcareProfile { Pre65PerPerson = 0, MedicareExtrasPerPerson = 0 },
            Strategy = new StrategyProfile { BucketYears = 0, RothConversion = "none" },
            OutsideAssets = [new OutsideAsset { Name = "Joint", Type = TaxTypes.Taxable, Owner = AccountOwners.Joint, Value = 3_000_000, CostBasis = 0, StockPct = 100, BondPct = 0, CashPct = 0 }],
        };
        var h = Household.Compile(p, [], RetirementFixtures.Today, new Overrides { DeathAge = [80, null] });
        var r = Projection.Run(h, Flat(h.Years), record: true);
        double GainShare(int year) { var y = r.Rows!.Single(x => x.Year == year); return y.GainsRealized / y.WdTaxable; }
        // Zero starting basis (only reinvested dividends add any): almost every dollar sold is gain.
        var before = GainShare(2029);
        Assert.True(before > 0.9, $"{before}");
        // At Primary's death at the end of 2030 half the gain is stepped up (IRC 1014, 2040(b)): about half as much gain.
        var after = GainShare(2031);
        Assert.InRange(after, before * 0.45, before * 0.6);
    }

    // ---- (21) Robustness ----

    [Fact]
    public void PartialOrBadProfileJson_NormalizesAndPlans()
    {
        var json = """{"primary":null,"spouse":{"birthDate":"1970-09-02"},"goals":null,"income":[null],"essentialSpending":"NaN","healthcare":null,"priorMagi":[{"year":2025,"magi":-5}]}""";
        var p = System.Text.Json.JsonSerializer.Deserialize<RetirementProfile>(json, RetirementProfile.Json)!;
        var problems = p.Normalize();
        Assert.NotNull(p.Primary);
        Assert.Empty(p.Income);
        Assert.Equal(0, p.EssentialSpending);
        Assert.Empty(p.PriorMagi);
        Assert.Contains(problems, x => x.Contains("birth date"));
        var res = Planner.Run(p, [], RetirementFixtures.Today, new PlanOptions { Paths = 500, ComparePaths = 200, Quick = true });
        Assert.False(res.Ready);
        Assert.NotEmpty(res.Headline.Warnings);
    }
}
