using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>
/// Pure mail-triage rules (kept here so they're unit tested): GitHub notification mail and its PR / other split, the
/// digest section a message goes in, List-Unsubscribe and List-Id header parsing, highlighted (★) digest lines, and
/// cutting quoted reply text out of a message body for thread summaries.
/// </summary>
public static partial class MailRules
{
    public const string GitHubPrs = "GitHub PRs";
    public const string GitHub = "GitHub";
    /// <summary>A digest line that matters to you starts with this right after its [M3] tag.</summary>
    public const string Star = "★";

    [GeneratedRegex(@"^(?:(?:re|fwd?|aw)\s*:\s*)*\[[\w.-]+/[\w.-]+\]", RegexOptions.IgnoreCase)]
    private static partial Regex RepoTag();

    [GeneratedRegex(@"\(PR #\d+\)|\bpull request\b|\bPR #\d+|\bmerged #\d+|\bdependabot\b", RegexOptions.IgnoreCase)]
    private static partial Regex PrSubject();

    private static bool FromGitHub(string? fromAddress)
    {
        var at = (fromAddress ?? "").LastIndexOf('@');
        var domain = at >= 0 ? fromAddress![(at + 1)..].Trim().ToLowerInvariant() : "";
        return domain == "github.com" || domain.EndsWith(".github.com", StringComparison.Ordinal);
    }

    /// <summary>
    /// True when a message carries GitHub's own notification headers (X-GitHub-Reason, X-GitHub-Sender, or a List-Id
    /// under github.com), which GitHub Enterprise mail from other domains has too. <paramref name="header"/> looks up a
    /// header value by name (null when missing).
    /// </summary>
    public static bool HasGitHubHeaders(Func<string, string?>? header)
    {
        if (header is null) return false;
        if (!string.IsNullOrWhiteSpace(header("X-GitHub-Reason")) || !string.IsNullOrWhiteSpace(header("X-GitHub-Sender"))) return true;
        var listId = (header("List-Id") ?? "").Trim().TrimEnd('>').Trim();
        return listId.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// GitHub notification mail: from a github.com address (notifications@, noreply@ ...), or a subject that starts with a
    /// repository tag like "[Org/repo]" (optionally after Re:/Fwd:) on mail that has GitHub's headers. A "[Word/Word]"
    /// subject alone isn't enough (plenty of other senders bracket "Team/Project" in subjects).
    /// </summary>
    public static bool IsGitHub(string? fromAddress, string? subject, bool gitHubHeaders = false) =>
        FromGitHub(fromAddress) || gitHubHeaders && RepoTag().IsMatch((subject ?? "").Trim());

    /// <summary>
    /// Strong GitHub signal (checked ahead of the sales/newsletter guesses): notifications@github.com, or a repo-tagged
    /// subject from a github.com sender or with GitHub's headers.
    /// </summary>
    public static bool IsGitHubNotification(string? fromAddress, string? subject, bool gitHubHeaders = false) =>
        string.Equals((fromAddress ?? "").Trim(), "notifications@github.com", StringComparison.OrdinalIgnoreCase)
        || (FromGitHub(fromAddress) || gitHubHeaders) && RepoTag().IsMatch((subject ?? "").Trim());

    /// <summary>Pull request activity (opened, merged, synchronized, reviews, comments on a PR) by its subject.</summary>
    public static bool IsGitHubPullRequest(string? subject) => PrSubject().IsMatch(subject ?? "");

    /// <summary>"GitHub PRs" for pull request mail, "GitHub" for everything else (CI runs, issues, releases, security alerts).</summary>
    public static string GitHubSection(string? subject) => IsGitHubPullRequest(subject) ? GitHubPrs : GitHub;

    /// <summary>
    /// The digest section a sorted message goes in: GitHub mail (GitHub folder, or older Dev mail from GitHub) splits into
    /// "GitHub PRs" / "GitHub"; list posts get one section per list ("List: name", falling back to the sender); every other
    /// folder is its own section.
    /// </summary>
    public static string Section(string outcome, string? fromAddress, string? subject, string? listName, string? fromName)
    {
        if (outcome == GitHub || outcome == "Dev" && IsGitHub(fromAddress, subject)) return GitHubSection(subject);
        if (outcome == "Lists")
        {
            var name = (listName ?? "").Trim();
            if (name.Length == 0) name = (fromName ?? "").Trim();
            if (name.Length == 0) name = (fromAddress ?? "").Trim();
            return "List: " + (name.Length == 0 ? "unknown list" : name.TrimEnd('.'));
        }
        return outcome;
    }

    /// <summary>Order of digest sections: Dev, GitHub PRs, GitHub, the lists by name, then the remaining folders.</summary>
    public static int SectionRank(string section)
    {
        if (section.StartsWith("List: ", StringComparison.Ordinal)) return 3;
        return section switch
        {
            "Dev" => 0, GitHubPrs => 1, GitHub => 2, "Newsletters" => 4, "Updates" => 5, "Invites" => 6,
            "Orders & Receipts" => 7, "Notifications" => 8, "Sales" => 9, "Suspicious" => 10, _ => 11,
        };
    }

    [GeneratedRegex(@"<\s*([^>]+?)\s*>")]
    private static partial Regex Bracketed();

    /// <summary>
    /// Parses a List-Unsubscribe header ("&lt;mailto:x@y?subject=unsub&gt;, &lt;https://...&gt;"): the first http(s) URL and
    /// the first mailto: link, either may be null. Values without angle brackets are accepted too.
    /// </summary>
    public static (string? Url, string? Mailto) ParseListUnsubscribe(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return (null, null);
        var parts = Bracketed().Matches(header).Select(m => m.Groups[1].Value.Trim()).ToList();
        if (parts.Count == 0) parts = header.Split(',').Select(p => p.Trim().Trim('<', '>', ' ')).ToList();
        string? url = null, mailto = null;
        foreach (var p in parts.Select(p => Regex.Replace(p, @"\s+", "")))
        {
            if (url is null && Uri.TryCreate(p, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)) url = p;
            else if (mailto is null && p.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) && p.Length > 7) mailto = p;
        }
        return (url, mailto);
    }

