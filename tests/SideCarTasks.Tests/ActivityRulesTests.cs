using SideCarTasks;
using Xunit;
using F = SideCarTasks.ActivityRules.Facts;

namespace SideCarTasks.Tests;

public class ActivityRulesTests
{
    private static readonly DateTime Day = new(2026, 12, 5, 14, 0, 0);
    private static readonly DateTime Night = new(2026, 12, 5, 2, 30, 0);
    private const string DogYard = "the fenced dog yard behind the house";

    [Fact]
    public void Dogs_in_the_dog_yard_are_routine_but_people_there_are_not()
    {
        Assert.False(ActivityRules.Worth(new F("camera", "Animal", false, Day, Reasons: [ActivityRules.AnimalReason], Watches: DogYard)));
        Assert.True(ActivityRules.Worth(new F("camera", "Person", true, Day, Reasons: ["Person on the property", ActivityRules.AnimalReason], Watches: DogYard)));
        Assert.True(ActivityRules.Worth(new F("camera", "Animal", true, Day, Reasons: [ActivityRules.AnimalReason], Watches: "the driveway")));
    }

    [Fact]
    public void Judged_camera_events_follow_the_decision_model()
    {
        Assert.False(ActivityRules.Worth(new F("camera", "Person", false, Day, Reasons: [], Person: true)));  // only the street
        Assert.True(ActivityRules.Worth(new F("camera", "Vehicle", true, Day, Reasons: ["Vehicle arriving"])));
    }

    [Fact]
    public void Unjudged_camera_events_use_the_detections()
    {
        Assert.False(ActivityRules.Worth(new F("camera", "Motion", false, Day)));
        Assert.True(ActivityRules.Worth(new F("camera", "Person", false, Day, Person: true)));
        Assert.True(ActivityRules.Worth(new F("camera", "Animal", false, Day, Animal: true, Watches: "the front porch")));
        Assert.False(ActivityRules.Worth(new F("camera", "Animal", false, Day, Animal: true, Watches: DogYard)));
    }

    [Fact]
    public void Doors_are_worth_a_look_when_odd_at_night_or_an_alarm()
    {
        Assert.False(ActivityRules.Worth(new F("door", "Unlocked", false, Day)));
        Assert.True(ActivityRules.Worth(new F("door", "Unlocked", true, Day)));         // scored odd
        Assert.True(ActivityRules.Worth(new F("door", "Garage opened", false, Night)));
        Assert.False(ActivityRules.Worth(new F("door", "Locked", false, Night)));        // locking up for the night
        Assert.True(ActivityRules.Worth(new F("door", "Leak detected", false, Day)));
        Assert.True(ActivityRules.Worth(new F("door", "Alarm triggered", false, Day)));
        Assert.False(ActivityRules.Worth(new F("door", "Alarm disarmed", false, Day)));
    }

    [Fact]
    public void System_failures_and_blocked_actions_show_recoveries_do_not()
    {
        Assert.True(ActivityRules.Worth(new F("system", "Camera offline: Driveway", false, Day)));
        Assert.True(ActivityRules.Worth(new F("system", "Agent stopped unexpectedly", true, Day)));
        Assert.False(ActivityRules.Worth(new F("system", "Camera back online: Driveway", false, Day)));
        Assert.False(ActivityRules.Worth(new F("system", "Home Assistant connection restored", false, Day)));
        Assert.False(ActivityRules.Worth(new F("system", "Web search", false, Day)));
        Assert.True(ActivityRules.Worth(new F("sidecar", "SideCar blocked: unlock front door", true, Day)));
        Assert.False(ActivityRules.Worth(new F("sidecar", "SideCar: turn on porch light", false, Day)));
        Assert.False(ActivityRules.Worth(new F("house", "Good night", false, Night)));
        Assert.True(ActivityRules.Worth(new F("weather", "Strong gusts", true, Day)));
        Assert.True(ActivityRules.Worth(new F("workstream", "Decision: renew Contoso", true, Day)));
        Assert.False(ActivityRules.Worth(new F("workstream", "Prepared: QBR context", false, Day)));
    }
}

public class MailDigestRulesTests
{
    [Fact]
    public void Small_runs_join_the_open_digest()
    {
        Assert.Equal((5, 0), Summ(MailDigestRules.Plan(10, 5)));
        Assert.Equal((10, 0), Summ(MailDigestRules.Plan(50, 10)));   // 60 is still fine
    }

    [Fact]
    public void A_full_digest_starts_a_new_one()
    {
        var (toOpen, sizes) = MailDigestRules.Plan(55, 10);
        Assert.Equal(0, toOpen);
        Assert.Equal([10], sizes);
    }

    [Fact]
    public void A_small_digest_is_topped_up_to_about_fifty()
    {
        var (toOpen, sizes) = MailDigestRules.Plan(30, 45);
        Assert.Equal(20, toOpen);
        Assert.Equal([25], sizes);
    }

    [Fact]
    public void Without_an_open_digest_big_runs_split_evenly_and_never_pass_the_max()
    {
        Assert.Equal([12], MailDigestRules.Plan(null, 12).NewDigests);
        Assert.Equal([31, 30], MailDigestRules.Plan(null, 61).NewDigests);
        var big = MailDigestRules.Plan(null, 300).NewDigests;
        Assert.Equal(300, big.Sum());
        Assert.All(big, s => Assert.InRange(s, 1, MailDigestRules.Max));
        Assert.Empty(MailDigestRules.Plan(20, 0).NewDigests);
    }

    private static (int, int) Summ((int ToOpen, IReadOnlyList<int> NewDigests) p) => (p.ToOpen, p.NewDigests.Count);
}
