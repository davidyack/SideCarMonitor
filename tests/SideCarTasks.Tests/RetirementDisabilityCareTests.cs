using SideCarTasks.Retirement;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>The disability (SSDI) and home-care what-ifs: SSDI at 100% of the PIA after the 5-month wait, pay and savings
/// stop, Medicare 24 months later, the same benefit at full retirement age; home care = hours × 52 × rate, grown with
/// healthcare inflation, less the policy, ending at death; the "Care at home" stress card.</summary>
public class RetirementDisabilityCareTests
{
    private static readonly DateOnly Today = RetirementFixtures.Today; // Dec 6, 2026

    private static ReturnPath Flat(int years, double inflation = 0)
    {
        var p = new ReturnPath(years);
        for (var t = 0; t < years; t++) { for (var k = 0; k < 4; k++) p.R[t * 4 + k] = 0; p.Inflation[t] = inflation; }
        return p;
    }

    /// <summary>Single, 50 (born Jan 1976), $100k pay with a $20k 401(k) deferral until 65, PIA $2,500 claimed at 62, Roth
    /// savings. Healthcare inflation equals CPI so a flat path keeps costs flat.</summary>
    private static RetirementProfile Worker(double claimAge = 62)
    {
        var p = new RetirementProfile
        {
            Filing = "single", Spouse = null, EssentialSpending = 40000, DiscretionarySpending = 0, DiscretionaryDeclineAfter75 = 0,
            Primary = new PersonProfile { Name = "Alex", BirthDate = new DateOnly(1976, 1, 1), RetireAge = 65, LifeExpectancy = 90, Wages = 100000, Deferral401k = 20000, SsPia = 2500, SsClaimAge = claimAge },
            Healthcare = new HealthcareProfile { Pre65PerPerson = 12000, MedicareExtrasPerPerson = 4500, Inflation = 0.025 },
            Assumptions = new AssumptionsProfile { Inflation = 0.025 },
            Strategy = new StrategyProfile { BucketYears = 0, RothConversion = "none" },
        };
        p.OutsideAssets.Add(new OutsideAsset { Id = "oa_roth", Name = "Roth", Type = TaxTypes.Roth, Value = 1_500_000 });
        p.Normalize();
        return p;
    }

    private static (List<YearRow> Rows, Household H, Overrides Ov) Run(RetirementProfile p, ScenarioChanges? c = null, double inflation = 0)
    {
        var ov = new Overrides();
        var x = c is null ? p : c.Apply(p, ov, Today.Year);
        var h = Household.Compile(x, [], Today, ov);
        return (Projection.Run(h, Flat(h.Years, inflation), record: true).Rows!, h, ov);
    }

    private static YearRow At(List<YearRow> rows, int year) => rows.First(r => r.Year == year);

    [Fact]
    public void Ssdi_FullPiaAfterFiveMonths_NoEarlyReduction()
    {
        var (b, _, _) = Run(Worker());
        var (d, h, _) = Run(Worker(), new ScenarioChanges { DisabledAge = 55 });
        Assert.True(h.Disabled(0));
        // Onset Jan 2031 (55): SSDI from June, 7 months of the full $2,500 PIA.
        Assert.Equal(2500 * 7, At(d, 2031).SsPrimary, 6);
        Assert.Equal(0, At(d, 2030).SsPrimary, 6);
        Assert.Equal(2500 * 12, At(d, 2032).SsPrimary, 6);
        // The plan's claim at 62 (60 months early) pays 70% of the PIA (seen at 65, after the earnings test years);
        // SSDI pays 100% throughout.
        Assert.Equal(2500 * 12 * 0.70, At(b, 2041).SsPrimary, 6);
        Assert.Equal(2500 * 12, At(d, 2039).SsPrimary, 6);
        Assert.Equal(2500 * 12, At(d, 2041).SsPrimary, 6);
    }

    [Fact]
    public void Ssdi_ConvertsAtFullRetirementAge_AtTheSameAmount()
    {
        // Even with a planned claim at 70, the disabled worker gets no delayed credits: the same amount after FRA (67, 2043).
        var (d, _, _) = Run(Worker(claimAge: 70), new ScenarioChanges { DisabledAge = 55 });
        Assert.Equal(2500 * 12, At(d, 2042).SsPrimary, 6);
        Assert.Equal(2500 * 12, At(d, 2043).SsPrimary, 6);
        Assert.Equal(2500 * 12, At(d, 2050).SsPrimary, 6);
        var (b, _, _) = Run(Worker(claimAge: 70));
        Assert.Equal(2500 * 12 * 1.24, At(b, 2050).SsPrimary, 6);
    }

