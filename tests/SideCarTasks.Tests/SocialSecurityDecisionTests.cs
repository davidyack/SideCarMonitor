using System.Text.Json;
using SideCarTasks.Retirement;

namespace SideCarTasks.Tests;

/// <summary>The Social Security claiming decision: SSA reduction / delayed-credit tables, PIA from statement amounts and
/// from an earnings record (AIME, bend points), break-even math, survivor outcomes, life-table weighting, determinism.</summary>
public class SocialSecurityDecisionTests
{
    // SSA "Benefit reduction for early retirement" / "Delayed retirement credits": born 1960+ (FRA 67) → 70% at 62,
    // 75% at 63, 80% at 64, 86.7% at 65, 93.3% at 66, 100% at 67, 108% at 68, 116% at 69, 124% at 70.
    [Theory]
    [InlineData(62, 0.70)]
    [InlineData(63, 0.75)]
    [InlineData(64, 0.80)]
    [InlineData(65, 0.866667)]
    [InlineData(66, 0.933333)]
    [InlineData(67, 1.00)]
    [InlineData(68, 1.08)]
    [InlineData(69, 1.16)]
    [InlineData(70, 1.24)]
    public void BenefitByAge_Born1960_MatchesSsaTable(int age, double factor) =>
        Assert.Equal(factor, SocialSecurity.OwnFactor(1962, age * 12), 5);

    [Fact]
    public void Born1955_FraSixtySixAndTwoMonths_SsaPercentages()
    {
        // SSA: born 1955, FRA 66 and 2 months; at 62 the benefit is 74.2% (50 months early: 36 × 5/9% + 14 × 5/12%).
        Assert.Equal(66 * 12 + 2, SocialSecurity.FraMonths(1955));
        Assert.Equal(0.741667, SocialSecurity.OwnFactor(1955, 62 * 12), 5);
        // 8% a year in delayed credits: 46 months past FRA to 70 → 130.67%.
        Assert.Equal(1 + 46 * 2.0 / 3 / 100, SocialSecurity.OwnFactor(1955, 70 * 12), 6);
    }

    [Fact]
    public void PiaFromStatementAmounts_ByAge()
    {
        Assert.Equal(2000, SsInputs.PiaFromAgeAmount(1400, 1964, 62), 6);   // 70% at 62
        Assert.Equal(2000, SsInputs.PiaFromAgeAmount(2480, 1964, 70), 6);   // 124% at 70
        Assert.Equal(2000, SsInputs.PiaFromAgeAmount(1600, 1964, 64), 6);   // 80% at 64
        var (pia, notes) = SsInputs.PiaFromStatement(new SsStatement { At62 = 1400, At70 = 2510 }, 1964);
        Assert.InRange(pia, 2000, 2025);   // median of the implied PIAs
        Assert.Empty(notes);               // 1.2% apart: later ages assume more work, not flagged
        var (fraPia, _) = SsInputs.PiaFromStatement(new SsStatement { At62 = 1400, AtFra = 2010, At70 = 2480 }, 1964);
        Assert.Equal(2010, fraPia);        // the FRA figure wins when given
    }

    [Fact]
    public void PiaFromStatement_FlagsMismatch()
    {
        var (_, notes) = SsInputs.PiaFromStatement(new SsStatement { At62 = 1400, AtFra = 2400 }, 1964);
        Assert.Contains(notes, n => n.Contains("don't quite agree"));
    }

    // SSA's PIA formula (ssa.gov/oact/cola/piaformula.html): 90% of AIME to the first bend point, 32% to the second,
    // 15% above; rounded down to the dime. 2026 bend points $1,286 / $7,749; 2025 $1,226 / $7,391.
    [Fact]
    public void PiaFormula_SsaBendPoints()
    {
        Assert.Equal((1286, 7749), SsInputs.BendPoints(2026));
        Assert.Equal((1226, 7391), SsInputs.BendPoints(2025));    // from AWI 2023 = 66,621.80
        Assert.Equal((1174, 7078), SsInputs.BendPoints(2024));    // from AWI 2022 = 63,795.13
        Assert.Equal(2665.8, SsInputs.PiaFromAime(6000, 1286, 7749), 6);
        Assert.Equal(3563.2, SsInputs.PiaFromAime(10000, 1286, 7749), 6);
        Assert.Equal(1157.4, SsInputs.PiaFromAime(1286.99, 1286, 7749), 6);    // AIME rounds down to the dollar
    }

