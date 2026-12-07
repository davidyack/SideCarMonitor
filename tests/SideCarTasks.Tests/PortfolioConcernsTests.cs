using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

public class PortfolioConcernsTests
{
    private static readonly DateOnly Today = new(2026, 12, 6);

    private static ConcernHolding Stock(string sym, decimal value, decimal? cost = null, string? sector = null, ConcentrationClass? cls = null) => new()
    {
        Symbol = sym, Kind = HoldingKinds.Stock, Shares = value / 100m, Price = 100m, Value = value, Cost = cost,
        Sector = sector ?? SectorMap.SectorFor(sym, HoldingKinds.Stock, "Technology"),
        Class = cls ?? SectorMap.ConcentrationOf(sym, HoldingKinds.Stock),
    };

    private static ConcernHolding Fund(string sym, decimal value, decimal? cost = null) => new()
    {
        Symbol = sym, Kind = HoldingKinds.Stock, Shares = value / 100m, Price = 100m, Value = value, Cost = cost ?? value,
        Sector = SectorMap.SectorFor(sym, HoldingKinds.Stock, null), Class = SectorMap.ConcentrationOf(sym, HoldingKinds.Stock),
    };

    private static ConcernHolding Cash(string sym, decimal value, string? name = null, decimal? rate = null) => new()
    {
        Symbol = sym, Name = name, Kind = HoldingKinds.Cash, Shares = value, Price = 1, Value = value, Sector = SectorMap.Cash, Class = ConcentrationClass.None, Rate = rate,
    };

    private static ConcernHolding Cd(string sym, decimal face, DateOnly maturity, decimal rate) => new()
    {
        Symbol = sym, Name = sym + " CD", Kind = HoldingKinds.Fixed, Shares = face, Price = 100, Value = face, Sector = SectorMap.FixedIncome,
        Class = ConcentrationClass.None, Rate = rate, Maturity = maturity, AsOf = Today, Cost = face,
    };

    private static ConcernInput In(params ConcernAccount[] accounts) => new() { Today = Today, Accounts = accounts };
    private static ConcernAccount Acct(string name, string? tax, params ConcernHolding[] h) => new(name.ToLowerInvariant().Replace(' ', '-'), name, tax, h);

    private static Concern One(IReadOnlyList<Concern> list, string idPrefix) => Assert.Single(list, c => c.Id.StartsWith(idPrefix, StringComparison.Ordinal));
    private static void None(IReadOnlyList<Concern> list, string idPrefix) => Assert.DoesNotContain(list, c => c.Id.StartsWith(idPrefix, StringComparison.Ordinal));

    [Fact]
    public void Single_stock_over_10pct_of_account_is_flagged_with_a_trim_target()
    {
        var list = PortfolioConcerns.Evaluate(In(Acct("IRA", "pretax", Stock("LMT", 14_000, 9_000, "Industrials"), Fund("VOO", 60_000), Fund("BND", 26_000))));
        var c = One(list, "conc-LMT");
        Assert.Equal("medium", c.Severity);
        Assert.Contains("14%", c.Title);
        Assert.Contains("to about 7%", c.Recommendation);
        Assert.Contains("no tax on the sale", c.Recommendation);
        Assert.Equal("a", c.Recommended);
        Assert.Contains(c.Options, o => o.Label.StartsWith("Trim LMT to 7%"));
        Assert.Contains(c.Options, o => o.Label.StartsWith("Hold"));
        Assert.Equal(14m, c.Magnitude);
        // Funds and bonds are never concentration.
        None(list, "conc-VOO");
        None(list, "conc-BND");
    }

    [Fact]
    public void Concentration_severity_scales_and_small_positions_pass()
    {
        var big = PortfolioConcerns.Evaluate(In(Acct("Brokerage", "taxable", Stock("NVDA", 30_000, 5_000), Fund("VTI", 70_000))));
        var c = One(big, "conc-NVDA");
        Assert.Equal("high", c.Severity);
        Assert.Contains("embedded gain", c.Recommendation);
        var small = PortfolioConcerns.Evaluate(In(Acct("Brokerage", "taxable", Stock("NVDA", 4_000, 3_000), Fund("VTI", 96_000))));
        None(small, "conc-");
    }

    [Fact]
    public void No_account_total_in_concentration_text()
    {
        var list = PortfolioConcerns.Evaluate(In(Acct("IRA", "pretax", Stock("LMT", 14_000, 9_000, "Industrials"), Fund("VOO", 86_000))));
        foreach (var c in list) Assert.DoesNotContain("$100", c.Detail + c.Recommendation + c.Title);
    }

