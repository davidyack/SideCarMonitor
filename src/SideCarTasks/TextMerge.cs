using System.Text;
using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>
/// Three-way merge of a Markdown note: the version both sides started from (<c>base</c>), the text already saved
/// (<c>current</c>) and the text being saved now (<c>incoming</c>).
/// <list type="number">
/// <item>Block level: the note is split into blocks (paragraphs, headings, list runs, code fences kept whole).
/// Blocks changed on only one side take that side's text; the same change on both sides is kept once.</item>
/// <item>Word level: where both sides changed the same blocks, the words are merged the same way, so a typo fixed
/// at the start of a paragraph and a sentence added at its end both stay.</item>
/// <item>A block deleted on one side and edited on the other keeps the edit (nothing written is lost).</item>
/// <item>Only when the same words were changed two different ways are both versions kept, one after the other,
/// between marker lines naming where each came from, for you to keep one.</item>
/// </list>
/// </summary>
public static class TextMerge
{
    public sealed record Result(string Text, int Conflicts);

    public static Result Merge(string @base, string current, string incoming, string currentFrom = "elsewhere", string incomingFrom = "this device")
    {
        if (current == incoming || incoming == @base) return new(current, 0);
        if (current == @base) return new(incoming, 0);

        var b = Blocks(@base);
        var c = Blocks(current);
        var i = Blocks(incoming);
        var output = new List<string>();
        var conflicts = 0;
        foreach (var chunk in Diff3(b, c, i, StringComparer.Ordinal))
        {
            if (chunk.Resolved is { } done) { output.AddRange(done); continue; }
            // Both sides changed these blocks: try the words.
            var (cb, cc, ci) = (string.Join("\n\n", chunk.Base), string.Join("\n\n", chunk.Current), string.Join("\n\n", chunk.Incoming));
            if (chunk.Current.Count == 0) { output.AddRange(chunk.Incoming); continue; } // deleted there, edited here
            if (chunk.Incoming.Count == 0) { output.AddRange(chunk.Current); continue; } // edited there, deleted here
            var words = MergeWords(cb, cc, ci);
            if (words is not null) { output.Add(words); continue; }
            conflicts++;
            output.Add($"**⚠ Changed in two places. Keep one version and delete the other, with these marker lines.** Saved {currentFrom}:");
            output.AddRange(chunk.Current);
            output.Add($"**⚠ Saved {incomingFrom}:**");
            output.AddRange(chunk.Incoming);
            output.Add("**⚠ End of the two versions.**");
        }
        var text = string.Join("\n\n", output);
        if (current.EndsWith('\n') || incoming.EndsWith('\n')) text += "\n";
        return new(text, conflicts);
    }

    /// <summary>Merges words, or null when the same words were changed two different ways.</summary>
    private static string? MergeWords(string @base, string current, string incoming)
    {
        var sb = new StringBuilder();
        foreach (var chunk in Diff3(Words(@base), Words(current), Words(incoming), StringComparer.Ordinal))
        {
            if (chunk.Resolved is null) return null;
            foreach (var w in chunk.Resolved) sb.Append(w);
        }
        return sb.ToString();
    }

    private static List<string> Words(string text) =>
        Regex.Matches(text, @"\w+|\s+|[^\w\s]").Select(m => m.Value).ToList();

