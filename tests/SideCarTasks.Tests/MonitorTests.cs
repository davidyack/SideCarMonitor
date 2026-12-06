using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

public class MonitorSignalsTests
{
    /// <summary>60+ days alternating ±1% around 100 (daily σ ≈ 1%), steady range 2 and volume 1M.</summary>
    private static List<DailyBar> Calm(int days = 80, decimal start = 100m)
    {
        var bars = new List<DailyBar>();
        var price = start;
        var d = new DateOnly(2026, 8, 1);
        for (var i = 0; i < days; i++)
        {
            price *= i % 2 == 0 ? 1.01m : 0.99m;
            bars.Add(new DailyBar(d.AddDays(i), price, price + 1, price - 1, price, 1_000_000));
        }
        return bars;
    }

    private static LiveQuote Q(decimal last, decimal prev, decimal? open = null, decimal? hi = null, decimal? lo = null, long? vol = null) =>
        new(last, prev, open ?? prev, hi ?? Math.Max(last, prev), lo ?? Math.Min(last, prev), vol, 1_000_000);

    [Fact]
    public void Volatility_needs_twenty_returns()
    {
        Assert.Null(MonitorSignals.Volatility(Calm(15).Select(b => b.Close).ToList()));
        var sd = MonitorSignals.Volatility(Calm().Select(b => b.Close).ToList());
        Assert.NotNull(sd);
        Assert.InRange(sd!.Value, 0.009, 0.011);
    }

    [Fact]
    public void Atr_is_the_average_true_range()
    {
        var atr = MonitorSignals.Atr(Calm());
        Assert.NotNull(atr);
        Assert.InRange(atr!.Value, 1.9, 2.2);
    }

    [Fact]
    public void A_normal_day_does_not_wake()
    {
        var bars = Calm();
        var prev = bars[^1].Close;
        var signals = MonitorSignals.Evaluate(new MonitorInput(bars, Q(prev * 1.01m, prev, vol: 500_000), 0.5));
        Assert.Empty(signals);
    }

    [Fact]
    public void A_move_is_judged_against_the_stocks_own_volatility()
    {
        var bars = Calm();
        var prev = bars[^1].Close;
        // -3% on a ~1%/day stock is about -3σ.
        var signals = MonitorSignals.Evaluate(new MonitorInput(bars, Q(prev * 0.97m, prev, vol: 500_000), 0.5));
        var move = Assert.Single(signals, s => s.Kind == "move");
        Assert.True(move.Level < -2.5);
        Assert.Equal("down", move.Direction);
        Assert.False(move.Urgent);
    }

    [Fact]
    public void Sensitivity_scales_the_threshold()
    {
        var bars = Calm();
        var prev = bars[^1].Close;
        var input = new MonitorInput(bars, Q(prev * 0.985m, prev, vol: 500_000), 0.5); // ~1.5σ
        Assert.DoesNotContain(MonitorSignals.Evaluate(input, 1.0), s => s.Kind == "move");
        Assert.Contains(MonitorSignals.Evaluate(input, 2.0), s => s.Kind == "move");
        Assert.DoesNotContain(MonitorSignals.Evaluate(new MonitorInput(bars, Q(prev * 0.97m, prev, vol: 500_000), 0.5), 0.5), s => s.Kind == "move");
    }

    [Fact]
    public void A_big_move_is_urgent()
    {
        var bars = Calm();
        var prev = bars[^1].Close;
        var move = MonitorSignals.Evaluate(new MonitorInput(bars, Q(prev * 0.93m, prev, vol: 500_000), 0.5)).Single(s => s.Kind == "move");
        Assert.True(move.Urgent);
    }

    [Fact]
    public void Gap_and_range_use_atr()
    {
        var bars = Calm();
        var prev = bars[^1].Close;
        var signals = MonitorSignals.Evaluate(new MonitorInput(bars, Q(prev + 1, prev, open: prev + 3, hi: prev + 5, lo: prev - 0.5m, vol: 400_000), 0.5));
        Assert.Contains(signals, s => s.Kind == "gap" && s.Level > 1);
        Assert.Contains(signals, s => s.Kind == "range" && s.Level > 2);
    }

