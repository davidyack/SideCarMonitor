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
            ["title"] = Title, ["body"] = Body, ["level"] = Level, ["alert"] = Alert,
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
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly HttpClient _stream = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly HashSet<string> _seen = [];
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

    /// <summary>Reads the waiting cards. Safe to call from any thread; overlapping calls run once.</summary>
    public async Task RefreshAsync()
    {
        if (!await _refreshGate.WaitAsync(0)) return;
        try
        {
            if (Token() is not { Length: > 0 } token) { SetProblem($"No token at {TokenPath}: start coworkstream once"); return; }
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(_base, "api/inbox?filter=pending"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var res = await _http.SendAsync(req, _stop.Token);
            if (res.StatusCode == HttpStatusCode.PreconditionFailed) { SetProblem($"Finish the first-run wizard at {_base}"); return; }
            if (res.StatusCode == HttpStatusCode.Unauthorized) { SetProblem("The token was refused (restart coworkstream?)"); return; }
            if (!res.IsSuccessStatusCode) { SetProblem($"CoWorkStream answered HTTP {(int)res.StatusCode}"); return; }
            var root = JsonNode.Parse(await res.Content.ReadAsStringAsync(_stop.Token)) as JsonObject;
            var cards = (root?["items"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(Parse).Where(c => c is not null).Select(c => c!)
                .Where(c => c.Status == "pending").OrderByDescending(c => c.Created).ToList();
            Apply(cards);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (HttpRequestException) { SetProblem($"CoWorkStream isn't running at {_base}"); }
        catch (TaskCanceledException) { SetProblem("CoWorkStream didn't answer in time"); }
        catch (Exception ex) { SetProblem($"Couldn't read CoWorkStream: {ex.GetType().Name}"); }
        finally { _refreshGate.Release(); }
    }

    private static Card? Parse(JsonObject o)
    {
        var id = o["id"]?.GetValue<string>() ?? "";
        if (id.Length == 0) return null;
        DateTime.TryParse(o["createdAt"]?.GetValue<string>(), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var created);
        return new Card(id, o["category"]?.GetValue<string>() ?? "", o["title"]?.GetValue<string>() ?? id,
            o["payload"] is JsonObject p ? (JsonObject)p.DeepClone() : new JsonObject(),
            o["attribution"] is JsonValue a && a.TryGetValue<string>(out var at) ? at : "",
            o["status"]?.GetValue<string>() ?? "pending", created == default ? DateTime.Now : created.ToLocalTime());
    }

    private void Apply(List<Card> cards)
    {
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
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9._:\\-]{1,256}$")) return "That card id isn't valid";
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
            using var res = await _http.SendAsync(req, _stop.Token);
            if (!res.IsSuccessStatusCode)
            {
                string? msg = null;
                try { msg = (JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject)?["message"]?.GetValue<string>(); }
                catch (Exception) { }
                return msg ?? $"CoWorkStream answered HTTP {(int)res.StatusCode}";
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return "CoWorkStream isn't reachable right now";
        }
        // Drop it from the list straight away; the re-read confirms.
        Cards = Cards.Where(c => c.Id != id).ToList();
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

    /// <summary>
    /// Publishes one card (record_prepared, record_decision, ...). Returns null when CoWorkStream took it, else a short
    /// reason (not running, wizard not finished, refused). Never retried here: a publish isn't idempotent.
    /// </summary>
    public async Task<string?> PublishAsync(string tool, JsonObject args)
    {
        if (!PublishTools.Contains(tool)) return $"{tool} isn't a publish tool";
        if (Token() is not { Length: > 0 } token) return "CoWorkStream isn't set up on the kiosk (no token)";
        try
        {
            var result = await McpWithSessionAsync(token, () => McpRpcAsync(token, "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = args }));
            if (result?["isError"] is JsonValue e && e.TryGetValue<bool>(out var isError) && isError)
            {
                var text = string.Join(" ", (result["content"] as JsonArray ?? []).Select(c => c?["text"]?.GetValue<string>()).Where(t => t is not null));
                return "CoWorkStream refused it: " + (text.Length > 200 ? text[..200] + "…" : text);
            }
            _ = RefreshAsync();
            return null;
        }
        catch (McpException ex) { return ex.Message; }
        catch (HttpRequestException) { return $"CoWorkStream isn't running at {_base}"; }
        catch (TaskCanceledException) { return "CoWorkStream didn't answer in time"; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return $"CoWorkStream sent an answer SideCar couldn't read ({ex.GetType().Name})"; }
    }

    private async Task<JsonNode?> McpWithSessionAsync(string token, Func<Task<JsonNode?>> work)
    {
        await EnsureMcpSessionAsync(token);
        try { return await work(); }
        catch (McpException ex) when (ex.Status is 404 || ex.Status is 400 && ex.Message.Contains("session", StringComparison.OrdinalIgnoreCase))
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

    private async Task<JsonNode?> McpRpcAsync(string token, string method, JsonObject? @params, bool notification = false)
    {
        var msg = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (@params is not null) msg["params"] = @params;
        if (!notification) msg["id"] = Interlocked.Increment(ref _mcpNextId);
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(_base, "mcp")) { Content = new StringContent(msg.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Accept.ParseAdd("text/event-stream");
        if (!string.IsNullOrEmpty(_mcpSession)) req.Headers.Add("Mcp-Session-Id", _mcpSession);
        if (method != "initialize") req.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        using var res = await _http.SendAsync(req, _stop.Token);
        if (res.Headers.TryGetValues("Mcp-Session-Id", out var sid)) _mcpSession = sid.FirstOrDefault();
        var text = await res.Content.ReadAsStringAsync(_stop.Token);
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
            var root = JsonNode.Parse(File.ReadAllText(CachePath)) as JsonObject;
            Cards = (root?["items"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(Parse).Where(c => c is not null).Select(c => c!).ToList();
            foreach (var c in Cards) _seen.Add(c.Id);
            _loadedOnce = Cards.Count > 0; // cards that arrived while SideCar was off still alert
            if (root?["at"]?.GetValue<string>() is { } at && DateTime.TryParse(at, out var t)) LastRead = t;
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
