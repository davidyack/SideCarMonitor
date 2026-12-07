using System.Text.Json;
using SideCarTasks.Retirement;

namespace SideCarTasks.Tests;

/// <summary>The "Get on track" solver: monotone levers, bisection that lands on the smallest change, a balanced plan that
/// reaches the target, and levers that can't reach it flagged.</summary>
public class RetirementOnTrackTests
{
    private static readonly DateOnly Today = RetirementFixtures.Today;

    /// <summary>A synthetic household that falls short: 55 and 53, retiring at 60 / 58 on $150k a year with modest savings,
    /// a house with a mortgage. No Roth optimizer (fixed strategy) so the solver's plan profile is the profile itself.</summary>
    public static RetirementProfile Short()
    {
        var p = new RetirementProfile
        {
            Filing = "married", EssentialSpending = 65000, DiscretionarySpending = 35000, SetupDone = true,
            Primary = new PersonProfile { Name = "Alex", BirthDate = new DateOnly(1971, 3, 1), RetireAge = 62, Wages = 160000, Deferral401k = 10000, SsPia = 3000, SsClaimAge = 65 },
            Spouse = new PersonProfile { Name = "Jo", BirthDate = new DateOnly(1973, 7, 1), RetireAge = 61, Wages = 70000, SsPia = 1700, SsClaimAge = 62 },
            Strategy = new StrategyProfile { RothConversion = "none", BucketYears = 1 },
        };
        p.OutsideAssets.Add(new OutsideAsset { Id = "oa_home", Name = "House", Type = "realEstate", Value = 650000, CostBasis = 400000, Spendable = false });
        p.Liabilities.Add(new Liability { Name = "Mortgage", Balance = 180000, Rate = 0.04, MonthlyPayment = 1600, LinkedAssetId = "oa_home" });
        return p;
    }

    public static List<AccountBalance> ShortAccounts() =>
    [
        new("pf_ira", "Rollover IRA", TaxTypes.PreTax, 0, 1_000_000, null, 0.45, 0.15, 0.35, 0.05, [], true),
        new("pf_roth", "Roth IRA", TaxTypes.Roth, 1, 120_000, null, 0.6, 0.2, 0.2, 0, [], true),
        new("pf_tax", "Joint brokerage", TaxTypes.Taxable, 2, 250_000, 180_000, 0.5, 0.15, 0.3, 0.05, [], true),
        new("pf_cash", "Savings", TaxTypes.Cash, 2, 40_000, null, 0, 0, 0, 1, [], true),
    ];

    private static PlanResult _plan = null!;
    private static PlanResult Plan() => _plan ??= Planner.Run(Short(), ShortAccounts(), Today, new PlanOptions { Paths = 1000, ComparePaths = 400 });

    private static RetirementProfile PlanProfile() { var p = Short(); p.Normalize(); return p; }

    [Fact]
    public void Levers_AreMonotone_OnTheSamePaths()
    {
        var pp = PlanProfile();
        var a = ShortAccounts();
        double S(ScenarioChanges c) => OnTrack.SuccessWith(pp, a, Today, c, 300);
        var spend = new[] { 0, 10000, 20000, 35000 }.Select(x => S(new ScenarioChanges { SpendingDelta = -x })).ToList();
        var retire = new[] { 0, 1, 2, 4 }.Select(k => S(new ScenarioChanges { RetireAge = 62 + k, SpouseRetireAge = 61 })).ToList();
        var save = new[] { 0, 10000, 25000 }.Select(x => S(new ScenarioChanges { ExtraSavings = x })).ToList();
        var part = new[] { 0, 15000, 40000 }.Select(x => S(new ScenarioChanges { PartTimeIncome = x, PartTimeYears = 5 })).ToList();
        foreach (var series in new[] { spend, retire, save, part })
            for (var i = 1; i < series.Count; i++) Assert.True(series[i] >= series[i - 1] - 1e-9, string.Join(", ", series));
        Assert.True(spend[^1] > spend[0] + 0.1, "a big spending cut should matter");
    }

