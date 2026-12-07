using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SideCarMonitor.Models;

namespace SideCarMonitor.Services;

/// <summary>
/// CoWorkStream Personal: the local triage queue (decisions, drafts, signals, prepared context, incidents) that agents
/// publish into. The server runs on this PC at 127.0.0.1:7100 (`coworkstream`, Node); the kiosk is its only client and
/// the phone and desk reach it through the gateway, so it never leaves loopback.
///
/// Reads `GET /api/inbox?filter=pending`; the event stream `GET /api/inbox/stream` (SSE) triggers a re-read as soon as a
/// card arrives, with a 60-second poll behind it (the REST action route doesn't publish to the stream, and the stream is
/// lossy by design). Taps go to `POST /api/inbox/{id}/{action}`. The bearer token is read from the server's own file
/// (default %USERPROFILE%\.coworkstream\token) and is never logged or copied. 412 = the first-run wizard hasn't been
/// completed in a browser yet.
/// </summary>
public sealed class CoWorkStream : IDisposable
{
    public sealed record Card(string Id, string Category, string Title, JsonObject Payload, string Attribution, string Status, DateTime Created)
    {
        public string Str(string key) => Payload[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

        /// <summary>decision → urgency; signal and incident → severity.</summary>
        public string Level => Category == "decision" ? Str("urgency") is { Length: > 0 } u ? u : "medium" : Str("severity");

        /// <summary>"Needs you" (decision), "Review" (draft, prepared) or "Watch" (signal, incident, the rest), as CoWorkStream groups them.</summary>
        public string Group => Category switch
        {
            "decision" or "approval" or "question" => "needs-you",
            "draft" or "prepared" or "proposal" => "review",
            _ => "watch",
        };

        /// <summary>Worth interrupting for: every decision and incident, and error/critical signals.</summary>
        public bool Alert => Category is "decision" or "incident" || (Category == "signal" && Level is "error" or "critical");

        public string CategoryLabel => Category switch
        {
            "decision" => "Decision", "prepared" => "Prepared", "signal" => "Signal", "draft" => "Draft",
            "incident" => "Incident", "consolidated" => "Bundle", "audit" => "Audit", _ => Category.Length > 0 ? char.ToUpper(Category[0]) + Category[1..] : "Card",
        };

        public string Glyph => Category switch
        {
            "decision" => "",   // accept
            "prepared" => "",   // document
            "signal" => "",     // radar-ish (wifi)
            "draft" => "",      // edit
            "incident" => "",   // warning
            _ => "",            // list
        };

        /// <summary>The main text of the card: rationale, body, draft, context or evidence.</summary>
        public string Body => Category switch
        {
            "decision" => Str("rationale"),
            "prepared" => Str("context_blob"),
            "signal" => Str("body"),
            "draft" => Str("draft_text"),
            "incident" => Str("evidence"),
            _ => Str("body") is { Length: > 0 } b ? b : Str("summary"),
        };

        /// <summary>The body without SideCar's "Open in SideCar: sidecar:…" marker line, and where that marker points
        /// (null for cards SideCar didn't publish or without one; <see cref="SideCarTasks.CardLinks"/>).</summary>
        public string DisplayBody => SideCarTasks.CardLinks.Split(Body).Body;
        public SideCarTasks.SideCarTarget? Target => SideCarTasks.CardLinks.Split(Body).Target;

        /// <summary>A decision's options (id, label, description), in the agent's order.</summary>
        public IReadOnlyList<(string Id, string Label, string Description)> Options =>
            Payload["options"] is JsonArray a
                ? a.OfType<JsonObject>().Select(o => (S(o, "id"), S(o, "label"), S(o, "description"))).Where(o => o.Item1.Length > 0).ToList()
                : [];

        public IReadOnlyList<(string Title, string Url)> Sources =>
            Payload["sources"] is JsonArray a ? a.OfType<JsonObject>().Select(o => (S(o, "title"), S(o, "url"))).ToList() : [];

        private static string S(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

        /// <summary>The verbs a card offers on the kiosk, phone and desk: (action, label, needs a second tap).</summary>
        public IReadOnlyList<(string Action, string Label, bool Confirm)> Verbs => Category switch
        {
            "decision" => [("reject", "Reject", true), ("defer", "Later", false)], // plus one Approve per option
            "draft" => [("approve", "Approve", true), ("request-changes", "Request changes", false), ("reject", "Reject", true)],
            "prepared" => [("acknowledge", "Got it", false), ("need-more", "Need more", false)],
            "signal" => [("acknowledge", "Got it", false), ("investigate", "Investigate", false), ("ignore", "Ignore", false)],
            "incident" => [("resolve", "Resolved", true), ("investigate", "Investigate", false), ("escalate", "Escalate", true)],
            "consolidated" => [("approve-bundle", "Approve all", true), ("reject", "Reject", true)],
            _ => [("acknowledge", "Got it", false), ("ignore", "Ignore", false)],
        };

        public JsonObject ToJson() => new()
        {
            ["id"] = Id, ["category"] = Category, ["categoryLabel"] = CategoryLabel, ["group"] = Group,
            ["title"] = Title, ["body"] = DisplayBody, ["level"] = Level, ["alert"] = Alert,
            ["sidecarTarget"] = Target is { } t ? new JsonObject { ["kind"] = t.Kind, ["value"] = t.Value, ["label"] = t.Label } : null,
            ["attribution"] = Attribution, ["status"] = Status, ["created"] = Created.ToString("o"),
            ["options"] = new JsonArray(Options.Select(o => (JsonNode)new JsonObject { ["id"] = o.Id, ["label"] = o.Label, ["description"] = o.Description }).ToArray()),
            ["recommended"] = Str("recommended_option"),
            ["sources"] = new JsonArray(Sources.Select(s => (JsonNode)new JsonObject { ["title"] = s.Title, ["url"] = s.Url }).ToArray()),
            ["suggestedRecovery"] = Str("suggested_recovery"),
            ["target"] = Str("target"),
            ["verbs"] = new JsonArray(Verbs.Select(v => (JsonNode)new JsonObject { ["action"] = v.Action, ["label"] = v.Label, ["confirm"] = v.Confirm }).ToArray()),
        };
    }

    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "coworkstream.json");

