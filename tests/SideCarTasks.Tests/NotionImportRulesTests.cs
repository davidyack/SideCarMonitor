using SideCarTasks;
using Xunit;
using R = SideCarTasks.NotionImportRules;

namespace SideCarTasks.Tests;

public class NotionImportRulesTests
{
    [Fact]
    public void StripId_removes_long_and_short_ids()
    {
        Assert.Equal(("Projects", "1d706e8f899480a5af63dd07314f760a", null), R.StripId("Projects 1d706e8f899480a5af63dd07314f760a"));
        var (name, id, shortId) = R.StripId("@September 23, 2025 3 45 PM 2770-7ca3");
        Assert.Equal("@September 23, 2025 3 45 PM", name);
        Assert.Null(id);
        Assert.Equal(("2770", "7ca3"), shortId);
        Assert.Equal(("Call with Vlad", null, null), R.StripId("Call with Vlad"));
        Assert.Equal(("", "1d706e8f89948128af6800426c2b1eb1", null), R.StripId("1d706e8f89948128af6800426c2b1eb1"));
        Assert.True(R.ShortIdMatches(("2770", "7ca3"), "27706e8f89948095a956ea3f24e47ca3"));
        Assert.False(R.ShortIdMatches(("2770", "7ca3"), "27706e8f899480e6b948e25a75aadff5"));
    }

    [Fact]
    public void Recognizes_id_levels_and_export_root()
    {
        Assert.True(R.IsIdOnly("1d706e8f89948128af6800426c2b1eb1"));
        Assert.False(R.IsIdOnly("CTC HQ"));
        Assert.True(R.IsExportRoot("Export-318206db-d920-4693-8c37-d8012945c54d"));
        Assert.False(R.IsExportRoot("Exports"));
        Assert.Equal("1d706e8f899480a5af63dd07314f760a", R.FindId("Projects%201d706e8f899480a5af63dd07314f760a_all.csv"));
        Assert.Null(R.FindId("image.png"));
    }

    [Fact]
    public void SafeName_makes_windows_and_store_safe_names()
    {
        Assert.Equal("@October 21, 2025 10-29 AM", R.SafeName("@October 21, 2025 10:29 AM"));
        Assert.Equal("a-b-c", R.SafeName("a/b?c"));
        Assert.Equal("Untitled", R.SafeName("  ..  "));
        Assert.Equal("_CON", R.SafeName("CON"));
        Assert.Equal("_com1.txt", R.SafeName("com1.txt"));
        Assert.Equal("hidden", R.SafeName(".hidden"));
        Assert.Equal("tmp", R.SafeName("~$tmp"));
        Assert.Equal("assets (notes)", R.SafeName("assets"));
        Assert.Equal(120, R.SafeName(new string('x', 300)).Length);
        Assert.Equal("ends", R.SafeName("ends. "));
    }

