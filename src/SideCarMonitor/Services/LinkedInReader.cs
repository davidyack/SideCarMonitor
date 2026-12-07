using System.Text.Json.Serialization;
using Microsoft.Playwright;

namespace SideCarMonitor.Services;

/// <summary>One post as read from your LinkedIn feed.</summary>
public sealed record FeedPost
{
    [JsonPropertyName("urn")] public string Urn { get; init; } = "";
    [JsonPropertyName("author")] public string Author { get; init; } = "";
    [JsonPropertyName("authorUrl")] public string AuthorUrl { get; init; } = "";
    [JsonPropertyName("headline")] public string Headline { get; init; } = "";
    [JsonPropertyName("age")] public string Age { get; init; } = "";
    [JsonPropertyName("text")] public string Text { get; init; } = "";
    /// <summary>Line above the post, e.g. "Jane Doe likes this" or "Suggested".</summary>
    [JsonPropertyName("context")] public string Context { get; init; } = "";
    [JsonPropertyName("promoted")] public bool Promoted { get; init; }
    /// <summary>The post's visible text, as a fallback when LinkedIn changes its page structure.</summary>
    [JsonPropertyName("raw")] public string Raw { get; init; } = "";
    /// <summary>The post's own link when the page shows one, else the author's profile.</summary>
    [JsonPropertyName("link")] public string PostLink { get; init; } = "";

    public string OpenUrl() => PostLink.Length > 0 ? PostLink : AuthorUrl;
}

/// <summary>One comment (or reply) under a post.</summary>
public sealed record LinkedInComment
{
    [JsonPropertyName("author")] public string Author { get; init; } = "";
    [JsonPropertyName("authorUrl")] public string AuthorUrl { get; init; } = "";
    [JsonPropertyName("headline")] public string Headline { get; init; } = "";
    [JsonPropertyName("text")] public string Text { get; init; } = "";
    /// <summary>Reactions shown on the comment (0 when none are visible).</summary>
    [JsonPropertyName("reactions")] public int Reactions { get; init; }
    /// <summary>A reply to the comment above it.</summary>
    [JsonPropertyName("isReply")] public bool IsReply { get; init; }
}

/// <summary>A post read from its own page, with its comments (<see cref="LinkedInReader.ReadPostAsync"/>).</summary>
public sealed record LinkedInPostDetail
{
    [JsonPropertyName("url")] public string Url { get; init; } = "";
    [JsonPropertyName("author")] public string Author { get; init; } = "";
    [JsonPropertyName("authorUrl")] public string AuthorUrl { get; init; } = "";
    [JsonPropertyName("headline")] public string Headline { get; init; } = "";
    [JsonPropertyName("age")] public string Age { get; init; } = "";
    [JsonPropertyName("text")] public string Text { get; init; } = "";
    /// <summary>The post's comment count as LinkedIn shows it (0 if not shown); usually more than were read.</summary>
    [JsonPropertyName("commentCount")] public int CommentCount { get; init; }
    [JsonPropertyName("comments")] public List<LinkedInComment> Comments { get; init; } = [];
    [JsonPropertyName("readAt")] public DateTime ReadAt { get; init; }
    /// <summary>The comments were loaded (a read for a share's summary skips them).</summary>
    [JsonPropertyName("commentsRead")] public bool CommentsRead { get; init; }
}

/// <summary>LinkedIn asked for a login, captcha or verification; stop and let the user handle it.</summary>
public sealed class LinkedInChallengeException(string message) : Exception(message);

