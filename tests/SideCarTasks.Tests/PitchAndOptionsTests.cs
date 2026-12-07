using SideCarTasks;
using SideCarTasks.Retirement;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>The weekly stock pitch rules (eligibility, schedule, gaps, checks, fit, size, funding, risk impact, replies,
/// scorecard) and the options math / ideas (Black-Scholes, implied vol, IV rank, payoff, strategy builders, flags,
/// ranking, outcomes).</summary>
public class PitchAndOptionsTests
{
    private static readonly DateOnly Today = new(2026, 12, 7); // a Monday

    // ---- Pitch: eligibility and schedule ----

    [Theory]
    [InlineData(true, "pretax", "Fidelity 401(k)", PitchEligibility.EmployerPlan)]
    [InlineData(true, "roth", "Roth 401k", PitchEligibility.EmployerPlan)]
    [InlineData(false, null, "Company 403(b)", PitchEligibility.EmployerPlan)]
    [InlineData(true, "pretax", "Rollover IRA", PitchEligibility.Eligible)]
    [InlineData(true, "taxable", "Joint brokerage", PitchEligibility.Eligible)]
    [InlineData(false, null, "Joint brokerage", PitchEligibility.NeedsTag)]
    [InlineData(true, "cash", "Savings", PitchEligibility.Empty)]
    public void Eligibility_skips_employer_plans_and_asks_for_tags(bool tagged, string? tax, string name, PitchEligibility expected) =>
        Assert.Equal(expected, PitchRules.Eligibility(tagged, tax, name, 5));

    [Fact]
    public void Eligibility_empty_account() => Assert.Equal(PitchEligibility.Empty, PitchRules.Eligibility(true, "taxable", "Brokerage", 0));

    [Fact]
    public void Schedule_spreads_accounts_over_the_week_and_catches_up()
    {
        var days = PitchRules.ParseDays("mon,tue,wed,thu,fri");
        Assert.Equal(DayOfWeek.Monday, PitchRules.SlotFor(0, 3, days));
        Assert.Equal(DayOfWeek.Wednesday, PitchRules.SlotFor(1, 3, days));
        Assert.Equal(DayOfWeek.Friday, PitchRules.SlotFor(2, 3, days));
        Assert.Equal(DayOfWeek.Wednesday, PitchRules.SlotFor(0, 1, days));
        var accounts = new[] { "pf_c", "pf_a", "pf_b" };
        var none = new Dictionary<string, string>();
        Assert.Equal(["pf_a"], PitchRules.DueToday(accounts, Today, none, days));                    // Monday: first slot
        Assert.Equal(["pf_a", "pf_b"], PitchRules.DueToday(accounts, Today.AddDays(2), none, days)); // Wednesday, Monday's missed
        var week = PitchRules.WeekKey(Today);
        var done = new Dictionary<string, string> { ["pf_a"] = week, ["pf_b"] = week };
        Assert.Equal(["pf_c"], PitchRules.DueToday(accounts, Today.AddDays(4), done, days));
        Assert.Empty(PitchRules.DueToday(accounts, Today.AddDays(1), done, days)); // Tuesday: pf_c's slot is Friday
        // Last week's pitch doesn't count this week.
        Assert.Equal(["pf_a"], PitchRules.DueToday(accounts, Today, new Dictionary<string, string> { ["pf_a"] = PitchRules.WeekKey(Today.AddDays(-7)) }, days));
    }

    [Fact]
    public void WeekKey_is_iso() => Assert.Equal("2026-W50", PitchRules.WeekKey(Today));

    // ---- Pitch: gaps, checks, fit ----

    private static List<PitchHolding> TechHeavy() =>
    [
        new("NVDA", HoldingKinds.Stock, "Technology", 40_000, 120, 0.1, true),
        new("MSFT", HoldingKinds.Stock, "Technology", 30_000, 40, 0.8, true),
        new("VOO", HoldingKinds.Stock, SectorMap.BroadUs, 20_000, 30, 1.3, false),
        new("CASH", HoldingKinds.Cash, SectorMap.Cash, 10_000),
    ];

    [Fact]
    public void Gaps_look_through_broad_funds_and_flag_over_and_under()
    {
        var g = PitchRules.Gaps(TechHeavy(), "taxable");
        Assert.Equal(10, g.CashPct);
        Assert.Equal(90, g.EquityPct);
        var tech = g.Sectors.Single(s => s.Sector == "Technology");
        Assert.True(tech.Weight > 80);
        Assert.Contains("Technology", g.Overweight);
        Assert.Contains("Healthcare", g.Underweight);
        Assert.Contains("Taxable", g.TaxLocation);
    }

    private static PitchCheckContext Ctx(string? tax = "taxable", List<PitchPast>? history = null, List<PitchHeld>? held = null) =>
        new("pf_a", tax, held ?? [new("pf_a", "NVDA", 120, "taxable"), new("pf_a", "VOO", 30, "taxable"), new("pf_b", "IVV", -8, "taxable")],
            history ?? [], Today, PitchRules.Gaps(TechHeavy(), tax));

    [Fact]
    public void Checks_pass_a_liquid_gap_filler()
    {
        var c = new PitchCandidate("UNH", "Healthcare", 500m, 4_000_000, true, 1.6, "stock");
        Assert.Empty(PitchRules.Problems(c, Ctx()));
        Assert.True(PitchRules.FitScore(c, Ctx().Gaps, "taxable") > PitchRules.FitScore(new PitchCandidate("AMD", "Technology", 150m, 50_000_000, true, 0, "stock"), Ctx().Gaps, "taxable"));
    }

    [Fact]
    public void Checks_refuse_overlap_wash_sales_overweight_thin_and_recent()
    {
        Assert.Contains(PitchRules.Problems(new PitchCandidate("SPY", SectorMap.BroadUs, 600m, 60_000_000, true, 1.2, "etf"), Ctx()), p => p.Contains("already held"));
        // IVV is held at a loss in a taxable account: buying VOO-family SPY would wash it.
        Assert.Contains(PitchRules.Problems(new PitchCandidate("SPY", SectorMap.BroadUs, 600m, 60_000_000, true, 1.2, "etf"), Ctx()), p => p.Contains("wash-sale"));
        Assert.Contains(PitchRules.Problems(new PitchCandidate("AMD", "Technology", 150m, 50_000_000, true, 0, "stock"), Ctx()), p => p.Contains("overweight"));
        Assert.Contains(PitchRules.Problems(new PitchCandidate("TINY", "Healthcare", 12m, 50_000, true, 0, "stock"), Ctx()), p => p.Contains("thin trading"));
        Assert.Contains(PitchRules.Problems(new PitchCandidate("PENNY", "Healthcare", 2m, 50_000_000, true, 0, "stock"), Ctx()), p => p.Contains("price under"));
        Assert.Equal(["doesn't quote on Tradier"], PitchRules.Problems(new PitchCandidate("ZZZZ", null, null, null, false), Ctx()));
        var passed = new List<PitchPast> { new("UNH", "pf_b", Today.AddDays(-40), "pass") };
        Assert.Contains(PitchRules.Problems(new PitchCandidate("UNH", "Healthcare", 500m, 4_000_000, true, 1.6, "stock"), Ctx(history: passed)), p => p.Contains("passed"));
        var pitched = new List<PitchPast> { new("UNH", "pf_b", Today.AddDays(-20), "open") };
        Assert.Contains(PitchRules.Problems(new PitchCandidate("UNH", "Healthcare", 500m, 4_000_000, true, 1.6, "stock"), Ctx(history: pitched)), p => p.Contains("pitched recently"));
        var old = new List<PitchPast> { new("UNH", "pf_b", Today.AddDays(-200), "pass") };
        Assert.Empty(PitchRules.Problems(new PitchCandidate("UNH", "Healthcare", 500m, 4_000_000, true, 1.6, "stock"), Ctx(history: old)));
    }

    [Fact]
    public void Checks_respect_tax_location()
    {
        Assert.Contains(PitchRules.Problems(new PitchCandidate("O", "Real Estate", 55m, 5_000_000, true, 5.6, "stock"), Ctx("taxable")), p => p.Contains("tax-inefficient"));
        Assert.DoesNotContain(PitchRules.Problems(new PitchCandidate("O", "Real Estate", 55m, 5_000_000, true, 5.6, "stock"), Ctx("pretax")), p => p.Contains("tax-inefficient"));
        Assert.Contains(PitchRules.Problems(new PitchCandidate("EPD", "Energy", 30m, 100_000_000, true, 7, "stock", "Midstream / MLPs"), Ctx("roth")), p => p.Contains("UBTI"));
        // Income fits an IRA better than a taxable account.
        var g = Ctx().Gaps;
        Assert.True(PitchRules.FitScore(new PitchCandidate("VZ", "Communication Services", 40m, 1, true, 6.5), g, "pretax") > PitchRules.FitScore(new PitchCandidate("VZ", "Communication Services", 40m, 1, true, 6.5), g, "taxable"));
    }

    // ---- Pitch: size, funding, risk ----

    [Fact]
    public void Size_scales_to_the_gap_and_volatility()
    {
        Assert.Equal((5.0, 2.5), PitchRules.Size(9, 25, single: true));
        Assert.Equal((3.0, 1.5), PitchRules.Size(9, 55, single: true));
        Assert.Equal((2.0, 1.0), PitchRules.Size(0.5, 20, single: true));
        Assert.Equal((8.0, 4.0), PitchRules.Size(12, 15, single: false));
    }

    [Fact]
    public void Funding_uses_cash_then_trims_the_overweight_name()
    {
        var h = TechHeavy();
        var g = PitchRules.Gaps(h, "taxable");
        Assert.Equal("cash", PitchRules.Funding(h, g, 5).Source);
        var (src, text) = PitchRules.Funding(h, g, 9);
        Assert.Equal("NVDA", src);
        Assert.Contains("overweight Technology", text);
    }

    [Fact]
    public void Risk_impact_compares_before_and_after()
    {
        var spy = Series(1, 1, 0.002);
        var input = new RiskInput(
        [
            new RiskAsset("NVDA", HoldingKinds.Stock, "US stocks", 60_000, Series(2, 1.8, 0.03)),
            new RiskAsset("CASH", HoldingKinds.Cash, "Cash", 40_000, []),
        ], spy, Today);
        var defensive = new RiskAsset("XLV", HoldingKinds.Stock, "US stocks", 0, Series(3, 0.6, 0.006));
        var r = PitchRules.RiskImpact(input, defensive, "NVDA", 20_000);
        Assert.NotNull(r);
        Assert.True(r!.VolAfter < r.VolBefore, $"{r.VolBefore} -> {r.VolAfter}");
        Assert.True(r.CandidateWeight is > 19 and < 21);
        var fromCash = PitchRules.RiskImpact(input, defensive, "cash", 20_000)!;
        Assert.True(fromCash.VolAfter > fromCash.VolBefore);
    }

    private static List<(DateOnly Date, decimal Close)> Series(int seed, double beta, double idio)
    {
        var market = new Random(1);
        var own = new Random(seed);
        var list = new List<(DateOnly, decimal)>();
        var p = 100.0;
        var d = Today.AddDays(-420);
        for (var i = 0; i < 300; i++)
        {
            d = d.AddDays(1);
            while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(1);
            p *= Math.Exp(0.0003 + beta * (market.NextDouble() - 0.5) * 0.02 + (own.NextDouble() - 0.5) * idio);
            list.Add((d, (decimal)Math.Round(p, 4)));
        }
        return list;
    }

    // ---- Pitch: replies, lessons, scorecard ----

    [Fact]
    public void Proposals_parse_symbols_in_order_without_duplicates()
    {
        var p = PitchRules.ParseProposals("""Here: {"candidates":[{"symbol":"unh","why":"healthcare gap"},{"symbol":"UNH","why":"dup"},{"symbol":"bad symbol!","why":"x"},{"symbol":"XLV","why":"fund"}]}""");
        Assert.Equal(["UNH", "XLV"], p.Select(x => x.Symbol));
        Assert.Equal("healthcare gap", p[0].Why);
        Assert.Empty(PitchRules.ParseProposals("no json"));
    }

    [Fact]
    public void Pitch_parses_masks_totals_and_normalizes_probabilities()
    {
        var reply = """
            {"name":"UnitedHealth","thesis":"Healthcare gap at a trough multiple","fit":"Your account is worth $1,263,412 and has no healthcare",
             "valuation":"13x forward","catalysts":[{"when":"Jan 15","what":"Q4 results"}],
             "bull":{"target":650,"probability":30,"thesis":"margins recover"},"base":{"target":560,"probability":50,"thesis":"steady"},"bear":{"target":420,"probability":30,"thesis":"MA cuts"},
             "risks":"policy","wrongIf":"medical cost ratio keeps rising","sizePct":4,"entryPlan":"two tranches","funding":"cash",
             "sources":[{"title":"10-Q","url":"https://www.sec.gov/x"},{"title":"bad","url":"javascript:x"}],"confidence":"HIGH"}
            """;
        var p = PitchRules.ParsePitch(reply, [1_263_412m])!;
        Assert.DoesNotContain("1,263,412", p.Fit);
        Assert.Contains("•••", p.Fit);
        Assert.Equal(3, p.Cases.Count);
        Assert.InRange(p.Cases.Sum(c => c.Probability ?? 0), 0.98, 1.02);
        Assert.Equal(4, p.SizePct);
        Assert.Single(p.Sources);
        Assert.Equal("high", p.Confidence);
        Assert.Null(PitchRules.ParsePitch("{\"thesis\":\"\"}", []));
    }

    [Fact]
    public void Lessons_put_passes_first()
    {
        var l = PitchRules.Lessons([new("AAA", "pf", Today.AddDays(-3), "buy"), new("BBB", "pf", Today.AddDays(-10), "pass", "Technology", "too pricey"), new("CCC", "pf", Today, "open")]);
        Assert.Equal(2, l.Count);
        Assert.StartsWith("Passed on BBB (Technology)", l[0]);
        Assert.Contains("too pricey", l[0]);
    }

    [Fact]
    public void Scorecard_measures_vs_spy()
    {
        var (r, s, e) = PitchRules.SincePitch(100m, 110m, 500m, 510m);
        Assert.Equal(10, r);
        Assert.Equal(2, s);
        Assert.Equal(8, e);
        Assert.Equal((null, null, null), PitchRules.SincePitch(0m, 110m, null, null));
        var score = PitchRules.Score([(10, 8, "buy"), (-5, -7, "pass"), (null, null, "open"), (3, 1, "watch")]);
        Assert.Equal(4, score.Count);
        Assert.Equal(3, score.Measured);
        Assert.Equal(67, score.HitRate);
        Assert.Equal(1, score.Bought);
        Assert.Equal(1, score.Passed);
        Assert.Equal(1, score.Open);
    }

    [Fact]
    public void Option_ids_round_trip()
    {
        Assert.Equal(("p_abc", "watch"), PitchRules.FromOptionId(PitchRules.OptionId("p_abc", "watch")));
        Assert.Null(PitchRules.FromOptionId("pitch:p_abc:sell"));
        Assert.Null(PitchRules.FromOptionId("todo:x:answer"));
        Assert.Equal(("o_1", "adjust"), OptionsIdeaRules.FromOptionId(OptionsIdeaRules.OptionId("o_1", "adjust")));
        Assert.Null(OptionsIdeaRules.FromOptionId("opt:o_1:buy"));
    }

    // ---- Options math ----

    [Fact]
    public void BlackScholes_matches_known_values_and_parity()
    {
        // Hull's textbook example: S=42, K=40, r=10%, sigma=20%, T=0.5 → call 4.76, put 0.81.
        Assert.Equal(4.76, OptionsMath.Price("call", 42, 40, 0.5, 0.10, 0.20), 2);
        Assert.Equal(0.81, OptionsMath.Price("put", 42, 40, 0.5, 0.10, 0.20), 2);
        var c = OptionsMath.Price("call", 100, 105, 0.25, 0.04, 0.3, 0.01);
        var p = OptionsMath.Price("put", 100, 105, 0.25, 0.04, 0.3, 0.01);
        Assert.Equal(c - p, 100 * Math.Exp(-0.01 * 0.25) - 105 * Math.Exp(-0.04 * 0.25), 6);
        var g = OptionsMath.Greeks("call", 42, 40, 0.5, 0.10, 0.20);
        Assert.Equal(0.779, g.Delta, 3);
        Assert.True(g.Theta < 0 && g.Vega > 0 && g.Gamma > 0);
        Assert.Equal(g.Delta - 1, OptionsMath.Greeks("put", 42, 40, 0.5, 0.10, 0.20).Delta, 6);
    }

    [Fact]
    public void ImpliedVol_inverts_the_price()
    {
        var price = OptionsMath.Price("put", 100, 95, 40 / 365.0, 0.04, 0.35);
        Assert.Equal(0.35, OptionsMath.ImpliedVol("put", price, 100, 95, 40 / 365.0, 0.04)!.Value, 4);
        Assert.Null(OptionsMath.ImpliedVol("call", 0.01, 100, 50, 0.1, 0.04)); // below intrinsic
    }

    [Fact]
    public void IvRank_needs_history_and_ranks()
    {
        Assert.Equal((null, null, 5), OptionsMath.IvRank([0.2, 0.3, 0.25, 0.22, 0.28], 0.3));
        var hist = Enumerable.Range(0, 30).Select(i => 0.20 + i * 0.01).ToList(); // 0.20 .. 0.49
        var (rank, pct, days) = OptionsMath.IvRank(hist, 0.40);
        Assert.Equal(30, days);
        Assert.Equal(69, rank);
        Assert.Equal(67, pct);
        var kept = OptionsMath.RememberIv([new IvDay(Today, 0.2)], new IvDay(Today, 0.25));
        Assert.Single(kept);
        Assert.Equal(0.25, kept[0].Iv);
    }

    [Fact]
    public void Liquidity_filter()
    {
        Assert.True(OptionsMath.Liquid(new OptionQuote("X", "call", 100, Today, 2.00m, 2.10m, null, 50, 500)));
        Assert.False(OptionsMath.Liquid(new OptionQuote("X", "call", 100, Today, 1.00m, 1.40m, null, 50, 500))); // 33% wide
        Assert.False(OptionsMath.Liquid(new OptionQuote("X", "call", 100, Today, 2.00m, 2.10m, null, 50, 20)));  // thin OI
        Assert.True(OptionsMath.Liquid(new OptionQuote("X", "call", 100, Today, 0.10m, 0.14m, null, 5, 300)));   // a nickel wide
    }

    // ---- Options ideas ----

    private static List<OptionQuote> Chain(decimal spot, DateOnly exp, double iv = 0.30)
    {
        var list = new List<OptionQuote>();
        var t = (exp.DayNumber - Today.DayNumber) / 365.0;
        for (var k = spot * 0.7m; k <= spot * 1.3m; k += 2.5m)
            foreach (var type in new[] { "call", "put" })
            {
                var price = (decimal)OptionsMath.Price(type, (double)spot, (double)k, t, 0.04, iv);
                if (price < 0.05m) continue;
                var bid = Math.Round(price * 0.98m, 2);
                var ask = Math.Round(price * 1.02m + 0.01m, 2);
                list.Add(OptionsIdeaRules.WithGreeks(new OptionQuote($"X{type}{k}", type, Math.Round(k, 2), exp, bid, ask, null, 100, 1000), spot, Today, 0.04, 0));
            }
        return list;
    }

    [Fact]
    public void Expiration_pick_prefers_about_38_days()
    {
        var exps = new[] { Today.AddDays(4), Today.AddDays(32), Today.AddDays(39), Today.AddDays(67) };
        Assert.Equal(Today.AddDays(39), OptionsIdeaRules.PickExpiration(exps, Today));
        Assert.Null(OptionsIdeaRules.PickExpiration([Today.AddDays(5), Today.AddDays(90)], Today));
    }

    [Fact]
    public void Covered_call_metrics()
    {
        var exp = Today.AddDays(38);
        var ctx = new OptionIdeaContext("LMT", 100m, 0.30, 0.04, 0, Today, CostPerShare: 70m, SharesHeld: 250, AccountValue: 500_000);
        var idea = OptionsIdeaRules.BuildCoveredCall(ctx, Chain(100m, exp), exp)!;
        Assert.Equal(2, idea.Contracts);
        var call = idea.Legs.Single(l => l.Type == "call");
        Assert.True(call.Strike > 100m && call.Quantity == -2);
        var m = idea.Metrics;
        Assert.Equal(call.Premium, m.NetPremium);
        Assert.Equal(Math.Round((call.Strike - 100m + call.Premium) * 200, 0), m.MaxProfit);
        Assert.Equal(Math.Round((100m - call.Premium) * 200, 0), m.MaxLoss);
        Assert.Single(m.Breakevens);
        Assert.Equal(100m - call.Premium, m.Breakevens[0], 1);
        Assert.InRange(m.Assignment!.Value, 15, 40);
        Assert.InRange(m.Pop, 50, 80);
        Assert.Equal(Math.Round(m.YieldPct!.Value * 365 / 38, 1), m.AnnualizedPct!.Value, 0);
        Assert.Equal(4, idea.CollateralPctOfAccount); // 2 × 100 × $100 of $500K
        Assert.Contains("Caps LMT upside", idea.Fit);
        Assert.InRange(m.NetDelta, 100, 200); // 200 shares less the short calls' delta
    }

    [Fact]
    public void Cash_secured_put_is_funded_by_cash()
    {
        var exp = Today.AddDays(38);
        var ctx = new OptionIdeaContext("UNH", 100m, 0.30, 0.04, 0, Today, AccountCash: 25_000, AccountValue: 200_000);
        var idea = OptionsIdeaRules.BuildCashSecuredPut(ctx, Chain(100m, exp), exp)!;
        var put = idea.Legs.Single();
        Assert.True(put.Strike < 100m);
        Assert.Equal((int)Math.Floor(20_000m / (put.Strike * 100)), idea.Contracts); // 10% of the account caps it below the cash
        Assert.Equal(Math.Round(put.Premium * 100 * idea.Contracts, 0), idea.Metrics.MaxProfit);
        Assert.Equal(Math.Round((put.Strike - put.Premium) * 100 * idea.Contracts, 0), idea.Metrics.MaxLoss);
        Assert.Equal(put.Strike * 100 * idea.Contracts, idea.Metrics.Capital);
        Assert.Null(OptionsIdeaRules.BuildCashSecuredPut(ctx with { AccountCash = 500 }, Chain(100m, exp), exp));
    }

    [Fact]
    public void Collar_and_spread_have_defined_risk()
    {
        var exp = Today.AddDays(38);
        var ctx = new OptionIdeaContext("AAPL", 100m, 0.30, 0.04, 0, Today, CostPerShare: 40m, SharesHeld: 100, AccountCash: 50_000, AccountValue: 400_000);
        var collar = OptionsIdeaRules.BuildCollar(ctx, Chain(100m, exp), exp)!;
        var put = collar.Legs.Single(l => l.Type == "put");
        var call = collar.Legs.Single(l => l.Type == "call");
        Assert.True(put.Strike < 100m && call.Strike > 100m);
        Assert.Equal(Math.Round((100m - put.Strike - collar.Metrics.NetPremium) * 100, 0), collar.Metrics.MaxLoss);
        Assert.Equal(Math.Round((call.Strike - 100m + collar.Metrics.NetPremium) * 100, 0), collar.Metrics.MaxProfit);
        Assert.InRange(OptionsIdeaRules.Score(collar), 0, 12);
        var spread = OptionsIdeaRules.BuildBullPutSpread(ctx, Chain(100m, exp), exp)!;
        Assert.True(OptionsIdeaRules.Score(spread) < 25, "spreads are weighted down");
        var sp = spread.Legs.Single(l => l.Quantity < 0);
        var lp = spread.Legs.Single(l => l.Quantity > 0);
        var credit = sp.Premium - lp.Premium;
        Assert.Equal(Math.Round(credit * 100 * spread.Contracts, 0), spread.Metrics.MaxProfit);
        Assert.Equal(Math.Round((sp.Strike - lp.Strike - credit) * 100 * spread.Contracts, 0), spread.Metrics.MaxLoss);
        Assert.Equal(sp.Strike - credit, spread.Metrics.Breakevens.Single(), 1);
    }

    [Fact]
    public void Levels_and_tax_types_limit_strategies()
    {
        Assert.Equal([OptionsIdeaRules.CoveredCall, OptionsIdeaRules.CashSecuredPut], OptionsIdeaRules.Allowed(null, "roth"));
        Assert.Contains(OptionsIdeaRules.Collar, OptionsIdeaRules.Allowed(2, "taxable"));
        Assert.DoesNotContain(OptionsIdeaRules.BullPutSpread, OptionsIdeaRules.Allowed(2, "taxable"));
        Assert.Contains(OptionsIdeaRules.BullPutSpread, OptionsIdeaRules.Allowed(3, "pretax"));
        Assert.False(OptionsIdeaRules.Permitted(OptionsIdeaRules.Collar, 1, "taxable"));
        Assert.False(OptionsIdeaRules.Permitted("naked", 4, "roth"));
    }

    [Fact]
    public void Flags_events_and_early_assignment()
    {
        var exp = Today.AddDays(38);
        var ctx = new OptionIdeaContext("XOM", 100m, 0.30, 0.04, 0.035, Today, SharesHeld: 100, AccountValue: 100_000,
            ExDividend: Today.AddDays(20), DividendAmount: 0.99m, Earnings: Today.AddDays(25));
        var legs = new List<OptionLeg> { new("stock", 100m, 1, 100m), new("call", 100m, -1, 0.80m) };
        var quotes = new List<OptionQuote> { new("C", "call", 100m, exp, 0.70m, 0.90m, null, 10, 500) };
        var flags = OptionsIdeaRules.Flags(OptionsIdeaRules.CoveredCall, ctx, exp, legs, quotes);
        Assert.Contains(flags, f => f.StartsWith("Earnings"));
        Assert.Contains(flags, f => f.StartsWith("Ex-dividend"));
        Assert.Contains(flags, f => f.StartsWith("Early assignment"));
        Assert.Contains(flags, f => f.Contains("spread"));
    }

    [Fact]
    public void Payoff_finds_breakevens_and_unlimited_sides()
    {
        // A long call: unlimited profit, loss limited to the premium.
        var (mp, ml, be, pop) = OptionsIdeaRules.Payoff([new OptionLeg("call", 100m, 1, 3m)], 100m, 0.3, 0.1);
        Assert.Null(mp);
        Assert.Equal(300m, ml);
        Assert.Equal(103m, be.Single());
        Assert.InRange(pop, 20, 45);
        // A short call alone: unlimited loss.
        Assert.Null(OptionsIdeaRules.Payoff([new OptionLeg("call", 100m, -1, 3m)], 100m, 0.3, 0.1).MaxLoss);
    }

    [Fact]
    public void PickTop_diversifies()
    {
        var ideas = new List<(string A, string S, string K, double Sc)>
        {
            ("a1", "AAA", "cc", 90), ("a1", "AAA", "collar", 85), ("a1", "BBB", "cc", 80), ("a1", "CCC", "csp", 70), ("a2", "DDD", "cc", 60),
        };
        var top = OptionsIdeaRules.PickTop(ideas, i => (i.A, i.S, i.K, i.Sc));
        Assert.Equal(3, top.Count);
        Assert.Equal(["AAA", "CCC", "DDD"], top.Select(t => t.S)); // one per symbol, ≤ 2 per account, strategies varied first
    }

    [Fact]
    public void Outcomes_at_expiry()
    {
        var cc = new List<OptionLeg> { new("stock", 100m, 1, 100m), new("call", 105m, -1, 2m) };
        var o1 = OptionsIdeaRules.Outcome(OptionsIdeaRules.CoveredCall, cc, 103m, 10_000m);
        Assert.Equal("Expired, kept the premium", o1.Result);
        Assert.Equal(200m, o1.PnL);
        var o2 = OptionsIdeaRules.Outcome(OptionsIdeaRules.CoveredCall, cc, 110m, 10_000m);
        Assert.Equal("Called away", o2.Result);
        Assert.Equal(-300m, o2.PnL); // the call's own P/L; the shares gained $5 up to the strike
        var csp = new List<OptionLeg> { new("put", 95m, -2, 1.5m) };
        var o3 = OptionsIdeaRules.Outcome(OptionsIdeaRules.CashSecuredPut, csp, 90m, 19_000m);
        Assert.Equal("Assigned the shares", o3.Result);
        Assert.Equal(-700m, o3.PnL);
    }

    [Fact]
    public void Rationales_parse_and_mask()
    {
        var r = OptionsIdeaRules.ParseRationales("""{"ideas":[{"id":"o_1","rationale":"Rich IV; account worth $812,000","recommendation":"ADJUST","adjust":"105 call","confidence":"low"},{"id":"o_2","recommendation":"yolo"}]}""", [812_000m]);
        Assert.Equal("adjust", r["o_1"].Recommendation);
        Assert.DoesNotContain("812,000", r["o_1"].Rationale);
        Assert.Equal("place", r["o_2"].Recommendation);
        Assert.Equal("medium", r["o_2"].Confidence);
    }
}