    [Fact]
    public void Energy_cluster_is_overweight_vs_the_sp()
    {
        var list = PortfolioConcerns.Evaluate(In(Acct("Brokerage", "taxable",
            Stock("EPD", 15_000, 10_000, "Energy"), Stock("ET", 10_000, 8_000, "Energy"), Fund("AMLP", 5_000), Fund("VOO", 70_000))));
        var c = One(list, "sector-Energy");
        Assert.Contains("Midstream", c.Title);
        Assert.Contains("SCHD", c.Recommendation);
        Assert.True(c.Magnitude >= 20);
        Assert.Contains(c.Holdings, h => h.Symbol == "EPD");
    }

    [Fact]
    public void Broad_funds_are_looked_through_for_sectors()
    {
        var s = PortfolioConcerns.EquitySectors([(Fund("VOO", 100), 100m)]);
        Assert.InRange(s["Technology"], 30m, 36m);
        var list = PortfolioConcerns.Evaluate(In(Acct("A", "roth", Fund("VOO", 50_000), Fund("VTI", 50_000))));
        None(list, "sector-");
    }

    [Fact]
    public void Overlapping_index_funds_are_flagged()
    {
        var list = PortfolioConcerns.Evaluate(In(Acct("Brokerage", "taxable", Fund("QQQ", 20_000), Fund("SCHG", 20_000), Fund("VOO", 40_000), Fund("BND", 20_000))));
        var c = One(list, "overlap-");
        Assert.Equal("medium", c.Severity);
        Assert.Contains("one bet on mega-cap tech", c.Recommendation);
        Assert.Contains("NVDA", c.Detail);
        Assert.Contains("new money", c.Recommendation); // taxable: don't sell gains to consolidate
        var single = PortfolioConcerns.Evaluate(In(Acct("A", "roth", Fund("VOO", 80_000), Fund("BND", 20_000))));
        None(single, "overlap-");
    }

    [Fact]
    public void Look_through_adds_direct_and_fund_exposure()
    {
        var lt = PortfolioConcerns.LookThrough([(Stock("NVDA", 1), 5m), (Fund("QQQ", 1), 20m)]);
        Assert.Equal(5m + 20m * 9.5m / 100m, lt["NVDA"]);
    }

    [Fact]
    public void Sweep_cash_below_market_rate_is_drag_but_money_market_is_not()
    {
        var drag = PortfolioConcerns.Evaluate(In(Acct("Brokerage", "taxable", Cash("CASH", 40_000, "Bank sweep", 0.4m), Fund("VTI", 160_000))) with { CashYield = 4.0m, CashYieldMeasured = true });
        var c = One(drag, "cash-drag");
        Assert.Contains("$40K", c.Title);
        Assert.Contains("SGOV", c.Recommendation);
        Assert.Equal("medium", c.Severity); // ~$1.4K a year
        Assert.DoesNotContain("%", c.Title); // dollars only, never next to a share of the account
        var mmf = PortfolioConcerns.Evaluate(In(Acct("Brokerage", "taxable", Cash("SWVXX", 40_000), Fund("VTI", 160_000))) with { CashYield = 4.0m });
        None(mmf, "cash-drag");
    }

    [Fact]
    public void Too_much_cash_beyond_the_reserve()
    {
        var list = PortfolioConcerns.Evaluate(In(Acct("Brokerage", "taxable", Cash("SWVXX", 30_000), Fund("VTI", 70_000))));
        var c = One(list, "cash-excess");
        Assert.Contains("30%", c.Title);
        Assert.Equal("high", c.Severity);
    }

    [Fact]
    public void Cd_maturing_soon_and_reinvestment_rate_risk()
    {
        var list = PortfolioConcerns.Evaluate(In(Acct("Brokerage", "taxable",
            Cd("CD1", 25_000, Today.AddDays(12), 5.1m), Cd("CD2", 20_000, Today.AddDays(60), 4.8m), Cd("CD3", 20_000, new DateOnly(2029, 6, 1), 4.0m), Fund("VTI", 100_000))) with { CashYield = 3.8m, CashYieldMeasured = true });
        var c30 = One(list, "cd-maturing-30");
        Assert.Equal("medium", c30.Severity);
        Assert.Contains("$25K", c30.Title);
        Assert.Contains("less income", c30.Detail);
        Assert.Contains("rung maturing in", c30.Recommendation);
        Assert.Equal("low", One(list, "cd-maturing-90").Severity);
    }