    private readonly CoWorkStreamSettings _cfg;
    private readonly Uri _base;
    // Per-request timeouts come from a linked token (see Deadline): a publish waits longer than a read.
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient _stream = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    /// <summary>Set by every RefreshAsync call; the refresh in flight reads again once when it was set meanwhile.</summary>
    private int _refreshWanted;
    /// <summary>Cards acted on here (id → when, UTC): hidden from any list read that started before the action.</summary>
    private readonly Dictionary<string, DateTime> _acted = [];
    private readonly HashSet<string> _seen = [];
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(20);
    /// <summary>A publish (tools/call) can be slow while CoWorkStream fans the card out; waiting longer avoids a false "failed".</summary>
    private static readonly TimeSpan PublishTimeout = TimeSpan.FromSeconds(90);

    /// <summary>
    /// A CoWorkStream card id as the loopback API accepts it: letters, digits and . _ : -, at least one letter or digit,
    /// so "." and ".." (which would walk up the URL path) are refused. The rule lives in SideCarTasks (unit tested).
    /// </summary>
    public static bool IsValidId(string? id) => SideCarTasks.WorkStreamRules.IsValidId(id);

    private CancellationTokenSource Deadline(TimeSpan timeout)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        cts.CancelAfter(timeout);
        return cts;
    }
    private bool _loadedOnce;
    private bool _reportedDown;

    /// <summary>Waiting cards, newest first (the last good read while the server is down).</summary>
    public IReadOnlyList<Card> Cards { get; private set; } = [];
    /// <summary>Plain status for the tile and page: "" when fine, else why the list may be stale.</summary>
    public string Problem { get; private set; } = "Connecting…";
    public DateTime? LastRead { get; private set; }
    public bool Connected => Problem.Length == 0;
    public Uri Dashboard => _base;