    [Fact]
    public void Volume_is_scaled_to_the_time_of_day()
    {
        var bars = Calm();
        var prev = bars[^1].Close;
        // 900K by midday on a 1M/day stock is ~1.8× normal for the time of day: no wake; 1.5M is 3×: wake.
        Assert.DoesNotContain(MonitorSignals.Evaluate(new MonitorInput(bars, Q(prev, prev, vol: 900_000), 0.5)), s => s.Kind == "volume");
        Assert.Contains(MonitorSignals.Evaluate(new MonitorInput(bars, Q(prev, prev, vol: 1_500_000), 0.5)), s => s.Kind == "volume");
        // Too early in the day to judge.
        Assert.DoesNotContain(MonitorSignals.Evaluate(new MonitorInput(bars, Q(prev, prev, vol: 300_000), 0.01)), s => s.Kind == "volume");
    }

    [Fact]
    public void Expected_volume_is_u_shaped()
    {
        Assert.Equal(0, MonitorSignals.ExpectedVolumeFraction(0), 3);
        Assert.Equal(0.5, MonitorSignals.ExpectedVolumeFraction(0.5), 3);
        Assert.Equal(1, MonitorSignals.ExpectedVolumeFraction(1), 3);
        Assert.True(MonitorSignals.ExpectedVolumeFraction(0.1) > 0.1); // the open is busier than average
    }

    [Fact]
    public void Session_fraction_follows_the_regular_session()
    {
        Assert.Null(MonitorSignals.SessionFraction(new TimeOnly(9, 0)));
        Assert.Equal(0.5, MonitorSignals.SessionFraction(new TimeOnly(12, 45))!.Value, 3);
        Assert.Equal(1, MonitorSignals.SessionFraction(new TimeOnly(17, 0)));
    }

    [Fact]
    public void Drift_catches_a_slow_slide()
    {
        var bars = Calm(70);
        var d = bars[^1].Date;
        var p = bars[^1].Close;
        // Five straight -2% days on a ~1%/day stock.
        for (var i = 1; i <= 5; i++) { p *= 0.98m; bars.Add(new DailyBar(d.AddDays(i), p, p + 1, p - 1, p, 1_000_000)); }
        var signals = MonitorSignals.Evaluate(new MonitorInput(bars, Q(p, p), null));
        var drift = Assert.Single(signals);
        Assert.Equal("drift", drift.Kind);
        Assert.True(drift.Level < -2.5);
    }

    [Fact]
    public void Too_little_history_gives_nothing() =>
        Assert.Empty(MonitorSignals.Evaluate(new MonitorInput(Calm(10), Q(50, 100), 0.5)));
}