    [Fact]
    public void Ladder_gaps_are_found()
    {
        var list = PortfolioConcerns.Evaluate(In(Acct("A", "taxable",
            Cd("CD1", 10_000, new DateOnly(2027, 6, 1), 4m), Cd("CD2", 10_000, new DateOnly(2028, 6, 1), 4m), Cd("CD3", 10_000, new DateOnly(2031, 6, 1), 4m), Fund("VTI", 70_000))));
        var c = One(list, "ladder-shape");
        Assert.Contains("2029", c.Title);
        Assert.Contains("2030", c.Title);
    }

    [Fact]
    public void Long_duration_bonds_are_rate_sensitive()
    {
        var list = PortfolioConcerns.Evaluate(In(Acct("IRA", "pretax", Fund("TLT", 30_000), Fund("BND", 10_000), Fund("VTI", 60_000))));
        var c = One(list, "bonds-duration");
        Assert.Contains("VGIT", c.Recommendation);
        Assert.True(c.Magnitude >= 10);
        Assert.Equal(16.3m, PortfolioConcerns.Duration(Fund("TLT", 1), Today));
        Assert.Equal(1m, Math.Round(PortfolioConcerns.Duration(Cd("X", 1, Today.AddDays(365), 4), Today)));
    }

    [Fact]
    public void All_short_bonds_note_reinvestment_risk()
    {
        var list = PortfolioConcerns.Evaluate(In(Acct("IRA", "pretax", Fund("VGSH", 40_000), Fund("VTI", 60_000))));
        One(list, "bonds-short");
    }

    [Fact]
    public void Allocation_vs_plan_target_and_default()
    {
        var input = In(Acct("IRA", "pretax", Fund("VTI", 40_000), Fund("BND", 40_000), Cash("SWVXX", 20_000))) with { TargetStockPct = 70, TargetFromPlan = true, Age = 52 };
        var c = One(PortfolioConcerns.Evaluate(input), "allocation");
        Assert.Equal("high", c.Severity); // 40% vs 70%
        Assert.Contains("Too defensive at 52", c.Title);
        Assert.Contains("inside IRA", c.Recommendation);
        Assert.Contains(c.Options, o => o.Label.Contains("30%"));
        var dflt = PortfolioConcerns.Evaluate(In(Acct("A", null, Fund("VTI", 85_000), Fund("BND", 15_000))));
        var d = One(dflt, "allocation");
        Assert.Contains("Set your real target in Retirement", d.Recommendation);
        Assert.Equal("low", d.Confidence);
    }

    [Fact]
    public void Underperformance_names_the_detractors()
    {
        var input = In(Acct("A", "roth", Stock("INTC", 30_000), Fund("VOO", 70_000))) with
        {
            EquityReturns = new PeriodReturns(0, 0, 4m, 6m), SpyReturns = new PeriodReturns(0, 0, 15m, 17m),
            EquityDetractorsYtd = [new Contribution("INTC", -6000, -6.5m, -20m, 30m)],
        };
        var c = One(PortfolioConcerns.Evaluate(input), "lag-ytd");
        Assert.Contains("INTC", c.Recommendation);
        Assert.Contains("11 pts", c.Title);
        Assert.Equal("medium", c.Severity);
        var fine = PortfolioConcerns.Evaluate(input with { EquityReturns = new PeriodReturns(0, 0, 13m, 16m) });
        None(fine, "lag-");
    }

    private static IReadOnlyList<(DateOnly, decimal)> Falling(decimal from, decimal to, int days = 260) =>
        Enumerable.Range(0, days).Select(i => (Today.AddDays(i - days), from + (to - from) * i / (days - 1))).ToList();

    [Fact]
    public void Drawdown_in_a_downtrend_is_flagged_for_review()
    {
        var h = Stock("XYZ", 6_000, 10_000, "Healthcare") with { Price = 60, Closes = Falling(100, 61), Week52High = 100 };
        var c = One(PortfolioConcerns.Evaluate(In(Acct("A", "taxable", h, Fund("VTI", 94_000)))), "drawdown-XYZ");
        Assert.Contains("40%", c.Title);
        Assert.Contains("cut it in half", c.Recommendation);
        // A dip in an uptrend isn't flagged.
        var rising = Stock("XYZ", 6_000, 4_000, "Healthcare") with { Price = 74, Closes = Falling(50, 100).Concat([(Today, 74m)]).ToList(), Week52High = 100 };
        None(PortfolioConcerns.Evaluate(In(Acct("A", "taxable", rising, Fund("VTI", 94_000)))), "drawdown-");
    }

