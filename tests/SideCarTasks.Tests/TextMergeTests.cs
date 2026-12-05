using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>The three-way merge used when a note was saved on two devices from the same starting version.</summary>
public sealed class TextMergeTests
{
    private const string Base = "# Trip\n\nFlights are booked.\n\nPack the charger.\n\nCall the hotel.\n";

    private static TextMerge.Result M(string current, string incoming) => TextMerge.Merge(Base, current, incoming, "on the phone", "on the desk");

    [Fact]
    public void Only_one_side_changed_takes_that_side()
    {
        var edited = Base.Replace("Pack the charger.", "Pack the charger and cables.");
        Assert.Equal(edited, M(Base, edited).Text);
        Assert.Equal(edited, M(edited, Base).Text);
    }

    [Fact]
    public void Different_paragraphs_both_kept()
    {
        var phone = Base.Replace("Flights are booked.", "Flights are booked (UA 512).");
        var desk = Base.Replace("Call the hotel.", "Call the hotel about late check-in.");
        var r = M(phone, desk);
        Assert.Equal(0, r.Conflicts);
        Assert.Contains("Flights are booked (UA 512).", r.Text);
        Assert.Contains("Call the hotel about late check-in.", r.Text);
    }

    [Fact]
    public void Same_paragraph_different_words_merged()
    {
        var b = "The meting is on Tuesday.\n";
        var phone = "The meeting is on Tuesday.\n";                    // typo fixed at the start
        var desk = "The meting is on Tuesday. Bring the slides.\n";    // sentence added at the end
        var r = TextMerge.Merge(b, phone, desk);
        Assert.Equal(0, r.Conflicts);
        Assert.Equal("The meeting is on Tuesday. Bring the slides.\n", r.Text);
    }

    [Fact]
    public void Same_words_changed_two_ways_keeps_both_marked()
    {
        var phone = Base.Replace("Call the hotel.", "Email the hotel.");
        var desk = Base.Replace("Call the hotel.", "Text the hotel.");
        var r = M(phone, desk);
        Assert.Equal(1, r.Conflicts);
        Assert.Contains("Email the hotel.", r.Text);
        Assert.Contains("Text the hotel.", r.Text);
        Assert.Contains("Saved on the phone", r.Text);
        Assert.Contains("Saved on the desk", r.Text);
        Assert.Contains("Flights are booked.", r.Text); // the rest is untouched
    }

    [Fact]
    public void Same_change_on_both_sides_kept_once()
    {
        var both = Base.Replace("Pack the charger.", "Pack the charger and passport.");
        var r = M(both, both);
        Assert.Equal(both, r.Text);
    }

    [Fact]
    public void Paragraphs_added_on_both_sides_both_kept()
    {
        var phone = Base + "\nBook a car.\n";
        var desk = Base.Replace("# Trip\n\n", "# Trip\n\nLeaving Friday.\n\n");
        var r = M(phone, desk);
        Assert.Equal(0, r.Conflicts);
        Assert.Contains("Book a car.", r.Text);
        Assert.Contains("Leaving Friday.", r.Text);
    }

    [Fact]
    public void Deleted_on_one_side_edited_on_other_keeps_the_edit()
    {
        var phone = Base.Replace("Pack the charger.\n\n", "");
        var desk = Base.Replace("Pack the charger.", "Pack the charger and adapter.");
        var r = M(phone, desk);
        Assert.Equal(0, r.Conflicts);
        Assert.Contains("Pack the charger and adapter.", r.Text);
    }

    [Fact]
    public void Deleted_on_one_side_untouched_on_other_stays_deleted()
    {
        var phone = Base.Replace("Pack the charger.\n\n", "");
        var desk = Base.Replace("Call the hotel.", "Call the hotel today.");
        var r = M(phone, desk);
        Assert.DoesNotContain("Pack the charger.", r.Text);
        Assert.Contains("Call the hotel today.", r.Text);
    }

    [Fact]
    public void Code_fence_with_blank_lines_is_one_block()
    {
        var blocks = TextMerge.Blocks("Intro\n\n```\nline 1\n\nline 2\n```\n\nAfter\n");
        Assert.Equal(3, blocks.Count);
        Assert.Equal("```\nline 1\n\nline 2\n```", blocks[1]);
    }
}
