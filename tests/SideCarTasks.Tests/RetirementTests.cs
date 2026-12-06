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
        Assert.Equal(750000, f30.IrmaaMfj[^1]);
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
        Assert.Equal(100000 * 0.0765, Tax.Payroll(f, 100000, true), 2);
        Assert.Equal(184500 * 0.062 + 300000 * 0.0145 + 50000 * 0.009, Tax.Payroll(f, 300000, true), 2);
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
        Assert.Equal(1_000_000 - 11 * 50000, r.EndLiquidReal, 0);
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
        Assert.Equal(6, res.Roth.Strategies.Count);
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