    [Fact]
    public void Tax_losses_only_in_taxable_or_unknown_accounts()
    {
        var taxable = PortfolioConcerns.Evaluate(In(Acct("Brokerage", "taxable", Fund("VXUS", 20_000, 26_000), Fund("VTI", 80_000))));
        var c = One(taxable, "tlh-brokerage");
        Assert.Contains("$6K", c.Title);
        Assert.Contains("IXUS", c.Recommendation);
        Assert.Contains("31 days", c.Recommendation);
        Assert.Contains("before Dec 31", c.Title); // December
        Assert.Equal("high", c.Confidence);
        var unknown = PortfolioConcerns.Evaluate(In(Acct("Schwab", null, Fund("VXUS", 20_000, 26_000), Fund("VTI", 80_000))));
        Assert.Contains("(if taxable)", One(unknown, "tlh-").Title);
        var ira = PortfolioConcerns.Evaluate(In(Acct("IRA", "pretax", Fund("VXUS", 20_000, 26_000), Fund("VTI", 80_000))));
        None(ira, "tlh-");
    }

    [Fact]
    public void Embedded_gain_in_a_big_taxable_winner()
    {
        var list = PortfolioConcerns.Evaluate(In(Acct("Brokerage", "taxable", Stock("AAPL", 12_000, 3_000), Fund("VTI", 88_000))));
        var c = One(list, "gain-brokerage-AAPL");
        Assert.Contains("$9K", c.Title);
        Assert.Contains("two tax years", c.Recommendation);
    }

    private static List<DividendRecord> Quarterly(params decimal[] amounts) =>
        amounts.Select((a, i) => new DividendRecord(Today.AddMonths(-3 * (amounts.Length - 1 - i)).AddDays(-10), null, a)).ToList();

    [Fact]
    public void Income_concentrated_in_midstream()
    {
        var epd = Stock("EPD", 30_000, 20_000, "Energy") with { Shares = 1000, Dividends = Quarterly(0.5m, 0.5m, 0.5m, 0.5m) };
        var et = Stock("ET", 20_000, 15_000, "Energy") with { Shares = 1000, Dividends = Quarterly(0.3m, 0.3m, 0.3m, 0.3m) };
        var ko = Stock("KO", 10_000, 8_000, "Consumer Defensive") with { Shares = 100, Dividends = Quarterly(0.5m, 0.5m, 0.5m, 0.5m) };
        var c = One(PortfolioConcerns.Evaluate(In(Acct("A", "taxable", epd, et, ko, Fund("VTI", 40_000)))), "income-concentration");
        Assert.Contains("midstream", c.Title);
        Assert.Equal("medium", c.Severity);
    }

    [Fact]
    public void Dividend_cut_is_detected_and_specials_ignored()
    {
        var cut = Stock("WBA", 3_000, 6_000, "Healthcare") with { Shares = 100, Dividends = Quarterly(0.48m, 0.48m, 0.48m, 0.25m) };
        var c = One(PortfolioConcerns.Evaluate(In(Acct("A", "roth", cut, Fund("VTI", 97_000)))), "divcut-WBA");
        Assert.Contains("48%", c.Title);
        var special = Quarterly(0.5m, 0.5m, 0.5m, 0.5m);
        special.Add(new DividendRecord(Today.AddDays(-5), null, 3m, Special: true));
        var steady = Stock("COST", 3_000, 2_000, "Consumer Defensive") with { Shares = 10, Dividends = special };
        None(PortfolioConcerns.Evaluate(In(Acct("A", "roth", steady, Fund("VTI", 97_000)))), "divcut-");
        // A fund's distributions and a variable payer's swings aren't cuts.
        var etf = Fund("EEM", 3_000) with { Shares = 100, Dividends = Quarterly(0.5m, 0.5m, 0.5m, 0.2m) };
        None(PortfolioConcerns.Evaluate(In(Acct("A", "roth", etf, Fund("VTI", 97_000)))), "divcut-");
        var variable = Stock("RIO", 3_000, 2_000, "Basic Materials") with { Shares = 100, Dividends = Quarterly(1.8m, 2.3m, 1.5m, 1.2m) };
        None(PortfolioConcerns.Evaluate(In(Acct("A", "roth", variable, Fund("VTI", 97_000)))), "divcut-");
    }

