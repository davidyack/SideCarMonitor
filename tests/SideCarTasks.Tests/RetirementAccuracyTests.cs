using SideCarTasks.Retirement;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>Quick start and the accuracy score / "Improve your plan" checklist.</summary>
public class RetirementAccuracyTests
{
    private static readonly DateOnly Today = RetirementFixtures.Today;
    private static PlanOptions Fast => new() { Paths = 500, ComparePaths = 200, Quick = true };

    private static QuickStartInput Couple(double? spending = null) => new()
    {
        Married = true, BirthYear = 1966, BirthMonth = 4, SpouseBirthYear = 1968, SpouseBirthMonth = 10, RetireAge = 64, Spending = spending,
    };

    [Fact]
    public void MinimalProfile_BirthDateOnly_GivesAValidPlan()
    {
        var p = RetirementProfile.Default();
        p.Filing = "single";
        p.Spouse = null;
        p.Primary.BirthDate = new DateOnly(1965, 3, 1);
        var res = Planner.Run(p, [], Today, Fast);
        Assert.True(res.Ready);
        Assert.InRange(res.Headline.Success, 0, 1);
        Assert.NotEmpty(res.Years);
        Assert.Equal("Basic", res.Accuracy.Level);
        Assert.Contains(res.Accuracy.Items, i => i.Id == Accuracy.Outside && i.Detail.Contains("no savings"));
        Assert.Contains(res.Accuracy.Assumptions, a => a.Field == "spending");
    }

    [Fact]
    public void QuickStart_FillsAProfile_ThatPlansWithLabelledAssumptions()
    {
        var q = Couple();
        Assert.Empty(QuickStart.Validate(q, Today));
        var p = QuickStart.Apply(null, q, Today);
        Assert.True(p.SetupDone);
        Assert.Equal("quick", p.SetupMode);
        Assert.True(p.SpendingTypical);
        Assert.Equal(QuickStart.DefaultSpendingMarried, p.EssentialSpending + p.DiscretionarySpending, 0);
        Assert.Equal(60000, p.EssentialSpending, 0);
        Assert.Equal(64, p.Spouse!.RetireAge);
        Assert.Equal(new DateOnly(1968, 10, 1), p.Spouse.BirthDate);

        var res = Planner.Run(p, RetirementFixtures.Accounts(), Today, new PlanOptions { Paths = 500, ComparePaths = 200 });
        Assert.True(res.Ready);
        Assert.InRange(res.Headline.Success, 0, 1);
        // No statement and no pay: a typical benefit for both, flagged as an estimate.
        Assert.All(res.Household.People, x => { Assert.Equal(SsInputs.TypicalPia, x.Pia, 0); Assert.True(x.PiaEstimated); });
        var ss = res.Accuracy.Assumptions.Where(a => a.Item == Accuracy.Ss).ToList();
        Assert.Equal(2, ss.Count);
        Assert.All(ss, a => Assert.Contains("typical", a.Source));
        Assert.Contains(res.Accuracy.Assumptions, a => a.Field == "spending" && a.Source.StartsWith("typical figure"));
        // Unlinked Stocks portfolios are guessed and listed.
        Assert.Contains(res.Accuracy.Items, i => i.Id == Accuracy.Accounts);
        Assert.Contains(res.Accuracy.Assumptions, a => a.Field == "account:pf_roth" && a.Value.StartsWith("Roth"));
        // The measured items carry a swing, and Social Security is near the top.
        var ssItem = res.Accuracy.Items.Single(i => i.Id == Accuracy.Ss);
        Assert.NotNull(ssItem.Swing);
        Assert.Contains("25%", ssItem.Impact);
        Assert.Contains(res.Accuracy.Items.Take(3), i => i.Id == Accuracy.Ss);
        Assert.Contains(res.Accuracy.Level, new[] { "Basic", "Good" });
    }

    [Fact]
    public void QuickStart_UsesTheSpendingTyped_AndPayForTheTypicalFigure()
    {
        var p = QuickStart.Apply(null, Couple(120000), Today);
        Assert.False(p.SpendingTypical);
        Assert.Equal(120000, p.EssentialSpending + p.DiscretionarySpending, 0);
        Assert.Equal(70000, QuickStart.TypicalSpending(100000, true), 0);
        Assert.Equal(60000, QuickStart.TypicalSpending(0, false), 0);
        var withPay = QuickStart.Apply(null, new QuickStartInput { BirthYear = 1975, BirthMonth = 6, RetireAge = 60, Income = 150000 }, Today);
        Assert.Equal("single", withPay.Filing);
        Assert.Equal(105000, withPay.EssentialSpending + withPay.DiscretionarySpending, 0);
        Assert.Equal(PiaSources.Estimate, SsInputs.Resolve(withPay.Primary, Today).Source);
        Assert.NotEqual(SsInputs.TypicalPia, SsInputs.Resolve(withPay.Primary, Today).Pia); // from pay, not the typical figure
    }

