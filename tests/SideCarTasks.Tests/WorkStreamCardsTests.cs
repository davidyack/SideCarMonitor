using SideCarTasks;
using SideCarTasks.Retirement;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>Workstream cards SideCar publishes: the Open in SideCar marker, the year-end tax card, concern cards,
/// the retirement cards' specifics and the shared light-markdown inline rules.</summary>
public class WorkStreamCardsTests
{
    private static readonly DateOnly Today = new(2026, 12, 7);

    // ---- Open in SideCar marker ----

    [Fact]
    public void Marker_is_split_off_and_parsed()
    {
        var body = "Do this.\n\n" + CardLinks.Drill("/api/stocks/taxharvest") + "\n\n---\n_SideCar > portfolio insights_";
        var (text, target) = CardLinks.Split(body);
        Assert.NotNull(target);
        Assert.Equal("drill", target!.Kind);
        Assert.Equal("/api/stocks/taxharvest", target.Value);
        Assert.Equal("Open the year-end tax plan", target.Label);
        Assert.DoesNotContain("sidecar:", text);
        Assert.Contains("_SideCar > portfolio insights_", text);
        Assert.StartsWith("Do this.", text);
    }

    [Fact]
    public void Marker_kinds_and_rejects()
    {
        Assert.Equal(("concern", "conc-ABC"), Kv(CardLinks.Split("x\n" + CardLinks.Concern("conc-ABC")).Target));
        Assert.Equal(("retirement", "ontrack"), Kv(CardLinks.Split(CardLinks.Retirement("ontrack")).Target));
        Assert.Equal(("holding", "BRK.B"), Kv(CardLinks.Split(CardLinks.Holding("brk.b")).Target));
        Assert.Equal(("stocks", "insights"), Kv(CardLinks.Split(CardLinks.Insights()).Target));
        var scen = CardLinks.Split(CardLinks.Drill("/api/stocks/scenarios/OWL?portfolio=pf_abc123")).Target;
        Assert.Equal("Open Scenarios: OWL", scen!.Label);
        Assert.Equal("/api/stocks/scenarios/OWL?portfolio=pf_abc123", scen.Value);
        // Anything that isn't a known drill path opens nothing.
        Assert.Null(CardLinks.Split("Open in SideCar: sidecar:drill/api/tasks/delete").Target);
        Assert.Null(CardLinks.Split("Open in SideCar: sidecar:drill/../../etc").Target);
        // A card without a marker is left as it is.
        Assert.Equal(("plain text", (SideCarTarget?)null), CardLinks.Split("plain text"));
        // A sentence that mentions sidecar: mid-line isn't a marker.
        Assert.Null(CardLinks.Split("see sidecar:drill/api/stocks/risk for more").Target);
    }

    private static (string, string)? Kv(SideCarTarget? t) => t is null ? null : (t.Kind, t.Value);

    // ---- Light markdown ----

    [Theory]
    [InlineData("_SideCar > portfolio insights · tax · medium confidence_", 7, "SideCar > portfolio insights · tax · medium confidence")]
    [InlineData("an *important* word", 6, "important")]
    [InlineData("**bold** text", 1, "bold")]
    public void Inline_tokens(string line, int group, string value)
    {
        var m = LightMarkdown.Inline().Match(line);
        Assert.True(m.Success);
        Assert.True(m.Groups[group].Success);
        Assert.Equal(value, m.Groups[group].Value);
    }

    [Theory]
    [InlineData("call record_decision with the snake_case_name")]
    [InlineData("2 * 3 * 4 is 24")]
    [InlineData("a_b")]
    public void No_italics_inside_words_or_math(string line)
    {
        foreach (System.Text.RegularExpressions.Match m in LightMarkdown.Inline().Matches(line))
            Assert.False(m.Groups[6].Success || m.Groups[7].Success, m.Value);
    }

    [Fact]
    public void Urls_keep_their_underscores_and_rules_are_dividers()
    {
        var m = LightMarkdown.Inline().Match("see https://example.com/a_b_c/d_e here");
        Assert.True(m.Groups[5].Success);
        Assert.Equal("https://example.com/a_b_c/d_e", m.Groups[5].Value);
        Assert.True(LightMarkdown.IsRule("---"));
        Assert.True(LightMarkdown.IsRule("  *** "));
        Assert.False(LightMarkdown.IsRule("--- not a rule"));
        Assert.Equal("Approving only records it", LightMarkdown.Plain("_Approving only records it_"));
    }

