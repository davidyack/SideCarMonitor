using SideCarTasks;
using SideCarTasks.Retirement;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>Stocks Concerns and the retirement plan agree: one three-way target, the cash bucket, one tax-loss rule, no
/// duplicate Workstream cards, pitches / options don't spend the bucket, and nobody is told to ask an advisor.
/// Synthetic data only.</summary>
public class PlanConcernsAlignmentTests
{
    private static readonly DateOnly Today = new(2026, 12, 6);

    private static ConcernHolding Fund(string sym, decimal value, decimal? cost = null) => new()
    {
        Symbol = sym, Kind = HoldingKinds.Stock, Shares = value / 100m, Price = 100m, Value = value, Cost = cost ?? value,
        Sector = SectorMap.SectorFor(sym, HoldingKinds.Stock, null), Class = SectorMap.ConcentrationOf(sym, HoldingKinds.Stock),
    };

    private static ConcernHolding Stock(string sym, decimal value, decimal? cost, DateOnly? acquired = null) => new()
    {
        Symbol = sym, Kind = HoldingKinds.Stock, Shares = value / 100m, Price = 100m, Value = value, Cost = cost, Acquired = acquired,
        Sector = "Technology", Class = ConcentrationClass.Single,
    };

    private static ConcernHolding Cash(string sym, decimal value, decimal? rate = null) => new()
    {
        Symbol = sym, Kind = HoldingKinds.Cash, Shares = value, Price = 1, Value = value, Sector = SectorMap.Cash, Class = ConcentrationClass.None, Rate = rate,
    };

    private static ConcernHolding Cd(string sym, decimal face, DateOnly maturity, decimal rate) => new()
    {
        Symbol = sym, Name = sym + " CD", Kind = HoldingKinds.Fixed, Shares = face, Price = 100, Value = face, Sector = SectorMap.FixedIncome,
        Class = ConcentrationClass.None, Rate = rate, Maturity = maturity, AsOf = Today, Cost = face,
    };

    private static ConcernAccount Acct(string name, string? tax, params ConcernHolding[] h) => new(name.ToLowerInvariant().Replace(' ', '-'), name, tax, h);

    private static PlanAllocation Plan(AllocationMix target, AllocationMix current, double years = 2, bool active = true, double covered = 2, double reserved = 1) => new()
    {
        Target = target, Current = current, CashBasis = active ? "bucket" : "reserve", BucketYears = years, BucketActive = active,
        BucketCoveredYears = covered, ReservedShare = active ? reserved : 0, BucketStartYear = active ? null : 2030,
    };

    // ---- The shared rules ----

    [Fact]
    public void Target_split_uses_the_glide_path_and_the_bucket()
    {
        Assert.Equal(new AllocationMix(55, 30, 15), AllocationTargets.TargetFor(55, 15, bucketActive: true));
        // Before the bucket starts: a 5% reserve.
        Assert.Equal(new AllocationMix(55, 40, 5), AllocationTargets.TargetFor(55, 15, bucketActive: false));
        // Cash gives way to stocks, bonds never go negative.
        Assert.Equal(new AllocationMix(80, 0, 20), AllocationTargets.TargetFor(80, 35, bucketActive: true));
        Assert.Equal(new AllocationMix(60, 35, 5), AllocationTargets.DefaultTarget);
        Assert.Equal("stocks 55% · bonds 30% · cash 15%", AllocationTargets.Line(new AllocationMix(55, 30, 15)));
    }