    /// <summary>
    /// A mailing list's name from its List-Id header ("\"MVP Discussion\" &lt;mvp.lists.example.com&gt;" → "MVP Discussion",
    /// "&lt;dev.example.org&gt;" → "dev.example.org"), else the first list-looking address (the To/CC address that isn't
    /// you), else empty.
    /// </summary>
    public static string ListName(string? listId, IEnumerable<string>? addresses = null, string? me = null)
    {
        var v = (listId ?? "").Trim();
        if (v.Length > 0)
        {
            var lt = v.IndexOf('<');
            var display = (lt >= 0 ? v[..lt] : "").Trim().Trim('"').Trim();
            if (display.Length > 0) return display;
            var id = lt >= 0 ? v[(lt + 1)..].TrimEnd('>', ' ').Trim() : v.Trim('"');
            if (id.Length > 0) return id;
        }
        foreach (var a in addresses ?? [])
        {
            var addr = (a ?? "").Trim();
            if (addr.Length > 0 && !string.Equals(addr, me, StringComparison.OrdinalIgnoreCase)) return addr;
        }
        return "";
    }

    [GeneratedRegex(@"^\s*\[[^\]]*\]\s*")]
    private static partial Regex LineTag();

    /// <summary>A digest line without its "[M3 M7]" tag.</summary>
    public static string StripTag(string line) => LineTag().Replace(line ?? "", "");

    /// <summary>True for a digest line marked as mattering to you ("[M4] ★ Jane is adding ...").</summary>
    public static bool IsHighlighted(string line) => StripTag(line).TrimStart().StartsWith(Star, StringComparison.Ordinal);

    /// <summary>The line's text without the star (for display next to a highlight style).</summary>
    public static string WithoutStar(string text)
    {
        var t = (text ?? "").TrimStart();
        return t.StartsWith(Star, StringComparison.Ordinal) ? t[Star.Length..].TrimStart() : text ?? "";
    }

    /// <summary>How many highlighted lines a digest text has.</summary>
    public static int CountHighlights(string? digestText) =>
        (digestText ?? "").Replace("\r", "").Split('\n').Count(l => l.TrimStart().StartsWith('[') && IsHighlighted(l));

