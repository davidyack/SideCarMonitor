using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>The drill-down engines: risk budget, position scenarios, the CD ladder planner, year-end tax harvest,
/// the analyst reply parser and cost-basis imports.</summary>
public class DrilldownEngineTests
{
    private static readonly DateOnly Today = new(2026, 12, 4);

    /// <summary>Deterministic synthetic closes: a market factor plus idiosyncratic noise, scaled by beta / vol.</summary>
    private static List<(DateOnly Date, decimal Close)> Series(int seed, double beta, double idio, double drift = 0.0003, int days = 300, double start = 100)
    {
        var market = new Random(1);
        var own = new Random(seed);
        var list = new List<(DateOnly, decimal)>();
        var p = start;
        var d = Today.AddDays(-days * 7 / 5);
        for (var i = 0; i < days; i++)
        {
            d = d.AddDays(1);
            while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(1);
            var m = (market.NextDouble() - 0.5) * 0.02;
            var e = (own.NextDouble() - 0.5) * idio;
            p *= Math.Exp(drift + beta * m + e);
            list.Add((d, (decimal)Math.Round(p, 4)));
        }
        return list;
    }

    private static List<(DateOnly Date, decimal Close)> Spy() => Series(99, 1.0, 0.0);

    // ---- RiskBudget ----

    [Fact]
    public void Risk_shares_sum_to_100_and_cash_carries_none()
    {
        var input = new RiskInput(
        [
            new RiskAsset("VTI", HoldingKinds.Stock, "Stocks", 50_000, Series(2, 1.0, 0.004)),
            new RiskAsset("HOT", HoldingKinds.Stock, "Stocks", 10_000, Series(3, 1.8, 0.05)),
            new RiskAsset("CASH", HoldingKinds.Cash, "Cash", 40_000, []),
        ], Spy(), Today);
        var r = RiskBudget.Compute(input);
        Assert.Equal(100, r.Positions.Sum(p => p.RiskShare), 0);
        Assert.Equal(0, r.Positions.Single(p => p.Symbol == "CASH").RiskShare);
        var hot = r.Positions.Single(p => p.Symbol == "HOT");
        Assert.True(hot.RiskShare > hot.Weight * 2, "the volatile name carries far more risk than money");
        Assert.Contains(RiskBudget.RiskHogs(r), h => h.Symbol == "HOT");
        Assert.Equal(r.Positions.Sum(p => p.EquityEquivalent), r.EquityEquivalentPct, 0);
        Assert.InRange(r.Shrinkage, 0, 1);
        Assert.True(r.EffectiveBets >= 1);
        Assert.True(r.Var95 > r.Vol && r.Cvar95 > r.Var95);
    }

    [Fact]
    public void Risk_short_history_is_excluded_not_guessed()
    {
        var short1 = Series(4, 1, 0.01).TakeLast(20).ToList();
        var r = RiskBudget.Compute(new RiskInput([new RiskAsset("NEW", HoldingKinds.Stock, "Stocks", 1000, short1), new RiskAsset("VTI", HoldingKinds.Stock, "Stocks", 1000, Series(2, 1, 0.004))], Spy(), Today));
        Assert.Contains("NEW", r.Excluded);
        Assert.DoesNotContain(r.Positions, p => p.Symbol == "NEW");
    }

    [Fact]
    public void Ledoit_wolf_intensity_is_bounded_and_keeps_variances()
    {
        var rng = new Random(5);
        var x = new double[100, 6];
        for (var t = 0; t < 100; t++) for (var j = 0; j < 6; j++) x[t, j] = (rng.NextDouble() - 0.5) * 0.02;
        var (cov, delta) = RiskBudget.LedoitWolfConstantCorrelation(x);
        Assert.InRange(delta, 0, 1);
        for (var j = 0; j < 6; j++)
        {
            double s = 0;
            for (var t = 0; t < 100; t++) s += x[t, j] * x[t, j];
            Assert.Equal(s / 100, cov[j, j], 10); // the target keeps the diagonal
        }
    }

