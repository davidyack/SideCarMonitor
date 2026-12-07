using System.Text.Json;
using SideCarTasks.Retirement;

namespace SideCarTasks.Tests;

/// <summary>The year-by-year budget: the template, expansion (steps, repeats, overrides, start / end), survivor shares, the
/// engine using it, guardrails, Get on track and Make it my plan, and the profile JSON.</summary>
public class RetirementBudgetTests
{
    private static readonly DateOnly Today = RetirementFixtures.Today;

    private static RetirementProfile Couple()
    {
        var p = RetirementFixtures.Couple();
        p.Normalize();
        return p;
    }

    private static RetirementProfile WithSeed(RetirementProfile p)
    {
        Budget.StartBudget(p, Today);
        p.Normalize();
        return p;
    }

    [Fact]
    public void Seed_FirstYearEqualsCurrentSpending_AndKeepsTheSplit()
    {
        var p = Couple();
        var (e0, d0) = (p.EssentialSpending, p.DiscretionarySpending);
        var b = Budget.Seed(p, Today);
        p.Budget = b;
        var (e, d) = Budget.FirstYear(p, Today.Year);
        Assert.Equal(e0, e, 0);
        Assert.Equal(d0, d, 0);
        Assert.InRange(b.Items.Count, 20, 26);
        Assert.True(b.Seeded);
        Assert.False(b.Edited);
        Assert.Contains(b.Items, i => i.Name == "Travel" && !i.Essential && i.Steps.Count == 2);
        Assert.Contains(b.Items, i => i.Id == "bi_carRunning" && i.Steps.Any(s => s.Label == "One car") && i.Steps.Any(s => s.Label == "No car"));
        Assert.Contains(b.Items, i => i.Id == "bi_healthOop" && i.Inflation == BudgetInflation.Healthcare);
        Assert.Contains(b.Items, i => i.Repeat is { EveryYears: 7 });
        // Switching keeps the numbers.
        WithSeed(p);
        Assert.Equal(e0, p.EssentialSpending, 0);
        Assert.Equal(d0, p.DiscretionarySpending, 0);
    }

    [Fact]
    public void Seed_ForASingle_StartsWithOneCar_AndSkipsCarsWhenAGoalHasOne()
    {
        var p = Couple();
        p.Filing = "single";
        p.Normalize();
        p.Goals.Add(new Goal { Name = "New car", Kind = "car", Amount = 30000, Year = 2028 });
        var b = Budget.Seed(p, Today);
        var car = b.Items.Single(i => i.Id == "bi_carRunning");
        Assert.DoesNotContain(car.Steps, s => s.Label == "One car");
        Assert.Contains(car.Steps, s => s.Label == "No car");
        Assert.DoesNotContain(b.Items, i => i.Id == "bi_carReplace");
        Assert.All(b.Items, i => Assert.Null(i.SurvivorShare));
        p.Budget = b;
        Assert.Equal(p.EssentialSpending, Budget.FirstYear(p, Today.Year).Essential, 0);
    }

    [Fact]
    public void Expand_StepsRepeatsOverridesAndEndAges()
    {
        int[] born = [1960, 1962];
        var it = new BudgetItem
        {
            Name = "Cars", Amount = 9000, Essential = true,
            Steps = [new BudgetStep { Person = 0, FromAge = 70, Amount = 5000 }, new BudgetStep { Person = 0, FromAge = 75, Amount = 0 }],
            Repeat = new BudgetRepeat { EveryYears = 4, Amount = 30000, FirstYear = 2027 },
            End = new BudgetWhen { Person = 0, Age = 74 },
            Overrides = new() { [2028] = 1234 },
        };
        var a = Budget.ExpandItem(it, 2026, 20, born); // 2026..2045, ages 66..85
        Assert.Equal(9000, a[0]);                // 2026, 66
        Assert.Equal(39000, a[1]);               // 2027: + the car
        Assert.Equal(1234, a[2]);                // 2028 overridden
        Assert.Equal(9000, a[3]);                // 2029, 69
        Assert.Equal(5000, a[4]);                // 2030, 70: the step
        Assert.Equal(35000, a[5]);               // 2031: 5000 + car (2027 + 4)
        Assert.Equal(5000, a[7]);                // 2033, 73
        Assert.Equal(0, a[8]);                   // 2034, 74: ended (until 74)
        Assert.Equal(0, a[9]);                   // 2035: past the end, no repeat either
        // Start by the spouse's age, real growth.
        var g = new BudgetItem { Amount = 1000, Inflation = BudgetInflation.Real, RealGrowth = 0.10, Start = new BudgetWhen { Person = 1, Age = 66 } };
        var b = Budget.ExpandItem(g, 2026, 4, born); // spouse 64..67
        Assert.Equal(0, b[1]);
        Assert.Equal(1000 * 1.1 * 1.1, b[2], 6);  // 2028: spouse 66, two years of growth from 2026
        Assert.Equal(1000 * Math.Pow(1.1, 3), b[3], 6);
    }