    [Fact]
    public void Bond_funds_moving_together_are_not_a_cluster_concern_but_stocks_are()
    {
        var bonds = new Cluster("Bond funds", ["BND", "VGIT"], 40m, 0.9);
        var eq = new Cluster("Mixed", ["AAPL", "MSFT"], 30m, 0.8);
        var input = In(Acct("A", "roth", Fund("BND", 20_000), Fund("VGIT", 20_000), Stock("AAPL", 15_000, 10_000, "Technology"), Stock("MSFT", 15_000, 10_000, "Technology"), Fund("VXUS", 30_000)))
            with { Clusters = [bonds, eq] };
        var list = PortfolioConcerns.Evaluate(input);
        None(list, "cluster-BND");
        Assert.Equal("medium", One(list, "cluster-AAPL").Severity);
    }

    [Fact]
    public void Earnings_within_a_week_on_a_big_position()
    {
        var h = Stock("MSFT", 15_000, 10_000) with { NextEarnings = Today.AddDays(3) };
        var c = One(PortfolioConcerns.Evaluate(In(Acct("A", "roth", h, Fund("VTI", 85_000)))), "earnings-MSFT");
        Assert.Equal("low", c.Severity);
        Assert.Equal("b", c.Recommended); // over 10% of the account: trim before the print
        var small = Stock("MSFT", 2_000, 1_000) with { NextEarnings = Today.AddDays(3) };
        None(PortfolioConcerns.Evaluate(In(Acct("A", "roth", small, Fund("VTI", 98_000)))), "earnings-");
    }

    [Fact]
    public void Data_issues_matured_stale_no_cost_unpriced()
    {
        var other = new ConcernHolding { Symbol = "FUNDX", Name = "Some fund", Kind = HoldingKinds.Other, Shares = 10, Value = 1_000, Cost = 900, AsOf = Today.AddDays(-60), Sector = SectorMap.BroadUs, Class = ConcentrationClass.Fund };
        var list = PortfolioConcerns.Evaluate(In(Acct("A", "taxable",
            Cd("OLD", 10_000, Today.AddDays(-20), 4), other, Stock("ABC", 5_000), new ConcernHolding { Symbol = "ZZZZ", Shares = 5, Kind = HoldingKinds.Stock }, Fund("VTI", 80_000))));
        Assert.Equal("medium", One(list, "data-matured").Severity);
        One(list, "data-stale");
        Assert.Contains("ABC", One(list, "data-cost").Detail);
        Assert.Contains("ZZZZ", One(list, "data-unpriced").Detail);
    }

    [Fact]
    public void Findings_sorted_by_severity_and_ids_are_url_safe()
    {
        var list = PortfolioConcerns.Evaluate(In(Acct("Brokerage", "taxable",
            Stock("NVDA", 30_000, 5_000), Stock("BRK.B", 9_000, 9_500, "Financial Services"), Cash("CASH", 30_000, "Sweep", 0.1m), Fund("VTI", 31_000))));
        Assert.NotEmpty(list);
        Assert.Equal(list.OrderBy(c => PortfolioConcerns.SeverityRank(c.Severity)).Select(c => c.Id), list.Select(c => c.Id));
        Assert.All(list, c => Assert.True(PortfolioConcerns.IsValidId(c.Id), c.Id));
        Assert.All(list, c => Assert.Contains(c.Options, o => o.Id == c.Recommended));
    }

    [Fact]
    public void Dismissal_holds_30_days_unless_the_number_moves()
    {
        var c = PortfolioConcerns.Evaluate(In(Acct("IRA", "pretax", Stock("LMT", 14_000, 9_000, "Industrials"), Fund("VOO", 86_000)))).First(x => x.Id == "conc-LMT");
        var now = new DateTime(2026, 12, 6, 10, 0, 0);
        var mark = new ConcernMark { DismissedAt = now.AddDays(-5), DismissedMagnitude = 14m };
        Assert.True(PortfolioConcerns.IsDismissed(c, mark, now));
        Assert.False(PortfolioConcerns.IsDismissed(c, mark, now.AddDays(26)));
        Assert.False(PortfolioConcerns.IsDismissed(c with { Magnitude = 19m }, mark, now));
        Assert.True(PortfolioConcerns.IsDismissed(c with { Magnitude = 15m }, mark, now));
        Assert.False(PortfolioConcerns.IsDismissed(c, null, now));
        var sent = new ConcernMark { SentAt = now, SentMagnitude = 14m };
        Assert.True(PortfolioConcerns.AlreadySent(c, sent));
        Assert.False(PortfolioConcerns.AlreadySent(c with { Magnitude = 20m }, sent));
        Assert.True(PortfolioConcerns.MateriallyChanged(1000m, 1300m));
        Assert.False(PortfolioConcerns.MateriallyChanged(1000m, 1200m));
    }