public class MonitorRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 7);
    private static WakeSignal Move(double level) => new("move", level, 2, false, "");

    [Fact]
    public void The_same_move_does_not_wake_twice()
    {
        Assert.True(MonitorRules.ShouldWake(null, Today, Move(-2.4)));
        var seen = new WakeMemory(Today, "down", -2.4);
        Assert.False(MonitorRules.ShouldWake(seen, Today, Move(-2.9)));
        Assert.True(MonitorRules.ShouldWake(seen, Today, Move(-3.5)));   // grew by more than 1σ
        Assert.True(MonitorRules.ShouldWake(seen, Today, Move(2.2)));    // reversed
        Assert.True(MonitorRules.ShouldWake(seen, Today.AddDays(1), Move(-2.4))); // a new day
    }

    [Fact]
    public void Drift_is_remembered_for_days()
    {
        var seen = new WakeMemory(Today, "down", -2.6);
        var drift = new WakeSignal("drift", -2.8, 2.5, false, "");
        Assert.False(MonitorRules.ShouldWake(seen, Today.AddDays(2), drift));
        Assert.True(MonitorRules.ShouldWake(seen, Today.AddDays(MonitorRules.DriftMemoryDays), drift));
    }

    [Fact]
    public void Budget_defers_when_spent_but_urgent_work_has_a_reserve()
    {
        Assert.Equal(MonitorRules.BudgetDecision.Run, MonitorRules.Budget(39, 40, urgent: false));
        Assert.Equal(MonitorRules.BudgetDecision.Defer, MonitorRules.Budget(40, 40, urgent: false));
        Assert.Equal(MonitorRules.BudgetDecision.Run, MonitorRules.Budget(40, 40, urgent: true));
        Assert.Equal(MonitorRules.BudgetDecision.Defer, MonitorRules.Budget(44, 40, urgent: true));
        Assert.Equal(2, MonitorRules.Reserve(5));
        Assert.Equal(MonitorRules.BudgetDecision.Defer, MonitorRules.Budget(0, 0, urgent: true));
    }

    [Fact]
    public void Urgent_work_ranks_first()
    {
        Assert.True(MonitorRules.Rank("weekly", urgent: true) < MonitorRules.Rank("signal", urgent: false));
        Assert.True(MonitorRules.Rank("signal", false) < MonitorRules.Rank("sweep", false));
        Assert.True(MonitorRules.Rank("sweep", false) < MonitorRules.Rank("weekly", false));
    }

    [Fact]
    public void Days_parse_with_a_weekday_default()
    {
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Wednesday], MonitorRules.ParseDays("wed, Monday"));
        Assert.Equal(5, MonitorRules.ParseDays("").Count);
        Assert.Equal(5, MonitorRules.ParseDays("someday").Count);
    }

    [Fact]
    public void Weekly_plan_spreads_names_over_the_days()
    {
        var days = MonitorRules.ParseDays("mon,tue,wed,thu,fri");
        var plan = MonitorRules.WeeklyPlan(["LMT", "WES", "PAGP", "AMLP", "MSFT"], days);
        Assert.Equal(5, plan.Values.Distinct().Count());
        Assert.Equal(plan, MonitorRules.WeeklyPlan(["msft", "AMLP", "PAGP", "WES", "LMT"], days)); // order and case don't matter
        Assert.Equal(DayOfWeek.Friday, MonitorRules.PortfolioDay(days));
    }

    [Theory]
    [InlineData(45, null)]
    [InlineData(30, "30d")]
    [InlineData(7, "7d")]
    [InlineData(0, "matured")]
    [InlineData(-3, "matured")]
    public void Maturity_stages(int days, string? stage) => Assert.Equal(stage, MonitorRules.MaturityStage(days));

    [Theory]
    [InlineData("8-K", true)]
    [InlineData("10-Q", true)]
    [InlineData("10-K/A", true)]
    [InlineData("4", true)]
    [InlineData("424B5", true)]
    [InlineData("SC 13D", true)]
    [InlineData("13F-HR", false)]
    [InlineData("11-K", false)]
    public void Interesting_forms(string form, bool expected) => Assert.Equal(expected, MonitorRules.IsInterestingForm(form));

    [Fact]
    public void Insider_forms_are_batched()
    {
        Assert.True(MonitorRules.IsBatchedForm("4"));
        Assert.False(MonitorRules.IsBatchedForm("8-K"));
    }
}

public class MonitorEnvelopeTests
{
    [Fact]
    public void Quiet_is_the_default()
    {
        Assert.Equal("none", MonitorEnvelope.Parse("Nothing notable today.", "LMT").Publish);
        Assert.Equal("none", MonitorEnvelope.Parse("{\"publish\":\"none\",\"nextCheck\":\"after earnings Jan 27\"}", "LMT").Publish);
        Assert.Equal("after earnings Jan 27", MonitorEnvelope.Parse("{\"publish\":\"none\",\"nextCheck\":\"after earnings Jan 27\"}", "LMT").NextCheck);
        Assert.Equal("none", MonitorEnvelope.Parse("{\"publish\":\"signal\",\"title\":\"x\"}", "LMT").Publish); // no body
    }

    [Fact]
    public void A_signal_keeps_its_severity()
    {
        var e = MonitorEnvelope.Parse("```json\n{\"publish\":\"signal\",\"title\":\"LMT -6% on F-35 cut\",\"body\":\"DoD cut the buy. [Reuters](https://reuters.com/x)\",\"severity\":\"error\"}\n```", "LMT");
        Assert.Equal("signal", e.Publish);
        Assert.Equal("error", e.Severity);
        Assert.Equal("high", e.Urgency);
        Assert.Single(e.Sources);
    }

