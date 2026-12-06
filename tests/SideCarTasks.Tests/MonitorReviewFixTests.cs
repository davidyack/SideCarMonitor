using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>Rounded and worded totals are masked; amounts far from the totals stay.</summary>
public class MonitorPrivacyRoundingTests
{
    private static readonly decimal[] Totals = [1_263_412m, 48_250m];

    [Theory]
    [InlineData("The account is about $1M.")]
    [InlineData("The account is about $1.3M.")]
    [InlineData("The account is $1.26M.")]
    [InlineData("The account is $1.2M.")]          // truncated, not rounded
    [InlineData("The account is over $1 million.")]
    [InlineData("The account is 1.3 million.")]
    [InlineData("The account is 1.26 million dollars.")]
    [InlineData("The account is 1.26M.")]
    [InlineData("The account is $1,263,000.")]
    [InlineData("The account is $1,300,000.")]
    [InlineData("The account is 1,263,412.")]
    [InlineData("The account is $1.3mm.")]
    [InlineData("The account is $1263412.")]
    [InlineData("The account is $ 1.26 million.")]
    [InlineData("The account is $1.263 million.")]
    [InlineData("Your IRA is $48K.")]
    [InlineData("Your IRA is $48.3k.")]
    [InlineData("Your IRA is 48 thousand.")]
    [InlineData("Your IRA is $50,000.")]           // one significant digit: $45K-55K
    public void Totals_are_masked_at_the_precision_shown(string text)
    {
        var r = MonitorPrivacy.Redact(text, Totals);
        Assert.DoesNotMatch(@"\d", r);
        Assert.Contains("•••", r);
    }

    [Theory]
    [InlineData("LMT gained $12,400 this year.")]
    [InlineData("Up $80K on the position.")]          // ($50K would be the $48,250 portfolio rounded, so it's masked)
    [InlineData("The position is worth $310,000.")]
    [InlineData("A $2M insider sale.")]             // ~1.6x the total, outside its rounding
    [InlineData("A $900K block trade.")]
    [InlineData("A $1.5M buyback tranche.")]
    [InlineData("Revenue was $71 billion.")]
    [InlineData("LMT trades at $455.10.")]
    [InlineData("It's 1.5% of the portfolio.")]
    [InlineData("In 2026 it rose 12%.")]
    [InlineData("Volume 1,050 shares.")]
    [InlineData("Down $3,100 today.")]
    [InlineData("The stake is $30K.")]              // far from the $48,250 portfolio
    public void Other_amounts_stay(string text) => Assert.Equal(text, MonitorPrivacy.Redact(text, Totals));

    [Fact]
    public void One_digit_rounding_doesnt_reach_a_much_smaller_total() =>
        Assert.Equal("A $1M check.", MonitorPrivacy.Redact("A $1M check.", [512_000m]));

    [Fact]
    public void Precision_follows_the_last_shown_digit()
    {
        Assert.Equal(10_000m, MonitorPrivacy.PrecisionTolerance("1.26", 1_000_000m));
        Assert.Equal(500_000m, MonitorPrivacy.PrecisionTolerance("1", 1_000_000m));
        Assert.Equal(100_000m, MonitorPrivacy.PrecisionTolerance("1300000", 1m));
        Assert.Equal(1m, MonitorPrivacy.PrecisionTolerance("1263412", 1m));
        Assert.Equal(0.01m, MonitorPrivacy.PrecisionTolerance("455.10", 1m));
    }

    [Fact]
    public void Position_file_text_is_masked_but_user_notes_stay()
    {
        var f = new PositionFile { Symbol = "LMT", Thesis = "Core holding in the $1.26M account.", NextCheck = "after earnings" };
        f.KeyDates.Add(new PositionFile.KeyDate { Date = "2027-01-27", What = "earnings; account near 1.3 million" });
        f.Log.Add(new PositionFile.LogEntry { Summary = "Portfolio at $1.2M" });
        f.UserNotes.Add(new PositionFile.UserNote { Text = "my account is $1.26M, keep it" });
        Assert.True(PositionFiles.Redact(f, Totals));
        Assert.DoesNotContain("1.26", f.Thesis);
        Assert.DoesNotContain("1.3", f.KeyDates[0].What);
        Assert.DoesNotContain("1.2M", f.Log[0].Summary);
        Assert.Contains("$1.26M", f.UserNotes[0].Text);
        Assert.False(PositionFiles.Redact(f, Totals)); // nothing left to mask
    }
}