    [Fact]
    public void Disability_StopsPayAndContributions()
    {
        var (b, _, _) = Run(Worker());
        var (d, _, _) = Run(Worker(), new ScenarioChanges { DisabledAge = 55 });
        Assert.Equal(100000, At(d, 2030).Wages, 6);
        Assert.Equal(0, At(d, 2031).Wages, 6);
        Assert.Equal(100000, At(b, 2031).Wages, 6);
        Assert.True(At(b, 2031).Contributions >= 20000);
        Assert.Equal(0, At(d, 2031).Contributions, 6);
        // No earnings test on SSDI: nothing withheld in the onset year.
        Assert.All(d, r => Assert.Equal(0, r.SsWithheld, 6));
    }

    [Fact]
    public void Medicare_StartsTwentyFourMonthsAfterSsdi_ReplacingPre65Cover()
    {
        var (b, _, _) = Run(Worker());
        var (d, h, _) = Run(Worker(), new ScenarioChanges { DisabledAge = 55 });
        Assert.Equal(55 + 29 / 12.0, h.MedicareStartAge[0], 6);       // June 2031 + 24 months = June 2033
        Assert.Equal(0, At(b, 2032).Healthcare, 6);                    // still working (employer cover)
        Assert.Equal(12000, At(d, 2032).Healthcare, 6);                // pre-Medicare cover after onset
        var medicare = At(d, 2034).Healthcare;                         // a whole Medicare year: Part B + extras
        Assert.InRange(medicare, 4500 + 1000, 12000 - 1);
        // 2033: 5 months of pre-Medicare cover, then 7 months of Medicare.
        Assert.Equal(12000 * 5 / 12.0 + medicare * 7 / 12.0, At(d, 2033).Healthcare, 0);
    }

    [Fact]
    public void Disability_AfterRetirement_IsANoOpWithANote()
    {
        var (b, _, _) = Run(Worker());
        var (d, h, ov) = Run(Worker(), new ScenarioChanges { DisabledAge = 66 });
        Assert.False(h.Disabled(0));
        Assert.Contains(ov.Notes, n => n.Contains("changes nothing"));
        Assert.Equal(b.Sum(r => r.SsPrimary), d.Sum(r => r.SsPrimary), 6);
        Assert.Equal(b.Sum(r => r.Wages), d.Sum(r => r.Wages), 6);
    }

    [Fact]
    public void Disability_SpouseGetsSpousalFrom62OnTheDisabledRecord()
    {
        var p = Worker();
        p.Filing = "married";
        p.Spouse = new PersonProfile { Name = "Sam", BirthDate = new DateOnly(1974, 1, 1), RetireAge = 50, LifeExpectancy = 90, SsClaimAge = 62 };
        p.Normalize();
        var (b, _, _) = Run(p);
        var (d, _, _) = Run(p, new ScenarioChanges { DisabledAge = 55 });
        // Sam (no record) files at 62 in 2036: half of the $2,500 PIA reduced for 60 months early (65%) once the worker has
        // filed: SSDI from 2031 here, the worker's own claim at 62 (2038) in the plan.
        Assert.Equal(1250 * 0.65 * 12, At(d, 2036).SsSpouse, 6);
        Assert.Equal(0, At(b, 2036).SsSpouse, 6);
    }

    [Fact]
    public void DisabilityPia_FromEarnings_UsesFewerComputationYears()
    {
        Assert.Equal(28, SsInputs.DisabilityComputationYears(1976, 2031));   // 33 elapsed years, 5 dropout
        Assert.Equal(2, SsInputs.DisabilityComputationYears(2000, 2024));
        var x = new PersonProfile { BirthDate = new DateOnly(1976, 1, 1), Wages = 60000, RetireAge = 55 };
        x.SsStatement = new SsStatement { Earnings = Enumerable.Range(2000, 26).Select(y => new EarningsYear { Year = y, Amount = 60000 }).ToList() };
        var retirement = SsInputs.Resolve(x, Today).Pia;                       // 35 years, work stopping at 55
        var disability = SsInputs.DisabilityPia(x, Today, 55).Pia;            // the best 28 years
        Assert.True(disability > retirement, $"{disability} vs {retirement}");
    }