    [Fact]
    public void Arrays_UseEachItemsSurvivorShare_AndSplitHealthcareInflation()
    {
        var p = Couple();
        p.Budget = new BudgetProfile
        {
            Items =
            [
                new BudgetItem { Id = "a", Name = "House", Amount = 20000, Essential = true, SurvivorShare = 1 },
                new BudgetItem { Id = "b", Name = "Food", Amount = 10000, Essential = true, SurvivorShare = 0.5 },
                new BudgetItem { Id = "c", Name = "Doctor", Amount = 3000, Essential = true, Inflation = BudgetInflation.Healthcare, SurvivorShare = 0.5 },
                new BudgetItem { Id = "d", Name = "Travel", Amount = 8000, Essential = false },   // profile default 0.8
            ],
        };
        p.Normalize();
        var arr = Budget.Arrays(p, Today.Year, 5)!;
        Assert.Equal(30000, arr.Ec[0]);
        Assert.Equal(25000, arr.EcS[0]);
        Assert.Equal(3000, arr.Eh[0]);
        Assert.Equal(1500, arr.EhS[0]);
        Assert.Equal(8000, arr.Dc[0]);
        Assert.Equal(8000 * p.SurvivorSpendingPct, arr.DcS[0], 6);
        Assert.Equal(33000, p.EssentialSpending);
        Assert.Equal(8000, p.DiscretionarySpending);
    }

    [Fact]
    public void Engine_AfterADeath_UsesTheItemsSurvivorShares()
    {
        var p = Couple();
        p.Primary.LifeExpectancy = 75;
        p.Budget = new BudgetProfile { Items = [new BudgetItem { Id = "a", Name = "House", Amount = 40000, Essential = true, SurvivorShare = 1 }, new BudgetItem { Id = "b", Name = "Food", Amount = 20000, Essential = true, SurvivorShare = 0.25 }] };
        p.Normalize();
        var h = Household.Compile(p, RetirementFixtures.Accounts(), Today);
        var rows = Projection.Run(h, MonteCarlo.Expected(h), record: true).Rows!;
        var before = rows.First(r => r.Ages[0] == 74);
        var after = rows.First(r => r.Ages[0] == 77);
        Assert.Equal(60000, before.Essential / before.Index, 0);
        Assert.Equal(45000, after.Essential / after.Index, 0);
    }

    /// <summary>A flat budget (one required line, one discretionary line, the profile's survivor share, no decline) gives the
    /// same plan as the two numbers.</summary>
    [Fact]
    public void Engine_FlatBudget_EqualsTheFlatNumbers()
    {
        var simple = Couple();
        simple.DiscretionaryDeclineAfter75 = 0;
        var budget = simple.Clone();
        budget.Budget = new BudgetProfile
        {
            Items =
            [
                new BudgetItem { Id = "e", Name = "Required", Amount = simple.EssentialSpending, Essential = true },
                new BudgetItem { Id = "d", Name = "Fun", Amount = simple.DiscretionarySpending, Essential = false },
            ],
        };
        budget.Normalize();
        Assert.Equal(simple.EssentialSpending, budget.EssentialSpending);
        var acc = RetirementFixtures.Accounts();
        var hs = Household.Compile(simple, acc, Today);
        var hb = Household.Compile(budget, acc, Today);
        var rs = Projection.Run(hs, MonteCarlo.Expected(hs), record: true).Rows!;
        var rb = Projection.Run(hb, MonteCarlo.Expected(hb), record: true).Rows!;
        Assert.Equal(rs.Count, rb.Count);
        for (var i = 0; i < rs.Count; i++)
        {
            Assert.Equal(rs[i].Essential, rb[i].Essential, 6);
            Assert.Equal(rs[i].Discretionary, rb[i].Discretionary, 6);
            Assert.Equal(rs[i].EndTaxable + rs[i].EndPretax + rs[i].EndRoth, rb[i].EndTaxable + rb[i].EndPretax + rb[i].EndRoth, 2);
        }
        Assert.Equal(MonteCarlo.SuccessRate(hs, 300, false), MonteCarlo.SuccessRate(hb, 300, false), 6);
    }