    [Fact]
    public void Bucket_counts_cash_tbills_and_short_cds_outside_iras()
    {
        Assert.True(AllocationTargets.Counts("cash", "SPAXX", "Money market", null, "taxable", Today));
        Assert.True(AllocationTargets.Counts("stock", "SGOV", null, null, "taxable", Today));
        Assert.True(AllocationTargets.Counts("stock", "SWVXX", null, null, null, Today));
        Assert.True(AllocationTargets.Counts("fixed", "CD1", null, Today.AddYears(3), "cash", Today));
        Assert.False(AllocationTargets.Counts("fixed", "BOND", null, Today.AddYears(8), "taxable", Today));
        Assert.False(AllocationTargets.Counts("stock", "VTI", null, null, "taxable", Today));
        // Money in IRAs, Roths and HSAs is never the bucket.
        Assert.False(AllocationTargets.Counts("cash", "CASH", null, null, "pretax", Today));
        Assert.False(AllocationTargets.Counts("stock", "SGOV", null, null, "roth", Today));
    }

    [Fact]
    public void Bucket_short_and_too_much_cash()
    {
        var shortPlan = Plan(new(55, 30, 15), new(60, 30, 10), covered: 1.3);
        Assert.True(shortPlan.BucketShort);                                     // 10 < 0.75 × 15
        Assert.False(AllocationTargets.TooMuchCash(shortPlan, shortPlan.Current, shortPlan.Target));
        var rich = Plan(new(55, 30, 15), new(45, 20, 35), covered: 4.5);
        Assert.False(rich.BucketShort);
        Assert.Equal(18, AllocationTargets.ExcessCashPts(rich.Current, rich.Target)); // 35 − 15 − 2
        Assert.True(AllocationTargets.TooMuchCash(rich, rich.Current, rich.Target));
        // Within target + a small reserve: fine.
        Assert.False(AllocationTargets.TooMuchCash(null, new(55, 25, 20), new(55, 30, 15)));
    }

    [Fact]
    public void Spendable_cash_sets_the_bucket_aside_in_taxable_accounts_only()
    {
        Assert.Equal(1, AllocationTargets.ReservedShare(100_000, 80_000, active: true));
        Assert.Equal(0.5, AllocationTargets.ReservedShare(100_000, 200_000, active: true));
        Assert.Equal(0, AllocationTargets.ReservedShare(100_000, 80_000, active: false));
        var plan = Plan(new(55, 30, 15), new(55, 30, 15), reserved: 0.5);
        Assert.Equal(20_000m, AllocationTargets.SpendableCash(40_000m, "taxable", plan));
        Assert.Equal(20_000m, AllocationTargets.SpendableCash(40_000m, null, plan));
        Assert.Equal(40_000m, AllocationTargets.SpendableCash(40_000m, "pretax", plan));   // IRA cash isn't the bucket
        Assert.Equal(40_000m, AllocationTargets.SpendableCash(40_000m, "taxable", null));  // no plan: nothing reserved
        Assert.Equal(0m, AllocationTargets.SpendableCash(40_000m, "taxable", plan with { ReservedShare = 1 }));
        Assert.Contains("2-year cash bucket", AllocationTargets.ReserveNote(plan));
    }

    // ---- A1: the cash rules follow the bucket ----

    [Fact]
    public void Short_bucket_agrees_with_the_plan_instead_of_saying_too_much_cash()
    {
        var input = new ConcernInput
        {
            Today = Today,
            Accounts = [Acct("Brokerage", "taxable", Fund("VTI", 60_000), Fund("BND", 30_000), Cash("SPAXX", 10_000))],
            Plan = Plan(new(55, 30, 15), new(60, 30, 10), years: 3, covered: 1.6),
        };
        var list = PortfolioConcerns.Evaluate(input);
        var c = Assert.Single(list, x => x.Id == "cash-bucket");
        Assert.Contains("1.6 of 3 years", c.Title);
        Assert.Contains("3-year", c.Recommendation + c.Detail);
        Assert.DoesNotContain("$", c.Title + c.Detail + c.Recommendation); // household figures: percent and years only
        Assert.DoesNotContain(list, x => x.Id == "cash-excess");
    }

