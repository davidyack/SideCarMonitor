using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

public class MailRulesTests
{
    [Theory]
    [InlineData("notifications@github.com", "anything", true)]
    [InlineData("noreply@github.com", "[GitHub] A third-party OAuth application was added", true)]
    [InlineData("someone@example.com", "[PMCollabAI/pmcollab] Run failed: CI - main (abc123)", false)] // subject alone isn't enough
    [InlineData("someone@example.com", "Re: [Org/repo] Fix login (PR #12)", false)]
    [InlineData("notifications@github.com", "[PMCollabAI/pmcollab] Run failed: CI - main (abc123)", true)]
    [InlineData("alerts@pmcollab.ai", "[PMCollab] Ticket updated", false)]
    [InlineData("news@example.com", "Weekly roundup", false)]
    [InlineData("x@notgithub.com", "hello", false)]
    [InlineData("events@contoso.com", "[Sales/Marketing] Q3 kickoff", false)]
    public void Recognizes_GitHub_mail(string from, string subject, bool expected) =>
        Assert.Equal(expected, MailRules.IsGitHub(from, subject));

    [Fact]
    public void A_repo_tag_counts_with_GitHub_headers()
    {
        Assert.True(MailRules.IsGitHub("ghe@corp.example", "[Org/repo] Fix login (PR #12)", gitHubHeaders: true));
        Assert.False(MailRules.IsGitHub("ghe@corp.example", "Weekly roundup", gitHubHeaders: true));
        Assert.True(MailRules.IsGitHubNotification("ghe@corp.example", "[Org/repo] Release v1.2", gitHubHeaders: true));
        Assert.False(MailRules.IsGitHubNotification("events@contoso.com", "[Sales/Marketing] Q3 kickoff"));
    }

    [Fact]
    public void Reads_GitHub_headers()
    {
        Assert.True(MailRules.HasGitHubHeaders(h => h == "X-GitHub-Reason" ? "subscribed" : null));
        Assert.True(MailRules.HasGitHubHeaders(h => h == "X-GitHub-Sender" ? "octocat" : null));
        Assert.True(MailRules.HasGitHubHeaders(h => h == "List-Id" ? "Org/repo <repo.Org.github.com>" : null));
        Assert.False(MailRules.HasGitHubHeaders(h => h == "List-Id" ? "<dev.lists.example.org>" : null));
        Assert.False(MailRules.HasGitHubHeaders(_ => null));
        Assert.False(MailRules.HasGitHubHeaders(null));
    }

    [Fact]
    public void Notification_signal_is_stricter_than_any_github_address()
    {
        Assert.True(MailRules.IsGitHubNotification("notifications@github.com", "x"));
        Assert.True(MailRules.IsGitHubNotification("noreply@github.com", "[Org/repo] Release v1.2"));
        Assert.False(MailRules.IsGitHubNotification("me@x.com", "[Org/repo] Release v1.2"));
        Assert.False(MailRules.IsGitHubNotification("noreply@github.com", "GitHub Universe early bird pricing"));
    }

    [Theory]
    [InlineData("[Org/repo] Add retry to uploads (PR #431)", "GitHub PRs")]
    [InlineData("Re: [Org/repo] Add retry to uploads (PR #431)", "GitHub PRs")]
    [InlineData("[Org/repo] Bump axios from 1.6.0 to 1.7.2", "GitHub")]
    [InlineData("[Org/repo] dependabot: Bump axios", "GitHub PRs")]
    [InlineData("[Org/repo] Run failed: CI - main (1a2b3c)", "GitHub")]
    [InlineData("[Org/repo] Crash on start (Issue #88)", "GitHub")]
    [InlineData("[Org/repo] Release v2.0.0", "GitHub")]
    [InlineData("[Org/repo] Merged #12 into main", "GitHub PRs")]
    public void Splits_PRs_from_other_GitHub_mail(string subject, string expected) =>
        Assert.Equal(expected, MailRules.GitHubSection(subject));

    [Fact]
    public void Sections_for_the_digest()
    {
        Assert.Equal("GitHub PRs", MailRules.Section("GitHub", "notifications@github.com", "[O/r] X (PR #1)", null, null));
        Assert.Equal("GitHub", MailRules.Section("Dev", "notifications@github.com", "[O/r] Run failed", null, null)); // older Dev mail
        Assert.Equal("Dev", MailRules.Section("Dev", "app@pmcollab.ai", "[TKT-12] Updated", null, null));
        Assert.Equal("List: MVP Discussion", MailRules.Section("Lists", "a@b.com", "s", "MVP Discussion", "Ann"));
        Assert.Equal("List: Ann", MailRules.Section("Lists", "a@b.com", "s", "", "Ann"));
        Assert.Equal("Sales", MailRules.Section("Sales", "a@b.com", "s", null, null));
        Assert.True(MailRules.SectionRank("Dev") < MailRules.SectionRank("GitHub PRs"));
        Assert.True(MailRules.SectionRank("GitHub PRs") < MailRules.SectionRank("GitHub"));
        Assert.True(MailRules.SectionRank("GitHub") < MailRules.SectionRank("List: x"));
        Assert.True(MailRules.SectionRank("List: x") < MailRules.SectionRank("Newsletters"));
    }

