using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>
/// Turns SEC filing documents into text the agent can read (unit tested): HTML stripped (scripts, styles and the
/// hidden inline-XBRL header dropped), and large filings cut to the parts that matter: for 10-K / 10-Q the MD&amp;A and
/// risk factors (or guidance / outlook paragraphs), for 8-K the items. Every result is capped.
/// </summary>
public static class SecText
{
    public const int DefaultMaxChars = 24_000;

    private static readonly Regex Drop = new(@"<(script|style|head|ix:header)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private static readonly Regex Hidden = new(@"<div[^>]*display:\s*none[^>]*>.*?</div>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private static readonly Regex Comment = new(@"<!--.*?-->", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private static readonly Regex Block = new(@"<\s*/?\s*(p|div|br|tr|li|h[1-6]|table|section|article|ul|ol|center|title)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Cell = new(@"<\s*/?\s*(td|th)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Tag = new(@"<[^>]+>", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"[ \t\f\v    ]+", RegexOptions.CultureInvariant);
    private static readonly Regex BlankLines = new(@"\n\s*\n(\s*\n)+", RegexOptions.CultureInvariant);

    /// <summary>Plain text from an HTML (or plain text / XML) filing document.</summary>
    public static string HtmlToText(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var looksHtml = html.Contains('<') && Regex.IsMatch(html, @"<\s*(html|body|p|div|table|font|span|br|document)\b", RegexOptions.IgnoreCase);
        var s = html;
        if (looksHtml)
        {
            s = Comment.Replace(s, " ");
            s = Drop.Replace(s, " ");
            s = Hidden.Replace(s, " ");
            s = Block.Replace(s, "\n");
            s = Cell.Replace(s, " ");
            s = Tag.Replace(s, "");
            s = WebUtility.HtmlDecode(s);
        }
        else if (s.TrimStart().StartsWith('<'))
        {
            s = Tag.Replace(s, " "); // XML (e.g. a Form 4): the values are what matter
            s = WebUtility.HtmlDecode(s);
        }
        s = s.Replace("\r\n", "\n").Replace('\r', '\n');
        s = Spaces.Replace(s, " ");
        s = string.Join("\n", s.Split('\n').Select(l => l.Trim()));
        s = BlankLines.Replace(s, "\n\n");
        return s.Trim();
    }

    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant;
    private const string Sep = @"\s*[\.:\-–—]?\s*";

    private static Regex Heading(string item, string words) => new(@"^\s*item\s*" + item + Sep + words, Opt);
    /// <summary>The next item heading of any number ends a section (in the body the next one is 1B / 7A / 3; in the table
    /// of contents it's the next entry, which keeps a TOC entry from swallowing the sections after it).</summary>
    private static Regex Next(string items) => new(@"^\s*item\s*(" + items + @"|\d{1,2}[a-d]?)\b", Opt);

    /// <summary>The span from a heading to the next end heading that's longest (skips the table of contents' entries).</summary>
    public static string? Span(string text, Regex start, Regex end, int minLength = 400)
    {
        string? best = null;
        var starts = start.Matches(text).ToList();
        for (var i = 0; i < starts.Count; i++)
        {
            var m = starts[i];
            var e = end.Match(text, m.Index + m.Length);
            var stop = e.Success ? e.Index : Math.Min(text.Length, m.Index + 200_000);
            // A table-of-contents entry ends where the same heading appears again.
            if (i + 1 < starts.Count && starts[i + 1].Index < stop) stop = starts[i + 1].Index;
            var span = text[m.Index..stop].Trim();
            if (best is null || span.Length > best.Length) best = span;
        }
        return best is { } b && b.Length >= Math.Min(minLength, 200) ? b : null;
    }

    public static string? RiskFactors(string text, string form) => IsAnnual(form)
        ? Span(text, Heading("1a", @"risk\s+factors"), Next(@"1b|1c|2"))
        : Span(text, Heading("1a", @"risk\s+factors"), Next(@"2|3|4|5|6"));

    public static string? Mdna(string text, string form) => IsAnnual(form)
        ? Span(text, Heading("7", @"management\W{0,3}s\s+discussion"), Next(@"7a|8"))
        : Span(text, Heading("2", @"management\W{0,3}s\s+discussion"), Next(@"3|4"));

    /// <summary>An 8-K's items (from the first "Item n.nn" to the signatures).</summary>
    public static string? Items8K(string text)
    {
        var m = new Regex(@"^\s*item\s*\d{1,2}\.\d{2}\b", Opt).Match(text);
        if (!m.Success) return null;
        var end = new Regex(@"^\s*signatures?\b", Opt).Match(text, m.Index);
        return text[m.Index..(end.Success ? end.Index : text.Length)].Trim();
    }

    private static readonly Regex GuidanceWords = new(
        @"\b(outlook|guidance|guide[sd]?|forecast|expects?\s+to|we\s+expect|anticipate[sd]?|full[\s-]year|fiscal\s+20\d\d\s+(?:revenue|earnings|eps)|next\s+quarter|reaffirm|raise[sd]?\s+(?:its|our)?\s*(?:outlook|guidance)|lower(?:s|ed)?\s+(?:its|our)?\s*(?:outlook|guidance))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Paragraphs that talk about guidance / outlook / expectations, in order, up to <paramref name="max"/> characters.</summary>
    public static string Guidance(string text, int max = DefaultMaxChars)
    {
        var sb = new StringBuilder();
        foreach (var p in text.Split("\n\n").Select(p => p.Trim()).Where(p => p.Length is > 60 and < 6000))
        {
            if (!GuidanceWords.IsMatch(p)) continue;
            // Boilerplate safe-harbor paragraphs mention "expect" constantly; skip them.
            if (Regex.IsMatch(p, @"forward[\s-]looking\s+statements|safe\s+harbor|private\s+securities\s+litigation", RegexOptions.IgnoreCase)) continue;
            if (sb.Length + p.Length + 2 > max) break;
            sb.Append(p).Append("\n\n");
        }
        return sb.ToString().Trim();
    }

    private static bool IsAnnual(string form) => form.Trim().ToUpperInvariant() is "10-K" or "10-K/A" or "20-F" or "40-F" or "10-KT";

    /// <summary>
    /// The part of a filing asked for: section auto (10-K/10-Q: MD&amp;A then risk factors; 8-K: items; others: the whole
    /// text), mdna, risk, guidance, items or full. Returns the text and which section it is ("full" when the asked
    /// section wasn't found).
    /// </summary>
    public static (string Text, string Section) Extract(string text, string form, string? section)
    {
        var f = form.Trim().ToUpperInvariant();
        var periodic = f.StartsWith("10-K") || f.StartsWith("10-Q") || f is "20-F" or "40-F";
        var sec = (section ?? "auto").Trim().ToLowerInvariant();
        switch (sec)
        {
            case "mdna" or "md&a" or "management":
                return Mdna(text, f) is { } m ? (m, "mdna") : (text, "full");
            case "risk" or "risks" or "risk factors":
                return RiskFactors(text, f) is { } r ? (r, "risk") : (text, "full");
            case "guidance" or "outlook":
                return Guidance(text) is { Length: > 0 } g ? (g, "guidance") : (text, "full");
            case "items":
                return Items8K(text) is { } i ? (i, "items") : (text, "full");
            case "full":
                return (text, "full");
        }
        if (f.StartsWith("8-K") || f.StartsWith("6-K"))
            return Items8K(text) is { } items ? (items, "items") : (text, "full");
        if (periodic)
        {
            var mdna = Mdna(text, f);
            var risk = RiskFactors(text, f);
            if (mdna is null && risk is null) return (text, "full");
            // MD&A first (results, guidance), then the risk factors with whatever room is left.
            var parts = new List<string>();
            if (mdna is not null) parts.Add(mdna);
            if (risk is not null) parts.Add(risk);
            return (string.Join("\n\n----\n\n", parts), mdna is not null && risk is not null ? "mdna+risk" : mdna is not null ? "mdna" : "risk");
        }
        return (text, "full");
    }

    /// <summary>Up to <paramref name="max"/> characters from <paramref name="offset"/>, cut at a paragraph or sentence end when possible.</summary>
    public static (string Text, bool More, int NextOffset) Page(string text, int offset, int max = DefaultMaxChars)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        if (text.Length - offset <= max) return (text[offset..], false, text.Length);
        var end = offset + max;
        var cut = text.LastIndexOf("\n\n", end, max, StringComparison.Ordinal);
        if (cut < offset + max / 2) cut = text.LastIndexOf(". ", end, max, StringComparison.Ordinal) + 1;
        if (cut < offset + max / 2) cut = end;
        return (text[offset..cut].TrimEnd(), true, cut);
    }

    /// <summary>"0000320193-24-000123" or 18 digits → the dashed accession number; null when it isn't one.</summary>
    public static string? NormalizeAccession(string? s)
    {
        if (s is null) return null;
        var digits = new string(s.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length != 18 || Regex.IsMatch(s, @"[A-Za-z/]")) return null;
        return $"{digits[..10]}-{digits[10..12]}-{digits[12..]}";
    }

    /// <summary>True for an https sec.gov archive URL (www.sec.gov, or bare sec.gov which <see cref="CanonicalSecUrl"/>
    /// rewrites to www), the only place filing text is fetched from.</summary>
    public static bool IsSecUrl(string? url) => CanonicalSecUrl(url) is not null;

    /// <summary>
    /// The URL as the kiosk fetches it: an https archive URL on www.sec.gov (bare sec.gov is rewritten to www.sec.gov,
    /// the host the fetcher allows; it never follows redirects), or null for anything else.
    /// </summary>
    public static string? CanonicalSecUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Port != 443 || u.Host is not ("www.sec.gov" or "sec.gov")
            || !u.AbsolutePath.StartsWith("/Archives/edgar/data/", StringComparison.OrdinalIgnoreCase) || u.UserInfo.Length > 0)
            return null;
        return new UriBuilder(u) { Host = "www.sec.gov", Port = -1 }.Uri.AbsoluteUri;
    }
}