    [Fact]
    public void Aime_IndexesTopThirtyFiveYears()
    {
        // A worker born 1964 who earned exactly the average wage every year from 22 to 60: every year indexes to AWI(2024)
        // (the year they turn 60), so AIME = floor(69,846.57 / 12) = 5,820 and the PIA with 2026's bend points is
        // 0.9 × 1,286 + 0.32 × (5,820 − 1,286) = 2,608.28 → $2,608.20.
        var record = Enumerable.Range(1986, 39).Select(y => new EarningsYear { Year = y, Amount = SsInputs.Awi[y] }).ToList();
        Assert.Equal(5820, SsInputs.Aime(record, 1964));
        Assert.Equal(2608.2, SsInputs.PiaFromEarnings(record, 1964, new DateOnly(2026, 12, 6)), 6);
        // Only the top 35 count: four extra zero years change nothing; earnings above the taxable maximum are capped.
        var capped = new List<EarningsYear> { new() { Year = 2024, Amount = 1_000_000 } };
        Assert.Equal(Math.Floor(168600 / 420.0), SsInputs.Aime(capped, 1964));
    }

    [Fact]
    public void EarningsRecord_StopWorkingEarlierLowersPia()
    {
        var x = new PersonProfile
        {
            BirthDate = new DateOnly(1968, 5, 10), Wages = 120000, RetireAge = 67,
            SsStatement = new SsStatement { Earnings = Enumerable.Range(1990, 36).Select(y => new EarningsYear { Year = y, Amount = SsInputs.Awi.TryGetValue(y, out var a) ? a * 1.4 : 100000 }).ToList() },
        };
        var full = SsInputs.Resolve(x, RetirementFixtures.Today);
        Assert.Equal(PiaSources.Earnings, full.Source);
        x.RetireAge = 58;
        var early = SsInputs.Resolve(x, RetirementFixtures.Today);
        Assert.True(early.Pia < full.Pia);
        // No statement, no record: a rough estimate, flagged as such.
        var est = SsInputs.Resolve(new PersonProfile { BirthDate = new DateOnly(1968, 5, 10), Wages = 90000 }, RetirementFixtures.Today);
        Assert.Equal(PiaSources.Estimate, est.Source);
    }

    [Fact]
    public void Breakeven_62vs70_IsAboutEightyAndAHalf()
    {
        // 70% at 62 vs 124% at 70, no discounting: 1,240 (m − 839) ≥ 700 (m − 743) → month 964 → 80.42.
        var be = Claiming.Breakeven(700, 744, 1240, 840, 744, _ => 1);
        Assert.Equal(80.42, be!.Value, 2);
        // Discounting at a positive real rate pushes it later; at 0 the discounted equals the real break-even.
        var disc = Claiming.Breakeven(700, 744, 1240, 840, 744, Claiming.Discount(0.03));
        Assert.True(disc > be);
        Assert.Equal(be, Claiming.Breakeven(700, 744, 1240, 840, 744, Claiming.Discount(0)));
        // A later claim that pays no more never breaks even.
        Assert.Null(Claiming.Breakeven(1000, 744, 1000, 840, 744, _ => 1));
    }

    [Fact]
    public void SurvivorOutcomes_HigherEarnerDelaying()
    {
        // PIA $3,000, born 1960. Claimed at 70 → the widow(er) at survivor FRA gets 124% = $3,720.
        Assert.Equal(3720, SocialSecurity.Survivor(3000, 1960, true, 840, 80 * 12, 1962, 79 * 12), 6);
        // Claimed at 62 ($2,100) → widow(er)'s limit: the larger of $2,100 and 82.5% of PIA = $2,475.
        Assert.Equal(2475, SocialSecurity.Survivor(3000, 1960, true, 744, 80 * 12, 1962, 79 * 12), 6);
        // Couple value: the higher earner delaying is worth more to the couple than to the higher earner alone.
        var hi = new Claiming.Person(3000, 1962, 64 * 12, true, 1);
        var lo = new Claiming.Person(1200, 1965, 61 * 12, false, 1);
        var single62 = Claiming.ExpectedValue(hi, 64 * 12 + 1, 0.02);
        var single70 = Claiming.ExpectedValue(hi, 840, 0.02);
        var couple62 = Claiming.CoupleExpected(hi, 64 * 12 + 1, lo, 67 * 12, 0.02);
        var couple70 = Claiming.CoupleExpected(hi, 840, lo, 67 * 12, 0.02);
        Assert.True(couple70 - couple62 > single70 - single62);
    }

