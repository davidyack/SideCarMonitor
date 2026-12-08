using System.Text.Json;
using SideCarTasks;
using Xunit;
using static SideCarTasks.ResearchBriefRules;

namespace SideCarTasks.Tests;

public class ResearchBriefsTests
{
    [Theory]
    [InlineData(null, "note+phone")]
    [InlineData("", "note+phone")]
    [InlineData("note", "note")]
    [InlineData("notes", "note")]
    [InlineData("note+phone", "note+phone")]
    [InlineData("phone", "note+phone")]
    [InlineData("workstream", "note+workstream")]
    [InlineData("workstream+phone", "note+workstream+phone")]
    [InlineData("speak + note + workstream", "note+workstream+speak")]
    [InlineData("email", null)]
    [InlineData("note+slack", null)]
    public void Deliver_always_has_the_note(string? input, string? expected) => Assert.Equal(expected, NormalizeDeliver(input));

    [Fact]
    public void Old_jobs_without_a_kind_are_normal_jobs()
    {
        var old = JsonSerializer.Deserialize<ScheduledJob>("""{"Id":"job_0123456789ab","Title":"x","Deliver":"workstream+phone","Status":"active"}""")!;
        Assert.False(old.IsBrief);
        Assert.Equal("", old.Topic);
        Assert.Equal("", old.LastNoteId);
        Assert.Null(old.LastBriefAt);
        Assert.Equal("Workstream and a phone notification", ScheduledJobRules.DeliverText(old.Deliver));
        Assert.Equal("workstream+phone", ScheduledJobRules.NormalizeDeliver("phone+workstream")); // schedule_task unchanged
        var brief = new ScheduledJob { Kind = Kind };
        Assert.True(brief.IsBrief);
    }

    [Fact]
    public void Deliver_text_for_briefs()
    {
        Assert.Equal("Notes › Agent briefs", DeliverText("note"));
        Assert.Equal("Notes › Agent briefs and a phone notification", ScheduledJobRules.DeliverText("note+phone"));
        Assert.Equal("Notes › Agent briefs, Workstream and a phone notification", DeliverText("note+workstream+phone"));
    }

    [Theory]
    [InlineData("weekly", "weekly:mon")]
    [InlineData("daily", "daily")]
    [InlineData("weekly:fri", "weekly:fri")]
    [InlineData("", "")]
    [InlineData("every minute", null)]
    public void Repeat(string input, string? expected) => Assert.Equal(expected, NormalizeRepeat(input));

    [Fact]
    public void Default_anchor_is_8am_and_monday_for_weekly()
    {
        var tue = new DateTime(2026, 12, 8, 14, 23, 0); // a Tuesday afternoon
        Assert.Equal(new DateTime(2026, 12, 14, 8, 0, 0), DefaultAnchor("weekly:mon", tue));
        Assert.Equal(new DateTime(2026, 12, 9, 8, 0, 0), DefaultAnchor("daily", tue));
        Assert.Equal(new DateTime(2026, 12, 8, 8, 0, 0), DefaultAnchor("daily", new DateTime(2026, 12, 8, 6, 0, 0)));
        Assert.Equal(new DateTime(2026, 12, 14, 8, 0, 0), DefaultAnchor("weekdays", new DateTime(2026, 12, 12, 9, 0, 0))); // Saturday
        Assert.Equal(tue, DefaultAnchor("", tue));
    }

    [Fact]
    public void Cadence_text()
    {
        var at = new DateTime(2026, 12, 14, 8, 0, 0);
        Assert.Equal("Weekly · Mon 8:00 AM", CadenceText("weekly:mon", at));
        Assert.Equal("Weekly · Mon, Thu 8:00 AM", CadenceText("weekly:mon,thu", at));
        Assert.Equal("Daily · 8:00 AM", CadenceText("daily", at));
        Assert.Equal("Once", CadenceText("", at));
    }

    [Fact]
    public void Note_titles_and_collisions()
    {
        var d = new DateTime(2026, 12, 8);
        Assert.Equal("AI chip export controls — Dec 8, 2026", NoteTitle("  AI chip export controls?  ", d, update: false));
        Assert.Equal("The Fed — update Dec 8, 2026", NoteTitle("The Fed", d, update: true));
        Assert.Equal("Research brief — Dec 8, 2026", NoteTitle("", d, false));
        Assert.Equal("Quantum computing", TopicTitle("\"quantum computing.\""));
        var t = "X — Dec 8, 2026";
        Assert.Equal(t, UniqueTitle(t, ["Other"]));
        Assert.Equal(t + " (2)", UniqueTitle(t, [t]));
        Assert.Equal(t + " (3)", UniqueTitle(t, [t.ToUpperInvariant(), t + " (2)"]));
        Assert.True(TopicTitle(new string('a', 200)).Length <= 80);
    }