    [Fact]
    public void Risk_targets_from_plan_and_tolerance()
    {
        var plan = RiskBudget.FromPlan(60, 0.92);
        Assert.Equal("plan", plan.Source);
        Assert.True(plan.Low < plan.High && plan.Low > 8 && plan.High < 14);
        Assert.Equal((9, 11), (RiskBudget.FromTolerance("moderate").Low, RiskBudget.FromTolerance("moderate").High));
        Assert.Equal(12, RiskBudget.FromTolerance("growth").Low);
        Assert.Contains("low-beta", RiskBudget.EquityLens(41, 33));
    }

    [Fact]
    public void Risk_feeds_new_concerns()
    {
        var risk = new RiskResult(5.8, 0.4, 33, 9.5, 12, 1.3, 3.2,
            [new PositionRisk("OWL", "Stocks", null, 2, 45, 1.5, 3, 30, 9, 30, 40, false, null), new PositionRisk("VTI", "Stocks", null, 40, 16, 1, 40, 5, 60, 10, 15, false, null)],
            [], [], [], 250, 0.3);
        var input = new ConcernInput
        {
            Today = Today, Risk = risk, RiskTarget = new RiskTarget(9, 11, "tolerance", "Moderate"),
            Accounts = [new ConcernAccount("a", "Brokerage", "taxable", [new ConcernHolding { Symbol = "VTI", Value = 41_000, Shares = 100, Price = 410, Sector = SectorMap.BroadUs, Class = ConcentrationClass.Fund },
                new ConcernHolding { Symbol = "CASH", Kind = HoldingKinds.Cash, Value = 59_000, Shares = 59_000, Price = 1, Sector = SectorMap.Cash, Class = ConcentrationClass.None }])],
        };
        var cs = PortfolioConcerns.Evaluate(input);
        Assert.Contains(cs, c => c.Id == "riskconc-OWL" && c.Title.Contains("2%") && c.Title.Contains("9%"));
        Assert.Contains(cs, c => c.Id == "riskband" && c.Title.Contains("below"));
        var alloc = cs.Single(c => c.Id == "allocation");
        Assert.Contains("Risk lens", alloc.Detail);
        Assert.Contains("beta-adjusted", alloc.Detail);
    }

    // ---- PositionScenarios ----

    private static ScenarioInput Owl(string? taxType = "taxable", DateOnly? acquired = null) => new()
    {
        Symbol = "OWL", Price = 12m, Shares = 300, CostBasis = 5_700m, Acquired = acquired ?? new DateOnly(2024, 3, 15), TaxType = taxType,
        AccountValue = 100_000, OverallValue = 400_000, Daily = Series(7, 1.4, 0.03, drift: -0.0015, start: 21), AnnualDividend = 0.72m, CashYield = 4m,
        Today = Today, Paths = 1000, Seed = 3,
    };

    [Fact]
    public void Scenarios_cover_the_five_actions_with_consistent_money()
    {
        var r = PositionScenarios.Run(Owl());
        Assert.Equal(["exit", "trim", "hold", "add50", "double"], r.Actions.Select(a => a.Id).ToArray());
        var exit = r.Actions.Single(a => a.Id == "exit");
        Assert.Equal(0, exit.NewValue);
        Assert.Equal(3_600, exit.CashDelta);
        Assert.Equal(-2_100, exit.RealizedGain);       // 300 × (12 − 19)
        Assert.True(exit.Tax < 0, "a loss saves tax in a taxable account");
        Assert.Equal("long", exit.Term);
        Assert.Equal(0, exit.ProbLoss);
        var dbl = r.Actions.Single(a => a.Id == "double");
        Assert.Equal(600, dbl.NewShares);
        Assert.Equal(-3_600, dbl.CashDelta);
        Assert.Equal(216, dbl.IncomeChange);            // 300 more × $0.72
        Assert.True(dbl.Var95 > r.Actions.Single(a => a.Id == "hold").Var95);
        var hold = r.Actions.Single(a => a.Id == "hold");
        Assert.True(hold.PositionP10 < hold.PositionP50 && hold.PositionP50 < hold.PositionP90);
        Assert.Equal(3.6, hold.WeightAccount, 1);
    }

