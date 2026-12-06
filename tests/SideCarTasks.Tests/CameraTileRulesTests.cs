using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

public class CameraTileRulesTests
{
    private sealed record Ev(string Source, DateTime Start, string Name);

    private static readonly DateTime Now = new(2026, 12, 6, 14, 0, 0);

    private static Ev? Pick(params Ev[] events) =>
        CameraTileRules.Recent(events, e => e.Source, e => e.Start, Now);

    [Fact]
    public void Newest_camera_event_within_ten_minutes_wins()
    {
        var pick = Pick(new Ev("camera", Now.AddMinutes(-8), "older"), new("camera", Now.AddMinutes(-3), "newer"));
        Assert.Equal("newer", pick?.Name);
    }

    [Fact]
    public void Older_than_ten_minutes_falls_back()
    {
        Assert.Null(Pick(new Ev("camera", Now.AddMinutes(-10).AddSeconds(-1), "old")));
        Assert.NotNull(Pick(new Ev("camera", Now.AddMinutes(-10), "edge")));
    }

    [Fact]
    public void Only_camera_events_count()
    {
        var pick = Pick(new Ev("door", Now.AddMinutes(-1), "door"), new("weather", Now, "wx"), new("system", Now, "sys"),
                        new("camera", Now.AddMinutes(-6), "cam"));
        Assert.Equal("cam", pick?.Name);
        Assert.Null(Pick(new Ev("house", Now, "h")));
    }

    [Fact]
    public void Events_cleared_from_Activity_never_show()
    {
        var events = new[] { new Ev("camera", Now.AddMinutes(-6), "kept"), new("camera", Now.AddMinutes(-2), "cleared") };
        var pick = CameraTileRules.Recent(events, e => e.Source, e => e.Start, Now, e => e.Name == "cleared");
        Assert.Equal("kept", pick?.Name);
        // Activity's Clear marks every event: the tile goes back to the live count.
        Assert.Null(CameraTileRules.Recent(events, e => e.Source, e => e.Start, Now, _ => true));
    }

    [Fact]
    public void A_small_clock_skew_counts_but_far_future_does_not()
    {
        Assert.NotNull(Pick(new Ev("camera", Now.AddMinutes(1), "skew")));
        Assert.Null(Pick(new Ev("camera", Now.AddMinutes(5), "future")));
    }

    [Fact]
    public void Ago_text()
    {
        Assert.Equal("just now", CameraTileRules.Ago(Now.AddSeconds(-40), Now));
        Assert.Equal("just now", CameraTileRules.Ago(Now.AddSeconds(30), Now));
        Assert.Equal("1 min ago", CameraTileRules.Ago(Now.AddSeconds(-61), Now));
        Assert.Equal("9 min ago", CameraTileRules.Ago(Now.AddMinutes(-9.9), Now));
    }

    [Fact]
    public void Description_wins_first_sentence_clipped()
    {
        Assert.Equal("Person", CameraTileRules.What(null, "Person"));
        Assert.Equal("Motion", CameraTileRules.What("  ", ""));
        Assert.Equal("A man in a red jacket carries a box", CameraTileRules.What("A man in a red jacket carries a box. A dog follows.", "Person"));
        var clipped = CameraTileRules.What(new string('a', 100), "Person", 20);
        Assert.Equal(20, clipped.Length);
        Assert.EndsWith("…", clipped);
    }

    [Fact]
    public void Line_joins_what_where_and_when()
    {
        Assert.Equal("Person · Front door · 3 min ago",
            CameraTileRules.Line(null, "Person", "Front door", Now.AddMinutes(-3), Now));
    }
}