    [Fact]
    public void DisabilityInsurance_IsTaxableIncomeUntil65()
    {
        var (d, _, _) = Run(Worker(), new ScenarioChanges { DisabledAge = 55, DisabilityInsuranceMonthly = 3000 });
        // $3,000 a month in today's dollars, grown at the assumed 2.5% to onset (5 years), then level.
        var annual = Math.Round(36000 * Math.Pow(1.025, 5));
        Assert.Equal(annual, At(d, 2031).Pensions, 6);
        Assert.Equal(annual, At(d, 2040).Pensions, 6);                         // age 64
        Assert.Equal(0, At(d, 2041).Pensions, 6);                              // 65
    }

    [Fact]
    public void WhatIf_Disability_ReportsSsdiMedicareAndPayLost()
    {
        var p = Worker();
        var res = Planner.WhatIf(p, [], Today, new ScenarioChanges { DisabledAge = 55 }, paths: 200);
        Assert.NotNull(res.Disability);
        var who = Assert.Single(res.Disability!.People);
        Assert.Equal(2031, who.OnsetYear);
        Assert.Equal(2031, who.SsdiStartYear);
        Assert.Equal(2500, who.SsdiMonthly);
        Assert.Equal(2033, who.MedicareStartYear);
        Assert.True(res.Disability.PayLost > 900_000);                         // 10 years of pay in today's dollars
        Assert.True(res.Disability.IncomeGap > 0);
        Assert.True(res.SuccessDelta <= 0);
    }

    // ---- Home care ----

    /// <summary>Single, 80 (born Jan 1946), retired, no Social Security, Roth only; healthcare inflation = CPI.</summary>
    private static RetirementProfile Retiree(int lifeExpectancy = 95, double policyDaily = 0)
    {
        var p = new RetirementProfile
        {
            Filing = "single", Spouse = null, EssentialSpending = 40000, DiscretionarySpending = 0, DiscretionaryDeclineAfter75 = 0,
            Primary = new PersonProfile { BirthDate = new DateOnly(1946, 1, 1), RetireAge = 60, LifeExpectancy = lifeExpectancy, NoSocialSecurity = true },
            Healthcare = new HealthcareProfile { Pre65PerPerson = 0, MedicareExtrasPerPerson = 0, Inflation = 0.025, LtcPolicyDaily = policyDaily },
            Assumptions = new AssumptionsProfile { Inflation = 0.025 },
            Strategy = new StrategyProfile { BucketYears = 0, RothConversion = "none" },
        };
        p.OutsideAssets.Add(new OutsideAsset { Id = "oa_roth", Name = "Roth", Type = TaxTypes.Roth, Value = 2_000_000 });
        p.Normalize();
        return p;
    }

    private static ScenarioChanges Care(double hourly = 40, double? mods = null, double? policy = null) =>
        new() { HomeCare = new HomeCareChange { Person = 0, StartAge = 82, Years = 4, HoursPerWeek = 44, HourlyCost = hourly, HomeMods = mods, PolicyDaily = policy } };

    [Fact]
    public void HomeCare_CostIsHoursTimes52TimesRate()
    {
        var (rows, _, _) = Run(Retiree(), Care());
        var annual = 44 * 52 * 40.0;                                           // $91,520
        foreach (var y in new[] { 2028, 2029, 2030, 2031 })
        {
            Assert.Equal(annual, At(rows, y).CareCost, 6);
            Assert.Equal(annual, At(rows, y).Ltc, 6);
        }
        Assert.Equal(0, At(rows, 2027).CareCost, 6);
        Assert.Equal(0, At(rows, 2032).CareCost, 6);
    }

    [Fact]
    public void HomeCare_GrowsWithHealthcareInflation()
    {
        var (rows, _, _) = Run(Retiree(), Care(), inflation: 0.03);
        var r = At(rows, 2030);
        Assert.True(r.Index > 1.05);
        Assert.Equal(44 * 52 * 40.0 * r.Index, r.CareCost, 4);                 // healthcare inflation = CPI here
    }