    [Fact]
    public void Parses_List_Unsubscribe()
    {
        Assert.Equal(("https://ex.com/u?id=1", "mailto:u@ex.com?subject=unsubscribe"),
            MailRules.ParseListUnsubscribe("<mailto:u@ex.com?subject=unsubscribe>, <https://ex.com/u?id=1>"));
        Assert.Equal(((string?)null, "mailto:leave@lists.ex.org"), MailRules.ParseListUnsubscribe("<mailto:leave@lists.ex.org>"));
        Assert.Equal(("https://ex.com/a", (string?)null), MailRules.ParseListUnsubscribe("<https://ex.com/a>, <https://ex.com/b>"));
        Assert.Equal(("http://ex.com/x", (string?)null), MailRules.ParseListUnsubscribe("http://ex.com/x"));
        Assert.Equal(((string?)null, (string?)null), MailRules.ParseListUnsubscribe(""));
        Assert.Equal(((string?)null, (string?)null), MailRules.ParseListUnsubscribe("<javascript:alert(1)>"));
        // Folded header with whitespace inside the brackets
        Assert.Equal(("https://ex.com/long/path", (string?)null), MailRules.ParseListUnsubscribe("<https://ex.com/long\r\n /path>"));
    }

    [Fact]
    public void List_names()
    {
        Assert.Equal("MVP Discussion", MailRules.ListName("\"MVP Discussion\" <mvp.lists.example.com>"));
        Assert.Equal("Dev Team", MailRules.ListName("Dev Team <dev.example.org>"));
        Assert.Equal("dev.example.org", MailRules.ListName("<dev.example.org>"));
        Assert.Equal("rd@mstechdiscussions.com", MailRules.ListName(null, ["me@ctc.com", "rd@mstechdiscussions.com"], "me@ctc.com"));
        Assert.Equal("", MailRules.ListName(null, [], null));
    }

    [Fact]
    public void Highlights()
    {
        Assert.True(MailRules.IsHighlighted("[M4] ★ Jane is adding Raj Patel to the list."));
        Assert.False(MailRules.IsHighlighted("[M5] Two +1 replies."));
        Assert.Equal(1, MailRules.CountHighlights("List: X.\n[M4] ★ Big news.\n[M5] Noise.\n\nDev.\n[M1] ok."));
        Assert.Equal("Highlight: Big news.", MailRules.Spoken("[M4] ★ Big news."));
        Assert.Equal("Noise.", MailRules.Spoken("[M5 M6] Noise."));
        Assert.Equal("Big news.", MailRules.WithoutStar("★ Big news."));
    }

    [Fact]
    public void Strips_quoted_replies()
    {
        var body = "Sounds good, ship it Friday.\n\nOn Tue, Dec 1, 2026 at 9:00 AM Ann <ann@x.com> wrote:\n> Should we ship?\n> Thanks";
        Assert.Equal("Sounds good, ship it Friday.", MailRules.StripQuoted(body));
        var outlook = "Agreed.\n\nFrom: Bob <bob@x.com>\nSent: Monday\nSubject: Re: plan\n\nOld text";
        Assert.Equal("Agreed.", MailRules.StripQuoted(outlook));
        Assert.EndsWith("…", MailRules.StripQuoted(new string('a', 50), 10));
    }

    [Fact]
    public void Cleans_newsletter_text_for_summaries()
    {
        var body = "View in browser <https://track.example.com/abc?x=1>\r\n\u200B\u200B\u00A0\u034F\r\n" +
                   "4. Huang Says Trump Asked for 50% of Nvidia China Chip Sales <https://t.co/xyz>\r\n\r\n\r\n\r\n" +
                   "By Nick Wingfield [https://links.example.com/author]\r\n" +
                   "Those were details in a 253-page transcript (https://x.example.com/t) released Friday.\r\n" +
                   "--------------------\r\n" +
                   "https://only-a-link.example.com/q\r\n" +
                   "Unsubscribe <https://u.example.com>\r\n";
        var clean = MailRules.CleanForSummary(body);
        Assert.DoesNotContain("http", clean);
        Assert.DoesNotContain("View in browser", clean);
        Assert.DoesNotContain("Unsubscribe", clean);
        Assert.False(clean.Contains('\u200B')); // ordinal: culture-aware search ignores zero-width characters
        Assert.DoesNotContain("\n\n\n", clean);
        Assert.Contains("4. Huang Says Trump Asked for 50% of Nvidia China Chip Sales", clean);
        Assert.Contains("Those were details in a 253-page transcript released Friday.", clean);
        Assert.Equal("", MailRules.CleanForSummary(null));
    }

    [Fact]
    public void Digest_reply_in_json_becomes_blocks()
    {
        var json = "{\"Dev.\":\"[M1 M2] Two CI runs failed. [M3] A ticket was closed.\",\"Newsletter: The Batch\":[\"[M4] Point one.\",\"[M5] Point two.\"]}";
        Assert.Equal("Dev.\n[M1 M2] Two CI runs failed.\n[M3] A ticket was closed.\n\nNewsletter: The Batch.\n[M4] Point one.\n[M5] Point two.",
            MailRules.NormalizeDigestReply(json));
        Assert.Equal("Dev.\n[M1] One.", MailRules.NormalizeDigestReply("```json\n{\"Dev.\":\"[M1] One.\"}\n```"));
        const string plain = "Dev.\n[M1] One.";
        Assert.Equal(plain, MailRules.NormalizeDigestReply(plain));
        Assert.Equal("{broken", MailRules.NormalizeDigestReply("{broken"));
    }

    [Fact]
    public void DigestReplyWithARepeatedSectionKeepsBoth()
    {
        var json = "{\"Newsletter: The Information\": \"[M1] First issue\", \"Newsletter: The Information\": \"[M2] Second issue\"}";
        var text = MailRules.NormalizeDigestReply(json);
        Assert.Equal("Newsletter: The Information.\n[M1] First issue\n\nNewsletter: The Information.\n[M2] Second issue", text);
    }
}