    /// <summary>
    /// The digest text in its plain block format even when the model answered with JSON instead (seen: an object of
    /// section label → the section's lines in one string, or an array of lines). Each property becomes a block: the label
    /// (with a closing period) on its own line, then one point per line, split before each "[M3]" tag. Anything that isn't
    /// such a JSON object (fenced or not) is returned unchanged.
    /// </summary>
    public static string NormalizeDigestReply(string? text)
    {
        var t = (text ?? "").Trim();
        var body = t;
        if (body.StartsWith("```", StringComparison.Ordinal))
        {
            var nl = body.IndexOf('\n');
            body = nl < 0 ? "" : body[(nl + 1)..];
            var end = body.LastIndexOf("```", StringComparison.Ordinal);
            if (end >= 0) body = body[..end];
            body = body.Trim();
        }
        if (!body.StartsWith('{')) return t;
        // JsonDocument keeps repeated keys (a model writing "Newsletter: X" twice for two issues), each its own block;
        // JsonObject would throw on them. Nothing here may throw: digests are normalized while the kiosk loads.
        var blocks = new List<string>();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return t;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var parts = new List<string>();
                if (prop.Value.ValueKind == System.Text.Json.JsonValueKind.String) parts.Add(prop.Value.GetString() ?? "");
                else if (prop.Value.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var x in prop.Value.EnumerateArray()) if (x.ValueKind == System.Text.Json.JsonValueKind.String) parts.Add(x.GetString() ?? "");
                var lines = parts.SelectMany(p => TagSplit().Split(p.Replace("\r", "")))
                    .SelectMany(p => p.Split('\n')).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
                var label = prop.Name.Trim();
                if (label.Length == 0 || lines.Count == 0) continue;
                if (!label.EndsWith('.') && !label.EndsWith(':')) label += ".";
                blocks.Add(label + "\n" + string.Join("\n", lines));
            }
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException or InvalidOperationException) { return t; }
        return blocks.Count == 0 ? t : string.Join("\n\n", blocks);
    }

    /// <summary>Splits before a "[M3 ...]" line tag that follows other text on the same line.</summary>
    [GeneratedRegex(@"(?<=\S)\s+(?=\[M\d)")]
    private static partial Regex TagSplit();

    /// <summary>The spoken form of a digest line: tag removed, a star said as "Highlight:".</summary>
    public static string Spoken(string line)
    {
        var t = StripTag(line).Trim();
        return t.StartsWith(Star, StringComparison.Ordinal) ? "Highlight: " + t[Star.Length..].TrimStart() : t;
    }

    [GeneratedRegex(@"^\s*(On .{4,200}wrote:|-{2,}\s*Original Message\s*-{2,}|_{8,}|From:\s.+|Sent from my \w+|-----\s*Forwarded message\s*-----)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex QuoteStart();

    /// <summary>
    /// A message body without its quoted history: stops at "On ... wrote:", "-----Original Message-----", an Outlook
    /// "From:" header block or a long underscore rule, and drops "&gt;" quoted lines. Cut to <paramref name="max"/> characters.
    /// </summary>
    public static string StripQuoted(string? body, int max = 2500)
    {
        var lines = (body ?? "").Replace("\r", "").Split('\n');
        var kept = new List<string>();
        foreach (var line in lines)
        {
            if (QuoteStart().IsMatch(line) && kept.Any(l => l.Trim().Length > 0)) break;
            if (line.TrimStart().StartsWith('>')) continue;
            kept.Add(line.TrimEnd());
        }
        var text = Regex.Replace(string.Join("\n", kept).Trim(), @"\n{3,}", "\n\n");
        return text.Length <= max ? text : text[..max] + "…";
    }

    /// <summary>
    /// A plain-text mail body made dense for summarizing: Outlook's text form of a newsletter is mostly tracking links
    /// ("&lt;https://…&gt;", "[https://…]", bare URLs), invisible preheader padding and blank lines, which used up the
    /// summary budget before the stories' details. Drops links, zero-width / padding characters, link-only and
    /// "view in browser / unsubscribe" boilerplate lines, and collapses whitespace. Words are never changed.
    /// </summary>
    public static string CleanForSummary(string? body)
    {
        if (string.IsNullOrEmpty(body)) return "";
        var s = body.Replace("\r", "");
        s = Regex.Replace(s, @"[\u200B-\u200F\u2028\u2029\u202A-\u202E\u2060-\u206F\uFEFF\u034F\u00AD\u180E]", "").Replace('\u00A0', ' ');
        s = Regex.Replace(s, @"<\s*(https?|mailto):[^>\s]*>", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\[\s*(https?|mailto):[^\]\s]*\]", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\(\s*https?://[^)\s]*\)", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"(https?://|www\.)\S+", "", RegexOptions.IgnoreCase);
        var kept = new List<string>();
        foreach (var raw in s.Split('\n'))
        {
            var line = Regex.Replace(raw, @"[ \t]{2,}", " ").Trim();
            if (line.Length > 0 && !line.Any(char.IsLetterOrDigit)) continue; // rules, bullets and link leftovers
            if (Regex.IsMatch(line, @"^(view (this|it|in|online)|read (it )?(online|in (your )?browser)|unsubscribe|manage (your )?(preferences|subscription)|update your preferences|forward(ed)? to a friend|share this|follow us|download the app)\b", RegexOptions.IgnoreCase) && line.Length < 120) continue;
            if (line.Length == 0 && kept.Count > 0 && kept[^1].Length == 0) continue;
            kept.Add(line);
        }
        return string.Join("\n", kept).Trim();
    }
}