    [Fact]
    public void Too_much_cash_is_measured_against_the_bucket()
    {
        var input = new ConcernInput
        {
            Today = Today,
            Accounts = [Acct("Brokerage", "taxable", Fund("VTI", 50_000), Cash("SPAXX", 40_000), Fund("BND", 10_000))],
            Plan = Plan(new(55, 30, 15), new(50, 10, 40), years: 2, covered: 5),
        };
        var c = Assert.Single(PortfolioConcerns.Evaluate(input), x => x.Id == "cash-excess");
        Assert.Contains("40%", c.Title);
        Assert.Contains("15%", c.Title);
        Assert.Contains("2-year cash bucket", c.Recommendation);
        Assert.Contains("Target: stocks 55% · bonds 30% · cash 15%", c.Detail);
        // Without the plan, the same holdings are judged against the 5% reserve.
        var noPlan = Assert.Single(PortfolioConcerns.Evaluate(input with { Plan = null }), x => x.Id == "cash-excess");
        Assert.Contains("5%", noPlan.Title);
    }

    [Fact]
    public void Maturing_cds_stay_in_the_bucket_and_sweep_cash_keeps_it()
    {
        var input = new ConcernInput
        {
            Today = Today,
            Accounts = [Acct("Brokerage", "taxable", Fund("VTI", 50_000), Cd("BANKCD", 20_000, Today.AddDays(20), 4.5m), Cash("CASH", 20_000, 0.5m))],
            Plan = Plan(new(55, 25, 20), new(50, 10, 40), years: 2, covered: 3),
        };
        var list = PortfolioConcerns.Evaluate(input);
        var cd = Assert.Single(list, x => x.Id == "cd-maturing-30");
        Assert.Contains("2-year cash bucket", cd.Recommendation);
        Assert.Contains("Don't move it into stocks", cd.Recommendation);
        Assert.Contains(cd.Options, o => o.Label == "Roll into a 2027 rung" || o.Label == "Roll into a 2028 rung");
        var sweep = Assert.Single(list, x => x.Id == "cash-drag");
        Assert.Contains("Keep the cash", sweep.Recommendation);
        Assert.Contains("Treasury money-market", sweep.Recommendation);
    }

    // ---- A2: one tax-loss rule ----

    [Fact]
    public void Concern_tax_loss_is_the_year_end_harvest_rule()
    {
        var accounts = new[]
        {
            Acct("Brokerage", "taxable", Stock("ABC", 8_000, 12_000, Today.AddMonths(-6)), Stock("XYZ", 9_500, 10_000), Fund("VOO", 40_000, 45_000)),
            Acct("IRA", "pretax", Fund("VOO", 10_000)),
        };
        var rates = TaxRates.FromMarginal(0.32, 0.24);
        var list = PortfolioConcerns.Evaluate(new ConcernInput { Today = Today, Accounts = accounts, Rates = rates });
        var tlh = Assert.Single(list, x => x.Id.StartsWith("tlh-", StringComparison.Ordinal));
        var cands = TaxHarvest.Candidates(PortfolioConcerns.HarvestPositions(accounts), Today, rates).Where(TaxHarvest.WorthRaising).ToList();
        // XYZ's $500 loss isn't worth a card; ABC (short-term) and VOO are.
        Assert.Equal(["VOO", "ABC"], cands.Select(c => c.Symbol).ToArray());
        Assert.Equal(cands.Sum(c => c.Loss), tlh.Magnitude);
        Assert.Contains("short-term", tlh.Detail);
        Assert.Contains("your plan's rates", tlh.Detail);
        Assert.Contains("Worth about " + PortfolioAnalytics.ShortMoney(cands.Sum(c => c.TaxSaved)), tlh.Detail);
        // The replacement comes from the harvest's map (VOO → VTI).
        Assert.Contains("VTI for VOO", tlh.Recommendation);
        // Assumed rates are labelled.
        var assumed = Assert.Single(PortfolioConcerns.Evaluate(new ConcernInput { Today = Today, Accounts = accounts }), x => x.Id.StartsWith("tlh-", StringComparison.Ordinal));
        Assert.Contains("assumed rates", assumed.Detail);
    }