    // ---- Year-end tax card ----

    private static HarvestPosition Pos(string sym, string acct, string? tax, decimal shares, decimal price, decimal? cost, DateOnly? acquired = null,
        ConcentrationClass cls = ConcentrationClass.Fund, IReadOnlyList<TaxLot>? lots = null) => new()
    {
        Symbol = sym, AccountId = acct, Account = acct, TaxType = tax, Shares = shares, Price = price, Cost = cost, Acquired = acquired, Class = cls,
        Sector = "Technology", Lots = lots ?? [],
    };

    private static HarvestResult YearEnd(YearEndFacts? facts = null, bool tagged = true) => TaxHarvest.Evaluate(new HarvestInput
    {
        Today = Today, AnyTagged = tagged, Rates = TaxRates.FromMarginal(0.284, 22), OrdinaryRate = 0.284,
        Facts = facts ?? new YearEndFacts(),
        Positions =
        [
            Pos("VOO", "Joint brokerage", "taxable", 20, 500, 12_000, new DateOnly(2024, 1, 2)),
            Pos("IVV", "Roth IRA", "roth", 2, 550, 1_000, Today.AddDays(-10)),
            Pos("XYZ", "Joint brokerage", "taxable", 300, 10, 6_000, Today.AddMonths(-4), ConcentrationClass.Single,
                [new TaxLot(Today.AddMonths(-4), 200, 4_400), new TaxLot(new DateOnly(2021, 5, 3), 100, 1_600)]),
        ],
    });

    [Fact]
    public void Year_end_card_is_a_concrete_to_do_list()
    {
        var facts = new YearEndFacts
        {
            HasPlan = true, RothConversion = 40_000, ConversionTax = 9_200, ConversionRate = 0.23, RothStrategy = "Filling the 22% bracket",
            PretaxAccounts = ["Rollover IRA"], RothAccounts = ["Roth IRA"],
        };
        var r = YearEnd(facts);
        var card = YearEndCard.Build(r, Today);

        // Each sale: shares, account, loss, term, replacement, buy-back date, wash-sale flags by name.
        Assert.Contains("Sell 20 shares of VOO** in Joint brokerage", card.Body);
        Assert.Contains("buy **VTI**", card.Body);
        Assert.Contains("Jan 7, 2027", card.Body);
        Assert.Contains("⚠ Wash sale: Bought IVV", card.Body);
        Assert.Contains("Sell 300 shares of XYZ", card.Body);
        Assert.Contains("buy **XLK**", card.Body);
        // Totals as dollars of loss and tax, never an account total.
        Assert.Contains("of losses used", card.Body);
        // Only the checklist items that apply, with the plan's numbers and where.
        Assert.Contains("convert about $40,000 from Rollover IRA to Roth IRA (filling the 22% bracket)", card.Body);
        Assert.Contains("Q4 estimated tax", card.Body);
        Assert.DoesNotContain("RMD", card.Body);
        Assert.DoesNotContain("HSA", card.Body);
        Assert.DoesNotContain("401(k)", card.Body);
        // Options are the plans, the recommended one marked; and the card opens the year-end view.
        Assert.Contains(card.Options, o => o.Id == "all" && o.Label.StartsWith("Harvest all 2 (~$", StringComparison.Ordinal));
        Assert.Contains(card.Options, o => o.Id == "none" && o.Label.StartsWith("Do nothing this year", StringComparison.Ordinal));
        Assert.Single(card.Options, o => o.Label.EndsWith("(recommended)", StringComparison.Ordinal));
        Assert.Contains(card.Options, o => o.Id == card.Recommended);
        Assert.Equal("drill", CardLinks.Split(card.Body).Target!.Kind);
        Assert.Contains("days left", card.Summary);
    }

    [Fact]
    public void Year_end_card_without_tagging_says_how_to_tag()
    {
        var card = YearEndCard.Build(YearEnd(tagged: false), Today);
        Assert.Contains("Retirement > Profile > Accounts", card.Body);
        Assert.Equal("tag", card.Recommended);
        Assert.Contains("tag your accounts", card.Summary);
    }