    [Fact]
    public void Advisor_verdict_and_changes_parse_and_are_masked()
    {
        var reply = """
            {"story":"Quiet day.","verdict":"Overall: solid but too much cash in a $512,300 account — fix that first.",
             "changes":[{"title":"Trim LMT from 14% to 7% of the IRA","why":"Single-name risk.","tradeoff":"Gives up upside.","ask":"None: IRA.","confidence":"HIGH","changeMyMind":"A big new contract."},
                        {"title":"","why":"skipped"},
                        {"title":"Move the sweep to SGOV","confidence":"odd"}]}
            """;
        var s = InsightStory.Parse(reply, [512_300m])!;
        Assert.Contains(MonitorPrivacy.Mask, s.Verdict);
        Assert.DoesNotContain("512", s.Verdict);
        Assert.Equal(2, s.Changes!.Count);
        Assert.Equal("high", s.Changes[0].Confidence);
        Assert.Equal("A big new contract.", s.Changes[0].ChangeMyMind);
        Assert.Equal("medium", s.Changes[1].Confidence);
        Assert.Null(InsightStory.Parse("{\"story\":\"x\"}", [])!.Verdict);
    }

    [Fact]
    public void Gateway_shape_of_the_shared_records_matches_the_phone_and_desk()
    {
        // The gateway serializes with the web defaults (camelCase); the phone's StConcernRef / StConcernOption / StChange
        // and the desk read these names.
        var web = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var json = System.Text.Json.JsonSerializer.Serialize(new
        {
            holdings = new[] { new ConcernRef("LMT", "p1") },
            options = new[] { new ConcernOption("a", "Trim LMT to 7%", "Sell half") },
            changes = new[] { new InsightChange("t", "w", "o", "high", "m") },
        }, web);
        var o = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        Assert.Equal("LMT", (string?)o["holdings"]![0]!["symbol"]);
        Assert.Equal("p1", (string?)o["holdings"]![0]!["portfolioId"]);
        Assert.Equal("Trim LMT to 7%", (string?)o["options"]![0]!["label"]);
        Assert.Equal("Sell half", (string?)o["options"]![0]!["description"]);
        foreach (var k in new[] { "title", "why", "tradeoff", "confidence", "changeMyMind" }) Assert.NotNull(o["changes"]![0]![k]);
        Assert.Null(o["changes"]![0]!["ask"]); // the user is the advisor: no "ask a CPA" field
        // Marks round-trip in the insights cache.
        var mark = System.Text.Json.JsonSerializer.Deserialize<ConcernMark>(System.Text.Json.JsonSerializer.Serialize(new ConcernMark { DismissedAt = new DateTime(2026, 12, 1), DismissedMagnitude = 14m }, web), web)!;
        Assert.Equal(14m, mark.DismissedMagnitude);
        // Stored changes come back (positional record).
        var ch = System.Text.Json.JsonSerializer.Deserialize<InsightChange>(System.Text.Json.JsonSerializer.Serialize(new InsightChange("t", "w", "o", "low", "m"), web), web)!;
        Assert.Equal("low", ch.Confidence);
        // An older cached change with "ask" still reads.
        var old = System.Text.Json.JsonSerializer.Deserialize<InsightChange>("""{"title":"t","why":"w","tradeoff":"o","ask":"a CPA","confidence":"high","changeMyMind":"m"}""", web)!;
        Assert.Equal("high", old.Confidence);
    }

    [Fact]
    public void Ask_text_carries_the_finding()
    {
        var t = PortfolioConcerns.AskText("LMT is too big", "14% of the IRA.", "Trim to 7%.");
        Assert.Contains("LMT is too big", t);
        Assert.Contains("Trim to 7%.", t);
    }

    [Fact]
    public void Empty_portfolio_gives_nothing_but_data_issues()
    {
        Assert.Empty(PortfolioConcerns.Evaluate(In()));
    }
}
