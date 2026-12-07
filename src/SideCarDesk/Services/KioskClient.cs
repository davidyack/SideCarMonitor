using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace SideCarDesk.Services;

public enum Link { Unknown, Home, Tailscale, Offline }

/// <summary>
/// Talks to the kiosk gateway like the phone does: HTTPS with the kiosk's self-signed certificate pinned
/// by SHA-256 (so the IP in the URL doesn't need to match it), and the pairing key as a bearer token.
/// Tries each paired address in order (home first, then Tailscale) and sticks with the one that answers.
/// </summary>
public sealed class KioskClient : IDisposable
{
    private readonly Pairing _pairing;
    private readonly HttpClient _http;
    /// <summary>The same connection with a long timeout, for answers the agent has to write (/api/ask, share actions).</summary>
    private readonly HttpClient _slow;
    private readonly SocketsHttpHandler _handler;
    private readonly SemaphoreSlim _probe = new(1, 1);
    private string? _base;

    public Link Link { get; private set; } = Link.Unknown;
    public string? Address => _base;
    public event Action? LinkChanged;

    public KioskClient(Pairing pairing)
    {
        _pairing = pairing;
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(5),
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, cert, _, _) => IsKiosk(cert) },
        };
        _handler = handler;
        _http = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Key);
        _slow = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(150) };
        _slow.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pairing.Key);
    }

    private bool IsKiosk(X509Certificate? cert) =>
        cert is not null && Convert.ToHexString(SHA256.HashData(cert.GetRawCertData()))
            .Equals(_pairing.Cert, StringComparison.OrdinalIgnoreCase);

    private static bool IsTailnet(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var u) && IPAddress.TryParse(u.Host, out var ip)
        && ip.GetAddressBytes() is [100, var b, _, _] && b is >= 64 and < 128;

    private void SetLink(string? address)
    {
        _base = address;
        var link = address is null ? Link.Offline : IsTailnet(address) ? Link.Tailscale : Link.Home;
        if (link == Link) return;
        Link = link;
        LinkChanged?.Invoke();
    }

    /// <summary>
    /// Finds an address that answers /api/ping. All addresses are tried at once; an earlier one (home)
    /// wins if it answers within a second of a later one (Tailscale). Returns false when none answer.
    /// Callers waiting on a probe already under way share its result.
    /// </summary>
    public async Task<bool> ConnectAsync(CancellationToken ct = default)
    {
        var started = _probeCount;
        await _probe.WaitAsync(ct);
        try
        {
            if (_probeCount != started) return _base is not null; // someone else just probed
            var addresses = _pairing.Addresses;
            var probes = addresses.Select(a => PingAsync(a, ct)).ToList();
            var pending = probes.ToList();
            int? best = null;
            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending);
                pending.Remove(done);
                if (!await done) continue;
                best = Math.Min(best ?? int.MaxValue, probes.IndexOf(done));
                // Give the addresses ahead of it a moment to answer too.
                var ahead = probes.Take(best.Value).Where(pending.Contains).ToList();
                if (ahead.Count > 0) await Task.WhenAny(Task.WhenAll(ahead), Task.Delay(1000, ct));
                for (var i = 0; i < best; i++)
                    if (probes[i].IsCompletedSuccessfully && probes[i].Result) { best = i; break; }
                break;
            }
            SetLink(best is { } b ? addresses[b] : null);
            return best is not null;
        }
        finally
        {
            _probeCount++;
            _probe.Release();
        }
    }

    private int _probeCount;

    private async Task<bool> PingAsync(string address, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            using var r = await _http.GetAsync($"{address}/api/ping", cts.Token);
            if (r.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("The kiosk no longer accepts this pairing (it was reset).");
            return r.IsSuccessStatusCode;
        }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    /// <summary>
    /// Sends a request on the address that last answered. On a network failure it looks for another
    /// address once, then reports the kiosk offline. The caller disposes the response.
    /// </summary>
    private async Task<HttpResponseMessage> SendCoreAsync(Func<string, HttpRequestMessage> make, CancellationToken ct,
        HttpCompletionOption read = HttpCompletionOption.ResponseContentRead, bool slow = false)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (_base is null && !await ConnectAsync(ct)) throw new KioskOfflineException();
            try
            {
                using var req = make(_base!);
                return await (slow ? _slow : _http).SendAsync(req, read, ct);
            }
            catch (HttpRequestException) when (attempt == 0) { _base = null; }
            catch (TaskCanceledException) when (attempt == 0 && !ct.IsCancellationRequested) { _base = null; }
            catch (HttpRequestException) { SetLink(null); throw new KioskOfflineException(); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { SetLink(null); throw new KioskOfflineException(); }
        }
    }

    /// <summary>
    /// GET as JSON. Every good answer is saved (like the phone's read cache), and when the kiosk can't be
    /// reached the saved copy is returned instead; <see cref="Link"/> is then Offline, so pages can say so.
    /// </summary>
    public async Task<JsonNode?> GetJsonAsync(string path, CancellationToken ct = default)
    {
        string text;
        try
        {
            using var r = await SendCoreAsync(b => new HttpRequestMessage(HttpMethod.Get, b + path), ct);
            text = await r.Content.ReadAsStringAsync(ct);
            if (r.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("The kiosk no longer accepts this pairing (it was reset).");
            if (!r.IsSuccessStatusCode) throw new InvalidOperationException(ErrorFrom(text) ?? $"The kiosk returned HTTP {(int)r.StatusCode}");
        }
        catch (KioskOfflineException) when (ReadCache.Get(path) is { } saved) { return JsonNode.Parse(saved.Text); }
        ReadCache.Put(path, text);
        _ = FlushOutboxAsync();
        return JsonNode.Parse(text);
    }

    /// <summary>Raw bytes (audio, pictures). Not cached.</summary>
    public async Task<byte[]> GetBytesAsync(string path, CancellationToken ct = default)
    {
        using var r = await SendCoreAsync(b => new HttpRequestMessage(HttpMethod.Get, b + path), ct);
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException(r.StatusCode == HttpStatusCode.NotFound ? "Not ready on the kiosk yet." : $"The kiosk returned HTTP {(int)r.StatusCode}");
        return await r.Content.ReadAsByteArrayAsync(ct);
    }

    /// <summary>
    /// A GET whose body is read as it arrives (live camera video): the caller reads <c>Content</c> as a stream and
    /// disposes the response. Throws <see cref="KioskOfflineException"/> when the kiosk can't be reached.
    /// </summary>
    public Task<HttpResponseMessage> OpenStreamAsync(string path, CancellationToken ct) =>
        SendCoreAsync(b => new HttpRequestMessage(HttpMethod.Get, b + path), ct, HttpCompletionOption.ResponseHeadersRead);

    /// <summary>POST with a body, returning the answer's bytes (speech: /api/listen, /api/speak).</summary>
    public async Task<byte[]> PostForBytesAsync(string path, Func<HttpContent> content, CancellationToken ct = default)
    {
        using var r = await SendCoreAsync(b => new HttpRequestMessage(HttpMethod.Post, b + path) { Content = content() }, ct);
        var bytes = await r.Content.ReadAsByteArrayAsync(ct);
        if (!r.IsSuccessStatusCode) throw new InvalidOperationException(ErrorFrom(System.Text.Encoding.UTF8.GetString(bytes)) ?? $"The kiosk returned HTTP {(int)r.StatusCode}");
        return bytes;
    }

    /// <summary>
    /// A request whose answer must be live (no read cache, no outbox), for note sync. Returns the status and
    /// JSON body; throws <see cref="KioskOfflineException"/> when the kiosk can't be reached.
    /// </summary>
    public async Task<(int Status, JsonNode? Body)> SendLiveAsync(HttpMethod method, string path, Func<HttpContent>? content = null, CancellationToken ct = default,
        bool slow = false)
    {
        using var r = await SendCoreAsync(b => new HttpRequestMessage(method, b + path) { Content = content?.Invoke() }, ct, slow: slow);
        if (r.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("The kiosk no longer accepts this pairing (it was reset).");
        var text = await r.Content.ReadAsStringAsync(ct);
        JsonNode? node = null;
        try { node = text.Length > 0 ? JsonNode.Parse(text) : null; } catch (JsonException) { }
        return ((int)r.StatusCode, node);
    }

    /// <summary>
    /// Uploads one picture (a JPEG from <see cref="ImageAttachments"/>) to POST /api/attachments and returns its id
    /// ("att_..."). Throws <see cref="KioskOfflineException"/> when the kiosk can't be reached, and
    /// InvalidOperationException with a readable reason when it refuses (an older kiosk without the endpoint: 404).
    /// </summary>
    public async Task<string> UploadAttachmentAsync(string file, CancellationToken ct = default)
    {
        var bytes = await File.ReadAllBytesAsync(file, ct);
        var (status, body) = await SendLiveAsync(HttpMethod.Post, $"/api/attachments?name={Uri.EscapeDataString(Path.GetFileName(file))}", () =>
        {
            var c = new ByteArrayContent(bytes);
            c.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            return c;
        }, ct, slow: true);
        if (status == 404) throw new InvalidOperationException("The kiosk can't take pictures yet: it needs the update that adds picture uploads.");
        if (status == 413) throw new InvalidOperationException("That picture is too big for the kiosk (15 MB at most).");
        if (status is < 200 or > 299) throw new InvalidOperationException(ErrorIn(body) ?? $"The kiosk refused the picture (HTTP {status})");
        return body?["id"] is JsonValue v && v.TryGetValue<string>(out var id) && id.Length > 0 ? id
            : throw new InvalidOperationException("The kiosk didn't return an id for the picture.");
    }

    // ---- Writes: sent once (Idempotency-Key), queued in the outbox when the kiosk is out of reach ----

    public Outbox Outbox { get; } = new();

    /// <summary>
    /// POSTs JSON. Like the phone's outbox: the write is saved first and sent with an Idempotency-Key, so a
    /// retry runs once on the kiosk. If the kiosk can't be reached and <paramref name="queue"/> is set it stays
    /// in the outbox (Queued) and is sent when the kiosk is back; a 4xx refusal isn't retried.
    /// </summary>
    /// <remarks>
    /// <paramref name="files"/> are pictures to upload first (their ids join the body's "attachments"); when the kiosk
    /// is out of reach they wait on disk with the queued write. <paramref name="slow"/> allows a long answer.
    /// </remarks>
    public async Task<PostResult> PostAsync(string path, JsonNode? body, string label, bool queue = true, CancellationToken ct = default,
        IReadOnlyList<string>? files = null, bool slow = false)
    {
        var item = new OutboxItem(Guid.NewGuid().ToString("N"), path, body?.ToJsonString() ?? "{}", DateTime.Now, label,
            files is { Count: > 0 } ? [.. files] : null, slow);
        if (queue) Outbox.Add(item);
        var result = await SendItemAsync(item, ct);
        if (queue && !result.Queued) Outbox.Remove(item.Key);
        return queue || !result.Queued ? result : result with { Error = "Can't reach the kiosk", Queued = false };
    }

    private async Task<PostResult> SendItemAsync(OutboxItem item, CancellationToken ct)
    {
        string[]? uploaded = null;
        try
        {
            if (item.Files is { Length: > 0 } files)
            {
                // Upload the pictures, then keep their ids in the waiting item so a later retry doesn't upload again.
                var ids = new List<string>();
                try
                {
                    foreach (var f in files.Where(File.Exists)) ids.Add(await UploadAttachmentAsync(f, ct));
                }
                catch (InvalidOperationException ex) { return new PostResult(false, null, ex.Message, false); }
                var json = JsonNode.Parse(item.Body) as JsonObject ?? [];
                var list = json["attachments"] as JsonArray ?? [];
                foreach (var id in ids) list.Add(id);
                json["attachments"] = list;
                item = item with { Body = json.ToJsonString(), Files = null };
                Outbox.Replace(item);
                uploaded = files;
            }
            using var r = await SendCoreAsync(b =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, b + item.Path) { Content = new StringContent(item.Body, Encoding.UTF8, "application/json") };
                req.Headers.Add("Idempotency-Key", item.Key);
                return req;
            }, ct, slow: item.Slow);
            var text = await r.Content.ReadAsStringAsync(ct);
            JsonNode? node = null;
            try { node = text.Length > 0 ? JsonNode.Parse(text) : null; } catch (JsonException) { }
            if (r.IsSuccessStatusCode)
            {
                if (ErrorIn(node) is null) ImageAttachments.Delete(uploaded);
                return new PostResult(true, node, ErrorIn(node), false);
            }
            // A 404 with no reason means the kiosk doesn't have this endpoint yet (it hasn't been updated).
            var fallback = r.StatusCode == HttpStatusCode.NotFound ? "The kiosk doesn't support this yet (it needs an update)."
                : $"The kiosk refused it (HTTP {(int)r.StatusCode})";
            return new PostResult(false, node, ErrorFrom(text) ?? fallback, false);
        }
        catch (KioskOfflineException) { return new PostResult(false, null, null, true); }
    }

    /// <summary>Some endpoints answer 200 with {"error": "..."}; treat a non-empty one as a refusal.</summary>
    private static string? ErrorIn(JsonNode? n) => n is JsonObject o && o["error"] is JsonValue v && v.TryGetValue<string>(out var e) && e.Length > 0 ? e : null;

    private int _flushing;

    /// <summary>Sends what's waiting in the outbox, oldest first; stops at the first one that can't get through.</summary>
    public async Task FlushOutboxAsync()
    {
        if (Interlocked.Exchange(ref _flushing, 1) == 1) return;
        try
        {
            foreach (var item in Outbox.Items)
            {
                var r = await SendItemAsync(item, CancellationToken.None);
                if (r.Queued) return;
                Outbox.Remove(item.Key);
                if (!r.Ok || r.Error is not null) ImageAttachments.Delete(item.Files); // refused: its pictures go too
                Sent?.Invoke(item, r);
            }
        }
        finally { Interlocked.Exchange(ref _flushing, 0); }
    }

    /// <summary>A queued write went through (or was refused) later.</summary>
    public event Action<OutboxItem, PostResult>? Sent;

    private static string? ErrorFrom(string text)
    {
        try { return JsonNode.Parse(text)?["error"]?.GetValue<string>(); } catch (Exception) { return null; }
    }

    /// <summary>
    /// One POST whose answer an agent turn writes and may take minutes (idea Ask with research): sent once, never
    /// retried (a retry would ask the agent twice), and waits up to <paramref name="timeout"/>. Returns the status and
    /// JSON body; throws <see cref="KioskOfflineException"/> when the kiosk can't be reached and TimeoutException when
    /// it took too long.
    /// </summary>
    public async Task<(int Status, JsonNode? Body)> PostOnceAsync(string path, JsonNode body, TimeSpan timeout, CancellationToken ct = default)
    {
        if (_base is null && !await ConnectAsync(ct)) throw new KioskOfflineException();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var req = new HttpRequestMessage(HttpMethod.Post, _base + path)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _pairing.Key);
        HttpResponseMessage r;
        try { r = await LongClient.SendAsync(req, cts.Token); }
        catch (HttpRequestException) { SetLink(null); throw new KioskOfflineException(); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException("The kiosk didn't answer in time."); }
        using (r)
        {
            if (r.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("The kiosk no longer accepts this pairing (it was reset).");
            var text = await r.Content.ReadAsStringAsync(ct);
            JsonNode? node = null;
            try { node = text.Length > 0 ? JsonNode.Parse(text) : null; } catch (JsonException) { }
            PostedOnce?.Invoke(path, (int)r.StatusCode, node);
            return ((int)r.StatusCode, node);
        }
    }

    /// <summary>A <see cref="PostOnceAsync"/> got an answer (path, status, body): Alerts uses it to skip Workstream cards this desk caused.</summary>
    public static event Action<string, int, JsonNode?>? PostedOnce;

    /// <summary>The same connection with no client timeout (callers set their own), for <see cref="PostOnceAsync"/>.</summary>
    private HttpClient LongClient => _longClient ??= new HttpClient(_handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    private HttpClient? _longClient;

    /// <summary>Opens the chat WebSocket (/api/chat) on the address that last answered.</summary>
    public async Task<ChatConnection> OpenChatAsync(CancellationToken ct = default)
    {
        if (_base is null && !await ConnectAsync(ct)) throw new KioskOfflineException();
        var ws = new ClientWebSocket();
        ws.Options.RemoteCertificateValidationCallback = (_, cert, _, _) => IsKiosk(cert);
        ws.Options.SetRequestHeader("Authorization", $"Bearer {_pairing.Key}");
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        await ws.ConnectAsync(new Uri(_base!.Replace("https://", "wss://") + "/api/chat"), ct);
        return new ChatConnection(ws);
    }

    public void Dispose()
    {
        _http.Dispose();
        _slow.Dispose();
        _longClient?.Dispose();
        _handler.Dispose();
    }
}

