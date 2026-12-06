using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

public class IdeaRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0);

    [Fact]
    public void Rank_adds_breadth_and_both_feeds()
    {
        Assert.Equal(60, IdeaRules.Rank(60, 1, false, Now, Now));
        Assert.Equal(66, IdeaRules.Rank(60, 3, false, Now, Now));
        Assert.Equal(75, IdeaRules.Rank(60, 20, false, Now, Now)); // capped at 15
        Assert.Equal(70, IdeaRules.Rank(60, 3, true, Now, Now));
    }

    [Fact]
    public void Rank_sinks_slowly_without_new_evidence()
    {
        Assert.Equal(60, IdeaRules.Rank(60, 1, false, Now.AddDays(-14), Now));
        Assert.Equal(54, IdeaRules.Rank(60, 1, false, Now.AddDays(-20), Now), 3);
        Assert.Equal(40, IdeaRules.Rank(60, 1, false, Now.AddDays(-90), Now)); // capped at 20
    }

    [Fact]
    public void A_better_scored_idea_overtakes_after_rescoring()
    {
        var old = IdeaRules.Rank(70, 1, false, Now.AddDays(-30), Now);
        var rising = IdeaRules.Rank(65, 4, true, Now, Now);
        Assert.True(rising > old);
    }

    [Fact]
    public void Trend_uses_score_at_window_start()
    {
        var history = new[] { (Now.AddDays(-20), 50), (Now.AddDays(-10), 55), (Now.AddDays(-2), 67) };
        Assert.Equal(12, IdeaRules.Trend(history, 67, Now));
    }

    [Fact]
    public void Trend_for_new_idea_is_against_first_score_and_zero_without_history()
    {
        Assert.Equal(8, IdeaRules.Trend(new[] { (Now.AddDays(-3), 40), (Now.AddDays(-1), 48) }, 48, Now));
        Assert.Equal(0, IdeaRules.Trend([], 48, Now));
        Assert.Equal(-6, IdeaRules.Trend(new[] { (Now.AddDays(-30), 60), (Now.AddDays(-1), 54) }, 54, Now));
    }

    [Fact]
    public void Deferred_idea_matures_on_score_gain()
    {
        Assert.Null(IdeaRules.MaturedReason(50, 64, ["a"], ["a"]));
        var reason = IdeaRules.MaturedReason(50, 65, ["a"], ["a", "b"]);
        Assert.NotNull(reason);
        Assert.Contains("50 → 65", reason);
        Assert.Contains("1 new voice", reason);
    }

    [Fact]
    public void Deferred_idea_matures_on_new_independent_authors()
    {
        Assert.Null(IdeaRules.MaturedReason(50, 50, ["a", "b"], ["a", "b", "c", "d"]));
        Assert.Null(IdeaRules.MaturedReason(50, 50, ["a"], ["A ", "b", "b", "c"])); // case/space and repeats don't count
        Assert.Contains("3 new voices", IdeaRules.MaturedReason(50, 48, ["a"], ["a", "b", "c", "d"]));
    }
}