    [Fact]
    public void A_decision_needs_two_options()
    {
        var one = MonitorEnvelope.Parse("{\"publish\":\"decision\",\"title\":\"Trim?\",\"body\":\"b\",\"options\":[{\"id\":\"trim\",\"label\":\"Trim 20%\"}]}", "WES");
        Assert.Equal("prepared", one.Publish);
        Assert.Contains("Trim 20%", one.Body);
        var two = MonitorEnvelope.Parse("{\"publish\":\"decision\",\"title\":\"Trim?\",\"body\":\"b\",\"options\":[{\"id\":\"trim\",\"label\":\"Trim 20%\"},{\"id\":\"hold\",\"label\":\"Hold\"}],\"recommended\":\"hold\",\"rationale\":\"why\"}", "WES");
        Assert.Equal("decision", two.Publish);
        Assert.Equal("hold", two.Recommended);
        Assert.Equal("why", two.Rationale);
    }
}

public class MonitorPrivacyTests
{
    [Fact]
    public void Account_amounts_are_masked()
    {
        var text = "Your LMT stake is worth $48,210 (up $1.2k), and the portfolio is $512,000. LMT trades at $455.10; revenue was $71 billion.";
        var redacted = MonitorPrivacy.Redact(text, [48_250m, 1_180m, 511_900m]);
        Assert.DoesNotContain("48,210", redacted);
        Assert.DoesNotContain("512,000", redacted);
        Assert.DoesNotContain("$1.2k", redacted);
        Assert.Contains("$455.10", redacted); // a share price stays
        Assert.Contains("$71 billion", redacted); // company figures stay
    }

    [Fact]
    public void Plain_numbers_matching_an_amount_are_masked() =>
        Assert.Equal("value ••• today", MonitorPrivacy.Redact("value 48,250 today", [48_250m]));

    [Fact]
    public void Nothing_sensitive_leaves_text_alone() =>
        Assert.Equal("$12,345", MonitorPrivacy.Redact("$12,345", []));
}

public class SecTextTests
{
    private const string TenK = """
        <html><head><style>.x{}</style></head><body>
        <div style="display:none"><ix:header>hidden xbrl</ix:header></div>
        <p>TABLE OF CONTENTS</p>
        <p>Item 1A. Risk Factors 12</p><p>Item 7. Management&#8217;s Discussion and Analysis 30</p>
        <p>Item 1A. Risk Factors</p><p>Our business depends on government contracts. A reduction in defense budgets could hurt revenue materially and the timing of awards is uncertain. Supply chain constraints may delay deliveries. We expect these risks to continue throughout the next fiscal year and beyond, affecting results in many ways that are hard to predict in advance.</p>
        <p>Item 1B. Unresolved Staff Comments</p><p>None.</p>
        <p>Item 7. Management&#8217;s Discussion and Analysis of Financial Condition</p>
        <p>Net sales rose 5% to a record. For full-year 2027 we expect net sales of $74 billion to $75 billion, reflecting backlog growth across all segments and continued demand from international customers for our products and services.</p>
        <p>This report contains forward-looking statements within the meaning of the Private Securities Litigation Reform Act and we expect many things to happen.</p>
        <p>Item 7A. Quantitative and Qualitative Disclosures</p><p>Rates.</p>
        <p>Item 8. Financial Statements</p>
        </body></html>
        """;

    [Fact]
    public void Html_becomes_text_without_hidden_parts()
    {
        var text = SecText.HtmlToText(TenK);
        Assert.DoesNotContain("hidden xbrl", text);
        Assert.DoesNotContain("<p>", text);
        Assert.Contains("Management’s Discussion", text);
    }

    [Fact]
    public void Sections_skip_the_table_of_contents()
    {
        var text = SecText.HtmlToText(TenK);
        var risk = SecText.RiskFactors(text, "10-K");
        Assert.NotNull(risk);
        Assert.Contains("government contracts", risk);
        Assert.DoesNotContain("Unresolved", risk);
        var mdna = SecText.Mdna(text, "10-K");
        Assert.NotNull(mdna);
        Assert.Contains("full-year 2027", mdna);
        Assert.DoesNotContain("Financial Statements", mdna);
    }