    [Fact]
    public void Guardrails_CutOnlyDiscretionaryItems()
    {
        var p = Couple();
        p.Strategy.Guardrails = true;
        p.Strategy.RothConversion = "none";
        p.Budget = new BudgetProfile
        {
            Items =
            [
                new BudgetItem { Id = "e", Name = "Required", Amount = 70000, Essential = true },
                new BudgetItem { Id = "d", Name = "Travel", Amount = 40000, Essential = false },
            ],
        };
        p.Normalize();
        var h = Household.Compile(p, RetirementFixtures.Accounts(), Today);
        // A long bear market: stocks -25% a year for six years, then flat.
        var path = new ReturnPath(h.Years);
        for (var t = 0; t < h.Years; t++)
        {
            var r = t is >= 2 and < 8 ? -0.25 : 0.03;
            path.R[t * 4] = r; path.R[t * 4 + 1] = r; path.R[t * 4 + 2] = 0.02; path.R[t * 4 + 3] = 0.02;
            path.Inflation[t] = 0.025;
        }
        var rows = Projection.Run(h, path, record: true).Rows!;
        // A row's multiplier is set at its year end, so it applies to the next year's spending.
        var cut = Enumerable.Range(1, rows.Count - 1).Where(i => rows[i - 1].SpendingMultiplier < 0.999 && rows[i].Ages[0] < 85).ToList();
        Assert.NotEmpty(cut);
        foreach (var i in cut)
        {
            var r = rows[i];
            Assert.Equal(70000, r.Essential / r.Index, 0);
            Assert.Equal(40000 * rows[i - 1].SpendingMultiplier, r.Discretionary / r.Index, 0);
        }
    }

    [Fact]
    public void Seed_CarsStepDown_AndLaterSpendingFalls()
    {
        var p = WithSeed(Couple());
        var o = Budget.Expand(p, Today.Year, 45)!;
        int Idx(int olderAge) => Array.IndexOf(o.Ages, olderAge);
        var cars = o.Items.Single(i => i.Id == "bi_carRunning");
        Assert.True(cars.Amounts[Idx(81)] < cars.Amounts[Idx(70)] * 0.6);
        Assert.Equal(0, cars.Amounts[Idx(88)]);
        Assert.True(o.Items.Single(i => i.Id == "bi_rideshare").Amounts[Idx(88)] > 0);
        Assert.Equal(0, o.Items.Single(i => i.Id == "bi_rideshare").Amounts[Idx(80)]);
        var travel = o.Items.Single(i => i.Id == "bi_travel");
        Assert.Equal(travel.Amounts[Idx(70)] * 0.15, travel.Amounts[Idx(86)], 0);
        Assert.Contains("until 75", travel.Summary);
        Assert.True(o.Total[Idx(88)] < o.Total[Idx(70)], "later spending is lower");
        // The engine follows: real spending at 88 is lower than at 70.
        var h = Household.Compile(p, RetirementFixtures.Accounts(), Today);
        var rows = Projection.Run(h, MonteCarlo.Expected(h), record: true).Rows!;
        double Real(int age) { var r = rows.First(x => x.Year == o.Years[Idx(age)]); return (r.Essential + r.Discretionary) / r.Index; }
        Assert.True(Real(88) < Real(70));
    }

    [Fact]
    public void WhatIf_SpendingDelta_ScalesDiscretionaryItems()
    {
        var p = WithSeed(Couple());
        var acc = RetirementFixtures.Accounts();
        var ov = new Overrides();
        var x = new ScenarioChanges { SpendingDelta = -10000 }.Apply(p, ov, Today.Year);
        Assert.Equal(p.DiscretionarySpending - 10000, x.DiscretionarySpending, 0);
        Assert.Equal(p.Budget!.RefDiscretionary, x.Budget!.RefDiscretionary);   // not re-synced: scaled
        var hb = Household.Compile(p, acc, Today);
        var hx = Household.Compile(x, acc, Today);
        var rb = Projection.Run(hb, MonteCarlo.Expected(hb), record: true).Rows!;
        var rx = Projection.Run(hx, MonteCarlo.Expected(hx), record: true).Rows!;
        var f = x.DiscretionarySpending / p.DiscretionarySpending;
        for (var i = 1; i < 10; i++)
        {
            Assert.Equal(rb[i].Essential, rx[i].Essential, 6);
            Assert.Equal(rb[i].Discretionary * f, rx[i].Discretionary, 3);
        }
        Assert.Contains("travel", Budget.DescribeCut(p, 10000, Today.Year));
    }