    [Fact]
    public void HomeCare_PolicyPaysItsDailyBenefit()
    {
        var (rows, _, _) = Run(Retiree(policyDaily: 150), Care());
        var r = At(rows, 2029);
        Assert.Equal(150 * 365, r.CarePolicy, 6);
        Assert.Equal(44 * 52 * 40.0 - 150 * 365, r.Ltc, 6);
        // The what-if's policy override replaces the profile's.
        var (rows2, _, _) = Run(Retiree(policyDaily: 150), Care(policy: 200));
        Assert.Equal(200 * 365, At(rows2, 2029).CarePolicy, 6);
        // A benefit above the cost pays only the cost.
        var (rows3, _, _) = Run(Retiree(policyDaily: 150), Care(policy: 400));
        Assert.Equal(44 * 52 * 40.0, At(rows3, 2029).CarePolicy, 6);
        Assert.Equal(0, At(rows3, 2029).Ltc, 6);
    }

    [Fact]
    public void HomeCare_StopsAtDeath_AndModsArePaidOnce()
    {
        var (rows, _, _) = Run(Retiree(lifeExpectancy: 83), Care(mods: 25000));
        Assert.Equal(2, rows.Count(r => r.CareCost > 0));                      // ages 82 and 83, then the plan ends
        var (none, _, _) = Run(Retiree(lifeExpectancy: 83));
        Assert.Equal(25000, At(rows, 2028).Goals - At(none, 2028).Goals, 6);
        Assert.Equal(0, At(rows, 2029).Goals - At(none, 2029).Goals, 6);
    }

    [Fact]
    public void HomeCare_DefaultRate_IsCareScoutColorado()
    {
        var l = Tables.ColoradoLtc;
        Assert.Equal(l.InHome / (44 * 52) * Math.Pow(1.03, 2026 - l.Year), HomeCareChange.DefaultHourly(2026), 6);
        Assert.InRange(HomeCareChange.DefaultHourly(2026), 35, 55);
        var c = new HomeCareChange { StartAge = 82, Years = 4 };
        Assert.Equal(44 * 52 * HomeCareChange.DefaultHourly(2026), c.Annual(2026), 6);
    }

    [Fact]
    public void WhatIf_HomeCare_LowersSuccess_AndReportsCosts()
    {
        var p = RetirementFixtures.Couple();
        var res = Planner.WhatIf(p, RetirementFixtures.Accounts(), Today,
            new ScenarioChanges { HomeCare = new HomeCareChange { Person = 2, StartAge = 82, Years = 4 } }, paths: 300);
        Assert.True(res.SuccessDelta <= 0);
        Assert.NotNull(res.HomeCare);
        Assert.Equal(8, res.HomeCare!.CareYears);                              // four years each
        Assert.True(res.HomeCare.TotalCost > 8 * res.HomeCare.AnnualCost * 0.95);   // grows faster than CPI
        Assert.InRange(res.HomeCare.OutOfPocket + res.HomeCare.PolicyPaid - res.HomeCare.TotalCost, -200, 200);
        Assert.True(res.HomeCare.WorstYear > 0);
        Assert.True(res.HomeCare.DefaultRate);
    }

    [Fact]
    public void FromJson_ReadsBothWhatIfs()
    {
        var j = System.Text.Json.Nodes.JsonNode.Parse("""{"spouseDisabledAge":"58","disabilityInsuranceMonthly":2500,"homeCare":{"person":"both","startAge":82,"years":5,"hourlyCost":"45"}}""")!.AsObject();
        var c = ScenarioChanges.FromJson(j);
        Assert.Equal(58, c.SpouseDisabledAge);
        Assert.Equal(2500, c.DisabilityInsuranceMonthly);
        Assert.Equal(2, c.HomeCare!.Person);
        Assert.Equal(5, c.HomeCare.Years);
        Assert.Equal(45, c.HomeCare.HourlyCost);
        Assert.Null(c.HomeCare.HoursPerWeek);
        Assert.Contains("spouse disabled at 58", c.Describe());
        Assert.Contains("home care for each of you from 82 for 5 years", c.Describe());
    }

    [Fact]
    public void Stress_HasCareAtHomeCard()
    {
        var res = Planner.Run(RetirementFixtures.Couple(), RetirementFixtures.Accounts(), Today, new PlanOptions { Paths = 300, ComparePaths = 150, Quick = true });
        var card = Assert.Single(res.Stress, s => s.Id == "homecare");
        Assert.Contains("Care at home", card.Name);
        var ltc = res.Stress.Single(s => s.Id == "ltc");
        Assert.True(card.Success <= res.Headline.Success + 0.02);
        Assert.NotNull(ltc);
    }
}