    [Fact]
    public void Scenarios_tax_depends_on_account_and_term()
    {
        Assert.Equal(0, PositionScenarios.Run(Owl("roth")).Actions.Single(a => a.Id == "exit").Tax);
        var st = PositionScenarios.Run(Owl("taxable", Today.AddMonths(-3))).Actions.Single(a => a.Id == "trim");
        Assert.Equal("short", st.Term);
        Assert.Contains("if taxable", PositionScenarios.Run(Owl(null)).Actions.Single(a => a.Id == "exit").TaxNote);
        Assert.Equal("unknown", PositionScenarios.Term(null, Today));
    }

    [Fact]
    public void Scenarios_are_deterministic_and_custom_size_is_added()
    {
        var a = PositionScenarios.Run(Owl() with { Custom = 1.25 });
        var b = PositionScenarios.Run(Owl() with { Custom = 1.25 });
        Assert.Equal(a.Distribution.P50, b.Distribution.P50);
        Assert.Contains(a.Actions, x => x.Id == "custom" && x.NewShares == 375);
    }

    [Fact]
    public void Scenarios_view_trims_a_downtrend_and_never_blesses_doubling_a_big_position()
    {
        var r = PositionScenarios.Run(Owl());
        Assert.True(r.DrawdownPct < -25);
        Assert.True(r.Downtrend);
        Assert.Equal("trim", r.Recommendation.Action);
        Assert.Contains("doubl", r.Recommendation.Text, StringComparison.OrdinalIgnoreCase);
        var big = PositionScenarios.Run(Owl() with { AccountValue = 15_000 });
        Assert.Contains("wouldn't double", big.Recommendation.Text);
    }

    [Fact]
    public void Scenarios_use_the_risk_model_for_portfolio_effect()
    {
        var model = RiskBudget.Fit(new RiskInput(
            [new RiskAsset("OWL", HoldingKinds.Stock, "Stocks", 3_600, Owl().Daily), new RiskAsset("VTI", HoldingKinds.Stock, "Stocks", 96_400, Series(2, 1, 0.004))], Spy(), Today));
        var r = PositionScenarios.Run(Owl() with { Risk = model });
        var exit = r.Actions.Single(a => a.Id == "exit");
        var dbl = r.Actions.Single(a => a.Id == "double");
        Assert.Equal(0, exit.RiskShare);
        Assert.True(dbl.RiskShare > r.Actions.Single(a => a.Id == "hold").RiskShare);
        Assert.True(dbl.PortfolioVol > exit.PortfolioVol);
    }

    [Fact]
    public void Analogs_find_past_drawdowns_and_label_small_samples()
    {
        // Weekly: rise, fall 40%, recover; then another fall.
        var bars = new List<(DateOnly, decimal)>();
        var d = Today.AddDays(-7 * 260);
        decimal p = 100;
        for (var i = 0; i < 260; i++)
        {
            p *= i switch { < 40 => 1.01m, < 60 => 0.975m, < 120 => 1.012m, < 140 => 0.975m, _ => 1.004m };
            bars.Add((d.AddDays(7 * i), p));
        }
        var a = PositionScenarios.Analogs(bars, weekly: true, currentDrawdown: -32);
        Assert.NotNull(a);
        Assert.Equal(30, a!.Threshold);
        Assert.Equal(2, a.Episodes);
        Assert.Contains("anecdote", a.Note);
        Assert.Equal(2, a.Horizons.Single(h => h.Label == "12 months").Count);
    }

    [Fact]
    public void Tax_rates_from_the_plan_bracket()
    {
        var r = TaxRates.FromMarginal(0.284, 22);
        Assert.Equal(0.194, r.LongTerm, 3);
        Assert.Equal(0.044, TaxRates.FromMarginal(0.164, 12).LongTerm, 3);
        Assert.Equal(0.282, TaxRates.FromMarginal(0.41, 37).LongTerm, 3);
    }