    [Fact]
    public void Adopt_Bake_ScalesTheItems()
    {
        var p = WithSeed(Couple());
        var travel = p.Budget!.Items.Single(i => i.Id == "bi_travel").Amount;
        var groceries = p.Budget.Items.Single(i => i.Id == "bi_groceries").Amount;
        var disc = p.DiscretionarySpending;
        var x = new ScenarioChanges { SpendingDelta = -8000 }.Apply(p, new Overrides(), Today.Year);
        Assert.True(Budget.Bake(x, Today.Year));
        Assert.True(x.Budget!.Edited);
        Assert.InRange(x.DiscretionarySpending, disc - 8010, disc - 7990);
        Assert.Equal(x.DiscretionarySpending, x.Budget.RefDiscretionary);
        Assert.Equal(travel * (disc - 8000) / disc, x.Budget.Items.Single(i => i.Id == "bi_travel").Amount, 0);
        Assert.Equal(groceries, x.Budget.Items.Single(i => i.Id == "bi_groceries").Amount);
        // Baked: a normalize keeps it (no scaling left over).
        x.Normalize();
        Assert.Equal(x.DiscretionarySpending, Budget.FirstYear(x, Today.Year).Discretionary, 2);
    }

    [Fact]
    public void GetOnTrack_SpendLever_NamesBudgetItems()
    {
        var p = RetirementOnTrackTests.Short();
        Budget.StartBudget(p, Today);
        var r = Planner.Run(p, RetirementOnTrackTests.ShortAccounts(), Today, new PlanOptions { Paths = 600, ComparePaths = 300 });
        Assert.NotNull(r.Budget);
        var spend = r.OnTrack.Levers.FirstOrDefault(l => l.Id == "spend");
        Assert.NotNull(spend);
        if (spend!.Reaches)
        {
            Assert.Contains("travel", spend.Detail);
            Assert.Contains("Scale your budget items", spend.AdoptText);
        }
        Assert.DoesNotContain(r.Accuracy.Items, i => i.Id == Accuracy.Spending);
        Assert.Contains(r.Accuracy.Assumptions, a => a.Field == "budget");
    }

    [Fact]
    public void ProfileJson_RoundTrips_AndOldProfilesAreUnchanged()
    {
        var p = WithSeed(Couple());
        p.Budget!.Items[0].Overrides[2030] = 999;
        p.Budget.Items[0].Start = new BudgetWhen { Person = 1, Age = 60 };
        var json = JsonSerializer.Serialize(p, RetirementProfile.Json);
        Assert.Contains("\"budget\"", json);
        var back = JsonSerializer.Deserialize<RetirementProfile>(json, RetirementProfile.Json)!;
        Assert.Equal(p.Budget.Items.Count, back.Budget!.Items.Count);
        Assert.Equal(999, back.Budget.Items[0].Overrides[2030]);
        Assert.Equal(60, back.Budget.Items[0].Start!.Age);
        Assert.Equal(p.Budget.Items.Single(i => i.Id == "bi_travel").Steps.Count, back.Budget.Items.Single(i => i.Id == "bi_travel").Steps.Count);

        var old = RetirementFixtures.Couple();
        var oldJson = JsonSerializer.Serialize(old, RetirementProfile.Json);
        Assert.DoesNotContain("\"budget\"", oldJson);
        var o2 = JsonSerializer.Deserialize<RetirementProfile>(oldJson, RetirementProfile.Json)!;
        o2.Normalize();
        Assert.Null(o2.Budget);
        Assert.Equal(70000, o2.EssentialSpending);
        Assert.Equal(40000, o2.DiscretionarySpending);
        // An empty budget is dropped (the numbers stand).
        o2.Budget = new BudgetProfile();
        o2.Normalize();
        Assert.Null(o2.Budget);
        Assert.Equal(70000, o2.EssentialSpending);
    }

    [Fact]
    public void StopBudget_KeepsTheFirstYearTotals()
    {
        var p = WithSeed(Couple());
        p.Budget!.Items.Single(i => i.Id == "bi_travel").Amount += 5000;
        p.Budget.Edited = true;
        p.Normalize();
        var total = p.EssentialSpending + p.DiscretionarySpending;
        Assert.Equal(115000, total, 0);
        Budget.StopBudget(p, Today.Year);
        Assert.Null(p.Budget);
        Assert.Equal(115000, p.EssentialSpending + p.DiscretionarySpending, 0);
    }
}