    [Fact]
    public void Footer_and_previous()
    {
        var f = Footer("brief me on  X\nplease", "kiosk", new DateTime(2026, 12, 8, 15, 5, 0));
        Assert.Contains("Requested: “brief me on X please” · kiosk · Dec 8, 2026 3:05 PM", f);
        var saved = "# X\n\nBody text" + f;
        Assert.Equal("# X\n\nBody text", PreviousForPrompt(saved));
        var big = PreviousForPrompt(new string('z', 20_000));
        Assert.True(big.Length < PreviousMaxChars + 20);
        Assert.Equal("", PreviousForPrompt(null));
    }

    private static PromptInput Input(string? previous = null, DateTime? previousAt = null, string repeats = "") => new(
        "job_0123456789ab", "AI chips", "export controls", "brief me on AI chips", "kiosk", new DateTime(2026, 12, 1, 9, 0, 0),
        new DateTime(2026, 12, 8, 9, 0, 0), false, null, repeats, previous is null ? 1 : 2, previous, previousAt);

    [Fact]
    public void Full_brief_prompt_has_every_section_and_no_referrals()
    {
        var p = Prompt(Input());
        foreach (var s in new[] { "**Bottom line**", "**Key points**", "**What's new**", "**Background**", "**Why it matters to you**",
                     "**Risks / counterpoints**", "**What to watch**", "**Sources**", "web_search", "context_call", "recall", "sec_filings", "stocks_quote",
                     "600-1200 words", "\"kind\":\"prepared\"", "Focus: export controls" })
            Assert.Contains(s, p);
        Assert.DoesNotContain("**Since", p);
        Assert.DoesNotContain("PREVIOUS BRIEF", p);
        Assert.DoesNotContain("CPA", p);
        Assert.DoesNotContain("attorney", p, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("financial advisor", p, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("never an account's or a portfolio's total value", p);
    }

    [Fact]
    public void Update_prompt_carries_the_previous_brief_and_asks_what_changed()
    {
        var p = Prompt(Input("# AI chips\n\n**Bottom line**: old view.", new DateTime(2026, 12, 1), "every Mon at 8:00 AM"));
        Assert.Contains("**Since Dec 1, 2026**", p);
        Assert.Contains("old view.", p);
        Assert.Contains("No material change", p);
        Assert.Contains("UPDATE", p);
        Assert.Contains("this is run 2", p);
        Assert.Contains("**Bottom line**", p);
        // A previous text without a date isn't an update.
        Assert.DoesNotContain("**Since", Prompt(Input("text", null)));
    }

    [Fact]
    public void Parses_the_json_envelope()
    {
        var reply = """
            {"kind":"prepared","title":"AI chip controls","body":"# AI chip controls\n_Research brief · Dec 8, 2026_\n\n**Bottom line**: Exports tighten in 2027. Vendors pivot.\n\n**Key points**\n- One","sources":[{"title":"Reuters","url":"https://reuters.com/a"},"https://ft.com/b","ftp://bad"]}
            """;
        var b = Parse(reply, "chips");
        Assert.Equal("AI chip controls", b.Title);
        Assert.StartsWith("# AI chip controls", b.Markdown);
        Assert.Equal("Exports tighten in 2027. Vendors pivot.", b.BottomLine);
        Assert.Equal(2, b.Sources.Count);
        Assert.Equal("Reuters", b.Sources[0].Title);
        Assert.False(b.NoMaterialChange);
    }

    [Fact]
    public void Parses_fenced_and_broken_json_and_plain_markdown()
    {
        var fenced = "```json\n{\"title\":\"T\",\"body\":\"## Bottom line\\nIt works.\"}\n```";
        var f = Parse(fenced, "topic");
        Assert.StartsWith("# T\n", f.Markdown);
        Assert.Equal("It works.", f.BottomLine);

        // Raw newlines inside the body string: not valid JSON, still read.
        var broken = "{\"kind\":\"prepared\",\"title\":\"Broken\",\"body\":\"# Broken\n\n**Bottom line**: still \"read\" fine.\n\",\"sources\":[]}";
        var b = Parse(broken, "topic");
        Assert.Equal("Broken", b.Title);
        Assert.Contains("still \"read\" fine.", b.Markdown);

        var md = "Here you go.\n\n**Bottom line** — Plain markdown with a [link](https://example.com/x) works too.\n\n**Sources**\n- [Ex](https://example.com/x)";
        var m = Parse(md, "plain topic");
        Assert.StartsWith("# Plain topic\n", m.Markdown);
        Assert.Equal("Plain markdown with a link works too.", m.BottomLine);
        Assert.Single(m.Sources);

        Assert.Contains("without a brief", Parse("", "x").Markdown);
    }

    [Fact]
    public void Short_no_change_update_is_flagged()
    {
        var b = Parse("# Fed: update\n\n**Since Dec 1, 2026**: No material change since Dec 1, 2026.\n\n**What to watch**\n- Dec 17 FOMC", "Fed");
        Assert.True(b.NoMaterialChange);
        Assert.Equal("No material change since Dec 1, 2026.", b.BottomLine);
    }
}