    // ---- LadderPlanner ----

    private static readonly CurvePoint[] Flat = [new(0.25, 4.0), new(1, 3.9), new(2, 3.8), new(5, 3.9), new(7, 4.0), new(10, 4.2)];

    [Fact]
    public void Ladder_rolls_maturing_cds_into_thin_rungs_without_selling_early()
    {
        var cds = new List<LadderCd>
        {
            new("CD1", "Bank A", "IRA", 30_000, 4.5m, Today.AddMonths(2)),
            new("CD2", "Bank B", "IRA", 10_000, 4.2m, new DateOnly(2028, 5, 1)),
            new("CD3", "Bank C", "IRA", 60_000, 4.0m, new DateOnly(2029, 3, 1)),
        };
        var r = LadderPlanner.Plan(new LadderInput { Today = Today, Cds = cds, Curve = Flat });
        Assert.Contains(r.Current.Years, y => y.Year == 2029 && y.Heavy);
        var p = r.Plans.Single(x => x.Id == "1-5");
        Assert.All(p.Moves, m => Assert.Equal("CD1", m.Source));
        Assert.Equal(30_000, p.Moves.Sum(m => m.Amount));
        Assert.DoesNotContain(p.Moves, m => m.RungYear == 2029);   // already over target
        Assert.Contains(p.EarlySales, e => e.Year == 2029);         // listed, never done
        Assert.Contains(p.After.Years, y => y.Year == 2029 && y.Face == 60_000);
        Assert.DoesNotContain(r.Plans, x => x.Id == "income");      // no plan, no income target
        Assert.Equal("1-5", r.Recommended);
    }

    [Fact]
    public void Ladder_income_target_follows_the_plan_gap_and_curve_falls_back_to_holdings()
    {
        var cds = new List<LadderCd> { new("CD1", null, "IRA", 50_000, 4.6m, Today.AddMonths(1)), new("CD2", null, "IRA", 10_000, 4.1m, new DateOnly(2030, 1, 1)) };
        var gap = new Dictionary<int, decimal> { [2027] = 20_000, [2028] = 20_000, [2029] = 10_000 };
        var r = LadderPlanner.Plan(new LadderInput { Today = Today, Cds = cds, IncomeGap = gap });
        Assert.Contains("implied by the CDs", r.CurveNote);
        Assert.Equal("income", r.Recommended);
        var inc = r.Plans.Single(p => p.Id == "income");
        Assert.Equal(20_000, inc.Moves.Where(m => m.RungYear == 2027).Sum(m => m.Amount));
        Assert.Equal(50_000, inc.Moves.Sum(m => m.Amount));
    }

    [Fact]
    public void Ladder_steep_curve_prefers_longer_rungs()
    {
        CurvePoint[] steep = [new(0.25, 3.0), new(1, 3.1), new(5, 4.0), new(7, 4.4)];
        var r = LadderPlanner.Plan(new LadderInput { Today = Today, Cds = [new("CD1", null, "A", 20_000, 5m, Today.AddMonths(3))], Curve = steep });
        Assert.Equal("2-7", r.Recommended);
        Assert.Equal(3.55, LadderPlanner.RateAt(steep, 3)!.Value, 2);
    }

    // ---- TaxHarvest ----

    private static HarvestPosition Pos(string sym, string acct, string? tax, decimal shares, decimal price, decimal? cost, DateOnly? acquired = null,
        ConcentrationClass cls = ConcentrationClass.Fund, IReadOnlyList<TaxLot>? lots = null) => new()
    {
        Symbol = sym, AccountId = acct, Account = acct, TaxType = tax, Shares = shares, Price = price, Cost = cost, Acquired = acquired, Class = cls,
        Sector = "Technology", Lots = lots ?? [],
    };