    [Fact]
    public void QuickStart_Validates_BirthDates()
    {
        Assert.NotEmpty(QuickStart.Validate(new QuickStartInput { BirthYear = 0, BirthMonth = 0 }, Today));
        Assert.NotEmpty(QuickStart.Validate(new QuickStartInput { Married = true, BirthYear = 1966, BirthMonth = 4 }, Today));
        Assert.NotEmpty(QuickStart.Validate(new QuickStartInput { BirthYear = 1966, BirthMonth = 13 }, Today));
    }

    [Fact]
    public void QuickStart_KeepsWhatsAlreadyEntered()
    {
        var existing = RetirementFixtures.Couple();
        var p = QuickStart.Apply(existing, Couple(), Today);
        Assert.Single(p.OutsideAssets, a => a.Name == "Sam 401k");
        Assert.Equal(3600, SsInputs.Resolve(p.Primary, Today).Pia, 0); // the typed figure still wins over "typical"
    }

    [Fact]
    public void Score_RisesAsInputsAreAdded_AndSkippedItemsLeaveTheList()
    {
        var accounts = RetirementFixtures.Accounts();
        var quick = QuickStart.Apply(null, Couple(), Today);
        var a0 = Planner.Run(quick, accounts, Today, Fast).Accuracy;

        var better = quick.Clone();
        better.Primary.SsPia = 3200; better.Spouse!.SsPia = 1500;
        foreach (var a in accounts) better.Accounts.Add(new AccountLink { PortfolioId = a.Id, TaxType = a.TaxType, Owner = 0 });
        QuickStart.Mark(better, Accuracy.Spending, "done");
        var a1 = Planner.Run(better, accounts, Today, Fast).Accuracy;
        Assert.True(a1.Score > a0.Score, $"{a1.Score} > {a0.Score}");
        Assert.DoesNotContain(a1.Items, i => i.Id is Accuracy.Ss or Accuracy.Accounts or Accuracy.Spending);
        Assert.DoesNotContain(a1.Assumptions, a => a.Item is Accuracy.Ss or Accuracy.Accounts or Accuracy.Spending);

        QuickStart.Mark(better, Accuracy.Income, "skip");
        var a2 = Planner.Run(better, accounts, Today, Fast).Accuracy;
        Assert.DoesNotContain(a2.Items, i => i.Id == Accuracy.Income);
        Assert.Contains(a2.Skipped, i => i.Id == Accuracy.Income);
        Assert.Equal(a1.Score, a2.Score); // skipping isn't entering
        QuickStart.Mark(better, Accuracy.Income, "unskip");
        Assert.Contains(Planner.Run(better, accounts, Today, Fast).Accuracy.Items, i => i.Id == Accuracy.Income);
    }

    [Fact]
    public void FullProfile_IsDetailed()
    {
        var p = RetirementFixtures.Couple();
        var accounts = RetirementFixtures.Accounts();
        foreach (var a in accounts) p.Accounts.Add(new AccountLink { PortfolioId = a.Id, TaxType = a.TaxType, Owner = 0 });
        foreach (var id in new[] { Accuracy.Spending, Accuracy.Healthcare, Accuracy.Income }) QuickStart.Mark(p, id, "done");
        var acc = Planner.Run(p, accounts, Today, Fast).Accuracy;
        Assert.Equal("Detailed", acc.Level);
        Assert.True(acc.Score >= 85);
    }

    [Fact]
    public void OldWizardProfiles_CountTheirSectionsAsEntered()
    {
        var json = """{"version":2,"setupDone":true,"primary":{"birthDate":"1966-04-01"},"filing":"single"}""";
        var p = System.Text.Json.JsonSerializer.Deserialize<RetirementProfile>(json, RetirementProfile.Json)!;
        p.Normalize();
        Assert.Equal(3, p.Version);
        Assert.Equal("full", p.SetupMode);
        Assert.Contains(Accuracy.Spending, p.Confirmed);
        var fresh = RetirementProfile.Default();
        fresh.Normalize();
        Assert.Empty(fresh.Confirmed);
    }

    [Fact]
    public void LevelBands()
    {
        Assert.Equal("Basic", Accuracy.LevelFor(49));
        Assert.Equal("Good", Accuracy.LevelFor(50));
        Assert.Equal("Good", Accuracy.LevelFor(84));
        Assert.Equal("Detailed", Accuracy.LevelFor(85));
    }

    [Fact]
    public void CrossCheckWarnings_StayAsWarnings_NotChecklistItems()
    {
        var p = RetirementFixtures.Couple();
        p.Primary.SsPia = 0;
        p.Primary.SsStatement = new SsStatement { At62 = 2000, AtFra = 3600, At70 = 3000 }; // inconsistent on purpose
        var acc = Planner.Run(p, RetirementFixtures.Accounts(), Today, Fast).Accuracy;
        Assert.DoesNotContain(acc.Items, i => i.Id == Accuracy.Ss && i.Title.Contains("agree"));
        Assert.All(acc.Warnings, w => Assert.Contains("Social Security", w));
    }
}