    [Fact]
    public void Mortality_MatchesSsaLifeExpectancy_AndHealthShifts()
    {
        Assert.InRange(Mortality.LifeExpectancy(65, true), 17.2, 17.8);
        Assert.InRange(Mortality.LifeExpectancy(65, false), 19.8, 20.4);
        Assert.InRange(Mortality.LifeExpectancy(80, true), 7.6, 8.2);
        Assert.True(Mortality.LifeExpectancy(65, true, Mortality.HealthFactor("below")) < Mortality.LifeExpectancy(65, true) - 2);
        Assert.True(Mortality.LifeExpectancy(65, true, Mortality.HealthFactor("above")) > Mortality.LifeExpectancy(65, true) + 2);
        Assert.Equal(1, Mortality.Survival(70, 70, true));
        Assert.True(Mortality.Survival(65, 90, false) > Mortality.Survival(65, 90, true));
    }

    [Fact]
    public void MortalityWeightedValue_LiesBetweenDeathAges()
    {
        var x = new Claiming.Person(2500, 1964, 62 * 12, true, 1);
        var expected = Claiming.ExpectedValue(x, 67 * 12, 0.02);
        Assert.InRange(expected, Claiming.ValueToDeath(x, 67 * 12, 75, 0.02), Claiming.ValueToDeath(x, 67 * 12, 100, 0.02));
        // Poor health lowers the weighted value of delaying more than of claiming early.
        var sick = x with { HealthFactor = Mortality.HealthFactor("below") };
        var gainHealthy = Claiming.ExpectedValue(x, 840, 0.02) - Claiming.ExpectedValue(x, 744, 0.02);
        var gainSick = Claiming.ExpectedValue(sick, 840, 0.02) - Claiming.ExpectedValue(sick, 744, 0.02);
        Assert.True(gainSick < gainHealthy);
        // The real yield at which waiting stops paying is positive for an average-health man.
        var y = Claiming.BreakevenYield(r => Claiming.ExpectedValue(x, 744, r), r => Claiming.ExpectedValue(x, 840, r));
        Assert.NotNull(y);
        Assert.InRange(y!.Value, 0.0, 0.08);
    }

    [Fact]
    public void Decision_OnCouple_IsDeterministicAndComplete()
    {
        var opts = new PlanOptions { Paths = 500, ComparePaths = 200, Quick = true };
        var a = Planner.Run(RetirementFixtures.Couple(), RetirementFixtures.Accounts(), RetirementFixtures.Today, opts);
        var b = Planner.Run(RetirementFixtures.Couple(), RetirementFixtures.Accounts(), RetirementFixtures.Today, opts);
        var d = a.SsDecision;
        Assert.True(d.Available);
        Assert.Equal(JsonSerializer.Serialize(d.PlanGrid), JsonSerializer.Serialize(b.SsDecision.PlanGrid));
        Assert.Equal(200, d.PlanPaths);
        Assert.Single(d.PlanGrid, o => o.Recommended);
        Assert.Single(d.PlanGrid, o => o.Planned);
        Assert.Equal(2, d.People.Count);
        foreach (var p in d.People)
        {
            Assert.InRange(p.Recommendation.Age, 62, 70);
            Assert.Contains(p.Recommendation.Confidence, new[] { "high", "medium", "low" });
            Assert.NotEmpty(p.Recommendation.Reasons);
            Assert.NotEmpty(p.Recommendation.ChangeMyMind);
            Assert.Equal(PiaSources.Entered, p.PiaSource);
            Assert.True(p.Table.Count >= 9);
            Assert.NotEmpty(p.Breakevens);
        }
        Assert.NotNull(d.Couple);
        Assert.NotEmpty(d.Couple!.Survivor);
        // The survivor's check rises with the higher earner's claiming age.
        var s = d.Couple.Survivor.OrderBy(x => x.HigherClaimAge).ToList();
        Assert.True(s[^1].WidowMonthly > s[0].WidowMonthly);
    }

    [Fact]
    public void DecisionCard_NearRecommendedAge()
    {
        var p = RetirementFixtures.Couple();
        p.Primary.BirthDate = new DateOnly(1965, 2, 10);   // 62 in Feb 2027: inside the 90-day window from Dec 6, 2026
        var r = Planner.Run(p, RetirementFixtures.Accounts(), RetirementFixtures.Today, new PlanOptions { Paths = 500, ComparePaths = 200, Quick = true });
        var cards = RetirementCards.Due(r, p, RetirementFixtures.Today);
        var card = Assert.Single(cards, c => c.Key.StartsWith("ss-decision-"));
        Assert.Contains("★", card.Body);
    }
}