public sealed class KioskOfflineException() : Exception("Can't reach the kiosk");

/// <summary>A write's outcome: Ok, refused (Error), or Queued in the outbox until the kiosk is reachable.</summary>
public sealed record PostResult(bool Ok, JsonNode? Body, string? Error, bool Queued)
{
    /// <summary>Done, or safely waiting in the outbox.</summary>
    public bool Accepted => (Ok && Error is null) || Queued;
}

/// <summary>One event from the chat socket: accepted | delta | message | tool | idle | error.</summary>
public sealed record ChatEvent(string Type, string? Id, string? Text, string? Name, string? Message);

/// <summary>
/// The chat socket. Send {"type":"chat","text"}; the kiosk answers "accepted" with the turn id, then streams
/// "delta"/"message"/"tool" for it, and the turn is only finished at "idle".
/// </summary>
public sealed class ChatConnection : IAsyncDisposable
{
    private readonly ClientWebSocket _ws;
    private readonly CancellationTokenSource _cts = new();
    private readonly Channel<ChatEvent> _events = Channel.CreateUnbounded<ChatEvent>();
    private readonly SemaphoreSlim _send = new(1, 1);

    public ChannelReader<ChatEvent> Events => _events.Reader;
    public bool IsOpen => _ws.State == WebSocketState.Open;