    /// <summary>
    /// Markdown blocks: runs of non-blank lines, separated by blank lines. A fenced code block (``` or ~~~) stays
    /// one block even with blank lines inside.
    /// </summary>
    public static List<string> Blocks(string text)
    {
        var blocks = new List<string>();
        var cur = new List<string>();
        string? fence = null;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw;
            var trimmed = line.TrimStart();
            if (fence is null && (trimmed.StartsWith("```") || trimmed.StartsWith("~~~"))) fence = trimmed[..3];
            else if (fence is not null && trimmed.StartsWith(fence)) { cur.Add(line); fence = null; continue; }
            if (fence is null && line.Trim().Length == 0)
            {
                if (cur.Count > 0) { blocks.Add(string.Join("\n", cur)); cur.Clear(); }
                continue;
            }
            cur.Add(line);
        }
        if (cur.Count > 0) blocks.Add(string.Join("\n", cur));
        return blocks;
    }

    // ---- diff3 ----

    private sealed record Chunk(List<string>? Resolved, List<string> Base, List<string> Current, List<string> Incoming);

    /// <summary>
    /// Splits three sequences into stable runs (unchanged on both sides) and changed chunks. A chunk changed on
    /// one side only, or changed the same way on both, comes back resolved; otherwise Resolved is null.
    /// </summary>
    private static IEnumerable<Chunk> Diff3(List<string> b, List<string> c, List<string> i, IEqualityComparer<string> eq)
    {
        var mc = Match(b, c, eq);
        var mi = Match(b, i, eq);
        int pb = 0, pc = 0, pi = 0;
        while (pb < b.Count || pc < c.Count || pi < i.Count)
        {
            // Stable: the base item is matched to the next item on both sides.
            if (pb < b.Count && mc[pb] == pc && mi[pb] == pi)
            {
                yield return new Chunk([b[pb]], [], [], []);
                pb++; pc++; pi++;
                continue;
            }
            // Find the next base item matched on both sides (after the current positions).
            var nb = pb;
            while (nb < b.Count && !(mc[nb] >= pc && mi[nb] >= pi)) nb++;
            var nc = nb < b.Count ? mc[nb] : c.Count;
            var ni = nb < b.Count ? mi[nb] : i.Count;
            var bs = b.GetRange(pb, nb - pb);
            var cs = c.GetRange(pc, nc - pc);
            var ins = i.GetRange(pi, ni - pi);
            yield return Resolve(bs, cs, ins, eq);
            pb = nb; pc = nc; pi = ni;
        }
    }

    private static Chunk Resolve(List<string> b, List<string> c, List<string> i, IEqualityComparer<string> eq)
    {
        bool Same(List<string> x, List<string> y) => x.Count == y.Count && x.Zip(y).All(p => eq.Equals(p.First, p.Second));
        if (Same(c, i)) return new Chunk(c, b, c, i);
        if (Same(c, b)) return new Chunk(i, b, c, i);
        if (Same(i, b)) return new Chunk(c, b, c, i);
        return new Chunk(null, b, c, i);
    }

    /// <summary>For each item of <paramref name="a"/>, the index it's matched to in <paramref name="b"/> by a
    /// longest common subsequence, or -1. Common start and end are matched first to keep the table small.</summary>
    private static int[] Match(List<string> a, List<string> b, IEqualityComparer<string> eq)
    {
        var map = Enumerable.Repeat(-1, a.Count).ToArray();
        int start = 0;
        while (start < a.Count && start < b.Count && eq.Equals(a[start], b[start])) { map[start] = start; start++; }
        int ea = a.Count, eb = b.Count;
        while (ea > start && eb > start && eq.Equals(a[ea - 1], b[eb - 1])) { ea--; eb--; map[ea] = eb; }
        int n = ea - start, m = eb - start;
        if (n == 0 || m == 0) return map;
        var dp = new int[n + 1, m + 1];
        for (var x = n - 1; x >= 0; x--)
            for (var y = m - 1; y >= 0; y--)
                dp[x, y] = eq.Equals(a[start + x], b[start + y]) ? dp[x + 1, y + 1] + 1 : Math.Max(dp[x + 1, y], dp[x, y + 1]);
        int px = 0, py = 0;
        while (px < n && py < m)
        {
            if (eq.Equals(a[start + px], b[start + py])) { map[start + px] = start + py; px++; py++; }
            else if (dp[px + 1, py] >= dp[px, py + 1]) px++;
            else py++;
        }
        return map;
    }
}