    [Fact]
    public void ShortPlan_IsBelowTarget_AndExplainsWhy()
    {
        var r = Plan();
        var o = r.OnTrack;
        Assert.True(o.Available);
        Assert.Equal(0.80, o.Target);
        Assert.True(r.Headline.Success < 0.8, $"fixture should fall short, got {r.Headline.Success:P0}");
        Assert.False(o.IsOnTrack);
        Assert.NotEmpty(o.Diagnosis);
        Assert.Contains(o.Diagnosis, d => d.Id is "gap" or "spending" or "bridge" or "healthcare");
        Assert.Contains("possible futures", o.WhatSuccessMeans);
        Assert.Contains("75-85%", o.TargetNote);
        Assert.Contains(o.Levers, l => l.Id == "spend");
        Assert.Contains(o.Levers, l => l.Id == "retire");
        Assert.Contains(o.Levers, l => l.Id == "retireSpouse");
        Assert.Contains(o.Levers, l => l.Id == "home");
        Assert.True(r.OnTrackSeconds < 30, $"solver took {r.OnTrackSeconds}s");
    }

    [Fact]
    public void Bisection_LandsOnTheSmallestSpendingCut()
    {
        var r = Plan();
        var o = r.OnTrack;
        var spend = o.Levers.Single(l => l.Id == "spend");
        Assert.True(spend.Reaches, spend.Detail);
        var cut = spend.Amount!.Value;
        Assert.True(spend.Success >= o.Target - 1e-9);
        // On the solver's paths (with its headline offset), a cut two steps smaller falls short.
        var pp = PlanProfile();
        var a = ShortAccounts();
        var offset = r.Headline.Success - OnTrack.SuccessWith(pp, a, Today, new ScenarioChanges(), o.Paths);
        var smaller = OnTrack.SuccessWith(pp, a, Today, new ScenarioChanges { SpendingDelta = -(cut - 1500) }, o.Paths) + offset;
        Assert.True(smaller < o.Target, $"cut {cut} - 1500 still reaches {smaller:P1}");
        var at = OnTrack.SuccessWith(pp, a, Today, new ScenarioChanges { SpendingDelta = -cut }, o.Paths) + offset;
        Assert.True(at >= o.Target - 1e-9);
        Assert.Contains("less a year", spend.Summary);
        Assert.True(spend.CanAdopt);
    }

    [Fact]
    public void BalancedPlan_ReachesTheTarget_WithLessPainThanAnySingleLever()
    {
        var r = Plan();
        var o = r.OnTrack;
        var b = o.Balanced;
        Assert.NotNull(b);
        Assert.True(b!.Reaches, b.Description);
        Assert.True(b.Success >= o.Target - 1e-9);
        Assert.NotEmpty(b.Steps);
        var pp = PlanProfile();
        var a = ShortAccounts();
        var offset = r.Headline.Success - OnTrack.SuccessWith(pp, a, Today, new ScenarioChanges(), o.Paths);
        Assert.True(OnTrack.SuccessWith(pp, a, Today, b.Changes, o.Paths) + offset >= o.Target - 1e-9);
        var cheapest = o.Levers.Where(l => l.Reaches).Select(l => l.Pain).DefaultIfEmpty(double.MaxValue).Min();
        Assert.True(b.Pain <= cheapest + 1.0, $"balanced pain {b.Pain} vs cheapest single {cheapest}");
        Assert.Contains("Recommended", o.Headline);
        // The changes round-trip as a what-if body.
        var json = JsonSerializer.Serialize(b.Changes, RetirementProfile.Json);
        Assert.DoesNotContain("isEmpty", json);
        var back = ScenarioChanges.FromJson(System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject);
        Assert.Equal(b.Changes.Describe(), back.Describe());
    }