    /// <summary>The list changed (any thread).</summary>
    public event Action? Changed;
    /// <summary>A card arrived that wasn't there before (not raised for the cards found at start).</summary>
    public event Action<Card>? Arrived;
    /// <summary>A verb was applied through SideCar (kiosk, phone, desk or chat): (the card as last read or null, id,
    /// action, option, actor). Lets the weekly pitch and options ideas record which option was chosen.</summary>
    public event Action<Card?, string, string, string?, string>? Acted;

    public CoWorkStream(CoWorkStreamSettings cfg)
    {
        _cfg = cfg;
        _base = new Uri(cfg.Url.EndsWith('/') ? cfg.Url : cfg.Url + "/");
        if (!_base.IsLoopback) throw new InvalidOperationException("coWorkStream.url must be on this PC (127.0.0.1 or localhost)");
        LoadCache();
    }

    public string TokenPath => string.IsNullOrWhiteSpace(_cfg.TokenPath)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".coworkstream", "token")
        : Environment.ExpandEnvironmentVariables(_cfg.TokenPath);

    private string? Token()
    {
        try { return File.Exists(TokenPath) ? File.ReadAllText(TokenPath).Trim() : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public void Start()
    {
        _ = Task.Run(() => PollLoopAsync(_stop.Token));
        _ = Task.Run(() => StreamLoopAsync(_stop.Token));
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await RefreshAsync();
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Max(15, _cfg.PollSeconds)), ct); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Holds the SSE stream open; any event (item.created, item.actioned, …) triggers a re-read.</summary>
    private async Task StreamLoopAsync(CancellationToken ct)
    {
        var wait = TimeSpan.FromSeconds(5);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (Token() is not { Length: > 0 } token) throw new IOException("no token");
                using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(_base, "api/inbox/stream"));
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                using var res = await _stream.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!res.IsSuccessStatusCode) throw new IOException($"HTTP {(int)res.StatusCode}");
                wait = TimeSpan.FromSeconds(5);
                using var reader = new StreamReader(await res.Content.ReadAsStreamAsync(ct));
                while (!ct.IsCancellationRequested && await reader.ReadLineAsync(ct) is { } line)
                    if (line.StartsWith("event:", StringComparison.Ordinal)) _ = RefreshAsync();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception) { /* the poll reports problems; just retry the stream */ }
            try { await Task.Delay(wait, ct); } catch (OperationCanceledException) { return; }
            wait = TimeSpan.FromSeconds(Math.Min(60, wait.TotalSeconds * 2));
        }
    }

    /// <summary>
    /// Reads the waiting cards. Safe to call from any thread. Overlapping calls don't queue up: a call that arrives while a
    /// read is in flight marks the list as wanted again, and the reader reads once more when it's done (so an SSE event or
    /// an action mid-read is never lost). Returns when this caller's read, or the follow-up covering it, has finished.
    /// </summary>
    public async Task RefreshAsync()
    {
        Interlocked.Exchange(ref _refreshWanted, 1);
        while (true)
        {
            if (!await _refreshGate.WaitAsync(0)) return; // the reader in flight sees the flag and reads again
            try
            {
                while (Interlocked.Exchange(ref _refreshWanted, 0) == 1 && !_stop.IsCancellationRequested) await ReadOnceAsync();
            }
            finally { _refreshGate.Release(); }
            // A call that set the flag between the last check and the release found the gate taken: pick it up here.
            if (Volatile.Read(ref _refreshWanted) == 0 || _stop.IsCancellationRequested) return;
        }
    }

    private async Task ReadOnceAsync()
    {
        var started = DateTime.UtcNow;
        try
        {
            if (Token() is not { Length: > 0 } token) { SetProblem($"No token at {TokenPath}: start coworkstream once"); return; }
            var root = await GetInboxAsync(token, "api/inbox?filter=pending", ReadTimeout);
            if (root is null) return; // SetProblem already said why
            Apply(ParseCards(root).Where(c => c.Status == "pending").OrderByDescending(c => c.Created).ToList(), started);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (HttpRequestException) { SetProblem($"CoWorkStream isn't running at {_base}"); }
        catch (OperationCanceledException) { SetProblem("CoWorkStream didn't answer in time"); }
        catch (Exception ex) { SetProblem($"Couldn't read CoWorkStream: {ex.GetType().Name}"); }
    }

    /// <summary>GET of an inbox list; null (with the problem set) when CoWorkStream refuses.</summary>
    private async Task<JsonObject?> GetInboxAsync(string token, string path, TimeSpan timeout, bool reportProblems = true)
    {
        using var cts = Deadline(timeout);
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(_base, path));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var res = await _http.SendAsync(req, cts.Token);
        string? problem = res.StatusCode switch
        {
            HttpStatusCode.PreconditionFailed => $"Finish the first-run wizard at {_base}",
            HttpStatusCode.Unauthorized => "The token was refused (restart coworkstream?)",
            _ when !res.IsSuccessStatusCode => $"CoWorkStream answered HTTP {(int)res.StatusCode}",
            _ => null,
        };
        if (problem is not null) { if (reportProblems) SetProblem(problem); return null; }
        return JsonNode.Parse(await res.Content.ReadAsStringAsync(cts.Token)) as JsonObject;
    }

    /// <summary>The cards of an inbox answer; a malformed card is skipped (logged), never the whole list.</summary>
    private static List<Card> ParseCards(JsonObject root)
    {
        var cards = new List<Card>();
        var skipped = 0;
        foreach (var o in (root["items"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (Parse(o) is { } c) cards.Add(c);
            else skipped++;
        }
        if (skipped > 0) System.Diagnostics.Debug.WriteLine($"[coworkstream] skipped {skipped} malformed card(s)");
        return cards;
    }

    /// <summary>A string field of a JSON object, or null when it's missing or not a string (never throws).</summary>
    private static string? Text(JsonObject o, string key) =>
        o.TryGetPropertyValue(key, out var n) && n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static Card? Parse(JsonObject o)
    {
        try
        {
            var id = Text(o, "id") ?? "";
            if (!IsValidId(id)) return null;
            DateTime.TryParse(Text(o, "createdAt"), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var created);
            return new Card(id, Text(o, "category") ?? "", Text(o, "title") is { Length: > 0 } t ? t : id,
                o.TryGetPropertyValue("payload", out var p) && p is JsonObject po ? (JsonObject)po.DeepClone() : new JsonObject(),
                Text(o, "attribution") ?? "", Text(o, "status") ?? "pending", created == default ? DateTime.Now : created.ToLocalTime());
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <param name="started">When this read was sent (UTC): cards acted on after that are still hidden.</param>
    private void Apply(List<Card> cards, DateTime started)
    {
        lock (_acted)
        {
            // A read that started after an action is authoritative for that card; an older one may still list it.
            foreach (var id in _acted.Where(a => a.Value < started).Select(a => a.Key).ToList()) _acted.Remove(id);
            if (_acted.Count > 0) cards = cards.Where(c => !_acted.ContainsKey(c.Id)).ToList();
        }
        var fresh = _loadedOnce ? cards.Where(c => !_seen.Contains(c.Id)).ToList() : [];
        var wasDown = _reportedDown;
        _reportedDown = false;
        foreach (var c in cards) _seen.Add(c.Id);
        _seen.IntersectWith(cards.Select(c => c.Id).Concat(Cards.Select(c => c.Id)));
        _loadedOnce = true;
        var changed = cards.Count != Cards.Count || cards.Zip(Cards).Any(p => p.First.Id != p.Second.Id) || Problem.Length > 0;
        Cards = cards;
        LastRead = DateTime.Now;
        Problem = "";
        if (wasDown) SystemEvents.Report("CoWorkStream is back", $"{cards.Count} waiting");
        if (changed) { SaveCache(); Changed?.Invoke(); }
        foreach (var c in fresh.OrderBy(c => c.Created)) Arrived?.Invoke(c);
    }

    private void SetProblem(string problem)
    {
        var changed = problem != Problem;
        Problem = problem;
        if (!changed) return;
        // The tile and page always show the problem; Activity gets it (at most every 6 hours) once a read has worked,
        // so a PC where CoWorkStream was never set up doesn't fill the feed.
        if (LastRead is not null)
        {
            _reportedDown = true;
            SystemEvents.Report("CoWorkStream offline", problem, alert: false, dedupe: TimeSpan.FromHours(6));
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Applies a verb (approve, reject, acknowledge, …). <paramref name="option"/> is a decision's chosen option id.
    /// Returns null when done, else a short reason.
    /// </summary>
    public async Task<string?> ActAsync(string id, string action, string? option = null, string? note = null, string actor = "kiosk")
    {
        if (!IsValidId(id)) return "That card id isn't valid";
        if (!System.Text.RegularExpressions.Regex.IsMatch(action, "^[a-z-]{1,32}$")) return "That action isn't valid";
        if (Token() is not { Length: > 0 } token) return "CoWorkStream isn't set up on the kiosk";
        var body = new JsonObject { ["via"] = $"SideCar {actor}" };
        if (!string.IsNullOrEmpty(option)) body["option"] = option;
        if (!string.IsNullOrWhiteSpace(note)) body["note"] = note.Trim();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(_base, $"api/inbox/{Uri.EscapeDataString(id)}/{action}"))
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var cts = Deadline(ReadTimeout);
            using var res = await _http.SendAsync(req, cts.Token);
            if (!res.IsSuccessStatusCode)
            {
                string? msg = null;
                try { msg = Text(JsonNode.Parse(await res.Content.ReadAsStringAsync(cts.Token)) as JsonObject ?? [], "message"); }
                catch (Exception) { }
                return msg ?? $"CoWorkStream answered HTTP {(int)res.StatusCode}";
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return "CoWorkStream isn't reachable right now";
        }
        // Drop it from the list straight away and keep it hidden from any read that was already on its way (it may
        // still list the card); the next read that starts after now confirms.
        lock (_acted) _acted[id] = DateTime.UtcNow;
        var card = Cards.FirstOrDefault(c => c.Id == id);
        Cards = Cards.Where(c => c.Id != id).ToList();
        try { Acted?.Invoke(card, id, action, option, actor); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        SaveCache();
        Changed?.Invoke();
        _ = RefreshAsync();
        return null;
    }

    // ---- Publishing a card through MCP (record_*), so the SSE stream fires ----
    // Streamable HTTP like ContextDevMcp: initialize once per process, keep the Mcp-Session-Id it hands back, send the
    // 2025 Accept header, read a JSON or SSE reply. The token goes only in the Authorization header.

    private readonly SemaphoreSlim _mcpGate = new(1, 1);
    private string? _mcpSession;
    private int _mcpNextId;

    /// <summary>The publish tools SideCar may call.</summary>
    public static readonly HashSet<string> PublishTools = ["record_decision", "record_prepared", "record_signal", "record_draft", "record_incident"];

    /// <summary>What a publish came to: <see cref="Error"/> null = CoWorkStream has the card. <see cref="Uncertain"/>: it
    /// didn't answer in time and the card couldn't be found either, so it may still have been created.</summary>
    public sealed record PublishOutcome(string? Error, bool Uncertain = false);

    /// <summary>
    /// Publishes one card (record_prepared, record_decision, ...). Returns null when CoWorkStream took it, else a short
    /// reason (not running, wizard not finished, refused). See <see cref="PublishCheckedAsync"/>.
    /// </summary>
    public async Task<string?> PublishAsync(string tool, JsonObject args) => (await PublishCheckedAsync(tool, args)).Error;

    /// <summary>
    /// Publishes one card. A publish isn't idempotent, so it's never resent: when CoWorkStream doesn't answer within
    /// <see cref="PublishTimeout"/>, the pending inbox is checked for the card (same title and attribution, created since
    /// the publish started) and a match counts as published; otherwise the outcome is <see cref="PublishOutcome.Uncertain"/>.
    /// </summary>
    public async Task<PublishOutcome> PublishCheckedAsync(string tool, JsonObject args)
    {
        if (!PublishTools.Contains(tool)) return new($"{tool} isn't a publish tool");
        if (Token() is not { Length: > 0 } token) return new("CoWorkStream isn't set up on the kiosk (no token)");
        var started = DateTime.UtcNow;
        try
        {
            var result = await McpWithSessionAsync(token, () => McpRpcAsync(token, "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = args }, timeout: PublishTimeout));
            if (result?["isError"] is JsonValue e && e.TryGetValue<bool>(out var isError) && isError)
            {
                var text = string.Join(" ", (result["content"] as JsonArray ?? []).OfType<JsonObject>().Select(c => Text(c, "text")).Where(t => t is not null));
                return new("CoWorkStream refused it: " + (text.Length > 200 ? text[..200] + "…" : text));
            }
            _ = RefreshAsync();
            return new(null);
        }
        catch (McpException ex) { return new(ex.Message); }
        catch (HttpRequestException) { return new($"CoWorkStream isn't running at {_base}"); }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
        {
            // It may have created the card and just been slow to answer: look before anyone falls back to elsewhere.
            if (await FindPublishedAsync(token, tool, args, started)) { _ = RefreshAsync(); return new(null); }
            return new("CoWorkStream didn't answer in time (it may still have created the card)", Uncertain: true);
        }
        catch (OperationCanceledException) { return new("SideCar is shutting down"); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return new($"CoWorkStream sent an answer SideCar couldn't read ({ex.GetType().Name})"); }
    }

    /// <summary>The title CoWorkStream gives a card from a publish tool's arguments.</summary>
    private static string? PublishedTitle(string tool, JsonObject args) => tool switch
    {
        "record_decision" => Text(args, "summary"),
        "record_prepared" => Text(args, "topic"),
        _ => Text(args, "title") ?? Text(args, "summary") ?? Text(args, "topic"),
    };

    /// <summary>
    /// Whether the card a timed-out publish was for is in the pending inbox (title and attribution match, created at most
    /// a couple of minutes before the publish started, allowing for clock rounding). False when it wasn't found or the
    /// inbox couldn't be read.
    /// </summary>
    private async Task<bool> FindPublishedAsync(string token, string tool, JsonObject args, DateTime startedUtc)
    {
        var title = PublishedTitle(tool, args)?.Trim();
        if (string.IsNullOrEmpty(title)) return false;
        var attribution = Text(args, "attribution") ?? "";
        // Give a slow server a moment to finish writing it.
        foreach (var wait in new[] { 0, 5, 15 })
        {
            try
            {
                if (wait > 0) await Task.Delay(TimeSpan.FromSeconds(wait), _stop.Token);
                if (await GetInboxAsync(token, "api/inbox?filter=pending", ReadTimeout, reportProblems: false) is not { } root) continue;
                var since = startedUtc.AddMinutes(-2).ToLocalTime();
                if (ParseCards(root).Any(c => SameTitle(c.Title, title)
                                              && (attribution.Length == 0 || c.Attribution == attribution) && c.Created >= since))
                    return true;
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return false; }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException) { }
        }
        return false;
    }

    /// <summary>The same title, allowing for CoWorkStream shortening a long one (the first 60 characters agree).</summary>
    private static bool SameTitle(string cardTitle, string published)
    {
        cardTitle = cardTitle.Trim().TrimEnd('…', '.').TrimEnd();
        if (string.Equals(cardTitle, published, StringComparison.Ordinal)) return true;
        var n = Math.Min(60, Math.Min(cardTitle.Length, published.Length));
        return n >= 30 && string.CompareOrdinal(cardTitle, 0, published, 0, n) == 0;
    }

    /// <summary>
    /// Runs an MCP call in the current session. Only a 404 (the session is gone, e.g. CoWorkStream restarted) gets a new
    /// session and one more try: the call never ran then. A 400 or anything else isn't retried, since the call may have
    /// run and a publish isn't idempotent.
    /// </summary>
    private async Task<JsonNode?> McpWithSessionAsync(string token, Func<Task<JsonNode?>> work)
    {
        await EnsureMcpSessionAsync(token);
        try { return await work(); }
        catch (McpException ex) when (ex.Status is 404)
        {
            _mcpSession = null; // the server restarted: a new session, then once more
            await EnsureMcpSessionAsync(token);
            return await work();
        }
    }

    private async Task EnsureMcpSessionAsync(string token)
    {
        if (_mcpSession is not null) return;
        await _mcpGate.WaitAsync();
        try
        {
            if (_mcpSession is not null) return;
            await McpRpcAsync(token, "initialize", new JsonObject
            {
                ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "sidecar", ["version"] = "1.0" },
            });
            await McpRpcAsync(token, "notifications/initialized", null, notification: true);
            _mcpSession ??= ""; // a stateless server sends no session id
        }
        finally { _mcpGate.Release(); }
    }

    private async Task<JsonNode?> McpRpcAsync(string token, string method, JsonObject? @params, bool notification = false, TimeSpan? timeout = null)
    {
        using var cts = Deadline(timeout ?? ReadTimeout);
        var msg = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (@params is not null) msg["params"] = @params;
        if (!notification) msg["id"] = Interlocked.Increment(ref _mcpNextId);
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(_base, "mcp")) { Content = new StringContent(msg.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Accept.ParseAdd("text/event-stream");
        if (!string.IsNullOrEmpty(_mcpSession)) req.Headers.Add("Mcp-Session-Id", _mcpSession);
        if (method != "initialize") req.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        using var res = await _http.SendAsync(req, cts.Token);
        if (res.Headers.TryGetValues("Mcp-Session-Id", out var sid)) _mcpSession = sid.FirstOrDefault();
        var text = await res.Content.ReadAsStringAsync(cts.Token);
        if (res.StatusCode == HttpStatusCode.PreconditionFailed) throw new McpException(412, $"Finish CoWorkStream's first-run wizard at {_base}");
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new McpException(401, "CoWorkStream refused the token (restart coworkstream?)");
        if (!res.IsSuccessStatusCode)
            throw new McpException((int)res.StatusCode, $"CoWorkStream answered HTTP {(int)res.StatusCode} to {method}" + (text.Contains("session", StringComparison.OrdinalIgnoreCase) ? " (session)" : ""));
        if (notification || text.Length == 0) return null;
        if (res.Content.Headers.ContentType?.MediaType == "text/event-stream") text = SseResponse(text, msg["id"]?.GetValue<int>());
        var node = JsonNode.Parse(text);
        if (node?["error"] is { } err) throw new McpException(0, $"CoWorkStream: {err["message"]}");
        return node?["result"];
    }

    /// <summary>The JSON-RPC response inside an SSE reply (an event's data may span several lines).</summary>
    private static string SseResponse(string sse, int? id)
    {
        foreach (var evt in sse.Replace("\r\n", "\n").Split("\n\n"))
        {
            var data = string.Join("\n", evt.Split('\n').Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l[5..].TrimStart()));
            if (!data.StartsWith('{')) continue;
            try
            {
                var n = JsonNode.Parse(data);
                if ((n?["result"] is not null || n?["error"] is not null) && (id is null || n?["id"]?.ToJsonString().Trim('"') == id.ToString()))
                    return data;
            }
            catch (JsonException) { }
        }
        throw new McpException(0, "CoWorkStream's event stream had no answer");
    }

    private sealed class McpException(int status, string message) : Exception(message)
    {
        public int Status { get; } = status;
    }

    // ---- Last good list, shown while the server is down ----

    private void LoadCache()
    {
        try
        {
            if (!File.Exists(CachePath)) return;
            if (JsonNode.Parse(File.ReadAllText(CachePath)) is not JsonObject root) return;
            Cards = ParseCards(root);
            foreach (var c in Cards) _seen.Add(c.Id);
            _loadedOnce = Cards.Count > 0; // cards that arrived while SideCar was off still alert
            if (Text(root, "at") is { } at && DateTime.TryParse(at, out var t)) LastRead = t;
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[coworkstream] cache: {ex.Message}"); }
    }

    private void SaveCache()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            var items = new JsonArray(Cards.Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c.Id, ["category"] = c.Category, ["title"] = c.Title, ["payload"] = c.Payload.DeepClone(),
                ["attribution"] = c.Attribution, ["status"] = c.Status, ["createdAt"] = c.Created.ToUniversalTime().ToString("o"),
            }).ToArray());
            File.WriteAllText(CachePath, new JsonObject { ["at"] = (LastRead ?? DateTime.Now).ToString("o"), ["items"] = items }.ToJsonString());
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[coworkstream] couldn't save the cache: {ex.Message}"); }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _http.Dispose();
        _stream.Dispose();
    }
}