    [Fact]
    public void Unique_adds_numbers()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Untitled", "untitled (2)" };
        Assert.Equal("Untitled (3)", R.Unique("Untitled", taken.Contains));
        Assert.Equal("Fresh", R.Unique("Fresh", taken.Contains));
        Assert.Equal("image-2.png", R.UniqueFile("image.png", n => n == "image.png"));
    }

    [Fact]
    public void FitName_cuts_at_a_word()
    {
        Assert.Equal("Short", R.FitName("Short", 10));
        Assert.Equal("The quick brown", R.FitName("The quick brown fox jumps", 18));
        Assert.Equal("Abcdefghij", R.FitName("Abcdefghijklmnop", 10));
    }

    [Fact]
    public void SafeAssetName_keeps_extension_and_simple_characters()
    {
        Assert.Equal("my-image.png", R.SafeAssetName("my image.PNG"));
        Assert.Equal("1753335812249.jpg", R.SafeAssetName("1753335812249", ".jpg"));
        Assert.Equal("Image.jpg", R.SafeAssetName("Image.jpg"));
    }

    [Fact]
    public void SplitTitle_takes_the_h1_out_and_keeps_properties()
    {
        var (title, body) = R.SplitTitle("# Sprint 1\n\nSprint status: Current\nDates: April 14, 2025 → April 27, 2025\n\nText");
        Assert.Equal("Sprint 1", title);
        Assert.StartsWith("Sprint status: Current", body);
        var props = R.Properties(body);
        Assert.Equal(2, props.Count);
        Assert.Equal("Dates", props[1].Key);
        Assert.Equal((null, "No title"), R.SplitTitle("No title"));
        Assert.Equal("Bold link", R.SplitTitle("# **Bold** [link](x.md)\n").Title);
    }

    [Fact]
    public void CreatedFrom_reads_notion_dates()
    {
        var created = R.CreatedFrom([new("Status", "Done"), new("Created", "April 14, 2025 3:22 PM")]);
        Assert.Equal(new DateTime(2025, 4, 14, 15, 22, 0), created!.Value.DateTime);
        Assert.Equal(new DateTime(2025, 4, 14), R.ParseNotionDate("April 14, 2025 → April 27, 2025")!.Value.DateTime);
        Assert.Null(R.CreatedFrom([new("Status", "Done")]));
        Assert.Null(R.ParseNotionDate("soon"));
    }

    [Fact]
    public void TitleFromBody_uses_the_first_line()
    {
        Assert.Equal("Call notes with the team", R.TitleFromBody("Status: Done\n\n## **Call notes** with the team\nmore"));
        Assert.Null(R.TitleFromBody("\n\n---\n"));
        var longOne = R.TitleFromBody("This is a rather long first line that keeps going well past the limit we set");
        Assert.EndsWith("…", longOne);
        Assert.True(longOne!.Length <= 61);
    }

    [Fact]
    public void RewriteLinks_rewrites_targets_and_skips_code()
    {
        var md = "See [Child](Page/Child%20abc.md) and ![img](../attachments/x/image.png) and [web](https://x.com)\n"
               + "```\nf[0](args)\n```\nand `a](b)` too, [paren](Meeting%20(202%2027706e8f899480c3b169ddfc6cf536e4.md) end";
        var seen = new List<string>();
        var result = R.RewriteLinks(md, t =>
        {
            seen.Add(t);
            return R.IsExternal(t) ? null : "NEW";
        });
        Assert.Equal(["Page/Child%20abc.md", "../attachments/x/image.png", "https://x.com", "Meeting%20(202%2027706e8f899480c3b169ddfc6cf536e4.md"], seen);
        Assert.Contains("[Child](NEW)", result);
        Assert.Contains("![img](NEW)", result);
        Assert.Contains("[web](https://x.com)", result);
        Assert.Contains("f[0](args)", result);
        Assert.Contains("`a](b)`", result);
        Assert.Contains("[paren](NEW) end", result);

        // A cut folder name "(2026-0" plus a full page name "(2026-03-18)": ends after ".md)", not at the first ")".
        var two = R.RewriteLinks("[x](Job%20(2026-0/Call%20(2026-03-18)%2033906e8f899480c3b169ddfc6cf536e4.md) after", t => "<" + t + ">");
        Assert.Equal("[x](<Job%20(2026-0/Call%20(2026-03-18)%2033906e8f899480c3b169ddfc6cf536e4.md>) after", two);
    }

    [Fact]
    public void Relative_links_between_folders()
    {
        Assert.Equal("Child.md", R.RelativeLink("Notion/A", "Notion/A/Child.md"));
        Assert.Equal("../B/My%20Note.md", R.RelativeLink("Notion/A", "Notion/B/My Note.md"));
        Assert.Equal("Sub/X%20%26%20Y.md", R.RelativeLink("Notion", "Notion/Sub/X & Y.md"));
        Assert.Equal("a/c/d.md", R.JoinRelative("a/b", "../c/d.md"));
        Assert.Null(R.JoinRelative("a", "../../x.md"));
        Assert.Equal("Private & Shared/Tasks abc.md", R.JoinRelative("CTC HQ/id/Projects", R.Unescape("../../../Private%20&%20Shared/Tasks%20abc.md")));
    }

    [Fact]
    public void Csv_to_markdown_table()
    {
        var rows = R.ParseCsv("Name,Status,Notes\r\nFirst,Done,\"has, comma\"\r\n\"Second \"\"quoted\"\"\",Open,\"two\nlines | pipe\"\r\n");
        Assert.Equal(3, rows.Count);
        Assert.Equal("has, comma", rows[1][2]);
        Assert.Equal("Second \"quoted\"", rows[2][0]);
        var table = R.MarkdownTable(rows[0], rows.Skip(1).ToList(), r => r == 0 ? "First.md" : null, maxCell: 20);
        var lines = table.TrimEnd('\n').Split('\n');
        Assert.Equal("| Name | Status | Notes |", lines[0]);
        Assert.Equal("| --- | --- | --- |", lines[1]);
        Assert.Equal("| [First](First.md) | Done | has, comma |", lines[2]);
        Assert.Equal("| Second \"quoted\" | Open | two lines \\| pipe |", lines[3]);
        Assert.EndsWith("…", R.MarkdownTable(["A"], [[new string('z', 50)]], _ => null, maxCell: 10).Trim().Split('\n')[2].Trim('|', ' '));
    }
}
