using System.Text.RegularExpressions;

namespace SideCarMonitor.Services;

/// <summary>
/// A written briefing script (BriefingWriter: paragraphs separated by blank lines, tagged with the posts they cover,
/// "[P1 P3] text", and sometimes "[P4]" mid-sentence) read as text with post references in place, for the View
/// (reading) page and for the paragraph → posts segments before any audio exists.
/// </summary>
public static class BriefingText
{
    /// <summary>A run of text, or a reference to a post (where the post icon goes).</summary>
    public sealed record Part(string? Text, string? PostId);

    /// <summary>The script's paragraphs, each a sequence of text runs and post references. P numbers map to
    /// <paramref name="postIds"/> (P1 = the first post the briefing was written from); other tags are dropped.</summary>
    public static List<List<Part>> Paragraphs(string script, IReadOnlyList<string> postIds)
    {
        var result = new List<List<Part>>();
        foreach (var para in script.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (para.StartsWith("[skip", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = new List<Part>();
            var at = 0;
            foreach (Match tag in Regex.Matches(para, @"\[([^\]]*)\](?!\()")) // not [text](link)
            {
                var ids = Regex.Matches(tag.Groups[1].Value, @"\bP(\d+)\b", RegexOptions.IgnoreCase)
                    .Select(m => int.Parse(m.Groups[1].Value)).Where(n => n >= 1 && n <= postIds.Count).Select(n => postIds[n - 1]).ToList();
                if (ids.Count == 0 && !Regex.IsMatch(tag.Groups[1].Value, @"^\s*(P\d+[\s,]*)+$", RegexOptions.IgnoreCase)) continue; // not a post tag
                AddText(parts, para[at..tag.Index]);
                foreach (var id in ids.Distinct()) parts.Add(new Part(null, id));
                at = tag.Index + tag.Length;
            }
            AddText(parts, para[at..]);
            if (parts.Any(p => p.Text is not null)) result.Add(parts);
        }
        return result;
    }

    private static void AddText(List<Part> parts, string text)
    {
        text = Regex.Replace(text, @"[ \t]{2,}", " ");
        if (parts.Count == 0) text = text.TrimStart();
        if (text.Length > 0) parts.Add(new Part(text, null));
    }

    /// <summary>Paragraph → posts, without times (Start = -1 until the audio is recorded).</summary>
    public static List<PodcastSegment> Segments(string script, IReadOnlyList<string> postIds) =>
        Paragraphs(script, postIds).Select(p => new PodcastSegment
        {
            Start = -1,
            Text = string.Concat(p.Where(x => x.Text is not null).Select(x => x.Text)).Trim(),
            PostIds = p.Where(x => x.PostId is not null).Select(x => x.PostId!).Distinct().ToList(),
        }).ToList();

    /// <summary>The paragraph text a post was discussed in (for Tag from the reading view).</summary>
    public static string? ParagraphFor(IEnumerable<PodcastSegment> segments, string postId) =>
        segments.FirstOrDefault(s => s.PostIds.Contains(postId))?.Text;
}