    [Fact]
    public void Plan_tax_loss_uses_the_same_candidates_and_rates()
    {
        var rates = TaxRates.FromMarginal(0.30, 0.22);
        var accounts = new List<AccountBalance>
        {
            new("t", "Brokerage", TaxTypes.Taxable, 0, 60_000, 63_000, 0.8, 0.1, 0.1, 0,
                [new HoldingLot("VXUS", "Intl", "stock", 20_000, 26_000, "intl", 200), new HoldingLot("VTI", "Total", "stock", 40_000, 37_000, "us", 400)], true),
            new("i", "IRA", TaxTypes.PreTax, 0, 50_000, null, 0.6, 0.2, 0.2, 0, [new HoldingLot("IXUS", "Intl", "stock", 50_000, 50_000, "intl", 500)], true),
        };
        var tlh = Assert.Single(Advisor.TaxLossFor(accounts, Today, rates));
        var c = Assert.Single(TaxHarvest.Candidates(Advisor.HarvestPositions(accounts), Today, rates), TaxHarvest.WorthRaising);
        Assert.Equal("VXUS", tlh.Symbol);
        Assert.Equal((double)c.Loss, tlh.Loss);
        Assert.Equal((double)c.TaxSaved, tlh.TaxValue);
        Assert.Contains("IXUS", tlh.Note); // the harvest's replacement
    }

    // ---- A3 + the shared target: Concerns and the plan return the same numbers ----

    private static (PlanResult Plan, List<AccountBalance> Accounts) RunPlan()
    {
        var p = RetirementFixtures.Couple();
        p.Primary.RetireAge = 60; p.Spouse!.RetireAge = 58; // both retire in 2028: the bucket applies now
        p.Strategy.BucketYears = 3;
        var accounts = RetirementFixtures.Accounts();
        accounts[2] = accounts[2] with
        {
            Holdings = [.. accounts[2].Holdings, new HoldingLot("SGOV", "T-bills", "stock", 20_000, 20_000, "bonds"),
                        new HoldingLot("CD27", "Bank CD", "fixed", 30_000, 30_000, "bonds", Maturity: Today.AddYears(1))],
        };
        return (Planner.Run(p, accounts, Today, new PlanOptions { Paths = 400, ComparePaths = 150, Quick = true }), accounts);
    }

    [Fact]
    public void Concerns_and_the_plan_show_the_same_target_and_mix()
    {
        var (r, _) = RunPlan();
        var a = r.Allocation;
        Assert.True(r.Bucket.Active);
        Assert.Equal("bucket", a.CashBasis);
        Assert.Equal(100, a.TargetStocks + a.TargetBonds + a.TargetCash, 1);
        Assert.Equal(a.Glide[0].StockPct, a.TargetStocks, 1);
        // The bucket's T-bills and short CD in taxable count as cash, on the plan's own base.
        Assert.Equal(Math.Round(r.Bucket.CashNow), Math.Round(RetirementFixtures.Accounts()[3].Value + 50_000 + 50_000), 0);
        var plan = PlanAllocations.From(r)!;
        var input = new ConcernInput
        {
            Today = Today, Plan = plan,
            Accounts = [Acct("Brokerage", "taxable", Fund("VTI", 300_000), Fund("BND", 50_000), Cash("SPAXX", 50_000))],
        };
        var mix = PortfolioConcerns.Mix(input);
        Assert.Equal(new AllocationMix(a.TargetStocks, a.TargetBonds, a.TargetCash), mix.Target);
        Assert.Equal(new AllocationMix(Math.Round(a.Us + a.Intl, 1), a.Bonds, a.Cash), mix.Current);
        Assert.Equal(a.TargetLine, mix.TargetLine);
        Assert.StartsWith("Target: ", a.TargetLine);
        Assert.Contains($"cash = your 3-year bucket", a.TargetLine);
        // The Stocks-only mix is the second line, not the comparison.
        Assert.Equal(75, mix.StocksOnly.Stocks, 1);
    }