    [Fact]
    public void LeversThatCantReach_AreFlagged()
    {
        var p = Short();
        p.TargetSuccess = 0.95;
        p.EssentialSpending = 130000; p.DiscretionarySpending = 40000;
        var r = Planner.Run(p, ShortAccounts(), Today, new PlanOptions { Paths = 600, ComparePaths = 300 });
        var o = r.OnTrack;
        Assert.Equal(0.95, o.Target);
        Assert.False(o.IsOnTrack);
        Assert.Contains(o.Levers, l => l.NotEnough);
        foreach (var l in o.Levers)
        {
            Assert.NotEqual(l.Reaches, l.NotEnough);
            if (l.NotEnough) Assert.True(l.Success < o.Target, $"{l.Id} flagged but {l.Success:P1}");
            else Assert.True(l.Success >= o.Target - 1e-9, $"{l.Id} reaches but {l.Success:P1}");
        }
        // Not-enough levers are listed after the ones that reach.
        var firstNot = o.Levers.FindIndex(l => l.NotEnough);
        Assert.All(o.Levers.Skip(firstNot), l => Assert.True(l.NotEnough));
    }

    [Fact]
    public void OnTrackPlan_HasNoLevers()
    {
        var r = Planner.Run(RetirementFixtures.Couple(), RetirementFixtures.Accounts(), Today, new PlanOptions { Paths = 600, ComparePaths = 300 });
        var o = r.OnTrack;
        Assert.True(o.Available);
        if (r.Headline.Success >= 0.8)
        {
            Assert.True(o.IsOnTrack);
            Assert.Empty(o.Levers);
            Assert.Null(o.Balanced);
            Assert.Contains("on track", o.Headline);
        }
    }

    [Fact]
    public void QuickRuns_SkipTheSolver()
    {
        var r = Planner.Run(Short(), ShortAccounts(), Today, new PlanOptions { Paths = 300, ComparePaths = 200, Quick = true });
        Assert.False(r.OnTrack.Available);
    }

    [Fact]
    public void Caveat_QuotesTheMeasuredSwings()
    {
        var acc = new AccuracyOut
        {
            Level = "Basic",
            Items =
            [
                new ImproveItem { Id = Accuracy.Ss, Title = "Add Sam's Social Security statement", Swing = 0.19, Low = 0.22, High = 0.41, Section = "ss" },
                new ImproveItem { Id = Accuracy.Spending, Title = "Split spending", Swing = 0.12, Low = 0.25, High = 0.50, Section = "spending" },
                new ImproveItem { Id = Accuracy.Accounts, Title = "Tag accounts", Section = "accounts" },
            ],
        };
        var c = OnTrack.Caveat(acc, 0.31)!;
        Assert.True(c.ConfirmFirst);
        Assert.Equal(2, c.Items.Count);
        Assert.Equal(0.22, c.Low);
        Assert.Equal(0.50, c.High);
        Assert.Contains("Sam's Social Security and your spending are estimates", c.Text);
        Assert.Contains("from 31%", c.Text);
        Assert.Null(OnTrack.Caveat(new AccuracyOut { Level = "Detailed", Items = acc.Items }, 0.31));
        Assert.Null(OnTrack.Caveat(new AccuracyOut { Level = "Good" }, 0.31));
    }

    [Fact]
    public void DecisionCard_OnlyWhenTheNumbersChangeMaterially()
    {
        var o = new OnTrackOut { Available = true, Success = 0.31, Target = 0.8, Balanced = new OnTrackBalanced { Description = "Retire 1 year later + spend $6,000 less a year (5%)", Success = 0.81 } };
        Assert.True(OnTrack.Material(null, null, null, o));
        Assert.False(OnTrack.Material(0.33, 0.8, o.Balanced.Description, o));
        Assert.True(OnTrack.Material(0.37, 0.8, o.Balanced.Description, o));
        Assert.True(OnTrack.Material(0.31, 0.9, o.Balanced.Description, o));
        Assert.True(OnTrack.Material(0.31, 0.8, "Spend $12,000 less a year (10%)", o));
        o.IsOnTrack = true;
        Assert.False(OnTrack.Material(null, null, null, o));
        o.IsOnTrack = false;
        o.Levers.Add(new OnTrackLever { Id = "spend", Summary = "Spend $9,000 less a year", Reaches = true, Success = 0.8, Pain = 2.5 });
        var (summary, options, rec, rationale) = OnTrack.Card(o);
        Assert.Contains("31% vs your 80% target", summary);
        Assert.Equal("balanced", rec);
        Assert.Equal(2, options.Count);
        Assert.Contains("Each lever on its own", rationale);
    }