    [Fact]
    public void Netting_follows_the_irs_order()
    {
        var e = TaxHarvest.Net(-10_000, 4_000, 0.3, 0.2, 0.3);
        Assert.Equal(0, e.NetLong);
        Assert.Equal(3_000, e.Deduction);
        Assert.Equal(3_000, e.Carryforward);
        Assert.Equal(-900, e.Tax);
        Assert.Equal(1_000, TaxHarvest.Net(0, 5_000, 0.3, 0.2, 0.3).Tax);
    }

    [Fact]
    public void Harvest_only_taxable_and_flags_wash_sales_across_all_accounts()
    {
        var input = new HarvestInput
        {
            Today = Today, AnyTagged = true, Rates = TaxRates.FromMarginal(0.284, 22), OrdinaryRate = 0.284,
            Positions =
            [
                Pos("VOO", "Brokerage", "taxable", 10, 500, 6_000, new DateOnly(2024, 1, 2)),
                Pos("IVV", "Roth", "roth", 2, 550, 1_000, Today.AddDays(-10)),              // same index bought in a Roth 10 days ago
                Pos("QQQ", "IRA", "pretax", 10, 400, 6_000, new DateOnly(2023, 1, 1)),      // a loss in an IRA never counts
                Pos("XYZ", "Brokerage", "taxable", 100, 10, 1_500, Today.AddMonths(-4), ConcentrationClass.Single),
            ],
        };
        var r = TaxHarvest.Evaluate(input);
        Assert.Equal(["VOO", "XYZ"], r.Candidates.Select(c => c.Symbol).Order().ToArray());
        var voo = r.Candidates.Single(c => c.Symbol == "VOO");
        Assert.Equal("long", voo.Term);
        Assert.Equal("VTI", voo.Replacement);
        Assert.Contains(voo.WashFlags, f => f.Contains("IVV") && f.Contains("Roth"));
        Assert.Equal(Today.AddDays(31), voo.BuyBackOn);
        var xyz = r.Candidates.Single(c => c.Symbol == "XYZ");
        Assert.Equal("short", xyz.Term);
        Assert.Equal("high", xyz.TrackingRisk);
        Assert.Equal(4, r.Plans.Count);
        Assert.Equal(0, r.Plans.Single(p => p.Id == "none").TaxSaved);
        var all = r.Plans.Single(p => p.Id == "all");
        Assert.Equal(1_500, all.LossesUsed);
        Assert.Equal(4, all.Trades);
        Assert.Contains(r.Checklist, c => c.Kind == "april");
    }

    [Fact]
    public void Harvest_uses_lots_and_gain_room_and_asks_for_tagging()
    {
        var lots = new List<TaxLot> { new(new DateOnly(2022, 1, 1), 5, 400), new(Today.AddMonths(-2), 5, 700) };
        var input = new HarvestInput
        {
            Today = Today, AnyTagged = true, GainRoom = 5_000, Rates = TaxRates.Assumed,
            Positions = [Pos("ABC", "B", "taxable", 10, 100, 1_100, lots: lots), Pos("WIN", "B", "taxable", 100, 100, 2_000, new DateOnly(2015, 1, 1))],
        };
        var r = TaxHarvest.Evaluate(input);
        var abc = r.Candidates.Single();
        Assert.True(abc.TermFromLots);
        Assert.Equal(200, abc.ShortLoss);       // only the recent lot is under water
        Assert.Equal(0, abc.LongLoss);
        Assert.Equal(5_000, r.Gains.Single(g => g.Symbol == "WIN").Realize);
        Assert.True(TaxHarvest.Evaluate(input with { AnyTagged = false }).NeedsTagging);
    }

    [Fact]
    public void Harvest_offset_plan_covers_entered_gains()
    {
        var input = new HarvestInput
        {
            Today = Today, AnyTagged = true, RealizedLong = 2_000, RealizedEntered = true, Rates = TaxRates.Assumed,
            Positions = [Pos("VOO", "B", "taxable", 10, 500, 8_000, new DateOnly(2024, 1, 1)), Pos("VXUS", "B", "taxable", 10, 60, 1_000, new DateOnly(2024, 1, 1))],
        };
        var r = TaxHarvest.Evaluate(input);
        var offset = r.Plans.Single(p => p.Id == "offset");
        Assert.Equal(["VOO"], offset.Symbols.ToArray());
        Assert.True(offset.TaxSaved > 0);
    }