/// <summary>Follow-ups a monitor turn books: an hour ahead at least, and capped per turn.</summary>
public class MonitorFollowUpTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 10, 0, 0);

    [Fact]
    public void Now_or_the_past_is_refused()
    {
        Assert.NotNull(MonitorRules.CheckFollowUpBooking(Now, Now, 0, false));
        Assert.NotNull(MonitorRules.CheckFollowUpBooking(Now.AddMinutes(-30), Now, 0, false));
        Assert.NotNull(MonitorRules.CheckFollowUpBooking(Now.AddMinutes(59), Now, 0, false));
        Assert.Null(MonitorRules.CheckFollowUpBooking(Now.AddHours(1), Now, 0, false));
        Assert.Null(MonitorRules.CheckFollowUpBooking(Now.AddDays(3), Now, 0, false));
    }

    [Fact]
    public void A_follow_up_books_at_most_one_more()
    {
        Assert.Null(MonitorRules.CheckFollowUpBooking(Now.AddDays(1), Now, 0, true));
        Assert.NotNull(MonitorRules.CheckFollowUpBooking(Now.AddDays(1), Now, 1, true));
        Assert.Null(MonitorRules.CheckFollowUpBooking(Now.AddDays(1), Now, 1, false));
        Assert.NotNull(MonitorRules.CheckFollowUpBooking(Now.AddDays(1), Now, 2, false));
    }

    [Fact]
    public void An_unreadable_time_is_left_to_the_scheduler() => Assert.Null(MonitorRules.CheckFollowUpBooking(null, Now, 0, true));
}

/// <summary>The queue: merging, deferred duplicates, the cap and waiting routine filings.</summary>
public class MonitorQueueTests
{
    private static readonly DateTime Yesterday = new(2026, 12, 6, 17, 0, 0);
    private static readonly DateTime Today = new(2026, 12, 7, 16, 50, 0);

    [Fact]
    public void A_deferred_sweep_merges_with_todays()
    {
        var q = new List<MonitorWork>();
        var old = MonitorQueue.Add(q, "sweep", ["LMT", "WES"], ["Daily sweep", "WES: Form 4"], false, Yesterday);
        old.DeferredAt = Yesterday;
        var item = MonitorQueue.Add(q, "sweep", ["LMT", "NOC"], ["Daily sweep"], false, Today);
        Assert.Single(q);
        Assert.Same(old, item);
        Assert.Null(item.DeferredAt);
        Assert.Equal(Today, item.Created);
        Assert.Equal(["LMT", "NOC"], item.Symbols);
        Assert.Equal("Daily sweep", item.Reasons[0]);
        Assert.Contains("WES: Form 4", item.Reasons);
        Assert.Contains(item.Reasons, r => r.StartsWith("Also covers the sweep", StringComparison.Ordinal));
        Assert.Single(item.Reasons, r => r == "Daily sweep");
    }

    [Fact]
    public void A_deferred_portfolio_note_merges_too()
    {
        var q = new List<MonitorWork>();
        MonitorQueue.Add(q, "portfolio", [], ["Weekly portfolio note"], false, Yesterday).DeferredAt = Yesterday;
        MonitorQueue.Add(q, "portfolio", [], ["Weekly portfolio note"], false, Today);
        Assert.Single(q);
        Assert.Null(q[0].DeferredAt);
    }

    [Fact]
    public void Looks_at_one_name_merge_and_a_signal_outranks()
    {
        var q = new List<MonitorWork>();
        MonitorQueue.Add(q, "event", ["LMT"], ["8-K"], false, Today);
        MonitorQueue.Add(q, "signal", ["LMT"], ["move 3σ"], true, Today);
        MonitorQueue.Add(q, "weekly", ["LMT"], ["weekly"], false, Today);
        Assert.Equal(2, q.Count);
        Assert.Equal("signal", q[0].Kind);
        Assert.True(q[0].Urgent);
        Assert.Equal(["8-K", "move 3σ"], q[0].Reasons);
    }

    [Fact]
    public void The_queue_is_capped_dropping_the_least_important_oldest()
    {
        var q = new List<MonitorWork>();
        for (var i = 0; i < 5; i++) MonitorQueue.Add(q, "weekly", [$"S{i}"], ["weekly"], false, Today.AddMinutes(i));
        MonitorQueue.Add(q, "signal", ["X"], ["move"], false, Today);
        MonitorQueue.Add(q, "event", ["Y"], ["8-K"], true, Today);
        var dropped = MonitorQueue.Trim(q, 4);
        Assert.Equal(4, q.Count);
        Assert.Equal(3, dropped.Count);
        Assert.All(dropped, w => Assert.Equal("weekly", w.Kind));
        Assert.Equal(["S0", "S1", "S2"], dropped.Select(w => w.Symbols[0]));
        Assert.Contains(q, w => w.Symbols[0] == "X");
        Assert.Contains(q, w => w.Symbols[0] == "Y");
    }