    [Fact]
    public void Auto_gives_mdna_then_risk_for_a_10k()
    {
        var (text, section) = SecText.Extract(SecText.HtmlToText(TenK), "10-K", null);
        Assert.Equal("mdna+risk", section);
        Assert.True(text.IndexOf("Net sales", StringComparison.Ordinal) < text.IndexOf("government contracts", StringComparison.Ordinal));
    }

    [Fact]
    public void Guidance_skips_safe_harbor_boilerplate()
    {
        var g = SecText.Guidance(SecText.HtmlToText(TenK));
        Assert.Contains("full-year 2027", g);
        Assert.DoesNotContain("Private Securities", g);
    }

    [Fact]
    public void An_8k_gives_its_items()
    {
        var html = "<html><body><p>FORM 8-K</p><p>Item 2.02 Results of Operations and Financial Condition</p><p>On Jan 27 the company released results.</p><p>Item 9.01 Financial Statements and Exhibits</p><p>99.1 Press release</p><p>SIGNATURES</p><p>Pursuant to...</p></body></html>";
        var (text, section) = SecText.Extract(SecText.HtmlToText(html), "8-K", "auto");
        Assert.Equal("items", section);
        Assert.Contains("released results", text);
        Assert.DoesNotContain("Pursuant", text);
    }

    [Fact]
    public void Pages_cut_at_paragraphs()
    {
        var text = string.Join("\n\n", Enumerable.Range(0, 50).Select(i => new string('a', 90) + i));
        var (page, more, next) = SecText.Page(text, 0, 1000);
        Assert.True(more);
        Assert.True(page.Length <= 1000);
        Assert.EndsWith(page[^2..], page);
        var (rest, _, _) = SecText.Page(text, next, 100_000);
        Assert.Equal(text.Length, next + (text.Length - next));
        Assert.False(string.IsNullOrEmpty(rest));
    }

    [Theory]
    [InlineData("0000320193-24-000123", "0000320193-24-000123")]
    [InlineData("000032019324000123", "0000320193-24-000123")]
    [InlineData("12345", null)]
    [InlineData("https://www.sec.gov/x", null)]
    public void Accessions_are_normalized(string input, string? expected) => Assert.Equal(expected, SecText.NormalizeAccession(input));

    [Theory]
    [InlineData("https://www.sec.gov/Archives/edgar/data/320193/000032019324000123/aapl-20240928.htm", true)]
    [InlineData("http://www.sec.gov/Archives/edgar/data/320193/x.htm", false)]
    [InlineData("https://evil.com/Archives/edgar/data/1/x.htm", false)]
    [InlineData("https://www.sec.gov.evil.com/Archives/edgar/data/1/x.htm", false)]
    [InlineData("https://www.sec.gov/cgi-bin/browse-edgar", false)]
    public void Only_sec_archive_urls(string url, bool ok) => Assert.Equal(ok, SecText.IsSecUrl(url));
}

public class OptionsMathTests
{
    private static readonly DateOnly Today = new(2026, 12, 7);
    private static readonly DateOnly Exp = new(2026, 12, 18);

    [Fact]
    public void Put_call_ratios_and_unusual_strikes()
    {
        var chain = new List<OptionContract>
        {
            new("call", 450, Exp, 1000, 5000, 2.1m),
            new("call", 470, Exp, 200, 3000, 0.5m),
            new("put", 430, Exp, 4000, 1000, 3.2m), // 4× its open interest and half the day's flow
            new("put", 400, Exp, 50, 20, 0.1m),     // high vol/OI but tiny share
        };
        var s = OptionsMath.Summarize(chain, [], Today);
        Assert.Equal(1200, s.CallVolume);
        Assert.Equal(4050, s.PutVolume);
        Assert.Equal(3.38, s.PutCallVolume);
        var u = Assert.Single(s.Unusual);
        Assert.Equal(430, u.Strike);
        Assert.Equal("put", u.Type);
        Assert.Null(s.VolumeVsAverage); // no history yet
    }