    // ---- Analyst reply ----

    [Fact]
    public void Analyst_reply_parses_cases_and_masks_totals()
    {
        var reply = """
            ```json
            {"why":"Private-credit worries after a fund gated withdrawals; the account is worth $1,263,412.","sources":[{"title":"Reuters","url":"https://example.com/a"}],
             "bull":{"target":18,"probability":25,"thesis":"Fundraising holds up"},"base":{"target":13,"probability":50,"thesis":"Range-bound"},
             "bear":{"target":8,"probability":25,"thesis":"Redemptions spread"},"catalysts":[{"when":"Feb 2027","what":"Q4 earnings"}],
             "quantView":"Close to the quant P50","changeMyMind":"Gating spreads","recommendation":"Cut in half.","action":"trim","confidence":"medium"}
            ```
            """;
        var a = ScenarioAnalysis.Parse(reply, [1_263_412m]);
        Assert.NotNull(a);
        Assert.Equal("trim", a!.Action);
        Assert.Equal(3, a.Cases.Count);
        Assert.Equal(0.5, a.Cases.Single(c => c.Name == "base").Probability);
        Assert.DoesNotContain("1,263,412", a.Why);
        Assert.Single(a.Sources);
        Assert.Null(ScenarioAnalysis.Parse("no json here", []));
    }

    // ---- Cost basis imports ----

    private static HoldingsImportResult Sample(string name) =>
        HoldingsCsv.ParseBasis(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", name)));

    [Fact]
    public void Basis_schwab_lot_details_sum_lots_and_skip_summary_and_cash()
    {
        var r = Sample("schwab-unrealized-lots.csv");
        Assert.Equal("Schwab lots", r.Format);
        Assert.Equal(["OWL", "VOO"], r.Rows.Select(x => x.Symbol).ToArray());
        var owl = r.Rows[0];
        Assert.Equal(300, owl.Shares);
        Assert.Equal(5_700, owl.TotalCost);
        Assert.Equal(19, owl.CostPerShare);
        Assert.Equal(new DateOnly(2024, 3, 15), owl.Acquired);
        Assert.Equal(2, owl.Lots!.Count);
    }

    [Fact]
    public void Basis_fidelity_and_vanguard_exports()
    {
        var f = Sample("fidelity-cost-basis.csv");
        Assert.Equal(["AAPL", "MSFT"], f.Rows.Select(x => x.Symbol).ToArray());
        Assert.Equal(2_350, f.Rows[0].TotalCost);
        Assert.Equal(15, f.Rows[0].Shares);
        Assert.Equal(new DateOnly(2021, 2, 1), f.Rows[0].Acquired);
        var v = Sample("vanguard-cost-basis.csv");
        Assert.Equal(180, v.Rows.Single().CostPerShare);
        Assert.Equal(2, v.Rows.Single().Lots!.Count);
    }

    [Fact]
    public void Basis_positions_csv_falls_back_to_one_row_per_holding()
    {
        var r = Sample("fidelity-positions.csv");
        Assert.NotEmpty(r.Rows);
        Assert.All(r.Rows, x => Assert.True(x.TotalCost is not null || x.CostPerShare is not null));
        Assert.DoesNotContain(r.Rows, x => x.EffectiveKind == HoldingKinds.Cash);
    }

    [Fact]
    public void Review_keeps_acquired_and_lots()
    {
        var row = Sample("schwab-unrealized-lots.csv").Rows[0];
        var reviewed = StockImportReview.ReviewOne(row, null, false, Today);
        Assert.Equal(row.Acquired, reviewed.Acquired);
        Assert.Equal(2, reviewed.Lots!.Count);
    }
}