    [Fact]
    public void NewWhatIfFields_ChangeTheProfile()
    {
        var p = Short();
        p.Normalize();
        var ov = new Overrides();
        // Savings: 401(k) room first (Alex 55: $24,500 + $8,000 catch-up − $10,000 deferred), then Jo's, then taxable.
        var split = ScenarioChanges.SavingsSplit(p, 60000, 2026);
        Assert.Equal("401k", split[0].Account);
        Assert.Equal(0, split[0].Who);
        Assert.Equal(Tables.Federal(2026).Limit("deferral401k") + Tables.Federal(2026).Limit("catchUp50") - 10000, split[0].Amount);
        Assert.Equal(60000, split.Sum(x => x.Amount), 3);
        var x = new ScenarioChanges { ExtraSavings = 5000, PartTimeIncome = 20000, PartTimeYears = 4, SellHomeYear = 2032, AnnuityAmount = 200000 }.Apply(p, ov, 2026);
        Assert.Equal(15000, x.Primary.Deferral401k);
        var part = x.Income.Single(i => i.Id == "in_parttime");
        Assert.Equal(62, part.StartAge);
        Assert.Equal(65, part.EndAge);
        Assert.False(part.Guaranteed);
        Assert.Equal(2032, x.OutsideAssets.Single(a => a.Id == "oa_home").SaleYear);
        // Downsizing buys the next home (a property afterwards), not a "Next home" goal.
        Assert.DoesNotContain(x.Goals, g => g.Id == "g_downsize");
        Assert.True(x.OutsideAssets.Single(a => a.Id == "oa_home").ReplaceWith is { Price: > 0, LoanAmount: 0 });
        var ann = x.Income.Single(i => i.Id == "in_annuity");
        Assert.True(ann.Guaranteed);
        Assert.Equal(1, ann.SurvivorPct);
        Assert.Contains(x.Goals, g => g.Id == "g_annuity" && g.Amount == 200000);
        Assert.Equal(0.05, ScenarioChanges.AnnuityPayout(65, false), 6);
        Assert.Contains("part-time", new ScenarioChanges { PartTimeIncome = 1 }.Describe());
        Assert.False(new ScenarioChanges { ExtraSavings = 1 }.HasOneOffs);
        Assert.True(new ScenarioChanges { ConvertThisYear = 1 }.HasOneOffs);
    }

    [Fact]
    public void TargetSuccess_IsClamped()
    {
        var p = Short();
        p.TargetSuccess = 85; p.Normalize(); Assert.Equal(0.85, p.TargetSuccess, 6);
        p.TargetSuccess = 0.99; p.Normalize(); Assert.Equal(0.95, p.TargetSuccess, 6);
        p.TargetSuccess = 0; p.Normalize(); Assert.Equal(0.80, p.TargetSuccess, 6);
    }

    /// <summary>Set RETIREMENT_ONTRACK_DUMP to a file path to write the synthetic household's on-track output and timing.</summary>
    [Fact]
    public void DumpWhenAsked()
    {
        var path = Environment.GetEnvironmentVariable("RETIREMENT_ONTRACK_DUMP");
        if (string.IsNullOrEmpty(path)) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = Planner.Run(Short(), ShortAccounts(), Today);
        File.WriteAllText(path, $"// total {sw.Elapsed.TotalSeconds:0.00}s, solver {r.OnTrackSeconds:0.00}s, headline {r.Headline.Success:P1}\n" + JsonSerializer.Serialize(r.OnTrack, RetirementProfile.Json));
    }
}