    internal ChatConnection(ClientWebSocket ws)
    {
        _ws = ws;
        _ = Task.Run(ReceiveLoopAsync);
    }

    /// <summary>
    /// A chat message; <paramref name="attachments"/> are ids from /api/attachments (the text may be empty then).
    /// <paramref name="conversation"/> is the saved chat it belongs to ("chat_" + 12 hex) and <paramref name="local"/>
    /// asks for the kiosk's own model instead of the cloud.
    /// </summary>
    public Task SendChatAsync(string text, IReadOnlyList<string>? attachments = null, string? conversation = null, bool local = false)
    {
        var msg = new JsonObject { ["type"] = "chat", ["text"] = text };
        if (attachments is { Count: > 0 }) msg["attachments"] = new JsonArray([.. attachments.Select(a => (JsonNode)a)]);
        if (conversation is not null)
        {
            msg["conversation"] = conversation;
            msg["model"] = local ? "local" : "cloud";
        }
        return SendAsync(msg);
    }

    /// <summary>New chat or switching chats: the kiosk ends that conversation (its memory pass); it stays saved.</summary>
    public Task EndConversationAsync(string? conversation = null)
    {
        var msg = new JsonObject { ["type"] = "end_conversation" };
        if (conversation is not null) msg["conversation"] = conversation;
        return SendAsync(msg);
    }

    private async Task SendAsync(JsonObject msg)
    {
        await _send.WaitAsync();
        try { await _ws.SendAsync(Encoding.UTF8.GetBytes(msg.ToJsonString()), WebSocketMessageType.Text, true, _cts.Token); }
        finally { _send.Release(); }
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (_ws.State == WebSocketState.Open)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult r;
                do
                {
                    r = await _ws.ReceiveAsync(buffer, _cts.Token);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    ms.Write(buffer, 0, r.Count);
                } while (!r.EndOfMessage);

                var n = JsonNode.Parse(ms.ToArray());
                string? S(string k) => n?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
                _events.Writer.TryWrite(new ChatEvent(S("type") ?? "", S("id"), S("text"), S("name"), S("message")));
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or JsonException)
        {
            if (!_cts.IsCancellationRequested)
                _events.Writer.TryWrite(new ChatEvent("error", null, null, null, $"Lost connection to the kiosk: {ex.Message}"));
        }
        finally { _events.Writer.TryComplete(); }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { if (_ws.State == WebSocketState.Open) await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); }
        catch (Exception) { }
        _ws.Dispose();
    }
}