    [Fact]
    public void Year_end_card_lists_rmd_qcd_and_gain_room_when_they_apply()
    {
        var r = TaxHarvest.Evaluate(new HarvestInput
        {
            Today = Today, AnyTagged = true, GainRoom = 8_000, Rates = TaxRates.Assumed,
            Facts = new YearEndFacts { HasPlan = true, Rmd = 31_000, Qcd = 5_000, HsaEligible = true, HsaLimit = 8_550, HsaContributing = 4_000, PretaxAccounts = ["IRA"] },
            Positions = [Pos("WIN", "Brokerage", "taxable", 100, 100, 2_000, new DateOnly(2015, 1, 1))],
        });
        var card = YearEndCard.Build(r, Today);
        Assert.Contains("take about $31,000 from IRA", card.Body);
        Assert.Contains("$5,000", card.Body);
        Assert.Contains("sell WIN in Brokerage to realize about $8,000", card.Body);
        Assert.Contains("$4,550 of room left", card.Body);
        Assert.Equal("none", card.Recommended);
        Assert.Single(card.Options);
    }

    // ---- Concern card ----

    [Fact]
    public void Concern_card_lists_positions_with_shares_to_sell()
    {
        var acct = new ConcernAccount("pf_1", "Brokerage", "taxable",
            [new ConcernHolding { Symbol = "LMT", Name = "Lockheed Martin", Shares = 120, Price = 450m, Value = 54_000m }]);
        var c = new Concern("conc-LMT", "high", "concentration", "LMT is too big a bet", "LMT is 24% of Brokerage.", "Trim LMT to 10% of the account.",
            [new ConcernRef("LMT", "pf_1")], ["Brokerage"], "high", 24,
            [new ConcernOption("a", "Trim LMT to 10%", "Sell about 58% of the position"), new ConcernOption("b", "Keep", "")], "a", 90);
        var body = ConcernCard.Body(c, [acct], "/api/stocks/scenarios/LMT?portfolio=pf_1");
        Assert.Contains("LMT (Lockheed Martin) in Brokerage: 120 shares at $450.00 → sell about 70 shares", body);
        Assert.Contains("★ Trim LMT to 10%: Sell about 58% of the position (recommended)", body);
        Assert.DoesNotContain("54,000", body);   // never the holding's $ value beside its weight
        Assert.Equal("Open Scenarios: LMT", CardLinks.Split(body).Target!.Label);
        Assert.Equal("concern", CardLinks.Split(ConcernCard.Body(c, [acct], null)).Target!.Kind);
    }

    // ---- Retirement cards ----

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
    public void Retirement_cards_say_what_where_and_when()
    {
        IReadOnlyList<AccountBalance> accounts =
        [
            new("pf_1", "Rollover IRA", TaxTypes.PreTax, 0, 1, null, 0, 0, 0, 0, [], true),
            new("pf_2", "Roth IRA", TaxTypes.Roth, 0, 1, null, 0, 0, 0, 0, [], true),
        ];
        var due = RetirementCards.Due(CardPlan(), RetirementFixtures.Couple(), new DateOnly(2026, 12, 6), accounts);
        var roth = due.Single(c => c.Key == "roth-2026");
        Assert.Contains("convert about $42,000 from Rollover IRA to Roth IRA", roth.Body);
        Assert.Contains("Dec 31", roth.Body);
        Assert.Equal(("retirement", "roth"), Kv(CardLinks.Split(roth.Body).Target));
        var rmd = due.Single(c => c.Key == "rmd-2026");
        Assert.Contains("withdraw about $30,000 from Rollover IRA", rmd.Body);
        var tlh = due.Single(c => c.Key == "tlh-2026");
        Assert.Contains("buy IXUS", tlh.Body);
        Assert.Contains("Jan 6, 2027", tlh.Body);
        Assert.Equal("drill", CardLinks.Split(tlh.Body).Target!.Kind);
        var drift = due.Single(c => c.Key.StartsWith("drift-", StringComparison.Ordinal));
        Assert.Contains("inside Rollover IRA and Roth IRA first", drift.Body);
        // Values of the accounts never appear: only their names.
        Assert.All(due, c => Assert.Contains("ecommendation", c.Body));
    }
}
