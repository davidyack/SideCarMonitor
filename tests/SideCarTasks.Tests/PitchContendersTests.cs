using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>The weekly pitch's contenders: ordering, the old rejected strings, the reward-vs-risk summary, the verdict
/// against the winner, the row hint and "Pitch this instead" option ids. Synthetic data only.</summary>
public class PitchContendersTests
{
    private static PitchContender C(string sym, bool passed, double? fit, bool winner = false, params string[] problems) =>
        new() { Symbol = sym, Passed = passed, FitScore = fit, Winner = winner, Problems = [.. problems] };

    [Fact]
    public void Sort_puts_the_winner_first_then_passed_by_fit_then_failed()
    {
        var list = PitchContenders.Sort(
        [
            C("FAIL1", false, 80, false, "thin trading"),
            C("OK1", true, 60),
            C("WIN", true, 70, winner: true),
            C("OK2", true, 65),
            C("FAIL2", false, null, false, "doesn't quote on Tradier"),
            C("FAIL3", false, 90, false, "pitched recently"),
        ]);
        Assert.Equal(["WIN", "OK2", "OK1", "FAIL3", "FAIL1", "FAIL2"], list.Select(c => c.Symbol));
        Assert.Equal([1, 2, 3, 4, 5, 6], list.Select(c => c.Rank));
    }

    [Fact]
    public void Sort_drops_duplicates_and_keeps_proposal_order_for_unscored_failures()
    {
        var list = PitchContenders.Sort([C("B", false, null), C("A", false, null), C("b", false, null)]);
        Assert.Equal(["B", "A"], list.Select(c => c.Symbol));
    }

    [Fact]
    public void Legacy_rejected_lines_become_failed_contenders()
    {
        var c = PitchContenders.FromLegacy("xyz: thin trading (average $1.2M a day, needs $20M); pitched recently")!;
        Assert.Equal("XYZ", c.Symbol);
        Assert.False(c.Passed);
        Assert.Equal(["thin trading (average $1.2M a day, needs $20M)", "pitched recently"], c.Problems);
        Assert.Null(PitchContenders.FromLegacy(""));
        Assert.Null(PitchContenders.FromLegacy("not a symbol at all: x"));
    }

    [Fact]
    public void Normalize_builds_winner_plus_rejected_for_old_pitches()
    {
        var list = PitchContenders.Normalize(null, ["AAA: already held in this account (or the same index)", "WIN: dup"], "win", "Winner Inc", "Health Care", 72, 50m);
        Assert.Equal(2, list.Count);
        Assert.True(list[0].Winner);
        Assert.Equal("WIN", list[0].Symbol);
        Assert.Equal(72, list[0].FitScore);
        Assert.Equal(50m, list[0].Price);
        Assert.False(list[1].Passed);

        // Nothing passed: only failed contenders.
        var none = PitchContenders.Normalize([], ["AAA: x", "BBB: y"], "");
        Assert.All(none, c => Assert.False(c.Passed));

        // Already has contenders: kept, re-sorted.
        var kept = PitchContenders.Normalize([C("Z", false, 10), C("Y", true, 50, winner: true)], ["ignored: x"], "Y");
        Assert.Equal(["Y", "Z"], kept.Select(c => c.Symbol));
    }

    [Fact]
    public void Summary_reads_median_bad_case_and_volatility()
    {
        Assert.Equal("Median +8% vs 1-in-10 −24%; adds 0.6 pts to account volatility",
            PitchContenders.Summary(new ContenderOdds(-24, 8, 40, 35, 10.2, 10.8)));
        Assert.Equal("Median +5% vs 1-in-10 −10%; lowers account volatility by 0.3 pts", PitchContenders.Summary(new ContenderOdds(-10, 5, 20, 30, 11, 10.7)));
        Assert.Equal("Median +5% vs 1-in-10 −10%; barely changes account volatility", PitchContenders.Summary(new ContenderOdds(-10, 5, 20, 30, 11, 11.02)));
        Assert.Equal("Median +5% vs 1-in-10 −10%", PitchContenders.Summary(new ContenderOdds(-10, 5, 20, 30)));
        Assert.Equal("+8% / −24%", PitchContenders.Hint(new ContenderOdds(-24, 8, 40, 35)));
    }

    [Fact]
    public void Verdict_for_the_winner_and_failed_names()
    {
        var w = C("WIN", true, 70, winner: true);
        Assert.StartsWith("This is the pitch", PitchContenders.Verdict(w, null, w, null));
        var f = C("BAD", false, 40, false, "wash-sale conflict: BAD is held at a loss in a taxable account");
        var v = PitchContenders.Verdict(f, new ContenderOdds(-20, 6, 30, 35), w, null);
        Assert.StartsWith("Can't be pitched to this account: wash-sale conflict", v);
        Assert.Contains("for reference", v);
    }

    [Fact]
    public void Verdict_compares_reward_for_risk_with_the_winner()
    {
        var w = C("WIN", true, 70, winner: true);
        var wOdds = new ContenderOdds(-20, 6, 30, 35, 10, 10.4);

        var close = C("ALT", true, 64) ;
        close.Rank = 2;
        var v1 = PitchContenders.Verdict(close, new ContenderOdds(-15, 9, 30, 30, 10, 10.3), w, wOdds);
        Assert.Contains("Ranked #2 on fit (64 vs 70 for WIN)", v1);
        Assert.Contains("Median +9% vs +6%", v1);
        Assert.Contains("Close call", v1);

        var weak = C("ALT", true, 40);
        weak.Rank = 3;
        var v2 = PitchContenders.Verdict(weak, new ContenderOdds(-15, 9, 30, 30, 10, 11.2), w, wOdds);
        Assert.Contains("WIN stays the pick", v2);
        Assert.Contains("adds more to account volatility", v2);

        var worse = PitchContenders.Verdict(C("ALT", true, 66), new ContenderOdds(-35, 5, 40, 40), w, wOdds);
        Assert.Contains("WIN offers more reward for its risk", worse);

        var similar = PitchContenders.Verdict(C("ALT", true, 66), new ContenderOdds(-20, 6.5, 30, 35), w, wOdds);
        Assert.Contains("Similar reward for its risk; WIN wins on fit", similar);

        Assert.Contains("stays the pick on fit", PitchContenders.Verdict(C("ALT", true, 66), null, w, wOdds));
    }

    [Fact]
    public void Contender_option_ids_round_trip_and_differ_from_pitch_ids()
    {
        var id = PitchContenders.OptionId("p_0123456789", "brk.b", "starter");
        Assert.Equal("pitchc:p_0123456789:BRK.B:starter", id);
        Assert.Equal(("p_0123456789", "BRK.B", "starter"), PitchContenders.FromOptionId(id));
        Assert.Null(PitchRules.FromOptionId(id));
        Assert.Null(PitchContenders.FromOptionId(PitchRules.OptionId("p_1", "buy")));
        Assert.Null(PitchContenders.FromOptionId("pitchc:p_1:XYZ:sell"));
    }

    [Theory]
    [InlineData("exit", "Pass")]
    [InlineData("trim", "Smaller starter")]
    [InlineData("hold", "Buy the suggested size")]
    [InlineData("double", "Buy more than suggested")]
    public void Analyst_actions_read_as_buy_choices(string action, string label) => Assert.Equal(label, PitchContenders.ActionLabel(action));
}