    [Fact]
    public void Allocation_concern_and_drift_card_quote_the_same_number()
    {
        var target = new AllocationMix(60, 30, 10);
        var current = new AllocationMix(40, 40, 20);
        var input = new ConcernInput
        {
            Today = Today, Plan = Plan(target, current, years: 2, covered: 3),
            // Stocks alone look stock-heavy; the household (as the plan counts it) is defensive.
            Accounts = [Acct("Brokerage", "taxable", Fund("VTI", 90_000), Cash("SPAXX", 10_000))],
        };
        var c = Assert.Single(PortfolioConcerns.Evaluate(input), x => x.Id == "allocation");
        Assert.Contains("40% stocks vs ~60%", c.Title);
        Assert.Contains("In Stocks alone: stocks 90%", c.Detail);
        Assert.Contains("leave the bucket alone", c.Recommendation);

        var r = new PlanResult { Ready = true };
        r.Household.People.Add(new PersonInfo { Name = "A", Age = 70, RetireAge = 65, BirthYear = 1956, ClaimAge = 70 });
        r.Allocation = new AllocationOut { Us = 32, Intl = 8, Bonds = 40, Cash = 20, Glide = [new GlidePoint { Age = 70, StockPct = 60 }], TargetStocks = 60, TargetBonds = 30, TargetCash = 10, Note = "drift" };
        var card = Assert.Single(RetirementCards.Due(r, new RetirementProfile { Estate = new EstateProfile { BeneficiariesReviewed = Today } }, Today), x => x.Key.StartsWith("drift-", StringComparison.Ordinal));
        Assert.Contains("stocks 40% vs 60% target", card.Title);
    }

    // ---- A4: no duplicate Workstream cards ----

    [Fact]
    public void Advice_sent_by_one_side_covers_the_other_for_30_days()
    {
        var now = new DateTime(2026, 12, 6, 12, 0, 0);
        Assert.Equal(AdviceOverlap.TaxLoss, AdviceOverlap.KindOfConcern("tlh-brokerage"));
        Assert.Equal(AdviceOverlap.Allocation, AdviceOverlap.KindOfConcern("allocation"));
        Assert.Equal(AdviceOverlap.CashBucket, AdviceOverlap.KindOfConcern("cash-bucket"));
        Assert.Null(AdviceOverlap.KindOfConcern("conc-LMT"));
        Assert.Equal(AdviceOverlap.TaxLoss, AdviceOverlap.KindOfCard("tlh-2026"));
        Assert.Equal(AdviceOverlap.Allocation, AdviceOverlap.KindOfCard("drift-2026-q4"));
        Assert.Equal(AdviceOverlap.CashBucket, AdviceOverlap.KindOfCard("bucket-2026-12"));
        Assert.Null(AdviceOverlap.KindOfCard("roth-2026"));

        var cards = AdviceOverlap.FromCards(new Dictionary<string, DateTime> { ["tlh-2026"] = now.AddDays(-10), ["drift-2026-q3"] = now.AddDays(-40), ["roth-2026"] = now.AddDays(-1) }).ToList();
        var cover = AdviceOverlap.CoveredBy(AdviceOverlap.KindOfConcern("tlh-brokerage"), AdviceOverlap.ByInsights, cards, now);
        Assert.NotNull(cover);
        Assert.Equal(AdviceOverlap.ByPlanner, cover!.By);
        // Older than 30 days, or a different kind: not covered.
        Assert.Null(AdviceOverlap.CoveredBy(AdviceOverlap.Allocation, AdviceOverlap.ByInsights, cards, now));
        Assert.Null(AdviceOverlap.CoveredBy(null, AdviceOverlap.ByInsights, cards, now));
        // A side's own sends never block itself.
        Assert.Null(AdviceOverlap.CoveredBy(AdviceOverlap.TaxLoss, AdviceOverlap.ByPlanner, cards, now));
        // And the other way: a concern sent last week skips the planner's card.
        var concerns = AdviceOverlap.FromConcerns(new Dictionary<string, DateTime> { ["allocation"] = now.AddDays(-7), ["conc-LMT"] = now }).ToList();
        Assert.Single(concerns);
        Assert.NotNull(AdviceOverlap.CoveredBy(AdviceOverlap.KindOfCard("drift-2026-q4"), AdviceOverlap.ByPlanner, concerns, now));
    }

