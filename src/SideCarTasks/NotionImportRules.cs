using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>
/// The pure parts of the one-time Notion importer (<c>SideCarMonitor.exe --import-notion</c>): cleaning Notion's
/// file and folder names, reading a page's title and properties, rewriting Markdown links and turning a database
/// CSV into a Markdown table. Nothing here touches the disk.
/// </summary>
public static class NotionImportRules
{
    private static readonly Regex LongIdSuffix = new(@"\s+([0-9a-f]{32})$", RegexOptions.IgnoreCase);
    private static readonly Regex ShortIdSuffix = new(@"\s+([0-9a-f]{4})-([0-9a-f]{4})$", RegexOptions.IgnoreCase);
    private static readonly Regex HexOnly = new(@"^[0-9a-f]{32}$", RegexOptions.IgnoreCase);
    private static readonly Regex ExportRoot = new(@"^Export-[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}(-Part-\d+)?$", RegexOptions.IgnoreCase);
    private static readonly Regex AnyId = new(@"(?<![0-9a-f])([0-9a-f]{32})(?![0-9a-f])", RegexOptions.IgnoreCase);

    /// <summary>A file or folder name without Notion's id: "Projects 1d70...0a" → ("Projects", "1d70...0a", null);
    /// "Page 2770-7ca3" (a folder name Notion shortened) → ("Page", null, ("2770", "7ca3")). Extension not included.</summary>
    public static (string Name, string? Id, (string First, string Last)? ShortId) StripId(string name)
    {
        var s = name.Trim();
        if (LongIdSuffix.Match(s) is { Success: true } m)
            return (s[..m.Index].Trim(), m.Groups[1].Value.ToLowerInvariant(), null);
        if (ShortIdSuffix.Match(s) is { Success: true } sm)
            return (s[..sm.Index].Trim(), null, (sm.Groups[1].Value.ToLowerInvariant(), sm.Groups[2].Value.ToLowerInvariant()));
        if (HexOnly.IsMatch(s)) return ("", s.ToLowerInvariant(), null);
        return (s, null, null);
    }

    /// <summary>A folder level that is only an id (e.g. "CTC HQ/1d706e8f.../"): dropped.</summary>
    public static bool IsIdOnly(string segment) => HexOnly.IsMatch(segment.Trim());

    /// <summary>The export's own top folder ("Export-&lt;guid&gt;"): dropped.</summary>
    public static bool IsExportRoot(string segment) => ExportRoot.IsMatch(segment.Trim());

    /// <summary>The Notion page id (32 hex) in a link or file name, if any (the last one wins).</summary>
    public static string? FindId(string text)
    {
        var ms = AnyId.Matches(Unescape(text));
        return ms.Count == 0 ? null : ms[^1].Groups[1].Value.ToLowerInvariant();
    }

    /// <summary>True when a shortened folder id ("2770", "7ca3") belongs to a full page id.</summary>
    public static bool ShortIdMatches((string First, string Last) shortId, string id) =>
        id.StartsWith(shortId.First, StringComparison.OrdinalIgnoreCase) && id.EndsWith(shortId.Last, StringComparison.OrdinalIgnoreCase);

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>A name that is safe as a Windows file or folder name and as a note title in the notes store: no
    /// invalid characters, no leading/trailing dots or spaces, not a reserved device name, not hidden (".x"), not a
    /// temp name ("~$"), not the images folder ("assets"), at most <paramref name="max"/> characters.</summary>
    public static string SafeName(string? name, int max = 120)
    {
        var bad = new HashSet<char>("<>:\"/\\|?*");
        var sb = new StringBuilder();
        foreach (var c in name ?? "")
            sb.Append(c < 32 || bad.Contains(c) ? '-' : c);
        var s = Regex.Replace(sb.ToString(), @"\s+", " ").Trim().Trim('.', ' ');
        while (s.StartsWith("~$")) s = s[2..].Trim();
        if (s.Length > max) s = s[..max].TrimEnd('.', ' ');
        if (s.Length == 0) return "Untitled";
        if (Reserved.Contains(s) || Reserved.Contains(s.Split('.')[0])) s = "_" + s;
        if (s.Equals("assets", StringComparison.OrdinalIgnoreCase)) s += " (notes)";
        return s;
    }

    /// <summary>A file name for an image or attachment in a note's assets folder: letters, digits, '-', '_' and '.'
    /// only (so the Markdown link needs no escaping), at most 100 characters, keeping the extension.</summary>
    public static string SafeAssetName(string fileName, string? extIfMissing = null)
    {
        var ext = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (ext.Length is 0 or > 6 || !Regex.IsMatch(ext, @"^\.[A-Za-z0-9]+$")) { stem = fileName; ext = extIfMissing ?? ""; }
        stem = Regex.Replace(stem, @"[^A-Za-z0-9_\-]+", "-").Trim('-');
        if (stem.Length == 0) stem = "file";
        if (stem.Length > 40) stem = stem[..40].TrimEnd('-');
        return stem + ext.ToLowerInvariant();
    }

