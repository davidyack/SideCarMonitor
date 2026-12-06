using SideCarTasks;
using Xunit;
using static SideCarTasks.ScheduledJobRules;

namespace SideCarTasks.Tests;

public class ScheduledJobRulesTests
{
    private static TimeZoneInfo Denver()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Denver"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("Mountain Standard Time"); }
    }

    private static readonly DateTime Now = new(2026, 12, 6, 14, 0, 0); // a Sunday

    [Theory]
    [InlineData("", "")]
    [InlineData("once", "")]
    [InlineData("Daily", "daily")]
    [InlineData("hourly", "hourly")]
    [InlineData("weekdays", "weekdays")]
    [InlineData("monthly", "monthly")]
    [InlineData("weekly:sun", "weekly:sun")]
    [InlineData("weekly: Thursday, monday", "weekly:mon,thu")]
    [InlineData("weekly", null)]
    [InlineData("every 5 minutes", null)]
    [InlineData("minutely", null)]
    [InlineData("weekly:funday", null)]
    public void Repeat_is_normalized(string input, string? expected) => Assert.Equal(expected, NormalizeRepeat(input));

    [Theory]
    [InlineData(null, "workstream")]
    [InlineData("", "workstream")]
    [InlineData("workstream+phone", "workstream+phone")]
    [InlineData("phone", "workstream+phone")]
    [InlineData("speak+workstream", "workstream+speak")]
    [InlineData("workstream + speak + phone", "workstream+phone+speak")]
    [InlineData("email", null)]
    public void Deliver_is_normalized(string? input, string? expected) => Assert.Equal(expected, NormalizeDeliver(input));

    [Fact]
    public void One_time_jobs_have_no_next_run() =>
        Assert.Null(NextAfter(Now.AddHours(1), "", Now.AddHours(2)));

    [Fact]
    public void A_future_first_run_is_the_next_run() =>
        Assert.Equal(Now.AddDays(1), NextAfter(Now.AddDays(1), "daily", Now, Denver()));

    [Fact]
    public void Daily_keeps_the_clock_time()
    {
        var first = new DateTime(2026, 12, 6, 9, 0, 0);
        Assert.Equal(new DateTime(2026, 12, 7, 9, 0, 0), NextAfter(first, "daily", first, Denver()));
        Assert.Equal(new DateTime(2026, 12, 7, 9, 0, 0), NextAfter(first, "daily", new DateTime(2026, 12, 6, 15, 0, 0), Denver()));
    }

    [Fact]
    public void Weekdays_skip_the_weekend()
    {
        var friday = new DateTime(2026, 12, 4, 7, 30, 0);
        Assert.Equal(new DateTime(2026, 12, 7, 7, 30, 0), NextAfter(friday, "weekdays", friday, Denver()));
    }

    [Fact]
    public void Weekly_picks_the_listed_days()
    {
        var first = new DateTime(2026, 12, 6, 15, 0, 0); // Sunday
        Assert.Equal(new DateTime(2026, 12, 13, 15, 0, 0), NextAfter(first, "weekly:sun", first, Denver()));
        Assert.Equal(new DateTime(2026, 12, 9, 15, 0, 0), NextAfter(first, "weekly:sun,wed", first, Denver()));
    }

    [Fact]
    public void Monthly_on_the_31st_uses_the_last_day_of_short_months()
    {
        var first = new DateTime(2027, 1, 31, 9, 0, 0);
        Assert.Equal(new DateTime(2027, 2, 28, 9, 0, 0), NextAfter(first, "monthly", first, Denver()));
        Assert.Equal(new DateTime(2027, 3, 31, 9, 0, 0), NextAfter(first, "monthly", new DateTime(2027, 2, 28, 9, 0, 0), Denver()));
    }

    [Fact]
    public void Hourly_runs_every_hour()
    {
        var first = new DateTime(2026, 12, 6, 9, 0, 0);
        Assert.Equal(new DateTime(2026, 12, 6, 10, 0, 0), NextAfter(first, "hourly", first, Denver()));
        Assert.Equal(new DateTime(2026, 12, 6, 15, 0, 0), NextAfter(first, "hourly", new DateTime(2026, 12, 6, 14, 20, 0), Denver()));
    }

    [Fact]
    public void Daily_keeps_wall_clock_time_across_daylight_saving()
    {
        var tz = Denver();
        // US DST starts Sunday March 14, 2027 at 2:00 AM and ends Sunday November 7, 2027 at 2:00 AM.
        var spring = new DateTime(2027, 3, 13, 9, 0, 0);
        Assert.Equal(new DateTime(2027, 3, 14, 9, 0, 0), NextAfter(spring, "daily", spring, tz));
        var fall = new DateTime(2027, 11, 6, 9, 0, 0);
        Assert.Equal(new DateTime(2027, 11, 7, 9, 0, 0), NextAfter(fall, "daily", fall, tz));
    }

    [Fact]
    public void A_time_skipped_by_spring_forward_moves_past_the_gap()
    {
        var first = new DateTime(2027, 3, 13, 2, 30, 0);
        Assert.Equal(new DateTime(2027, 3, 14, 3, 0, 0), NextAfter(first, "daily", first, Denver()));
    }

    [Fact]
    public void Hourly_across_spring_forward_is_sixty_real_minutes()
    {
        var first = new DateTime(2027, 3, 14, 1, 0, 0);
        // 1:00 MST + 1 hour = 3:00 MDT (2:00 doesn't exist).
        Assert.Equal(new DateTime(2027, 3, 14, 3, 0, 0), NextAfter(first, "hourly", first, Denver()));
    }

    [Fact]
    public void Hourly_across_fall_back_runs_both_one_oclocks()
    {
        var tz = Denver();
        // Nov 7, 2027: 1:00 MDT (07:00Z), then clocks go back, 1:00 MST (08:00Z), 2:00 MST (09:00Z).
        var first = new DateTime(2027, 11, 7, 0, 0, 0); // 06:00Z
        var at0100Mdt = new DateTime(2027, 11, 7, 7, 0, 0, DateTimeKind.Utc);
        Assert.Equal(at0100Mdt, NextAfterUtc(first, "hourly", new DateTime(2027, 11, 7, 6, 0, 30, DateTimeKind.Utc), tz));
        // Run at 1:00 MDT (a few seconds late): the next is 1:00 MST, not 2:00.
        Assert.Equal(new DateTime(2027, 11, 7, 8, 0, 0, DateTimeKind.Utc), NextAfterUtc(first, "hourly", at0100Mdt.AddSeconds(20), tz));
        Assert.Equal(new DateTime(2027, 11, 7, 9, 0, 0, DateTimeKind.Utc), NextAfterUtc(first, "hourly", new DateTime(2027, 11, 7, 8, 0, 20, DateTimeKind.Utc), tz));
        // Both 1:00s show as 1:00 local.
        Assert.Equal(new DateTime(2027, 11, 7, 1, 0, 0), ToLocal(new DateTime(2027, 11, 7, 8, 0, 0, DateTimeKind.Utc), tz));
    }

    [Fact]
    public void Utc_next_run_keeps_wall_clock_for_daily()
    {
        var tz = Denver();
        var first = new DateTime(2027, 11, 6, 9, 0, 0); // 15:00Z (MDT)
        Assert.Equal(new DateTime(2027, 11, 7, 16, 0, 0, DateTimeKind.Utc), NextAfterUtc(first, "daily", new DateTime(2027, 11, 6, 15, 0, 5, DateTimeKind.Utc), tz));
        Assert.Null(NextAfterUtc(first, "", new DateTime(2027, 11, 6, 15, 0, 5, DateTimeKind.Utc), tz));
        // A one-time first run in the future comes back as itself.
        Assert.Equal(new DateTime(2027, 11, 6, 15, 0, 0, DateTimeKind.Utc), NextAfterUtc(first, "daily", new DateTime(2027, 11, 6, 12, 0, 0, DateTimeKind.Utc), tz));
    }

    [Fact]
    public void Ambiguous_local_time_converts_to_its_first_instant()
    {
        Assert.Equal(new DateTime(2027, 11, 7, 7, 30, 0, DateTimeKind.Utc), ToUtc(new DateTime(2027, 11, 7, 1, 30, 0), Denver()));
        Assert.Equal(new DateTime(2027, 3, 14, 9, 0, 0, DateTimeKind.Utc), ToUtc(new DateTime(2027, 3, 14, 2, 30, 0), Denver())); // gap → 3:00 MDT
    }

    [Fact]
    public void Due_uses_utc_when_saved_else_the_local_time()
    {
        var tz = Denver();
        var job = new ScheduledJob { NextRun = new DateTime(2027, 11, 7, 1, 0, 0), NextRunUtc = new DateTime(2027, 11, 7, 8, 0, 0, DateTimeKind.Utc) };
        Assert.Equal(new DateTime(2027, 11, 7, 8, 0, 0, DateTimeKind.Utc), DueUtc(job, tz));
        job.NextRunUtc = null;
        Assert.Equal(new DateTime(2027, 11, 7, 7, 0, 0, DateTimeKind.Utc), DueUtc(job, tz));
        job.NextRun = null;
        Assert.Null(DueUtc(job, tz));
    }

    [Fact]
    public void Monitor_follow_ups_must_be_an_hour_ahead()
    {
        Assert.NotNull(CheckMonitorFollowUp(Now, "", true, 0, Now));
        Assert.NotNull(CheckMonitorFollowUp(Now.AddMinutes(59), "", true, 0, Now));
        Assert.Null(CheckMonitorFollowUp(Now.AddHours(1), "", true, 0, Now));
        Assert.NotNull(CheckMonitorFollowUp(Now.AddMinutes(-5), "", true, 0, Now));
    }

    [Fact]
    public void Caps_and_bounds()
    {
        Assert.Null(CheckNew(Now.AddDays(1), 0, Now));
        Assert.NotNull(CheckNew(Now.AddDays(1), MaxActive, Now));
        Assert.NotNull(CheckNew(Now.AddHours(-1), 0, Now));
        Assert.Null(CheckNew(Now.AddSeconds(-30), 0, Now)); // "now" said a moment ago
        Assert.NotNull(CheckNew(Now.AddDays(400), 0, Now));
        Assert.Null(CheckNew(Now.AddDays(360), 0, Now));
    }

    [Fact]
    public void Late_or_missed()
    {
        Assert.Equal(Timing.NotDue, TimingOf(Now.AddMinutes(1), Now));
        Assert.Equal(Timing.OnTime, TimingOf(Now, Now));
        Assert.Equal(Timing.OnTime, TimingOf(Now.AddMinutes(-4), Now));
        Assert.Equal(Timing.Late, TimingOf(Now.AddMinutes(-30), Now));
        Assert.Equal(Timing.Late, TimingOf(Now.AddHours(-12), Now));
        Assert.Equal(Timing.Missed, TimingOf(Now.AddHours(-12).AddMinutes(-1), Now));
    }

    [Fact]
    public void Prepared_envelope()
    {
        var e = ParseEnvelope("""{"kind":"prepared","title":"Weather for your Monday-night drive","body":"Dry, 28°F at 7 PM. [Forecast](https://example.com/f)"}""", "fallback");
        Assert.Equal("prepared", e.Kind);
        Assert.Equal("Weather for your Monday-night drive", e.Title);
        Assert.StartsWith("Dry", e.Body);
        Assert.Single(e.Sources);
        Assert.Equal("https://example.com/f", e.Sources[0].Url);
    }

    [Fact]
    public void Decision_envelope_in_a_code_fence()
    {
        var reply = """
            Here you go:
            ```json
            {"kind":"decision","title":"Leave earlier for Boulder?","body":"Snow after 8 PM.",
             "options":[{"id":"early","label":"Leave at 5"},"Leave at 7 as planned"],"recommended":"early","urgency":"high"}
            ```
            """;
        var e = ParseEnvelope(reply, "fallback");
        Assert.Equal("decision", e.Kind);
        Assert.Equal(2, e.Options.Count);
        Assert.Equal("early", e.Options[0].Id);
        Assert.Equal("opt2", e.Options[1].Id);
        Assert.Equal("early", e.Recommended);
        Assert.Equal("high", e.Urgency);
    }

    [Fact]
    public void Recommended_can_be_a_label()
    {
        var e = ParseEnvelope("""{"kind":"decision","title":"t","body":"b","options":["A","B"],"recommended":"b"}""", "f");
        Assert.Equal("opt2", e.Recommended);
    }

    [Fact]
    public void A_decision_with_one_option_falls_back_to_prepared()
    {
        var e = ParseEnvelope("""{"kind":"decision","title":"t","body":"b","options":["Only one"]}""", "f");
        Assert.Equal("prepared", e.Kind);
        Assert.Empty(e.Options);
        Assert.Contains("Only one", e.Body);
    }

    [Fact]
    public void Plain_text_falls_back_to_prepared()
    {
        var e = ParseEnvelope("It will be dry all evening.", "Weather check");
        Assert.Equal("prepared", e.Kind);
        Assert.Equal("Weather check", e.Title);
        Assert.Equal("It will be dry all evening.", e.Body);
    }

    [Fact]
    public void Broken_json_falls_back_to_prepared()
    {
        var e = ParseEnvelope("{\"kind\":\"prepared\",\"body\": oops}", "Weather check");
        Assert.Equal("prepared", e.Kind);
        Assert.Equal("Weather check", e.Title);
    }

    [Fact]
    public void Ids()
    {
        Assert.True(IsValidId(NewId()));
        Assert.False(IsValidId("job_../x"));
        Assert.False(IsValidId(null));
    }
}