/// <summary>
/// Reads your LinkedIn feed with Playwright, driving your installed Edge in a dedicated profile you log into once
/// (%LOCALAPPDATA%\SideCarMonitor\linkedin-edge). Read-only: it opens the feed, scrolls a little like a person,
/// copies author, text and link of the posts, and closes. It never clicks, likes, comments or messages.
/// If LinkedIn shows a login or verification page it stops (no retries) so you can deal with it.
/// Runs in the kiosk, not the sandboxed agent; the agent only ever sees the extracted text.
/// </summary>
public static class LinkedInReader
{
    public static string ProfileDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "linkedin-edge");

    private static async Task<IBrowserContext> OpenAsync(IPlaywright pw, bool minimized) =>
        await pw.Chromium.LaunchPersistentContextAsync(ProfileDirectory, new BrowserTypeLaunchPersistentContextOptions
        {
            Channel = "msedge",       // your installed Edge, not a bundled test browser
            Headless = false,
            ViewportSize = ViewportSize.NoViewport,
            // A minimized window never loads more posts (the feed only loads what's "visible"), so scheduled reads
            // open a normal window placed off-screen: it renders like any window but doesn't cover your desktop.
            Args = minimized ? ["--window-position=12000,0", "--window-size=1280,1400"] : ["--start-maximized"],
        });

    // Only one browser can use the profile at a time (feed read, a person's activity, a shared post): reads take turns.
    private static readonly SemaphoreSlim Browser = new(1, 1);

    private sealed class Release(SemaphoreSlim gate) : IDisposable { public void Dispose() => gate.Release(); }

    private static async Task<IDisposable> TakeBrowserAsync(CancellationToken ct, int waitSeconds = 180)
    {
        if (!await Browser.WaitAsync(TimeSpan.FromSeconds(waitSeconds), ct))
            throw new InvalidOperationException("LinkedIn is busy with another read; try again in a few minutes.");
        return new Release(Browser);
    }

    /// <summary>Opens the LinkedIn login page in the dedicated profile and waits (up to 10 minutes) until you reach the feed.</summary>
    public static async Task<bool> LoginAsync()
    {
        using var turn = await TakeBrowserAsync(default);
        using var pw = await Playwright.CreateAsync();
        await using var context = await OpenAsync(pw, minimized: false);
        var page = context.Pages.FirstOrDefault() ?? await context.NewPageAsync();
        await page.GotoAsync("https://www.linkedin.com/login");
        for (var i = 0; i < 600; i++)
        {
            if (page.IsClosed) return false;
            if (page.Url.Contains("/feed")) { await Task.Delay(2000); return true; }
            await Task.Delay(1000);
        }
        return false;
    }

    /// <summary>Reads roughly <paramref name="maxPosts"/> posts from the top of your feed.</summary>
    public static async Task<List<FeedPost>> ReadFeedAsync(int maxPosts = 40, CancellationToken ct = default, bool diagnose = false)
    {
        using var turn = await TakeBrowserAsync(ct);
        using var pw = await Playwright.CreateAsync();
        await using var context = await OpenAsync(pw, minimized: true);
        var page = context.Pages.FirstOrDefault() ?? await context.NewPageAsync();
        var responses = new List<(string Path, int Urns, string Sample)>();
        if (diagnose)
            page.Response += async (_, r) =>
            {
                try
                {
                    var u = new Uri(r.Url);
                    if (!u.Host.EndsWith("linkedin.com")) return;
                    var type = r.Headers.TryGetValue("content-type", out var t) ? t : "";
                    if (!(type.Contains("json") || type.Contains("text") || type.Contains("x-component"))) return;
                    var body = await r.TextAsync();
                    var m = System.Text.RegularExpressions.Regex.Matches(body, @"urn:li:(activity|ugcPost|share):\d+");
                    lock (responses) responses.Add((u.AbsolutePath, m.Count, m.Count > 0 ? m[0].Value : ""));
                }
                catch { }
            };
        await page.GotoAsync("https://www.linkedin.com/feed/", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60_000 });
        CheckForChallenge(page.Url);

        var random = new Random();
        await Task.Delay(random.Next(3000, 6000), ct);
        var posts = new Dictionary<string, FeedPost>();
        for (var scroll = 0; scroll < 12 && posts.Count < maxPosts; scroll++)
        {
            CheckForChallenge(page.Url);
            foreach (var p in await page.EvaluateAsync<FeedPost[]>(ExtractScript) ?? [])
                if (p.Urn.Length > 0 && !posts.ContainsKey(p.Urn)) posts[p.Urn] = p;
            // Scroll about a screen, at a human pace.
            // The feed scrolls an inner panel, not the window: bring the last loaded post into view so more load.
            await page.EvaluateAsync("""
                () => {
                  let p = document.querySelectorAll('[data-view-name="feed-full-update"]');
                  if (!p.length) p = [...document.querySelectorAll('[data-testid="mainFeed"] > div')].filter(d => d.firstElementChild);
                  let sc = p.length ? p[p.length - 1] : null;
                  while (sc && !(sc.scrollHeight > sc.clientHeight + 50 && /(auto|scroll)/.test(getComputedStyle(sc).overflowY))) sc = sc.parentElement;
                  if (sc) sc.scrollTop += 1200 + Math.floor(Math.random() * 500); else window.scrollBy(0, 1200);
                }
                """);
            await Task.Delay(random.Next(1800, 4200), ct);
        }
        if (posts.Count == 0) await SaveDiagnosticsAsync(page, "linkedin-diag");
        if (diagnose) await SaveFeedProbeAsync(page, responses);
        return posts.Values.Take(maxPosts).ToList();
    }

    // Read-only look at where (if anywhere) a feed card's post id lives: card attributes, hidden links, page JSON,
    // and the URNs in the feed's own network responses. Writes linkedin-feed-diag.json (no post text).
    private static async Task SaveFeedProbeAsync(IPage page, List<(string Path, int Urns, string Sample)> responses)
    {
        var path = Path.Combine(Path.GetDirectoryName(DiagnosticsPath)!, "linkedin-feed-diag.json");
        try
        {
            var probe = await page.EvaluateAsync<string>("""
                () => {
                  const feed = document.querySelector('[data-testid="mainFeed"]');
                  const cards = feed ? [...feed.children].filter(c => (c.innerText || '').startsWith('Feed post')) : [];
                  const urnRe = /urn(?::|%3A)li(?::|%3A)(activity|share|ugcPost|fsd_update|fs_updateV2|aggregate)(?::|%3A)[^"'&\s<>\\]{0,80}/gi;
                  const idRe = /\b\d{19}\b/g;
                  const card = c => {
                    const html = c.outerHTML;
                    const attrs = {};
                    for (const e of [c, ...c.querySelectorAll('*')]) for (const a of e.attributes) {
                      if (['class', 'style', 'src', 'srcset', 'd', 'viewBox', 'alt', 'aria-label', 'href', 'title'].includes(a.name)) continue;
                      if (/urn|\d{12,}/i.test(a.value) || a.name === 'componentkey' || a.name.startsWith('data-') && a.name !== 'data-testid') (attrs[a.name] ||= new Set()).add(a.value.slice(0, 160));
                    }
                    return {
                      htmlLen: html.length, urns: [...new Set(html.match(urnRe) || [])].slice(0, 20), ids19: [...new Set(html.match(idRe) || [])].slice(0, 20),
                      attrs: Object.fromEntries(Object.entries(attrs).map(([k, v]) => [k, [...v].slice(0, 25)])),
                      hrefKinds: [...new Set([...c.querySelectorAll('a[href]')].map(a => { try { const u = new URL(a.href); return u.host + u.pathname.split('/').slice(0, 2).join('/'); } catch (e) { return '?'; } }))],
                      // The comment bar's key prefix (base64 protobuf: first byte >> 3 is the id kind).
                      idKeys: [...c.querySelectorAll('[componentkey*="-replaceableCommentTools"],[componentkey*="-commentsSectionAnchorRef"]')].map(e => e.getAttribute('componentkey').split('-')[0]),
                    };
                  };
                  const scripts = [...document.querySelectorAll('script,code')].map(s => ({ tag: s.tagName, type: s.type, id: s.id, len: (s.textContent || '').length, urns: ((s.textContent || '').match(urnRe) || []).length }))
                    .filter(s => s.urns > 0);
                  const docHtml = document.documentElement.outerHTML;
                  return JSON.stringify({ cardCount: cards.length, cards: cards.slice(0, 12).map(card), scripts: scripts.slice(0, 50),
                    docUrns: [...new Set(docHtml.match(urnRe) || [])].slice(0, 300), docUrnCount: (docHtml.match(urnRe) || []).length }, null, 1);
                }
                """);
            var net = System.Text.Json.JsonSerializer.Serialize(responses.Select(r => new { path = r.Path, urns = r.Urns, sample = r.Sample }));
            await File.WriteAllTextAsync(path, "{\"dom\":" + probe + ",\n\"responses\":" + net + "}");
        }
        catch (Exception ex) { await File.WriteAllTextAsync(path, "{\"error\":\"" + ex.GetType().Name + "\"}"); }
    }

    /// <summary>Where an empty read leaves a screenshot and a page summary (URL, title, the markup's view names).</summary>
    public static string DiagnosticsPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "linkedin-diag");

    // A feed with no posts is almost always LinkedIn changing its page, not a quiet day: keep evidence to fix the reader.
    // <paramref name="name"/> picks the file pair in the kiosk's LocalAppData folder (linkedin-diag, linkedin-post-diag).
    private static async Task SaveDiagnosticsAsync(IPage page, string name)
    {
        var path = Path.Combine(Path.GetDirectoryName(DiagnosticsPath)!, name);
        try
        {
            await page.ScreenshotAsync(new PageScreenshotOptions { Path = path + ".png" });
            var summary = await page.EvaluateAsync<string>("""
                () => {
                  const names = {};
                  for (const e of document.querySelectorAll('[data-view-name]')) { const n = e.getAttribute('data-view-name'); names[n] = (names[n] || 0) + 1; }
                  const testids = {};
                  for (const e of document.querySelectorAll('[data-testid]')) { const n = e.getAttribute('data-testid'); testids[n] = (testids[n] || 0) + 1; }
                  const feed = document.querySelector('[data-testid="mainFeed"]') || document.querySelector('main');
                  const attrs = e => [...e.attributes].map(a => a.name + '=' + a.value.slice(0, 80)).join(' ');
                  const sample = feed ? [...feed.children].slice(0, 6).map(c => ({
                    tag: c.tagName, attrs: attrs(c), depthChildren: c.children.length,
                    links: [...c.querySelectorAll('a[href]')].slice(0, 12).map(a => (a.getAttribute('aria-label') || a.innerText || '').trim().slice(0, 60) + ' -> ' + a.getAttribute('href').slice(0, 120)),
                    testids: [...c.querySelectorAll('[data-testid]')].map(e => e.getAttribute('data-testid')).slice(0, 20),
                    componentkeys: [...c.querySelectorAll('[componentkey]')].map(e => e.getAttribute('componentkey').slice(0, 60)).slice(0, 8),
                    text: (c.innerText || '').slice(0, 400) })) : [];
                  return JSON.stringify({ sample, url: location.href, title: document.title, viewNames: names, testIds: testids,
                    urns: document.querySelectorAll('[data-urn],[data-id^="urn:"]').length,
                    buttons: [...document.querySelectorAll('button')].map(b => (b.innerText || b.getAttribute('aria-label') || '').trim().slice(0, 60)).filter(Boolean).slice(0, 120),
                    commentish: [...document.querySelectorAll('[data-testid*="omment"],[componentkey*="omment"],[aria-label*="omment"],article')].slice(0, 30)
                      .map(e => ({ tag: e.tagName, attrs: attrs(e), text: (e.innerText || '').slice(0, 300) })),
                    allLefts: [...document.querySelectorAll('[componentkey^="replaceableComment_"]')].map(e => Math.round((e.querySelector('a[href], img') || e).getBoundingClientRect().left)),
                    commentNodes: [...document.querySelectorAll('[componentkey^="replaceableComment_"]')].slice(0, 12).map(e => ({
                      key: e.getAttribute('componentkey'), left: Math.round(e.getBoundingClientRect().left),
                      lefts: [...e.querySelectorAll('a[href], img')].slice(0, 4).map(x => Math.round(x.getBoundingClientRect().left)),
                      name: (e.innerText || '').split('\n')[0].slice(0, 40), depth: (() => { let d = 0, p = e.parentElement; while (p) { if ((p.getAttribute('componentkey') || '').startsWith('replaceableComment_')) d++; p = p.parentElement; } return d; })(),
                      links: [...e.querySelectorAll('a[href]')].slice(0, 8).map(a => (a.getAttribute('aria-label') || a.innerText || '').trim().slice(0, 50) + ' -> ' + a.getAttribute('href').slice(0, 100)),
                      testids: [...e.querySelectorAll('[data-testid]')].map(x => x.getAttribute('data-testid').slice(0, 60)).slice(0, 12),
                      clickables: [...e.querySelectorAll('button,[role="button"]')].map(x => (x.innerText || x.getAttribute('aria-label') || '').trim().slice(0, 40)).slice(0, 12) })),
                    moreish: [...document.querySelectorAll('button,[role="button"],a,span,div')].filter(x => x.children.length < 3 && /^(load|see|show|view)\b.*\b(comments?|repl(y|ies))$/i.test((x.innerText || '').trim()))
                      .slice(0, 20).map(x => ({ tag: x.tagName, attrs: attrs(x).slice(0, 200), text: x.innerText.trim() })),
                    text: (document.body.innerText || '').slice(0, 8000) }, null, 1);
                }
                """);
            await File.WriteAllTextAsync(path + ".json", summary);
        }
        catch (Exception) { }
    }

    /// <summary>Reads a person's (or company's) recent posts from their activity page. Only when you tap Refresh.</summary>
    public static async Task<List<FeedPost>> ReadActivityAsync(string profileUrl, int maxPosts = 15, CancellationToken ct = default)
    {
        var url = profileUrl.TrimEnd('/') + (profileUrl.Contains("/company/") ? "/posts/" : "/recent-activity/all/");
        using var turn = await TakeBrowserAsync(ct);
        using var pw = await Playwright.CreateAsync();
        await using var context = await OpenAsync(pw, minimized: true);
        var page = context.Pages.FirstOrDefault() ?? await context.NewPageAsync();
        await page.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60_000 });
        CheckForChallenge(page.Url);
        var random = new Random();
        await Task.Delay(random.Next(3000, 5000), ct);
        var posts = new Dictionary<string, FeedPost>();
        for (var scroll = 0; scroll < 4 && posts.Count < maxPosts; scroll++)
        {
            foreach (var p in await page.EvaluateAsync<FeedPost[]>(ExtractScript) ?? [])
                if (p.Urn.Length > 0 && !posts.ContainsKey(p.Urn)) posts[p.Urn] = p;
            await page.EvaluateAsync("() => window.scrollBy(0, 1200)");
            await Task.Delay(random.Next(1800, 3500), ct);
        }
        return posts.Values.Take(maxPosts).ToList();
    }

    /// <summary>Accepts lnkd.in short links and linkedin.com /posts/, /feed/update/ and /pulse/ links.</summary>
    public static bool IsPostUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http") &&
        (u.Host.Equals("lnkd.in", StringComparison.OrdinalIgnoreCase) ||
         ((u.Host.Equals("linkedin.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".linkedin.com", StringComparison.OrdinalIgnoreCase)) &&
          (u.AbsolutePath.StartsWith("/posts/", StringComparison.OrdinalIgnoreCase) || u.AbsolutePath.StartsWith("/feed/update/", StringComparison.OrdinalIgnoreCase) ||
           u.AbsolutePath.StartsWith("/pulse/", StringComparison.OrdinalIgnoreCase))));

    /// <summary>
    /// Reads one post and its comments. Read-only: the only clicks are LinkedIn's "Load more comments" / "See more comments"
    /// (and replies) buttons and the "…more" text expanders. Stops at <paramref name="maxComments"/> or about 60 seconds.
    /// A lnkd.in link is followed to the post. Throws <see cref="LinkedInChallengeException"/> on a sign-in or verification page.
    /// </summary>
    public static async Task<LinkedInPostDetail> ReadPostAsync(string url, int maxComments = 50, CancellationToken ct = default, bool diagnose = false)
    {
        if (!IsPostUrl(url)) throw new ArgumentException("That isn't a LinkedIn post link.");
        using var turn = await TakeBrowserAsync(ct);
        using var pw = await Playwright.CreateAsync();
        await using var context = await OpenAsync(pw, minimized: true);
        var page = context.Pages.FirstOrDefault() ?? await context.NewPageAsync();
        await page.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60_000 });
        CheckForChallenge(page.Url);
        var random = new Random();
        await Task.Delay(random.Next(2500, 4000), ct);
        // lnkd.in sometimes shows its own "you're leaving" page instead of redirecting: go to the LinkedIn link it holds.
        if (new Uri(page.Url).Host.Equals("lnkd.in", StringComparison.OrdinalIgnoreCase))
        {
            var target = await page.EvaluateAsync<string>("() => ([...document.querySelectorAll('a[href]')].map(a => a.href).find(h => /linkedin\\.com\\/(posts|feed\\/update|pulse)\\//.test(h)) || '')");
            if (target.Length == 0) throw new InvalidOperationException("That short link doesn't lead to a LinkedIn post.");
            await page.GotoAsync(target, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 60_000 });
            CheckForChallenge(page.Url);
            await Task.Delay(random.Next(2500, 4000), ct);
        }

        var deadline = DateTime.UtcNow.AddSeconds(60);
        PostExtract? read = null;
        // Kept across passes (in page order) in case LinkedIn drops comments scrolled out of view.
        var comments = new List<LinkedInComment>();
        var keys = new Dictionary<string, int>();
        var stale = 0;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            CheckForChallenge(page.Url);
            read = await page.EvaluateAsync<PostExtract>(PostScript);
            var added = 0;
            foreach (var c in read.Comments)
            {
                var key = c.Author + "|" + (c.Text.Length > 80 ? c.Text[..80] : c.Text);
                // Seen before: the latest read wins (settled layout for the reply indent), keeping the longer text ("… more").
                if (keys.TryGetValue(key, out var at)) comments[at] = c.Text.Length >= comments[at].Text.Length ? c : c with { Text = comments[at].Text };
                else { keys[key] = comments.Count; comments.Add(c); added++; }
            }
            if (comments.Count >= maxComments && (read.Text.Length > 0 || stale >= 2)) break; // maxComments 0: just the post
            if (maxComments == 0) { stale++; await Task.Delay(1500, ct); continue; }
            // The only clicks: expanders and "load more comments" buttons (never anything that posts or reacts).
            var clicked = await page.EvaluateAsync<int>(LoadMoreScript);
            stale = added > 0 || clicked > 0 ? 0 : stale + 1;
            if (stale >= 3) break;
            await Task.Delay(random.Next(1500, 2800), ct);
        }
        read ??= await page.EvaluateAsync<PostExtract>(PostScript);
        if (diagnose || (read.Text.Length == 0 && comments.Count == 0)) await SaveDiagnosticsAsync(page, "linkedin-post-diag");
        var canonical = read.Canonical.Length > 0 ? read.Canonical : page.Url.Split('?')[0];
        return new LinkedInPostDetail
        {
            Url = canonical, Author = read.Author, AuthorUrl = read.AuthorUrl, Headline = read.Headline, Age = read.Age,
            Text = read.Text, CommentCount = read.CommentCount, Comments = comments.Take(maxComments).ToList(), ReadAt = DateTime.Now, CommentsRead = maxComments > 0,
        };
    }

    private sealed record PostExtract
    {
        [JsonPropertyName("canonical")] public string Canonical { get; init; } = "";
        [JsonPropertyName("author")] public string Author { get; init; } = "";
        [JsonPropertyName("authorUrl")] public string AuthorUrl { get; init; } = "";
        [JsonPropertyName("headline")] public string Headline { get; init; } = "";
        [JsonPropertyName("age")] public string Age { get; init; } = "";
        [JsonPropertyName("text")] public string Text { get; init; } = "";
        [JsonPropertyName("commentCount")] public int CommentCount { get; init; }
        [JsonPropertyName("comments")] public LinkedInComment[] Comments { get; init; } = [];
    }

    // LinkedIn's post page (Dec 2026): the post is the first "Feed post" block (author lines, then
    // [data-testid="expandable-text-box"]); the comment count is the text of button[aria-label="Comment"]; each comment is
    // [componentkey^="replaceableComment_urn:li:comment:"], replies are nested inside their comment. A comment's lines are
    // "<Name> Premium Profile 2nd" (picture label), "<Name>", "• 2nd" or "Author", headline, age, "Follow", text, "N reactions".
    private const string PostScript = """
        () => {
          const txt = e => e ? (e.innerText || '').trim() : '';
          const KEY = '[componentkey^="replaceableComment_urn:li:comment:"]';
          const ownerOf = e => e.parentElement ? e.parentElement.closest(KEY) : null;
          const isProfile = a => /linkedin\.com\/(in|company|showcase|school)\//.test(a.href);
          const ageRe = /^(\(edited\)\s*)?\d+(m|h|d|w|mo|yr)\b/;
          const skip = l => !l || l === '•' || /^.{0,80}(\s|•)(1st|2nd|3rd\+?)$/.test(l) || /\bProfile\b.*\b(1st|2nd|3rd\+?)$/.test(l) || /^(Author|Follow|Following|Connect|Premium|Reply|Like)$/i.test(l);
          const num = s => { const m = (s || '').replace(/,/g, '').match(/\d+/); return m ? parseInt(m[0], 10) : 0; };
          const nodes = [...document.querySelectorAll(KEY)];
          // Replies aren't nested in the markup; their picture is indented under their comment's.
          const lefts = nodes.map(e => { const a = e.querySelector('a[href], img'); return (a || e).getBoundingClientRect().left; });
          const minLeft = lefts.length ? lefts[0] : 0; // the first comment is always a top-level one
          // Post: everything outside the comments.
          const inComment = e => !!e.closest(KEY);
          const box = [...document.querySelectorAll('[data-testid="expandable-text-box"]')].find(e => !inComment(e));
          const raw = (document.querySelector('main') || document.body).innerText || '';
          const start = raw.indexOf('Feed post');
          const lines = (start >= 0 ? raw.slice(start) : raw).split('\n').map(l => l.trim()).filter(l => l && l !== 'Feed post' && l !== '​');
          let i = 0;
          if (lines[0] && /(likes this|loves this|celebrates this|supports this|finds this|commented on this|reposted this|^Followed by|^Suggested)/i.test(lines[0])) i = 1;
          const author = (lines[i] || '').split(' • ')[0].trim();
          const profiles = [...document.querySelectorAll('main a[href]')].filter(a => isProfile(a) && !inComment(a));
          const authorLink = profiles.find(a => author && txt(a).startsWith(author)) || profiles.find(a => txt(a)) || profiles[0];
          const head = lines.slice(i + 1, i + 6).filter(l => !skip(l) && !ageRe.test(l) && !/followers$/.test(l));
          const age = ((lines.slice(i, i + 8).find(l => ageRe.test(l)) || '').match(/\d+(m|h|d|w|mo|yr)\b/) || [''])[0];
          let text = txt(box);
          if (!text) { const ai = lines.findIndex(l => ageRe.test(l)); text = ai >= 0 ? lines.slice(ai + 1, ai + 30).join('\n') : ''; }
          const headline = head[0] && !text.startsWith(head[0].slice(0, 40)) ? head[0] : '';
          // Comments, in page order; a reply is a comment inside another.
          const seen = new Set(), comments = [];
          for (const e of nodes) {
            const key = e.getAttribute('componentkey');
            if (seen.has(key)) continue;
            seen.add(key);
            let own = txt(e);
            const inner = [...e.querySelectorAll(KEY)].filter(x => ownerOf(x) === e)[0];
            if (inner) { const it = txt(inner); const at = own.indexOf(it.slice(0, 60)); if (at > 0) own = own.slice(0, at); }
            const ls = own.split('\n').map(l => l.trim()).filter(l => l && l !== '​');
            const link = [...e.querySelectorAll('a[href]')].find(a => isProfile(a) && a.closest(KEY) === e && txt(a));
            let name = link ? txt(link).split('\n')[0].trim() : '';
            if (!name || /\bProfile\b/.test(name)) name = (ls.find(l => !skip(l)) || '').trim();
            name = name.replace(/\s*•?\s*(1st|2nd|3rd\+?)$/, '').trim();
            const ni = ls.findIndex(l => l === name);
            const after = ls.slice(ni + 1).filter(l => !skip(l));
            const ai = after.findIndex(l => ageRe.test(l));
            const headline = ai > 0 ? after[0] : '';
            const cbox = [...e.querySelectorAll('[data-testid="expandable-text-box"]')].find(b => b.closest(KEY) === e);
            let ctext = txt(cbox);
            const tail = ai >= 0 ? after.slice(ai + 1) : after.slice(1);
            if (!ctext) ctext = tail.filter(l => !/^\d[\d,]*( reactions?)?$/.test(l) && !/^(… ?more|See more)$/i.test(l)).join('\n');
            ctext = ctext.replace(/\n?…\s?more$/, '').trim();
            const r = ls.find(l => /^\d[\d,]* reactions?$/.test(l));
            const profile = [...e.querySelectorAll('a[href]')].find(a => isProfile(a) && a.closest(KEY) === e);
            if (!name && !ctext) continue;
            comments.push({ author: name, authorUrl: profile ? profile.href.split('?')[0] : '', headline, text: ctext.slice(0, 3000),
                            reactions: r ? num(r) : 0, isReply: !!ownerOf(e) || lefts[nodes.indexOf(e)] > minLeft + 12 });
          }
          const cb = document.querySelector('button[aria-label="Comment"]');
          return {
            canonical: ((document.querySelector('link[rel="canonical"]') || {}).href || location.href).split('?')[0],
            author, authorUrl: authorLink ? authorLink.href.split('?')[0] : '', headline, age, text: text.slice(0, 6000),
            commentCount: cb ? num(txt(cb)) : 0, comments,
          };
        }
        """;

    // The only clicks the reader makes: "… more" text expanders and LinkedIn's load-more-comments/replies buttons, matched by
    // their exact text (never Like, Reply, Follow, Comment or anything that posts). Then brings the last comment into view.
    private const string LoadMoreScript = """
        () => {
          const KEY = '[componentkey^="replaceableComment_urn:li:comment:"]';
          const moreRe = /^(load|see|show|view)\s+(more|previous|all|\d+\s+more)(\s+\d+)?\s+(comments?|repl(y|ies))$/i;
          const expandRe = /^(…\s?more|\.\.\.\s?more|see more)$/i;
          let clicked = 0;
          const scope = document.querySelector('main') || document.body;
          const targets = [...scope.querySelectorAll('button,[role="button"],span,div')].filter(x => {
            if (x.children.length > 2) return false;
            const t = (x.innerText || '').trim();
            return moreRe.test(t) || (expandRe.test(t) && (x.closest(KEY) || x.getAttribute('data-testid') === 'expandable-text-button'));
          });
          const done = new Set();
          for (const x of targets) {
            const b = x.closest('button,[role="button"]') || x;
            if (done.has(b) || b.closest('a[href]') || b.closest('[role="dialog"]')) continue;
            done.add(b);
            try { b.click(); clicked++; } catch (e) { }
            if (clicked >= 12) break;
          }
          const all = document.querySelectorAll(KEY);
          if (all.length) all[all.length - 1].scrollIntoView({ block: 'center' }); else window.scrollBy(0, 1200);
          return clicked;
        }
        """;

    private static void CheckForChallenge(string url)
    {
        if (url.Contains("/login") || url.Contains("/checkpoint") || url.Contains("/authwall") || url.Contains("/uas/"))
            throw new LinkedInChallengeException("LinkedIn wants you to sign in or verify. Open LinkedIn setup on the kiosk.");
    }

    // LinkedIn's markup (Nov 2026): posts are [data-view-name="feed-full-update"] with feed-actor (author link),
    // feed-commentary (text), feed-original-share-* (reshares) and feed-header-text ("X likes this").
    // Posts carry no id, so the id is a hash of author + text. "raw" keeps the visible text if this drifts.
    private const string ExtractScript = """
        () => {
          const v = (root, name) => root.querySelector('[data-view-name="' + name + '"]');
          const txt = e => e ? (e.innerText || '').trim() : '';
          const hash = s => { let h = 0; for (let i = 0; i < s.length; i++) h = (h * 31 + s.charCodeAt(i)) | 0; return (h >>> 0).toString(36); };
          const out = [];
          for (const n of document.querySelectorAll('[data-view-name="feed-full-update"]')) {
            const actor = [...n.querySelectorAll('[data-view-name="feed-actor"]')].find(e => txt(e));
            const actorLink = n.querySelector('a[data-view-name="feed-actor"][href]') || (actor && actor.closest('a[href]'));
            const author = txt(actor).split('\n')[0].split(' • ')[0].trim();
            const raw = txt(n);
            const lines = raw.split('\n').map(l => l.trim()).filter(l => l && l !== 'Feed post');
            const ai = lines.findIndex(l => l.startsWith(author));
            // The line(s) after the name: skip the connection degree ("• 2nd"), the age and follower counts.
            const after = ai >= 0 ? lines.slice(ai + 1, ai + 4).filter(l => !l.startsWith('•') && !/^\d+(m|h|d|w|mo|yr)\b/.test(l) && !/followers$/.test(l) && !/^(Follow|Following|Connect|Promoted|View my services|Visit my website)$/.test(l)) : [];
            const headline = after[0] || '';
            const age = (lines.find(l => /^\d+(m|h|d|w|mo|yr)\b/.test(l)) || '').replace(/\s*•.*$/, '');
            let text = txt(v(n, 'feed-commentary'));
            const shareActor = txt(v(n, 'feed-original-share-actor')).split('\n')[0].split(' • ')[0].trim();
            const shareText = txt(v(n, 'feed-original-share-description'));
            if (shareActor) text += (text ? '\n\n' : '') + 'Reshared from ' + shareActor + ': ' + shareText;
            const postLink = [...n.querySelectorAll('a[href*="/feed/update/"], a[href*="/posts/"]')].map(a => a.href.split('?')[0])[0] || '';
            out.push({
              urn: hash(author + '|' + text.slice(0, 300)),
              author, authorUrl: actorLink ? actorLink.href.split('?')[0] : '',
              headline, age,
              text: text.slice(0, 4000),
              // e.g. "Jon-Michael Horst likes this": the header element holds only the name, its parent the whole line.
              context: (() => { const h = v(n, 'feed-header-text'); return h ? txt(h.parentElement || h).replace(/\s+/g, ' ') : ''; })(),
              promoted: /\bPromoted\b/.test(raw.slice(0, 400)),
              postLink,
              raw: raw.slice(0, 2000),
            });
          }
          // LinkedIn's markup (Dec 2026): [data-testid="mainFeed"] > div cards whose text starts "Feed post";
          // the post text is [data-testid="expandable-text-box"] (a second one is the reshared post), no view names.
          // Cards carry no post link, but the comment bar's componentkey starts with the post's id as base64 protobuf:
          // "CgsIgIDM1PvYvZPRAQ-replaceableCommentTools<hash>FeedType_…" = field 1 (activity) or 2 (ugcPost) holding a
          // message whose field 1 is the id as a zigzag varint. A shown comment's key names the activity too.
          const keyLink = n => {
            const url = (kind, id) => 'https://www.linkedin.com/feed/update/urn:li:' + kind + ':' + id + '/';
            for (const e of n.querySelectorAll('[componentkey*="-replaceableCommentTools"],[componentkey*="-commentsSectionAnchorRef"]')) {
              const k = e.getAttribute('componentkey');
              const b64 = k.slice(0, k.indexOf('-'));
              try {
                const b = [...atob(b64.replace(/_/g, '/') + '==='.slice((b64.length + 3) % 4))].map(c => c.charCodeAt(0));
                const kind = { 1: 'activity', 2: 'ugcPost' }[b[0] >> 3];
                if (!kind || (b[0] & 7) !== 2 || b[1] !== b.length - 2 || b[2] !== 0x08) continue;
                let v = 0n, s = 0n, i = 3, end = false;
                while (i < b.length) { const x = b[i++]; v |= BigInt(x & 0x7f) << s; s += 7n; if (x < 0x80) { end = true; break; } }
                const id = (v >> 1n) ^ -(v & 1n);
                if (end && id > 1000000000000000000n) return url(kind, id.toString());
              } catch (err) { }
            }
            for (const e of n.querySelectorAll('[componentkey^="replaceableComment_urn:li:comment:("]')) {
              const m = e.getAttribute('componentkey').match(/comment:\((activity|ugcPost):(\d{16,20}),/);
              if (m) return url(m[1], m[2]);
            }
            return '';
          };
          const feed = document.querySelector('[data-testid="mainFeed"]');
          const ctxRe = /(likes this|loves this|celebrates this|supports this|finds this|commented on this|reposted this|replied|^Followed by|^Suggested|^Recommended for you|insightful|funny|curious about this)/i;
          const ageRe = /^(\d+(m|h|d|w|mo|yr))\b/;
          for (const n of feed ? feed.children : []) {
            const raw = txt(n);
            if (!raw.startsWith('Feed post')) continue;
            const lines = raw.split('\n').map(l => l.trim()).filter(l => l && l !== 'Feed post' && l !== '•');
            let i = 0, context = '';
            if (lines[0] && ctxRe.test(lines[0])) { context = lines[0]; i = 1; }
            const author = (lines[i] || '').split(' • ')[0].trim();
            const profiles = [...n.querySelectorAll('a[href]')].filter(a => /linkedin\.com\/(in|company|showcase|school)\//.test(a.href));
            const authorLink = profiles.find(a => txt(a).startsWith(author) && author) || profiles.find(a => txt(a) && !/^View /.test(a.getAttribute('aria-label') || '')) || profiles[0];
            const after = lines.slice(i + 1, i + 6).filter(l => !l.startsWith('•') && !ageRe.test(l) && !/followers$/.test(l)
              && !/^(Follow|Following|Connect|Promoted|View my blog|View my services|Visit my website|Book an appointment|Premium)$/i.test(l));
            const headline = after[0] || '';
            const age = ((lines.find(l => ageRe.test(l)) || '').match(ageRe) || [''])[0];
            const boxes = [...n.querySelectorAll('[data-testid="expandable-text-box"]')].map(txt).filter(Boolean);
            let text = boxes[0] || '';
            if (boxes.length > 1) text += '\n\nReshared: ' + boxes.slice(1).join('\n\n');
            if (!text) { const ai = lines.findIndex(l => l === 'Connect' || l === 'Follow' || ageRe.test(l)); text = lines.slice(ai + 1).join('\n'); }
            const postLink = keyLink(n) || [...n.querySelectorAll('a[href*="/feed/update/"], a[href*="/posts/"]')].map(a => a.href.split('?')[0])[0] || '';
            out.push({
              urn: hash(author + '|' + text.slice(0, 300)),
              author, authorUrl: authorLink ? authorLink.href.split('?')[0] : '',
              // Pages without a tagline: the "headline" found is just the post's first line.
              headline: text.startsWith(headline.slice(0, 40)) ? '' : headline, age, text: text.slice(0, 4000), context,
              // Sponsored cards carry "Promoted", or have no author profile and no age at all.
              promoted: lines.slice(0, 8).includes('Promoted') || (!authorLink && !age),
              postLink, raw: raw.slice(0, 2000),
            });
          }
          return out.filter(p => p.author || p.text);
        }
        """;
}