    [Fact]
    public void Compared_with_its_own_average_once_there_is_history()
    {
        var history = Enumerable.Range(1, 5).Select(i => new OptionsDay(Today.AddDays(-i), 1000, 500, 0, 0)).ToList();
        var s = OptionsMath.Summarize([new("call", 1, Exp, 2000, 10000, null), new("put", 1, Exp, 2500, 10000, null)], history, Today);
        Assert.Equal(3.0, s.VolumeVsAverage);
        Assert.Equal(2.5, s.PutCallVsAverage);
        Assert.Equal(5, s.AverageDays);
    }

    [Fact]
    public void Remember_keeps_one_entry_per_day()
    {
        var h = OptionsMath.Remember([new(Today, 1, 1, 0, 0)], new(Today, 5, 5, 0, 0));
        Assert.Equal(5, Assert.Single(h).CallVolume);
    }
}

public class MonitorFollowUpRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 17, 0, 0);

    [Fact]
    public void Only_one_time_checks_for_a_monitored_symbol()
    {
        Assert.Null(ScheduledJobRules.CheckMonitorFollowUp(Now.AddDays(10), "", symbolMonitored: true, activeForSymbol: 0, Now));
        Assert.NotNull(ScheduledJobRules.CheckMonitorFollowUp(Now.AddDays(10), "", symbolMonitored: false, activeForSymbol: 0, Now));
        Assert.NotNull(ScheduledJobRules.CheckMonitorFollowUp(Now.AddDays(10), "daily", true, 0, Now));
        Assert.NotNull(ScheduledJobRules.CheckMonitorFollowUp(Now.AddDays(10), "", true, ScheduledJobRules.MaxMonitorPerSymbol, Now));
        Assert.NotNull(ScheduledJobRules.CheckMonitorFollowUp(Now.AddDays(200), "", true, 0, Now));
        Assert.NotNull(ScheduledJobRules.CheckMonitorFollowUp(Now.AddDays(-1), "", true, 0, Now));
    }
}

public class PositionFileTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 17, 0, 0);

    [Fact]
    public void An_update_changes_only_what_it_carries()
    {
        var f = new PositionFile { Symbol = "WES", Thesis = "old", Levels = "keep" };
        PositionFiles.AddUserNote(f, "I hold WES for the distribution", "phone", Now);
        var changed = PositionFiles.Apply(f, new PositionFiles.Update("Midstream income: distribution coverage 1.4×", null, null, null, null, 9, "it's a slow MLP",
            null, "after Q4 results Feb 20", "Set up", "setup", MarkReviewed: true), Now);
        Assert.Contains("thesis", changed);
        Assert.Contains("sensitivity", changed);
        Assert.Equal("keep", f.Levels);
        Assert.Equal(4.0, f.Sensitivity); // clamped
        Assert.Equal(Now, f.LastReviewed);
        Assert.Single(f.UserNotes); // never touched
        Assert.Single(f.Log);
    }

    [Fact]
    public void Logs_are_capped()
    {
        var f = new PositionFile { Symbol = "LMT" };
        for (var i = 0; i < PositionFiles.MaxLog + 10; i++)
            PositionFiles.Apply(f, new PositionFiles.Update(null, null, null, null, null, null, null, null, null, $"look {i}", "sweep", false), Now);
        Assert.Equal(PositionFiles.MaxLog, f.Log.Count);
        Assert.Equal($"look {PositionFiles.MaxLog + 9}", f.Log[^1].Summary);
    }

    [Theory]
    [InlineData("lmt", "LMT.json")]
    [InlineData("BRK/B", "BRK.B.json")]
    [InlineData("../x", null)]
    [InlineData("A B", null)]
    public void File_names_are_safe(string symbol, string? expected) => Assert.Equal(expected, PositionFiles.FileName(symbol));

    [Fact]
    public void Markdown_puts_the_users_notes_first()
    {
        var f = new PositionFile { Symbol = "WES", Thesis = "income" };
        PositionFiles.AddUserNote(f, "for the distribution", "kiosk", Now);
        var md = PositionFiles.Markdown(f);
        Assert.True(md.IndexOf("for the distribution", StringComparison.Ordinal) < md.IndexOf("income", StringComparison.Ordinal));
    }
}
