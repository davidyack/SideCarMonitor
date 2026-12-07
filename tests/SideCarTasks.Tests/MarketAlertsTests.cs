using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

public class MarketAlertsTests
{
    private static readonly DateTime Midday = new(2026, 12, 7, 12, 0, 0);

    private static MarketMoveInput In(double? port = 0.2, double? portSigma = 0.9, double? spy = 0.1, double? vixPct = 1, double? vix = 16,
        DateTime? at = null, bool trading = true, params HeldMove[] held) =>
        new(at ?? Midday, trading, "open", port, portSigma, spy, 1.1, vixPct, vix, held);

    [Fact]
    public void Quiet_day_sends_nothing()
    {
        var mem = new MarketAlertMemory();
        Assert.Empty(MarketAlertRules.Evaluate(In(), mem));
        Assert.Equal(0, mem.Count);
    }

    [Fact]
    public void Portfolio_move_is_relative_to_its_own_volatility_with_a_floor()
    {
        // 2σ of a 0.9% daily vol = 1.8%: -1.9% fires.
        var a = Assert.Single(MarketAlertRules.Evaluate(In(port: -1.9, spy: -0.8), new MarketAlertMemory()));
        Assert.Equal("portfolio", a.Kind);
        Assert.Equal("Portfolio −1.9% today", a.Title);
        Assert.Contains("S&P −0.8%", a.Detail);
        // A calm portfolio (σ 0.5%) still needs 1.5%: -1.2% is 2.4σ but under the floor.
        Assert.Empty(MarketAlertRules.Evaluate(In(port: -1.2, portSigma: 0.5), new MarketAlertMemory()));
        // No volatility yet: 2.5% fixed.
        Assert.Empty(MarketAlertRules.Evaluate(In(port: -2.2, portSigma: null), new MarketAlertMemory()));
        Assert.Single(MarketAlertRules.Evaluate(In(port: -2.6, portSigma: null), new MarketAlertMemory()));
    }

    [Fact]
    public void Portfolio_text_names_the_biggest_mover_and_never_dollars()
    {
        var a = MarketAlertRules.Evaluate(In(port: -2.8, spy: -1.9, held: [new("NVDA", -6.1, 3.0, 0.5, 1.5), new("VTI", -1.8, 1.0, 0.2, 30)]), new MarketAlertMemory())[0];
        Assert.Equal("Portfolio −2.8% today", a.Title);
        Assert.Contains("biggest: NVDA −6.1%", a.Detail);
        Assert.DoesNotContain("$", a.Title + a.Detail);
    }

    [Fact]
    public void Spy_rides_along_with_the_portfolio_alert_and_alerts_alone_otherwise()
    {
        var mem = new MarketAlertMemory();
        var both = MarketAlertRules.Evaluate(In(port: -2.5, spy: -2.3), mem);
        Assert.Equal("portfolio", Assert.Single(both).Kind);
        // SPY alone (the portfolio held up).
        var alone = MarketAlertRules.Evaluate(In(port: -0.5, spy: 2.1), new MarketAlertMemory());
        Assert.Equal("S&P 500 +2.1% today", Assert.Single(alone).Title);
    }

    [Fact]
    public void Vix_jump_or_high_level()
    {
        Assert.Equal("vix", Assert.Single(MarketAlertRules.Evaluate(In(vixPct: 24, vix: 22), new MarketAlertMemory())).Kind);
        Assert.Equal("VIX above 30: 32", Assert.Single(MarketAlertRules.Evaluate(In(vixPct: 3, vix: 32), new MarketAlertMemory())).Title);
        Assert.Empty(MarketAlertRules.Evaluate(In(vixPct: 12, vix: 25), new MarketAlertMemory()));
    }

    [Fact]
    public void Held_stock_wakes_like_the_monitor_only_when_big_enough_in_the_portfolio()
    {
        var big = new HeldMove("AAPL", -5.2, 1.8, 0.4, 6.0);     // 2.9σ, 6% of everything
        var tiny = new HeldMove("XYZ", -12, 2.0, 3.0, 0.8);        // huge move, too small a position
        var gap = new HeldMove("MSFT", 2.0, 1.5, 2.4, 4.0);        // 1.3σ but a 2.4 ATR gap
        var list = MarketAlertRules.Evaluate(In(held: [big, tiny, gap]), new MarketAlertMemory());
        Assert.Equal(["stock:AAPL", "stock:MSFT"], list.Select(a => a.Key).ToArray());
        Assert.Equal("AAPL −5.2% today (2.9σ)", list[0].Title);
        Assert.Contains("6% of your holdings", list[0].Detail);
        Assert.Contains("gapped up 2.4 ATR", list[1].Detail);
    }

    [Fact]
    public void Once_a_day_per_kind_then_only_when_markedly_worse_or_reversed()
    {
        var mem = new MarketAlertMemory();
        var first = Assert.Single(MarketAlertRules.Evaluate(In(port: -2.0), mem));
        Assert.Equal("mkt-2026-12-07-portfolio-1", first.Id);
        Assert.Empty(MarketAlertRules.Evaluate(In(port: -2.5), mem));        // 2.8σ vs 2.2σ: not another 1σ
        var worse = Assert.Single(MarketAlertRules.Evaluate(In(port: -3.0), mem)); // 3.3σ
        Assert.Equal("mkt-2026-12-07-portfolio-2", worse.Id);
        Assert.Single(MarketAlertRules.Evaluate(In(port: 2.0), mem));         // reversed
        // A new day starts fresh.
        var tomorrow = Assert.Single(MarketAlertRules.Evaluate(In(port: -2.0, at: Midday.AddDays(1)), mem));
        Assert.Equal("mkt-2026-12-08-portfolio-1", tomorrow.Id);
    }