    // ---- A5: pitches and options don't spend the bucket ----

    [Fact]
    public void Pitch_funding_never_spends_the_bucket()
    {
        var h = new List<PitchHolding>
        {
            new("SPAXX", HoldingKinds.Cash, SectorMap.Cash, 12_000), new("NVDA", HoldingKinds.Stock, "Technology", 30_000, Single: true), new("VTI", HoldingKinds.Stock, SectorMap.BroadUs, 58_000),
        };
        var g = PitchRules.Gaps(h, "taxable");
        Assert.Equal("cash", PitchRules.Funding(h, g, 5).Source);
        var (src, text) = PitchRules.Funding(h, g, 5, reservedPct: g.CashPct, reserveNote: "cash in taxable and cash accounts is your plan's 2-year cash bucket");
        Assert.Equal("NVDA", src);
        Assert.Contains("held back", text);
        Assert.Contains("2-year cash bucket", text);
        // Half reserved still leaves enough for a small pitch.
        Assert.Equal("cash", PitchRules.Funding(h, g, 3, reservedPct: g.CashPct / 2).Source);
    }

    // ---- Goal B: the user is the advisor ----

    [Fact]
    public void Nothing_tells_the_user_to_consult_a_professional()
    {
        var (r, _) = RunPlan();
        string[] words = ["CPA", "attorney", "fiduciary", "tax advisor", "tax professional", "financial advisor", "not tax", "not investment", "not legal"];
        Assert.All(words, w => Assert.DoesNotContain(w, Planner.Disclaimer, StringComparison.OrdinalIgnoreCase));
        string Doc(string t) => t.Replace("power of attorney", "POA", StringComparison.OrdinalIgnoreCase); // a document's name, not a referral
        Assert.All(r.Recommendations, x => { Assert.Null(x.Consult); Assert.All(words, w => Assert.DoesNotContain(w, Doc(x.Detail + x.Title), StringComparison.OrdinalIgnoreCase)); });
        Assert.All(r.Actions, x => { Assert.Null(x.Consult); Assert.All(words, w => Assert.DoesNotContain(w, x.Detail, StringComparison.OrdinalIgnoreCase)); });
        Assert.All(RetirementCards.Due(r, RetirementFixtures.Couple(), Today), card => Assert.All(words, w => Assert.DoesNotContain(w, card.Body, StringComparison.OrdinalIgnoreCase)));
        var concerns = PortfolioConcerns.Evaluate(new ConcernInput
        {
            Today = Today,
            Accounts = [Acct("Brokerage", "taxable", Stock("LMT", 40_000, 10_000), Stock("ABC", 5_000, 12_000), Fund("VOO", 55_000))],
        });
        Assert.All(concerns, c => Assert.All(["CPA", "attorney", "fiduciary", "advisor"], w => Assert.DoesNotContain(w, c.Detail + c.Recommendation, StringComparison.OrdinalIgnoreCase)));
        var harvest = TaxHarvest.Evaluate(new HarvestInput { Today = Today, AnyTagged = true });
        Assert.All(TaxHarvest.Replacements.Values, v => Assert.DoesNotContain("CPA", v.Note));
        Assert.DoesNotContain("CPA", harvest.Why);
    }
}