    /// <summary>A name cut to at most <paramref name="max"/> characters, at a word when one is near, so paths stay
    /// well under Windows' 260-character limit on every synced copy.</summary>
    public static string FitName(string name, int max)
    {
        if (name.Length <= max) return name;
        var cut = name.LastIndexOf(' ', max);
        var s = (cut >= max * 2 / 3 ? name[..cut] : name[..max]).TrimEnd(',', ';', ':', '-', '.', ' ', '(', '[');
        return s.Length == 0 ? name[..max] : s;
    }

    /// <summary>The first name not taken: "Name", "Name (2)", "Name (3)"...</summary>
    public static string Unique(string name, Func<string, bool> taken)
    {
        if (!taken(name)) return name;
        for (var i = 2; ; i++)
            if ($"{name} ({i})" is var n && !taken(n)) return n;
    }

    /// <summary>The same for a file name with an extension: "image.png", "image (2).png"...</summary>
    public static string UniqueFile(string fileName, Func<string, bool> taken)
    {
        if (!taken(fileName)) return fileName;
        var ext = Path.GetExtension(fileName);
        var stem = fileName[..^ext.Length];
        for (var i = 2; ; i++)
            if ($"{stem}-{i}{ext}" is var n && !taken(n)) return n;
    }

    /// <summary>The page's "# Title" (first non-blank line) and the text without it (and the blank lines after it), so
    /// the title isn't shown twice: notes take their title from the file name.</summary>
    public static (string? Title, string Body) SplitTitle(string markdown)
    {
        var text = markdown.Replace("\r\n", "\n").TrimStart('﻿');
        var m = Regex.Match(text, @"\A\s*#[ \t]+([^\n]*)\n?");
        if (!m.Success) return (null, text);
        var title = PlainTitle(m.Groups[1].Value);
        var body = text[m.Length..].TrimStart('\n');
        return (title.Length == 0 ? null : title, body);
    }

    /// <summary>A heading's text without Markdown decoration (bold, links, code, trailing #s).</summary>
    public static string PlainTitle(string heading)
    {
        var s = Regex.Replace(heading, @"\[([^\]]*)\]\([^)]*\)", "$1");
        s = Regex.Replace(s, @"(\*\*|__|`|~~)", "");
        s = Regex.Replace(s, @"\s+#+\s*$", "");
        return s.Trim();
    }