    [Fact]
    public void Add_keeps_the_queue_under_its_cap()
    {
        var q = new List<MonitorWork>();
        for (var i = 0; i < MonitorQueue.MaxItems + 10; i++) MonitorQueue.Add(q, "event", [$"S{i}"], ["x"], false, Today.AddSeconds(i));
        Assert.Equal(MonitorQueue.MaxItems, q.Count);
    }

    [Fact]
    public void Pending_filings_join_the_next_look_at_their_symbol()
    {
        var pending = new List<PendingNote>();
        MonitorQueue.AddPending(pending, "WES", ["New SEC filing: 4", "New SEC filing: 4"], Yesterday);
        MonitorQueue.AddPending(pending, "LMT", ["New SEC filing: 144"], Yesterday);
        Assert.Equal(2, pending.Count); // de-duplicated
        var q = new List<MonitorWork>();
        var look = MonitorQueue.Add(q, "event", ["WES"], ["8-K"], false, Today, pending);
        Assert.Contains("WES: New SEC filing: 4", look.Reasons);
        Assert.Single(pending);
        var sweep = MonitorQueue.Add(q, "sweep", ["LMT", "WES"], ["Daily sweep"], false, Today, pending);
        Assert.Contains("LMT: New SEC filing: 144", sweep.Reasons);
        Assert.Empty(pending);
    }

    [Fact]
    public void Pending_filings_expire_and_are_capped()
    {
        var pending = new List<PendingNote>();
        MonitorQueue.AddPending(pending, "OLD", ["x"], Today.AddDays(-8));
        for (var i = 0; i < MonitorQueue.MaxPending + 5; i++) MonitorQueue.AddPending(pending, "WES", [$"f{i}"], Today);
        Assert.Equal(MonitorQueue.MaxPending, pending.Count);
        Assert.DoesNotContain(pending, p => p.Symbol == "OLD");
        Assert.Equal("f5", pending[0].Reason);
    }
}

public class MonitorFormsAndSessionTests
{
    [Theory]
    [InlineData("3/A", true)]
    [InlineData("4/A", true)]
    [InlineData("5/A", true)]
    [InlineData("144/A", true)]
    [InlineData("424B2/A", true)]
    [InlineData("DEFA14A/A", true)]
    [InlineData("SC 13G/A", true)]
    [InlineData(" 4 ", true)]
    [InlineData("8-K/A", false)]
    [InlineData("10-Q/A", false)]
    [InlineData("SC 13D/A", false)]
    [InlineData("424B5", false)]
    public void Amended_routine_forms_are_batched(string form, bool batched) => Assert.Equal(batched, MonitorRules.IsBatchedForm(form));

    [Fact]
    public void An_early_close_ends_the_session_early()
    {
        var close = new TimeOnly(13, 0);
        Assert.Null(MonitorSignals.SessionFraction(new TimeOnly(9, 0), close));
        Assert.Equal(0.5, MonitorSignals.SessionFraction(new TimeOnly(11, 15), close)!.Value, 3);
        Assert.Equal(1, MonitorSignals.SessionFraction(new TimeOnly(13, 0), close));
        Assert.Equal(1, MonitorSignals.SessionFraction(new TimeOnly(14, 30), close));
        // Without a calendar close (or a nonsense one) it's the regular 16:00.
        Assert.Equal(0.5, MonitorSignals.SessionFraction(new TimeOnly(12, 45))!.Value, 3);
        Assert.Equal(0.5, MonitorSignals.SessionFraction(new TimeOnly(12, 45), new TimeOnly(9, 0))!.Value, 3);
    }

    [Theory]
    [InlineData("13:00", 13, 0)]
    [InlineData("16:00", 16, 0)]
    [InlineData("9:30", 9, 30)]
    public void Calendar_closes_parse(string text, int h, int m) => Assert.Equal(new TimeOnly(h, m), MonitorSignals.ParseClose(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1pm")]
    public void Bad_calendar_closes_are_null(string? text) => Assert.Null(MonitorSignals.ParseClose(text));

    [Theory]
    [InlineData("https://sec.gov/Archives/edgar/data/320193/000032019324000123/a.htm", "https://www.sec.gov/Archives/edgar/data/320193/000032019324000123/a.htm")]
    [InlineData("https://www.sec.gov/Archives/edgar/data/1/x.htm", "https://www.sec.gov/Archives/edgar/data/1/x.htm")]
    [InlineData("https://data.sec.gov/Archives/edgar/data/1/x.htm", null)]
    [InlineData("https://sec.gov:8443/Archives/edgar/data/1/x.htm", null)]
    [InlineData("https://user@sec.gov/Archives/edgar/data/1/x.htm", null)]
    public void Sec_urls_are_canonical_for_the_fetcher(string url, string? expected) => Assert.Equal(expected, SecText.CanonicalSecUrl(url));
}