    [Fact]
    public void At_most_four_a_day_but_a_halt_always_goes_out()
    {
        var mem = new MarketAlertMemory();
        var held = Enumerable.Range(0, 6).Select(i => new HeldMove("S" + (char)('A' + i), -8, 2.0, 0, 5)).ToArray();
        var list = MarketAlertRules.Evaluate(In(port: -3, spy: -1, vixPct: 30, vix: 28, held: held), mem);
        Assert.Equal(MarketAlertRules.MaxPerDay, list.Count);
        Assert.Empty(MarketAlertRules.Evaluate(In(port: -5, spy: -1, held: held), mem));
        var halt = MarketAlertRules.Evaluate(In(port: -6, spy: -7.4, held: held), mem);
        Assert.Equal("halt", Assert.Single(halt).Kind);
        Assert.StartsWith("Market-wide halt likely", halt[0].Title);
    }

    [Fact]
    public void Only_during_and_just_after_the_session_on_trading_days()
    {
        Assert.Empty(MarketAlertRules.Evaluate(In(port: -4, at: new DateTime(2026, 12, 7, 9, 31, 0)), new MarketAlertMemory()));
        Assert.Empty(MarketAlertRules.Evaluate(In(port: -4, at: new DateTime(2026, 12, 7, 17, 0, 0)), new MarketAlertMemory()));
        Assert.Empty(MarketAlertRules.Evaluate(In(port: -4, trading: false), new MarketAlertMemory()));
        Assert.Single(MarketAlertRules.Evaluate(In(port: -4, at: new DateTime(2026, 12, 7, 16, 20, 0)), new MarketAlertMemory()));
    }

    [Fact]
    public void Big_day_for_the_story()
    {
        Assert.True(MarketAlertRules.BigDay(1, 0.1, 1, 0.1, 1));
        Assert.True(MarketAlertRules.BigDay(0, -1.6, 1.0, 0.1, 1));
        Assert.True(MarketAlertRules.BigDay(0, 0.2, 1.0, 1.8, 1.1));
        Assert.False(MarketAlertRules.BigDay(0, -1.2, 1.0, 0.5, 1.1));
        Assert.False(MarketAlertRules.BigDay(0, null, null, null, null));
    }

    [Fact]
    public void Stocks_alerts_are_worth_a_look()
    {
        Assert.True(ActivityRules.Worth(new("stocks", "Portfolio −2.8% today", true, Midday)));
    }
}

public class InsightStoryClipTests
{
    [Fact]
    public void Long_story_is_cut_at_a_boundary_never_mid_word()
    {
        var sentence = "Frontline quarterly results lifted tankers while the S&P slipped. ";
        var story = string.Concat(Enumerable.Repeat(sentence, 80));
        var s = InsightStory.Parse("{\"story\":\"" + story + "\"}", [])!;
        Assert.True(s.Story.Length <= InsightStory.MaxStory);
        Assert.EndsWith("slipped. …", s.Story);
        Assert.DoesNotContain("qua…", s.Story);
        // A story the old 1,200 cap cut ("Frontline qua") now arrives whole.
        var medium = string.Concat(Enumerable.Repeat(sentence, 25)).Trim();
        Assert.Equal(medium, InsightStory.Parse("{\"story\":\"" + medium + "\"}", [])!.Story);
    }

    [Fact]
    public void Clip_falls_back_to_the_last_space()
    {
        Assert.Equal("alpha beta…", InsightStory.Clip("alpha beta gamma", 14));
        Assert.Equal("short", InsightStory.Clip("short", 14));
    }

    [Fact]
    public void A_reply_cut_off_mid_json_keeps_its_story()
    {
        var s = InsightStory.Parse("{\"story\":\"Energy led. Frontline rose 4% on rates.\\nNext line", [])!;
        Assert.Equal("Energy led. Frontline rose 4% on rates.\nNext line", s.Story);
    }

    [Fact]
    public void Bullets_and_paragraphs()
    {
        var blocks = InsightStory.Blocks("Stocks fell hard.\n\n- NVDA -6% on export curbs\n* Treasuries rallied\nWatch the Fed.");
        Assert.Equal(4, blocks.Count);
        Assert.False(blocks[0].Bullet);
        Assert.True(blocks[1].Bullet);
        Assert.Equal("NVDA -6% on export curbs", blocks[1].Text);
        Assert.Equal("Treasuries rallied", blocks[2].Text);
        Assert.False(blocks[3].Bullet);
        // A negative number at the start of a line isn't a bullet.
        Assert.False(InsightStory.Blocks("-2.1% today")[0].Bullet);
    }

    [Fact]
    public void Moves_to_consider_are_parsed_and_masked()
    {
        var reply = """
            {"story":"Rough day.","moves":[
              {"action":"Trim NVDA into strength","symbol":"$nvda","size":"a third of the position (~2% of the IRA)","why":"14% of the IRA after the run; the account total is $250,100","risk":"It keeps running"},
              {"action":"Buy VTI on weakness","symbol":"VTI","size":"1% of the brokerage","why":"Below target","risk":"Further drop"},
              {"symbol":"X"}]}
            """;
        var s = InsightStory.Parse(reply, [250_100m])!;
        Assert.Equal(2, s.Moves!.Count);
        Assert.Equal("NVDA", s.Moves[0].Symbol);
        Assert.Contains("$•••", s.Moves[0].Why);
        Assert.Equal("1% of the brokerage", s.Moves[1].Size);
        Assert.Empty(InsightStory.Parse("{\"story\":\"Quiet.\"}", [])!.Moves!);
    }
}