    /// <summary>Notion's property lines at the top of a page ("Status: In progress"), up to the first blank line.</summary>
    public static List<KeyValuePair<string, string>> Properties(string bodyWithoutTitle)
    {
        var props = new List<KeyValuePair<string, string>>();
        foreach (var line in bodyWithoutTitle.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.Trim().Length == 0) break;
            var m = Regex.Match(line, @"^([A-Za-z][\w &/()\-]{0,40}):\s?(.*)$");
            if (!m.Success) break;
            props.Add(new(m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim()));
        }
        return props;
    }

    private static readonly string[] CreatedKeys = ["Created", "Created time", "Created at", "Date Created", "Created Date", "Date Added"];

    /// <summary>The page's creation time from a "Created" style property, or null.</summary>
    public static DateTimeOffset? CreatedFrom(IEnumerable<KeyValuePair<string, string>> props)
    {
        foreach (var key in CreatedKeys)
            foreach (var p in props.Where(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
                if (ParseNotionDate(p.Value) is { } d) return d;
        return null;
    }

    /// <summary>Notion's date text ("April 14, 2025 3:22 PM", "April 14, 2025", "2025/04/14", ISO), local time.</summary>
    public static DateTimeOffset? ParseNotionDate(string text)
    {
        var s = text.Trim();
        var arrow = s.IndexOf('→');
        if (arrow > 0) s = s[..arrow].Trim(); // a range: its start
        s = Regex.Replace(s, @"\s*\((?:GMT|UTC)[^)]*\)\s*$", "");
        string[] formats = ["MMMM d, yyyy h:mm tt", "MMMM d, yyyy", "MMM d, yyyy h:mm tt", "MMM d, yyyy", "yyyy/MM/dd h:mm tt", "yyyy/MM/dd", "yyyy-MM-dd"];
        if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var exact))
            return new DateTimeOffset(exact);
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var any) && s.Length >= 8 && Regex.IsMatch(s, @"\d{4}"))
            return any;
        return null;
    }

    /// <summary>A link target is external (a URL with a scheme, mailto:, or an in-page anchor) and left alone.</summary>
    public static bool IsExternal(string target) =>
        target.StartsWith('#') || Regex.IsMatch(target, @"^[a-z][a-z0-9+.\-]*:", RegexOptions.IgnoreCase);

    /// <summary>
    /// Rewrites every Markdown link and image target (<c>[text](target)</c>, <c>![alt](target)</c>) through
    /// <paramref name="resolve"/>: it gets the raw target and returns the new one, or null to leave it as it is.
    /// Targets with parentheses inside (Notion leaves "(" in file names) are read up to the balancing ")".
    /// </summary>
    public static string RewriteLinks(string markdown, Func<string, string?> resolve)
    {
        var sb = new StringBuilder(markdown.Length);
        var code = CodeRanges(markdown);
        var i = 0;
        while (i < markdown.Length)
        {
            var open = markdown.IndexOf("](", i, StringComparison.Ordinal);
            if (open < 0) break;
            if (code.FirstOrDefault(r => open >= r.Start && open < r.End) is { End: > 0 } inCode)
            {
                sb.Append(markdown, i, inCode.End - i); // code is shown as written: no links in it
                i = inCode.End;
                continue;
            }
            var start = open + 2;
            var depth = 0;
            var j = start;
            for (; j < markdown.Length; j++)
            {
                var c = markdown[j];
                if (c == '\n') { j = -1; break; }
                if (c == '(') depth++;
                else if (c == ')') { if (depth == 0) break; depth--; }
            }
            if (j < 0 || j >= markdown.Length || (markdown[start..j].Contains(' ') && !markdown[start..j].Contains(" \"")))
            {
                // Unbalanced parentheses (Notion cuts names like "Meeting (2026" short): the ")" right after a file
                // extension ends it, else the first ")" on the line (targets have no spaces; Notion encodes them).
                var nl = markdown.IndexOf('\n', start);
                var end = nl < 0 ? markdown.Length : nl;
                var space = markdown.IndexOf(' ', start, end - start);
                if (space >= 0) end = space;
                var closes = Enumerable.Range(start, end - start).Where(k => markdown[k] == ')').ToList();
                j = closes.Count == 0 ? -1
                  : closes.FirstOrDefault(k => Regex.IsMatch(markdown[start..k], @"\.[A-Za-z0-9]{1,5}(#[^)]*)?$"), closes[0]);
            }
            if (j < 0)
            {
                sb.Append(markdown, i, start - i);
                i = start;
                continue;
            }
            var inner = markdown[start..j];
            // An optional title after the URL: (url "title")
            var title = "";
            var tm = Regex.Match(inner, "^(\\S+)(\\s+\"[^\"]*\")$");
            var target = tm.Success ? tm.Groups[1].Value : inner;
            if (tm.Success) title = tm.Groups[2].Value;
            var angle = target.StartsWith('<') && target.EndsWith('>');
            if (angle) target = target[1..^1];
            var replaced = target.Length == 0 ? null : resolve(target);
            sb.Append(markdown, i, start - i);
            sb.Append(replaced is null ? inner : (angle ? $"<{replaced}>" : replaced) + title);
            sb.Append(')');
            i = j + 1;
        }
        if (i < markdown.Length) sb.Append(markdown, i, markdown.Length - i);
        return sb.ToString();
    }

    /// <summary>Fenced code blocks and inline code spans (start, end) where links aren't touched.</summary>
    private static List<(int Start, int End)> CodeRanges(string markdown)
    {
        var ranges = new List<(int, int)>();
        foreach (Match m in Regex.Matches(markdown, @"^[ \t]*(`{3,}|~{3,})[^\n]*\n.*?(^[ \t]*\1[^\n]*$|\z)", RegexOptions.Multiline | RegexOptions.Singleline))
            ranges.Add((m.Index, m.Index + m.Length));
        foreach (Match m in Regex.Matches(markdown, @"`[^`\n]+`"))
            if (!ranges.Any(r => m.Index >= r.Item1 && m.Index < r.Item2)) ranges.Add((m.Index, m.Index + m.Length));
        return ranges;
    }

    /// <summary>A name for a page Notion calls "Untitled" (or whose title is only symbols): its first line of text
    /// without Markdown, cut at a word near <paramref name="max"/> characters; null when there's no text.</summary>
    public static string? TitleFromBody(string bodyWithoutTitle, int max = 60)
    {
        // Text lines of two or more words first (a lone "Summary" or "## Description" says little), then headings,
        // then anything with letters.
        var lines = bodyWithoutTitle.Replace("\r\n", "\n").Split('\n').Skip(Properties(bodyWithoutTitle).Count)
            .Select(l => l.Trim())
            .Where(s => s.Length > 0 && !s.StartsWith("```") && !s.StartsWith("![") && !Regex.IsMatch(s, @"^(-{3,}|\*{3,}|_{3,}|\|.*)$"))
            .Select(s => (Heading: s.StartsWith('#'), Text: CleanLine(s)))
            .Where(l => l.Text.Any(char.IsLetterOrDigit))
            .ToList();
        static int Words(string s) => s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        var pick = lines.FirstOrDefault(l => !l.Heading && Words(l.Text) >= 2).Text
                ?? lines.FirstOrDefault(l => l.Heading && Words(l.Text) >= 2).Text
                ?? lines.FirstOrDefault().Text;
        if (pick is null) return null;
        if (pick.Length > max)
        {
            var cut = pick.LastIndexOf(' ', max);
            pick = (cut > max / 2 ? pick[..cut] : pick[..max]).TrimEnd(',', ';', ':', '-', ' ') + "…";
        }
        return pick;
    }

    private static string CleanLine(string s)
    {
        s = Regex.Replace(s, @"^(#+|>+|[-*+]\s+\[[ xX]\]|[-*+]|\d+[.)])\s*", "");
        s = PlainTitle(s).Replace("*", "").Replace("_", " ").Trim();
        return Regex.Replace(s, @"\s+", " ");
    }

    /// <summary>A relative link from a note in <paramref name="fromFolder"/> to <paramref name="toPath"/> (both
    /// relative to the notes root, '/' separated), each part URL-encoded ("../Other%20folder/Note.md").</summary>
    public static string RelativeLink(string fromFolder, string toPath)
    {
        var from = fromFolder.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var to = toPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var common = 0;
        while (common < from.Length && common < to.Length - 1 && string.Equals(from[common], to[common], StringComparison.OrdinalIgnoreCase)) common++;
        var parts = Enumerable.Repeat("..", from.Length - common).Concat(to.Skip(common).Select(Uri.EscapeDataString));
        return string.Join('/', parts);
    }

    /// <summary>Joins a folder (relative, '/' separated) and a relative link, resolving "." and ".." ("a/b" +
    /// "../c/d.md" → "a/c/d.md"). Null when it climbs above the top.</summary>
    public static string? JoinRelative(string folder, string relative)
    {
        var parts = folder.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var p in relative.Replace('\\', '/').Split('/'))
        {
            if (p.Length == 0 || p == ".") continue;
            if (p == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
            }
            else parts.Add(p);
        }
        return string.Join('/', parts);
    }

    /// <summary>URL-decodes a link target safely (a stray '%' is kept).</summary>
    public static string Unescape(string target)
    {
        try { return Uri.UnescapeDataString(target); } catch { return target; }
    }

    /// <summary>Reads CSV text (RFC 4180: quoted fields, "" for a quote, line breaks inside quotes).</summary>
    public static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        text = text.TrimStart('﻿');
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else quoted = false;
                }
                else field.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\r') { }
            else if (c == '\n')
            {
                row.Add(field.ToString()); field.Clear();
                rows.Add(row); row = [];
            }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows.Where(r => r.Any(f => f.Length > 0)).ToList();
    }

    /// <summary>A Markdown table of a database: the header row, then each row; the first column links to the row's
    /// note when <paramref name="linkFor"/> gives one. Cells are kept on one line, '|' escaped, and cut at
    /// <paramref name="maxCell"/> characters.</summary>
    public static string MarkdownTable(List<string> header, IReadOnlyList<List<string>> rows, Func<int, string?> linkFor, int maxCell = 160)
    {
        if (header.Count == 0) return "";
        var sb = new StringBuilder();
        sb.Append("| ").Append(string.Join(" | ", header.Select(h => Cell(h, maxCell)))).Append(" |\n");
        sb.Append('|').Append(string.Concat(header.Select(_ => " --- |"))).Append('\n');
        for (var r = 0; r < rows.Count; r++)
        {
            var cells = new List<string>();
            for (var c = 0; c < header.Count; c++)
            {
                var v = Cell(c < rows[r].Count ? rows[r][c] : "", maxCell);
                if (c == 0)
                {
                    if (v.Length == 0) v = "Untitled";
                    if (linkFor(r) is { } link) v = $"[{v.Replace("[", "\\[").Replace("]", "\\]")}]({link})";
                }
                cells.Add(v);
            }
            sb.Append("| ").Append(string.Join(" | ", cells)).Append(" |\n");
        }
        return sb.ToString();
    }

    private static string Cell(string value, int max)
    {
        var s = Regex.Replace(value, @"\s+", " ").Trim();
        if (s.Length > max) s = s[..(max - 1)].TrimEnd() + "…";
        return s.Replace("|", "\\|");
    }
}
