using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;

namespace SideCarMonitor.Services;

/// <summary>
/// HTTPS API for the SideCar phone and watch apps, served by the kiosk on the home network.
/// - TLS uses a self-signed certificate kept in the user's certificate store; the phone pins its SHA-256 fingerprint.
/// - Every request must carry the pairing key (Authorization: Bearer ...), handed to the phone once via a QR code.
/// - The agent stays sandboxed: the phone talks to the kiosk, and the kiosk talks to the agent.
/// - Azure credentials stay on the kiosk: speech-to-text and text-to-speech happen here.
/// </summary>
public sealed partial class Gateway : IAsyncDisposable
{
    private const string CertSubject = "CN=SideCar Kiosk Gateway";

    public sealed record Dependencies(
        AgentHost? Agent,
        VoiceService? Voice,
        DispatcherQueue Ui,
        Func<object> Status,                        // runs on the UI thread
        Func<int, CancellationToken, Task<byte[]?>> Snapshot,
        SideCarTasks.TaskService? Tasks = null,
        Func<string, Task>? TakePass = null);

    private readonly int _port;
    private readonly Dependencies _deps;
    private WebApplication? _app;

    public string Key { get; private set; } = "";
    public string CertSha256 { get; private set; } = "";
    public string Url { get; private set; } = "";

    public static string KeyPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SideCarMonitor", "gateway-key.txt");

    public Gateway(int port, Dependencies deps)
    {
        _port = port;
        _deps = deps;
    }

    /// <summary>Tailscale address of this PC (100.64.0.0/10), if Tailscale is connected.</summary>
    public string? TailnetUrl { get; private set; }

    /// <summary>
    /// The pairing payload shown as a QR code: where to connect (home Wi-Fi first, then Tailscale for when
    /// you're away), the key, and the certificate to trust.
    /// </summary>
    public string PairingPayload => JsonSerializer.Serialize(new
    {
        v = 2,
        url = Url,
        urls = new[] { Url, TailnetUrl }.OfType<string>().ToArray(),
        key = Key,
        cert = CertSha256,
    });

    public async Task StartAsync()
    {
        Key = LoadOrCreateKey();
        var cert = LoadOrCreateCertificate();
        CertSha256 = Convert.ToHexString(SHA256.HashData(cert.RawData));
        Url = $"https://{LocalIPv4() ?? "localhost"}:{_port}";
        TailnetUrl = TailscaleIPv4() is { } ts ? $"https://{ts}:{_port}" : null;

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Any, _port, o => o.UseHttps(cert)));
        _app = builder.Build();
        _app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
        _app.Use(RequireKey);
        _app.Use(IdempotencyCache.Middleware); // phone outbox retries run once
        Map(_app);
        await _app.StartAsync();
    }

    /// <summary>Makes a new pairing key; phones paired with the old one stop working.</summary>
    public void ResetPairing()
    {
        File.Delete(KeyPath);
        Key = LoadOrCreateKey();
    }

    // ---- X, calendar and briefs for the phone ----
    public XFeed? X { get; set; }
    public CalendarService? Calendar { get; set; }
    public CalendarTools? CalendarTools { get; set; }
    public BriefService? Briefs { get; set; }
    /// <summary>Speaks text to WAV in the assistant's voice (for brief playback on the phone).</summary>
    public Func<string, Task<byte[]>>? Synthesize { get; set; }

    /// <summary>A written briefing for the View page: paragraphs as text runs and post references ({ t } / { p }),
    /// and each referenced post's full details.</summary>
    private static object BriefingTextJson(string script, List<string> ids, DateTime? at, bool cleared, bool hasNews, Func<string, object?> post)
    {
        var paragraphs = BriefingText.Paragraphs(script, ids);
        var posts = paragraphs.SelectMany(p => p).Where(x => x.PostId is not null).Select(x => x.PostId!).Distinct()
            .Select(id => (id, json: post(id))).Where(x => x.json is not null).ToDictionary(x => x.id, x => x.json);
        return new
        {
            at, cleared, hasNews, available = script.Length > 0,
            paragraphs = paragraphs.Select(p => p.Select(x => x.PostId is null ? (object)new { t = x.Text } : new { p = x.PostId })),
            posts,
        };
    }

    private static object XPostJson(XItem p) => new
    {
        id = p.Id, author = p.Author, username = p.Username, authorId = p.AuthorId, text = p.Text, created = p.Created,
        likes = p.Likes, reposts = p.Reposts, replies = p.Replies, repost = p.IsRepost, link = p.Link, signal = p.IsSignal,
        yours = p.YourLabel, saved = p.Saved, analysis = p.RepliesInsight,
    };

    private void MapX(WebApplication app)
    {
        app.MapGet("/api/x", () =>
        {
            if (X is not { } x) return Results.Json(new { available = false });
            var s = x.State;
            return Results.Json(new
            {
                available = true, busy = x.Busy, lastUpdate = s.LastUpdate, health = x.HealthLine(), lastResult = s.LastResult, postsRead = s.PostsRead,
                signal = x.Signal.Take(60).Select(XPostJson), noise = x.Noise.Take(60).Select(XPostJson), saved = x.SavedPosts.Take(60).Select(XPostJson),
                listCandidates = x.ListCandidates.Take(25).Select(a => new { a.Name, a.Username, a.Seen, signal = a.Signal + a.YourSignal }),
                noisy = x.NoisyAccounts.Take(15).Select(a => new { a.Id, a.Name, a.Username, a.Seen, noise = a.Seen - a.Signal }),
                podcast = new { status = s.PodcastStatus, at = s.PodcastAt, seconds = Math.Round(s.PodcastSeconds), posts = s.PodcastPostIds.Count, cleared = s.PodcastCleared, candidates = x.PodcastCandidates, hasNews = x.PodcastHasNews,
                    text = x.HasBriefingText, audio = x.BriefingAudioReady,
                    segments = s.PodcastSegments.Select(g => new { start = g.Start, posts = g.PostIds }) },
            });
        });
        app.MapPost("/api/x/update", () => { if (X is { } x && !x.Busy) _ = Task.Run(x.UpdateAsync); return Results.Ok(new { ok = true }); });
        app.MapPost("/api/x/label", (JsonObject b) => { X?.Label(b["id"]?.GetValue<string>() ?? "", b["signal"]?.GetValue<bool>() == true); return Results.Ok(new { ok = true }); });
        app.MapPost("/api/x/save", async (JsonObject b) => X is { } x ? Results.Json(new { error = await x.SaveAsync(b["id"]?.GetValue<string>() ?? "") }) : Results.NotFound());
        app.MapPost("/api/x/unfollow", async (JsonObject b) => X is { } x ? Results.Json(new { error = await x.UnfollowAsync(b["authorId"]?.GetValue<string>() ?? "") }) : Results.NotFound());
        app.MapPost("/api/x/analyze", async (JsonObject b) => X is { } x ? Results.Json(new { analysis = await x.AnalyzeRepliesAsync(b["id"]?.GetValue<string>() ?? "") }) : Results.NotFound());
        app.MapPost("/api/x/podcast", () => { if (X is { } x) _ = Task.Run(x.PreparePodcastAsync); return Results.Ok(new { ok = true }); });
        app.MapGet("/api/x/podcast/audio", () => X is { } x && File.Exists(x.PodcastPath)
            ? Results.File(File.ReadAllBytes(x.PodcastPath), "audio/wav", enableRangeProcessing: true) : Results.NotFound());
        app.MapPost("/api/x/podcast/clear", () => X is { } x ? Results.Ok(new { cleared = x.ClearPodcastPosts() }) : Results.NotFound());
        // View (read instead of listen): write the text only if needed, then read it with each paragraph's posts in place.
        app.MapPost("/api/x/podcast/text", () => { if (X is { } x) _ = Task.Run(x.PrepareBriefingTextAsync); return Results.Ok(new { ok = true }); });
        app.MapGet("/api/x/podcast/text", () => X is not { } x ? Results.NotFound() : Results.Json(BriefingTextJson(
            x.State.PodcastScript, x.State.PodcastPostIds, x.State.PodcastAt, x.State.PodcastCleared, x.PodcastHasNews,
            id => x.State.Posts.GetValueOrDefault(id) is { } p ? XPostJson(p) : null)));
        app.MapPost("/api/x/podcast/tag-post", async (JsonObject b) => X is { } x
            ? Results.Ok(new { reply = await x.TagPostAsync(b["id"]?.GetValue<string>() ?? "", b["text"]?.GetValue<string>() ?? "") }) : Results.NotFound());
        // Tag (was Interrupt; the old path stays for phones not yet updated).
        foreach (var path in new[] { "/api/x/podcast/tag", "/api/x/podcast/interrupt" })
            app.MapPost(path, async (JsonObject b) => X is { } x
                ? Results.Ok(new { reply = await x.TagAsync(b["text"]?.GetValue<string>() ?? "", b["position"]?.GetValue<double>() ?? 0) }) : Results.NotFound());
    }

    private void MapCalendar(WebApplication app)
    {
        // One day from both calendars (any date).
        app.MapGet("/api/calendar/day", async (string? date) =>
        {
            if (Calendar is not { } cal) return Results.Json(new { available = false });
            var day = DateOnly.TryParse(date, out var d) ? d.ToDateTime(TimeOnly.MinValue) : DateTime.Today;
            var events = await cal.DayAsync(day);
            return Results.Json(new
            {
                available = true, date = day.ToString("yyyy-MM-dd"), calendars = cal.Calendars, problems = cal.Problems,
                events = events.Select(e => new { e.Calendar, e.Subject, start = e.Start, end = e.End, e.AllDay, e.ShowAs, e.Location, e.JoinUrl, e.Organizer, e.WebLink }),
            });
        });
        // Your own add / block time from the phone (not limited; logged).
        app.MapPost("/api/calendar/add", async (JsonObject b) =>
        {
            if (CalendarTools is not { } tools) return Results.NotFound();
            if (!DateTime.TryParse(b["start"]?.GetValue<string>(), out var start)) return Results.BadRequest(new { error = "start" });
            var minutes = b["minutes"]?.GetValue<int>() ?? 30;
            var error = await tools.UserAddAsync(b["calendar"]?.GetValue<string>() ?? "", b["subject"]?.GetValue<string>() ?? "Busy", start, start.AddMinutes(minutes));
            return error is null ? Results.Ok(new { ok = true }) : Results.Json(new { error }, statusCode: 400);
        });
    }

    public MeetingPrep? MeetingPrep { get; set; }
    public IdeaRadar? Ideas { get; set; }
    public SideCarMonitor.Mail.MailTriage? Mail { get; set; }

    public NoteStore? Notes { get; set; }
    /// <summary>Camera pictures (cached, thumbnails, battery-aware) and live video.</summary>
    public CameraFeed? Cameras { get; set; }

    private static object NoteJson(NoteStore.NoteInfo n) => new
    {
        id = n.Id, path = n.Path, folder = n.Folder, title = n.Title, version = n.Version,
        modified = n.Modified, created = n.Created, @private = n.Private, size = n.Size,
    };

    /// <summary>
    /// Notes: the kiosk keeps the master copy (NoteStore) and the desk and phone apps sync with it. Notes are named
    /// by id, folders by path ("" is the top). Every write is a POST so the outbox's Idempotency-Key covers it.
    /// A refused request (bad path, unknown folder) is a 400 with { error }.
    /// </summary>
    private void MapNotes(WebApplication app)
    {
        static IResult Try(Func<IResult> f)
        {
            try { return f(); }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
            { return Results.Json(new { error = ex.Message }, statusCode: 400); }
        }
        static string S(JsonObject? b, string key) => b?[key]?.GetValue<string>() ?? "";
        static string? Opt(JsonObject? b, string key) => b?[key]?.GetValue<string>();

        app.MapGet("/api/notes", () =>
        {
            if (Notes is not { } s) return Results.Json(new { available = false });
            return Try(() =>
            {
                var (folders, notes) = s.List();
                return Results.Json(new
                {
                    available = true,
                    folders = folders.Select(f => new { path = f.Path, @private = f.Private, own = f.Private && s.OwnPrivateFlag(f.Path) }),
                    notes = notes.Select(NoteJson),
                });
            });
        });
        // Long poll: answers { stamp } as soon as anything in the notes changes (or after 25 s), so the desk and phone
        // sync right away instead of polling. Pass the last stamp seen; 0 answers at once.
        app.MapGet("/api/notes/wait", async (long? since, CancellationToken ct) => Notes is not { } s
            ? Results.NotFound()
            : Results.Json(new { stamp = await s.WaitForChangeAsync(since ?? 0, TimeSpan.FromSeconds(25), ct) }));
        app.MapGet("/api/notes/file", (string path) =>
            Notes?.FilePath(path) is { } f
                ? Results.File(File.ReadAllBytes(f), Path.GetExtension(f).ToLowerInvariant() switch
                {
                    ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", ".svg" => "image/svg+xml", _ => "image/png",
                })
                : Results.NotFound());
        app.MapGet("/api/notes/{id}", (string id) =>
            Notes?.Read(id) is { } n
                ? Results.Json(new { note = NoteJson(n.Info), header = n.Header.ToDictionary(h => h.Key, h => h.Value), body = n.Body })
                : Results.NotFound());

        app.MapPost("/api/notes", (JsonObject b) => Notes is not { } s ? Results.NotFound() : Try(() =>
            Results.Json(new { note = NoteJson(s.Create(S(b, "folder"), Opt(b, "title") ?? "Untitled", S(b, "body"), Opt(b, "id"), Opt(b, "created"))) })));
        app.MapPost("/api/notes/{id}/save", (string id, JsonObject b) => Notes is not { } s ? Results.NotFound() : Try(() =>
            s.Save(id, S(b, "body"), Opt(b, "baseVersion"), Opt(b, "device")) is { } r
                ? Results.Json(new { note = NoteJson(r.Note), merged = r.Merged, conflicts = r.Conflicts, conflict = r.Conflict, conflictCopy = r.ConflictCopy is { } c ? NoteJson(c) : null })
                : Results.NotFound()));
        app.MapPost("/api/notes/{id}/rename", (string id, JsonObject b) => Notes is not { } s ? Results.NotFound() : Try(() =>
            s.Rename(id, S(b, "title")) is { } n ? Results.Json(new { note = NoteJson(n) }) : Results.NotFound()));
        app.MapPost("/api/notes/{id}/move", (string id, JsonObject b) => Notes is not { } s ? Results.NotFound() : Try(() =>
            s.Move(id, S(b, "folder")) is { } n ? Results.Json(new { note = NoteJson(n) }) : Results.NotFound()));
        // Deleting a note that's already gone counts as done (a resend, or deleted on another device).
        app.MapPost("/api/notes/{id}/delete", (string id) => Notes is not { } s ? Results.NotFound() : Try(() =>
            Results.Json(new { ok = true, existed = s.Delete(id) })));
        // Image bytes in the body; ?name= keeps the file name a client already put in the note's Markdown.
        app.MapPost("/api/notes/{id}/image", async (string id, string? name, HttpRequest req) =>
        {
            if (Notes is not { } s) return Results.NotFound();
            using var ms = new MemoryStream();
            await req.Body.CopyToAsync(ms);
            if (ms.Length is 0 or > 20_000_000) return Results.Json(new { error = "The image is empty or over 20 MB." }, statusCode: 400);
            return Try(() => s.SaveImage(id, name, req.ContentType, ms.ToArray()) is { } link
                ? Results.Json(new { link }) : Results.NotFound());
        });

        // { parent, name } makes a new folder (a unique name); { path, ensure: true } makes sure that folder exists.
        app.MapPost("/api/notes/folder/new", (JsonObject b) => Notes is not { } s ? Results.NotFound() : Try(() =>
            Results.Json(new
            {
                path = b["ensure"]?.GetValue<bool>() == true ? s.EnsureFolder(S(b, "path")) : s.NewFolder(S(b, "parent"), Opt(b, "name") ?? "New folder"),
            })));
        app.MapPost("/api/notes/folder/rename", (JsonObject b) => Notes is not { } s ? Results.NotFound() : Try(() =>
            Results.Json(new { path = s.RenameFolder(S(b, "path"), S(b, "name")) })));
        app.MapPost("/api/notes/folder/move", (JsonObject b) => Notes is not { } s ? Results.NotFound() : Try(() =>
            Results.Json(new { path = s.MoveFolder(S(b, "path"), S(b, "into")) })));
        app.MapPost("/api/notes/folder/delete", (JsonObject b) => Notes is not { } s ? Results.NotFound() : Try(() =>
            Results.Json(new { ok = true, deleted = s.DeleteFolder(S(b, "path"), b["onlyIfEmpty"]?.GetValue<bool>() == true) })));
        app.MapPost("/api/notes/folder/private", (JsonObject b) => Notes is not { } s ? Results.NotFound() : Try(() =>
        { s.SetPrivate(S(b, "path"), b["private"]?.GetValue<bool>() ?? true); return Results.Ok(new { ok = true }); }));
    }

    /// <summary>Pictures in chat, and the Share sheet (see ShareService); set by the window.</summary>
    public ShareService? Share { get; set; }

    /// <summary>
    /// Attachments (pictures for chat and Share; raw bytes in, an id out; kept 7 days) and Share: analyze what a shared
    /// thing is, then act on it (to-do, reminder, calendar, idea radar, PMCollab, note). Refusals are 4xx { error }.
    /// </summary>
    private void MapShare(WebApplication app)
    {
        app.MapPost("/api/attachments", async (HttpRequest req, string? name, CancellationToken ct) =>
        {
            if (Attachments.AcceptedMime(req.ContentType) is not { } mime)
                return Results.Json(new { error = "Send a JPEG, PNG or WebP image (Content-Type image/jpeg, image/png or image/webp)." }, statusCode: 400);
            if (req.ContentLength > Attachments.MaxBytes) return Results.Json(new { error = "The image is over 15 MB." }, statusCode: 400);
            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            int n;
            while ((n = await req.Body.ReadAsync(buffer, ct)) > 0)
            {
                ms.Write(buffer, 0, n);
                if (ms.Length > Attachments.MaxBytes) return Results.Json(new { error = "The image is over 15 MB." }, statusCode: 400);
            }
            if (ms.Length == 0) return Results.Json(new { error = "The image is empty." }, statusCode: 400);
            return Results.Json(new { id = Attachments.Save(ms.ToArray(), mime), kind = "image" });
        });
        app.MapGet("/api/attachments/{id}", (string id) =>
            Attachments.Load(id) is { } a ? Results.File(a.Data, a.Mime) : Results.NotFound());

        app.MapPost("/api/share/analyze", async (JsonObject b, CancellationToken ct) =>
        {
            if (Share is not { } share) return Results.Json(new { error = "Sharing isn't available on the kiosk." }, statusCode: 503);
            string? S(string k) => b[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s.Trim() : null;
            var ids = ShareService.Ids(b["attachments"]);
            if (ids.FirstOrDefault(a => !Attachments.IsValidId(a)) is not null) return Results.Json(new { error = "Not an attachment id." }, statusCode: 400);
            if (S("text") is null && S("url") is null && ids.Count == 0) return Results.Json(new { error = "Nothing to look at: send text, url or attachments." }, statusCode: 400);
            var r = await share.AnalyzeAsync(S("text"), S("url"), ids, ct);
            return Results.Json(new { kind = r.Kind, title = r.Title, summary = r.Summary, suggested = r.Suggested, url = r.Url });
        });
        app.MapPost("/api/share/action", async (JsonObject b, CancellationToken ct) =>
        {
            if (Share is not { } share) return Results.Json(new { error = "Sharing isn't available on the kiosk." }, statusCode: 503);
            try { return Results.Json(new { ok = true, message = await share.ActionAsync(ShareService.ItemFrom(b), ct) }); }
            catch (ShareService.ShareException ex) { return Results.Json(new { error = ex.Message }, statusCode: ex.Status); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return Results.Json(new { error = ex.Message }, statusCode: 500); }
        });
    }

    /// <summary>
    /// Saved chats (kiosk, phone and desk share them): list, read one, delete one for good (its file and the agent's
    /// session), and what Local is. Sending happens on the chat socket with "conversation" and "model".
    /// </summary>
    private void MapChats(WebApplication app)
    {
        app.MapGet("/api/chats", () =>
        {
            if (_deps.Agent is not { } agent) return Results.Json(new { chats = Array.Empty<object>(), local = new { available = false, name = "off" } });
            var local = agent.Local;
            return Results.Json(new
            {
                chats = agent.Chats.List().Select(c => new { id = c.Id, title = c.Title, created = c.Created, updated = c.Updated, count = c.Count, local = c.Local, preview = c.Preview, source = c.Source }),
                local = new { available = local?.Available ?? false, name = local?.Describe() ?? "off", running = local?.Running ?? false },
            });
        });
        app.MapGet("/api/chats/{id}", (string id) =>
        {
            if (_deps.Agent is not { } agent || !ChatStore.IsValidId(id)) return Results.NotFound();
            return agent.Chats.Get(id) is { } c
                ? Results.Json(new
                {
                    id = c.Id, title = c.Title, created = c.Created, updated = c.Updated, local = c.Local, source = c.Source,
                    lines = c.Lines.Select(l => new { role = l.Role, text = l.Text, at = l.At, model = l.Model, attachments = l.Attachments }),
                })
                : Results.NotFound();
        });
        app.MapPost("/api/chats/{id}/delete", async (string id) =>
        {
            if (_deps.Agent is not { } agent) return Results.Json(new { error = "The assistant isn't running." }, statusCode: 503);
            if (!ChatStore.IsValidId(id)) return Results.Json(new { error = "Not a chat id." }, statusCode: 400);
            await agent.DeleteConversationAsync(id);
            return Results.Json(new { ok = true }); // already gone is fine
        });
    }

    /// <summary>Mail digests (one per hourly triage run): list, audio, archive a whole digest, Back to Inbox, run now.</summary>
    private void MapMail(WebApplication app)
    {
        app.MapGet("/api/mail", () =>
        {
            if (Mail is not { } m) return Results.Json(new { available = false });
            return Results.Json(new
            {
                available = true, trial = m.Data.Trial, busy = m.Busy, lastRun = m.Data.LastRun, lastResult = m.Data.LastResult, catchUp = m.CatchUpStatus, progress = m.Progress, catchingUp = m.CatchingUp, smallDigests = m.SmallUnheardDigests().Count,
                folders = SideCarMonitor.Mail.MailTriage.Folders,
                digests = m.OpenDigests().Select(g => new
                {
                    g.Id, at = g.At, g.Title, g.Text, g.Status, g.Sorted, g.Kept, audio = m.AudioReady(g), order = g.Order, counts = m.FolderCounts(g),
                    items = m.ItemsOf(g).Where(i => i.Outcome != "Inbox").Select(i => new
                    {
                        i.Id, i.From, i.Subject, received = i.Received, folder = i.Outcome, i.Why, i.Summary, i.Flag,
                        link = i.WebLink, canReturn = i.Outcome != "Inbox" && !i.ReturnedToInbox && !m.Data.Trial, returned = i.ReturnedToInbox,
                    }),
                }),
            });
        });
        // The phone and desk fetch the audio only to play it: that counts as listening (later mail starts a new digest).
        app.MapGet("/api/mail/digest/{id}/audio", (string id) =>
        {
            if (Mail is not { } m || m.FindDigest(id) is not { } g || !m.AudioReady(g)) return Results.NotFound();
            m.MarkPlayed(id);
            return Results.File(File.ReadAllBytes(m.AudioPath(g)), "audio/wav", enableRangeProcessing: true);
        });
        app.MapPost("/api/mail/digest/{id}/archive", (string id, JsonObject? b) =>
        {
            if (Mail is not { } m) return Results.NotFound();
            m.Archive(id, b?["archived"]?.GetValue<bool>() ?? true);
            return Results.Ok(new { ok = true });
        });
        app.MapPost("/api/mail/archive-all", (JsonObject? b) =>
        {
            if (Mail is not { } m) return Results.NotFound();
            if (b?["undo"] is JsonArray ids) { m.Unarchive(ids.Select(x => x!.GetValue<string>())); return Results.Ok(new { ok = true }); }
            return Results.Json(new { ok = true, ids = m.ArchiveAll() });
        });
        app.MapPost("/api/mail/item/inbox", async (JsonObject b) =>
        {
            if (Mail is not { } m || b["id"]?.GetValue<string>() is not { } id) return Results.NotFound();
            var error = await m.ReturnToInboxAsync(id);
            return error is null ? Results.Ok(new { ok = true }) : Results.Json(new { error }, statusCode: 400);
        });
        // A digest line's To-do: {digest, items: [mail item ids as in /api/mail], text} -> {ok, id, title}. Sent through the
        // phone's and desk's outbox with an Idempotency-Key (the middleware replays the first answer for a repeat).
        app.MapPost("/api/mail/todo", async (JsonObject b) =>
        {
            if (Mail is not { } m) return Results.Json(new { error = "Mail triage isn't running on the kiosk." }, statusCode: 503);
            string? S(string k) => b[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            var ids = b["items"] is JsonArray arr
                ? arr.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).Where(x => x is not null).Select(x => x!).ToList()
                : [];
            try
            {
                var t = await OnUiAsync(() => m.AddTodo(S("digest"), ids, S("text"), S("details"))); // tasks change on the UI thread, like /api/tasks
                return Results.Json(new { ok = true, id = t.Id, title = t.Title });
            }
            catch (SideCarMonitor.Mail.MailTriage.TodoException ex) { return Results.Json(new { error = ex.Message }, statusCode: ex.Status); }
        });
        // A digest line's Actions menu, per message: List-Unsubscribe links (an http(s) page the user opens and confirms,
        // never posted to; or a mailto: for the device's mail app), the Outlook link, and the conversation's size (Summarize
        // the whole thread shows when it's over 1). Read from Graph on first ask, then cached on the item.
        app.MapGet("/api/mail/item/{id}/actions", async (string id) =>
        {
            if (Mail is not { } m) return Results.Json(new { error = "Mail triage isn't running on the kiosk." }, statusCode: 503);
            if (await m.ItemActionsAsync(id) is not { } a) return Results.Json(new { error = "Unknown mail item." }, statusCode: 404);
            return Results.Json(new { unsubscribeUrl = a.UnsubscribeUrl, unsubscribeMailto = a.UnsubscribeMailto, link = a.Link, threadCount = a.ThreadCount, error = a.Error });
        });
        // Summarize the whole thread: {subject, count, summary} (markdown), from a background read-only agent turn (up to ~4
        // minutes the first time; cached until a new reply arrives). Live only: the phone and desk send it once.
        app.MapPost("/api/mail/item/{id}/thread", async (string id) =>
        {
            if (Mail is not { } m) return Results.Json(new { error = "Mail triage isn't running on the kiosk." }, statusCode: 503);
            try
            {
                var r = await m.ThreadSummaryAsync(id);
                return Results.Json(new { subject = r.Subject, count = r.Count, summary = r.Summary });
            }
            catch (KeyNotFoundException) { return Results.Json(new { error = "Unknown mail item." }, statusCode: 404); }
            catch (Exception ex) { return Results.Json(new { error = "Couldn't summarize the thread: " + ex.Message }, statusCode: 502); }
        });
        // Rewrite open digests nobody has listened to with the current rules (re-summarizes their newsletters and sales,
        // fills in list names). Runs in the background; not run automatically.
        app.MapPost("/api/mail/rewrite", () =>
        {
            if (Mail is not { Busy: false } m) return Results.Json(new { error = "Mail is busy, try again in a moment." }, statusCode: 409);
            _ = Task.Run(m.RewriteOpenDigestsAsync);
            return Results.Ok(new { ok = true });
        });
        app.MapPost("/api/mail/stop", () => { Mail?.StopCatchUp(); return Results.Ok(new { ok = true }); });
        // Combine: regroup small digests nobody has listened to into digests of about 50 messages (runs in the background).
        app.MapPost("/api/mail/combine", () =>
        {
            if (Mail is not { Busy: false } m) return Results.Json(new { error = "Mail is busy, try again in a moment." }, statusCode: 409);
            _ = Task.Run(m.CombineSmallDigestsAsync);
            return Results.Ok(new { ok = true });
        });
        app.MapPost("/api/mail/run", () =>
        {
            if (Mail is { Busy: false } m) _ = Task.Run(() => m.RunAsync(onDemand: true));
            return Results.Ok(new { ok = true });
        });
    }
    /// <summary>The next significant weather change ("Down to 30° by 4 pm"), set by the window.</summary>
    public Func<string?>? WeatherNext { get; set; }
    /// <summary>Forecast for the phone (highlights, hours, days), set by the window.</summary>
    public Func<object?>? Forecast { get; set; }

    private void MapMeetingsAndWeather(WebApplication app)
    {
        // Meetings in the next 24 hours, with the prep note once it's written (the phone schedules its heads-ups from this).
        app.MapGet("/api/meetings", async () =>
        {
            if (Calendar is not { } cal) return Results.Json(new { available = false });
            var events = (await cal.DayAsync(DateTime.Today)).Concat(await cal.DayAsync(DateTime.Today.AddDays(1)))
                .Where(e => !e.AllDay && e.End > DateTime.Now && e.Start < DateTime.Now.AddHours(24) && e.ShowAs != "free")
                .GroupBy(e => SideCarMonitor.Services.MeetingPrep.KeyOf(e)).Select(g => g.First()).OrderBy(e => e.Start);
            return Results.Json(new
            {
                available = true, leadMinutes = MeetingPrep?.LeadMinutes ?? 30,
                meetings = events.Select(e => new
                {
                    key = SideCarMonitor.Services.MeetingPrep.KeyOf(e), calendar = e.Calendar, subject = e.Subject, start = e.Start, end = e.End,
                    location = e.Location, organizer = e.Organizer, joinUrl = e.JoinUrl, showAs = e.ShowAs, response = e.Response,
                    worthPrep = SideCarMonitor.Services.MeetingPrep.Worth(e),
                    prep = MeetingPrep?.Find(e) is { } p ? VoiceService.PlainText(p.Text) : "",
                }),
            });
        });
        // Idea radar: ranked PMCollab opportunities and wild ideas (filter all | pmcollab | revenue | wild | deferred | sent), with every
        // source post, the score history and trend, the Q&A (Ask), and Make to-do / Not useful / Defer / Undefer / Send to
        // PMCollab. Sent ideas are only in filter=sent.
        app.MapGet("/api/ideas", (string? filter) =>
        {
            if (Ideas is not { } r) return Results.Json(new { available = false });
            return Results.Json(new
            {
                available = true, busy = r.Busy, lastRun = r.Data.LastRun, lastResult = r.Data.LastResult, pmcollab = r.PmCollab is not null,
                deferredCount = r.DeferredCount, sentCount = r.SentCount,
                ideas = r.Ranked(filter ?? "all").Take(60).Select(i => new
                {
                    i.Id, i.Kind, i.KindLabel, i.Title, i.Pitch, i.Why, i.WhoPays, i.Smallest, i.Effort, i.Score, i.Status, pmcollab = i.IsPmCollab,
                    revenue = i.IsRevenue, i.RevenueModel, i.FirstRevenue, i.HumanEffort, whyLabel = i.WhyLabel,
                    signal = i.SignalId, sent = i.IsSent, sentAt = i.SignalAt,
                    qa = i.Qa.Select(q => new { at = q.At, question = q.Question, answer = q.Answer }),
                    sources = i.Authors, bothFeeds = i.BothFeeds, rank = Math.Round(i.Rank, 1),
                    trend = i.Trend, lastChange = i.LastChange, research = i.LastResearch,
                    history = i.History.TakeLast(6).Select(h => new { at = h.At, score = h.Score, reason = h.Reason }),
                    deferred = i.Status == "deferred", deferredAt = i.DeferredAt, deferScore = i.DeferScore,
                    matured = i.RecentlyMatured ? i.MaturedNote : null,
                    evidenceCount = i.Evidence.Count,
                    evidence = i.Evidence.OrderByDescending(e => e.At).Select(e => new { e.Source, e.Author, e.Quote, e.Link, at = e.At }),
                }),
            });
        });
        app.MapPost("/api/ideas/{id}/action", async (string id, JsonObject b) =>
        {
            if (Ideas is not { } r) return Results.NotFound();
            switch (b["action"]?.GetValue<string>())
            {
                case "dismiss": r.Dismiss(id); return Results.Ok(new { ok = true });
                case "defer": r.Defer(id); return Results.Ok(new { ok = true });
                case "undefer": r.Undefer(id); return Results.Ok(new { ok = true });
                case "pmcollab":
                    var sent = await r.SendToPmCollabAsync(id);
                    return sent is null ? Results.Ok(new { ok = true }) : Results.Json(new { error = sent }, statusCode: 400);
            }
            var error = r.MakeTask(id);
            return error is null ? Results.Ok(new { ok = true }) : Results.Json(new { error }, statusCode: 400);
        });
        // Ask about one idea: a user agent turn with the idea's full context and earlier Q&A; the answer is saved on the idea.
        app.MapPost("/api/ideas/{id}/ask", async (string id, JsonObject b) =>
        {
            if (Ideas is not { } r) return Results.NotFound();
            if (_deps.Agent is null) return Results.Json(new { error = "The assistant isn't running." }, statusCode: 503);
            var question = b["question"] is JsonValue v && v.TryGetValue<string>(out var q) ? q.Trim() : "";
            if (question.Length == 0) return Results.BadRequest(new { error = "Type a question first." });
            var (reply, error) = await r.AskAsync(id, question);
            return reply is not null ? Results.Json(new { reply }) : Results.Json(new { error }, statusCode: 400);
        });
        app.MapGet("/api/weather/forecast", () => Results.Json(Forecast?.Invoke() ?? new { error = "No forecast" }));
    }

    private void MapBriefs(WebApplication app)
    {
        app.MapGet("/api/brief", () => Briefs?.Latest is { } b
            ? Results.Json(new { available = true, b.Kind, title = b.Title, at = b.At, text = b.Text, dismissed = b.Dismissed })
            : Results.Json(new { available = false }));
        app.MapPost("/api/brief/dismiss", () => { if (Briefs?.Latest is { } b) Briefs.Dismiss(b); return Results.Ok(new { ok = true }); });
        app.MapPost("/api/brief/make", () =>
        {
            if (Briefs is { } br) _ = Task.Run(() => br.MakeAsync(DateTime.Now.Hour is >= 4 and < 15 ? "morning" : "evening"));
            return Results.Ok(new { ok = true });
        });
        // The brief read aloud (WAV) in the assistant's voice.
        app.MapGet("/api/brief/audio", async () =>
        {
            if (Briefs?.Latest is not { } b || Synthesize is null) return Results.NotFound();
            var spoken = $"{b.Title.Replace(" \u00B7 ", ", ")}. " + string.Join(" ", b.Text.Split('\n').Select(l => l.Trim().TrimStart('-', ' ').Trim()).Where(l => l.Length > 0).Select(l => l.EndsWith('.') ? l : l + "."));
            return Results.File(await Synthesize(spoken), "audio/wav");
        });
    }

    /// <summary>Clears the Activity feed (History keeps everything); set by the window.</summary>
    /// <summary>Marks every activity item cleared. Called on the UI thread.</summary>
    public Action? ClearActivity { get; set; }

    /// <summary>Reminders for the phone's notifications; null when not available.</summary>
    public ReminderService? Reminders { get; set; }

    private void MapReminders(WebApplication app)
    {
        app.MapGet("/api/reminders", () =>
        {
            if (Reminders is not { } rs) return Results.Json(new { available = false });
            var now = DateTime.Now;
            return Results.Json(new
            {
                available = true,
                due = new JsonArray(rs.Due(now).Select(r => (JsonNode)ReminderService.ToJson(r)).ToArray()),
                upcoming = new JsonArray(rs.Pending.Where(r => !r.IsDue(now)).Take(20).Select(r => (JsonNode)ReminderService.ToJson(r)).ToArray()),
            });
        });

        // From the phone's notification buttons: done | todo | cancel | snooze (minutes; -1 = tomorrow 9 AM).
        app.MapPost("/api/reminders/{id}/action", (string id, JsonObject body) =>
        {
            if (Reminders is not { } rs) return Results.NotFound();
            var error = rs.Act(id, body["action"]?.GetValue<string>() ?? "done", body["minutes"]?.GetValue<int>() ?? 60);
            return error is null ? Results.Ok(new { ok = true }) : Results.Json(new { error }, statusCode: 400);
        });
    }

    /// <summary>LinkedIn tile data for the phone; null when it isn't set up.</summary>
    public LinkedInFeed? LinkedIn { get; set; }

    private static object PostJson(LiPost p) => new
    {
        id = p.Id, author = p.Author, authorUrl = p.AuthorUrl, headline = p.Headline, age = p.Age, context = p.Context,
        text = p.Text, link = p.Link, promoted = p.Promoted, signal = p.IsSignal, yours = p.YourLabel, score = Math.Round(p.Score, 2),
        shared = p.SharedByYou, postLink = p.HasPostLink, analysis = p.Analysis,
    };

    private void MapLinkedIn(WebApplication app)
    {
        app.MapGet("/api/linkedin", () =>
        {
            if (LinkedIn is not { } li) return Results.Json(new { available = false });
            var s = li.State;
            return Results.Json(new
            {
                available = true, running = li.IsRunning, needsAttention = s.NeedsAttention,
                lastRun = s.LastRun, lastRunResult = s.LastRunResult, digest = s.Digest, digestAt = s.DigestAt,
                signal = li.Signal.Take(60).Select(PostJson), noise = li.Noise.Take(60).Select(PostJson),
                health = li.Health().ToString(),
                sources = li.NoisySources().Take(40).Select(x => new { author = x.Author, headline = x.Headline, authorUrl = x.AuthorUrl, posts = x.Posts, signal = x.Signal, ads = x.Ads, suppressed = x.Suppressed }),
                podcast = new
                {
                    status = s.PodcastStatus, at = s.PodcastAt, seconds = Math.Round(s.PodcastSeconds), posts = s.PodcastPostIds.Count,
                    cleared = s.PodcastCleared, candidates = li.PodcastCandidates, hasNews = li.PodcastHasNews,
                    text = li.HasBriefingText, audio = li.BriefingAudioReady,
                    segments = s.PodcastSegments.Select(g => new { start = g.Start, posts = g.PostIds }),
                },
            });
        });

        // "Analyze post and comments" (share sheet, post cards): reads the post and up to 50 comments, files it under its
        // author, and returns the agent's analysis (kept on the post; asking again returns it). Can take a few minutes.
        app.MapPost("/api/linkedin/analyze-post", async (JsonObject b, CancellationToken ct) =>
        {
            if (LinkedIn is not { } li) return Results.Json(new { error = "LinkedIn isn't set up on the kiosk." }, statusCode: 503);
            var url = b["url"] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
            // From a post card: its id (and link); the analysis is kept on that post.
            var postId = b["id"] is JsonValue iv && iv.TryGetValue<string>(out var id) && li.State.Posts.ContainsKey(id) ? id : null;
            if (url.Length == 0 && postId is not null) url = li.State.Posts[postId].Link;
            if (!LinkedInReader.IsPostUrl(url)) return Results.Json(new { error = "That isn't a LinkedIn post link." }, statusCode: 400);
            try
            {
                var r = await li.AnalyzePostAsync(url, ct, postId);
                return Results.Json(new
                {
                    id = r.PostId, url = r.Url, author = r.Author, headline = r.Headline, title = r.Title, analysis = r.Analysis,
                    commentsRead = r.CommentsRead, commentCount = r.CommentCount,
                });
            }
            catch (LinkedInChallengeException ex) { return Results.Json(new { error = ex.Message }, statusCode: 409); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return Results.Json(new { error = ex.Message }, statusCode: 502); }
        });

        app.MapPost("/api/linkedin/suppress", (JsonObject b) =>
        {
            if (LinkedIn is not { } li) return Results.NotFound();
            var author = b["author"]?.GetValue<string>() ?? "";
            if (author.Length == 0) return Results.BadRequest();
            li.SetSuppressed(author, b["suppressed"]?.GetValue<bool>() != false);
            return Results.Ok(new { ok = true });
        });

        // Podcast: prepare an episode, download its audio, and "Done" (clears its posts from the feed).
        app.MapPost("/api/linkedin/podcast", () =>
        {
            if (LinkedIn is not { } li) return Results.NotFound();
            _ = Task.Run(() => li.PreparePodcastAsync());
            return Results.Ok(new { ok = true });
        });
        app.MapGet("/api/linkedin/podcast/audio", () =>
            LinkedIn is { } li && File.Exists(li.PodcastPath)
                ? Results.File(File.ReadAllBytes(li.PodcastPath), "audio/wav", enableRangeProcessing: true)
                : Results.NotFound());
        // Tag from the phone: what you said after tapping Tag (already transcribed, may be empty) and where the episode was.
        foreach (var path in new[] { "/api/linkedin/podcast/tag", "/api/linkedin/podcast/interrupt" })
            app.MapPost(path, async (JsonObject body) => LinkedIn is { } li
                ? Results.Ok(new { reply = await li.TagAsync(body["text"]?.GetValue<string>() ?? "", body["position"]?.GetValue<double>() ?? 0) })
                : Results.NotFound());
        app.MapPost("/api/linkedin/podcast/text", () =>
        {
            if (LinkedIn is not { } li) return Results.NotFound();
            _ = Task.Run(() => li.PrepareBriefingTextAsync());
            return Results.Ok(new { ok = true });
        });
        app.MapGet("/api/linkedin/podcast/text", () => LinkedIn is not { } li ? Results.NotFound() : Results.Json(BriefingTextJson(
            li.State.PodcastScript, li.State.PodcastPostIds, li.State.PodcastAt, li.State.PodcastCleared, li.PodcastHasNews,
            id => li.State.Posts.GetValueOrDefault(id) is { } p ? PostJson(p) : null)));
        app.MapPost("/api/linkedin/podcast/tag-post", async (JsonObject b) => LinkedIn is { } li
            ? Results.Ok(new { reply = await li.TagPostAsync(b["id"]?.GetValue<string>() ?? "", b["text"]?.GetValue<string>() ?? "") }) : Results.NotFound());
        app.MapPost("/api/linkedin/podcast/clear", () =>
        {
            if (LinkedIn is not { } li) return Results.NotFound();
            return Results.Ok(new { cleared = li.ClearPodcastPosts() });
        });

        // Your Noise / Not noise tap (this is how it learns).
        app.MapPost("/api/linkedin/label", (JsonObject body) =>
        {
            if (LinkedIn is not { } li) return Results.NotFound();
            li.Label(body["id"]?.GetValue<string>() ?? "", body["signal"]?.GetValue<bool>() == true);
            return Results.Ok(new { ok = true });
        });

        app.MapPost("/api/linkedin/run", () =>
        {
            if (LinkedIn is not { } li) return Results.NotFound();
            if (!li.IsRunning) _ = Task.Run(() => li.RunAsync(manual: true));
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/linkedin/person", async (string url) =>
        {
            if (LinkedIn is not { } li) return Results.NotFound();
            if (!li.EnsurePerson(url)) return Results.NotFound();
            var summary = await li.SummarizePersonAsync(url);
            var person = li.State.People[url];
            return Results.Json(new
            {
                url, name = person.Name, headline = person.Headline, summary,
                posts = person.PostIds.Select(id => li.State.Posts.GetValueOrDefault(id)).Where(p => p is not null).Take(20).Select(p => PostJson(p!)),
            });
        });

        app.MapPost("/api/linkedin/person/refresh", async (JsonObject body) =>
        {
            if (LinkedIn is not { } li) return Results.NotFound();
            var added = await li.RefreshPersonAsync(body["url"]?.GetValue<string>() ?? "");
            return Results.Ok(new { added });
        });
    }

    /// <summary>Home Assistant for the phone's House screen; null when it isn't set up.</summary>
    public HomeAssistantBridge? Home { get; set; }

    private void MapHome(WebApplication app)
    {
        app.MapGet("/api/home", async () =>
        {
            if (Home is not { } home) return Results.Json(new { available = false });
            var devices = await home.DevicesAsync();
            var scripts = await home.ScriptsAsync();
            return Results.Json(new
            {
                available = true,
                paused = home.PausedReason,
                lightsOn = devices.Count(d => d.Domain == "light" && d.IsOn),
                lights = devices.Count(d => d.Domain == "light"),
                devices = devices.Select(d => new { name = d.Name, domain = d.Domain, state = d.State, area = d.Area, on = d.IsOn }),
                scripts = scripts.Select(s => new { tool = s.Tool, name = s.Name }),
                recent = HomeAssistantBridge.RecentActions(12),
            });
        });

        // Your own taps on the phone: logged, not checked by the decision model (that's for the agent).
        app.MapPost("/api/home/set", async (JsonObject body) =>
        {
            if (Home is not { } home) return Results.NotFound();
            var name = body["name"]?.GetValue<string>(); var domain = body["domain"]?.GetValue<string>();
            var device = (await home.DevicesAsync()).FirstOrDefault(d => d.Name == name && d.Domain == domain);
            if (device is null) return Results.NotFound(new { error = "No such device" });
            var error = await home.UserSetAsync(device, body["on"]?.GetValue<bool>() == true, "user (phone)");
            return error is null ? Results.Ok(new { ok = true }) : Results.Json(new { error }, statusCode: 502);
        });

        app.MapPost("/api/home/script", async (JsonObject body) =>
        {
            if (Home is not { } home) return Results.NotFound();
            var tool = body["tool"]?.GetValue<string>();
            var script = (await home.ScriptsAsync()).FirstOrDefault(s => s.Tool == tool);
            if (script is null) return Results.NotFound(new { error = "No such script" });
            var error = await home.UserRunScriptAsync(script, "user (phone)");
            return error is null ? Results.Ok(new { ok = true }) : Results.Json(new { error }, statusCode: 502);
        });

        app.MapPost("/api/home/resume", () =>
        {
            Home?.Resume();
            return Results.Ok(new { ok = true });
        });
    }

    // ---- Endpoints ------------------------------------------------------------------------

    private void Map(WebApplication app)
    {
        app.MapGet("/api/ping", () => Results.Ok(new { ok = true, name = "SideCar" }));

        app.MapGet("/api/status", async () => Results.Json(await OnUiAsync(_deps.Status)));

        // A camera's picture. ?size=thumb gives ~640 px for grids. Battery cameras answer with their last picture
        // unless ?fresh=1 (a wake); X-Snapshot-At says when it was taken. See CameraFeed.
        app.MapGet("/api/cameras/{index:int}/snapshot", async (int index, string? size, int? fresh, HttpResponse response, CancellationToken ct) =>
        {
            if (Cameras is not { } feed)
                return await _deps.Snapshot(index, ct) is { } jpeg ? Results.File(jpeg, "image/jpeg") : Results.NotFound();
            if (await feed.GetAsync(index, fresh == 1, ct) is not { } shot) return Results.NotFound();
            response.Headers["X-Snapshot-At"] = new DateTimeOffset(shot.At).ToString("o");
            response.Headers.CacheControl = "no-store";
            return Results.File(size == "thumb" ? shot.Thumb : shot.Full, "image/jpeg");
        });
        // Live video (FLV) passed through from the hub until the viewer leaves; ?hd=1 for the main stream.
        // Battery cameras wake for it (a few seconds) and it stops after 10 minutes.
        app.MapGet("/api/cameras/{index:int}/live", async (int index, int? hd, HttpContext http) =>
        {
            if (Cameras is not { } feed || index < 0 || index >= feed.Count) { http.Response.StatusCode = 404; return; }
            try { await feed.StreamLiveAsync(index, hd == 1, http.Response, http.RequestAborted); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (!http.Response.HasStarted) { http.Response.StatusCode = 502; await http.Response.WriteAsJsonAsync(new { error = "The camera's video couldn't be started." }); }
            }
        });

        // Pictures taken when an activity event happened (see EventStore).
        app.MapGet("/api/events/{id}/snapshot/{n:int}", (string id, int n) =>
            EventStore.SnapshotPath(id, n) is { } path && File.Exists(path)
                ? Results.File(File.ReadAllBytes(path), "image/jpeg")
                : Results.NotFound());

        MapTasks(app);
        MapHome(app);
        MapLinkedIn(app);
        MapReminders(app);
        MapX(app);
        MapCalendar(app);
        MapBriefs(app);
        MapMeetingsAndWeather(app);
        MapMail(app);
        MapNotes(app);
        MapShare(app);
        MapChats(app);
        MapWorkStream(app);
        MapScheduled(app);
        MapStocks(app);
        MapDrilldowns(app);
        MapPitches(app);
        MapTickers(app); // tap-a-ticker (Gateway.Tickers.cs)
        MapRetirement(app); // Retirement planner (Gateway.Retirement.cs)
        // What the phone's home tiles show: unread signal and the newest one per feed, and the house at a glance.
        app.MapGet("/api/summary", async () =>
        {
            static string Snip(string author, string text) { var t = text.ReplaceLineEndings(" ").Trim(); return $"{author}: {(t.Length > 70 ? t[..70] + "\u2026" : t)}"; }
            object? house = null;
            if (Home is { } home)
            {
                try
                {
                    var devices = await home.DevicesAsync();
                    var locks = devices.Where(d => d.Domain == "lock").ToList();
                    house = new
                    {
                        paused = home.PausedReason,
                        lightsOn = devices.Count(d => d.Domain == "light" && d.IsOn), lights = devices.Count(d => d.Domain == "light"),
                        locks = locks.Count, unlocked = locks.Where(d => d.State == "unlocked").Select(d => d.Name).ToList(),
                    };
                }
                catch { /* house unreachable: the tile keeps its label */ }
            }
            return Results.Json(new
            {
                x = X is { } x ? new { signal = x.Signal.Count(), newest = x.Signal.FirstOrDefault() is { } p ? Snip(p.Author, p.Text) : null } : null,
                linkedin = LinkedIn is { } li ? new { signal = li.Signal.Count(), newest = li.Signal.FirstOrDefault() is { } q ? Snip(q.Author, q.Text) : null } : null,
                house,
                weatherNext = WeatherNext?.Invoke(),
                workstream = WorkStreamSummary(),
                stocks = StocksSummary(),
            });
        });
        // A chat message the phone queued while it couldn't reach the kiosk: one user turn, the reply returned.
        app.MapPost("/api/ask", async (JsonObject b) =>
        {
            if (_deps.Agent is not { } agent) return Results.Json(new { error = "The assistant isn't running." }, statusCode: 503);
            var text = b["text"]?.GetValue<string>()?.Trim() ?? "";
            var attachments = ShareService.Ids(b["attachments"]);
            if (text.Length == 0 && attachments.Count == 0) return Results.BadRequest(new { error = "Empty message" });
            if (attachments.FirstOrDefault(a => !Attachments.IsValidId(a)) is not null) return Results.BadRequest(new { error = "Not an attachment id." });
            try
            {
                await agent.EnsureStartedAsync();
                var (message, said) = Share is { } share && attachments.Count > 0 ? await share.ComposeAsync(text, attachments) : (text, text);
                // A queued message from a saved chat goes back into that chat (Cloud: it was sent while away). Car mode and
                // the watch send their own conversation plus "source" ("car" / "watch"), so they're saved and in History too.
                var conversation = ChatStore.IsValidId((string?)b["conversation"]) ? (string?)b["conversation"] : null;
                var source = conversation is null ? null : ChatStore.CleanSource(b["source"] is JsonValue sv && sv.TryGetValue<string>(out var src) ? src : null);
                var reply = await agent.AskAsync(message, "phone-", TimeSpan.FromMinutes(4), fromUser: true, userText: said,
                    conversation: conversation, attachments: attachments, source: source);
                return Results.Json(new { reply });
            }
            catch (Exception ex) { return Results.Json(new { error = ex.Message }, statusCode: 503); }
        });
        // Waits until the clear is applied on the UI thread, so the phone's immediate re-fetch of /api/status sees it.
        app.MapPost("/api/activity/clear", async () =>
        {
            if (ClearActivity is { } clear)
            {
                try { await OnUiAsync(() => { clear(); return true; }).WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException) { return Results.Json(new { error = "The kiosk is busy; try again." }, statusCode: 503); }
            }
            return Results.Ok(new { ok = true });
        });

        // Speech-to-text: body is 16 kHz, 16-bit, mono PCM WAV recorded on the phone or watch.
        app.MapPost("/api/listen", async (HttpRequest req, CancellationToken ct) =>
        {
            if (_deps.Voice is null) return Results.Problem("Voice isn't configured on the kiosk.");
            using var ms = new MemoryStream();
            await req.Body.CopyToAsync(ms, ct);
            var text = await _deps.Voice.TranscribeWavAsync(ms.ToArray(), ct);
            return Results.Ok(new { text });
        });

        // Text-to-speech in the kiosk's MAI voice; returns a WAV file.
        app.MapPost("/api/speak", async (HttpRequest req, CancellationToken ct) =>
        {
            if (_deps.Voice is null) return Results.Problem("Voice isn't configured on the kiosk.");
            var body = await JsonNode.ParseAsync(req.Body, cancellationToken: ct);
            var text = (string?)body?["text"] ?? "";
            var wav = await _deps.Voice.SynthesizeWavAsync(text, ct);
            return Results.File(wav, "audio/wav");
        });

        // Chat with the agent. Client sends {"type":"chat","text":"...","attachments":["att_..."]?}; the server streams
        // {"type":"delta"|"message"|"tool"|"idle"|"error", "id", "text"/"name"/"message"} back.
        app.Map("/api/chat", async (HttpContext ctx) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            await ChatSessionAsync(ws, ctx.RequestAborted);
        });
    }

    // ---- To-do list (the phone acts as you; the same rules as the kiosk apply) -----------------

    private void MapTasks(WebApplication app)
    {
        // Weekly plan drop: the day's new order (top first); tasks dragged in from another day move there.
        app.MapPost("/api/tasks/order", (JsonObject b) =>
        {
            if (_deps.Tasks is not { } t) return Results.NotFound();
            var date = b["date"]?.GetValue<string>() is { Length: > 0 } ds ? DateOnly.Parse(ds) : (DateOnly?)null;
            var ids = (b["ids"]?.AsArray() ?? []).Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList();
            try { return Results.Ok(new { changed = t.OrderDay(SideCarTasks.Actor.User, date, ids) }); }
            catch (SideCarTasks.TaskRuleException ex) { return Results.Json(new { error = ex.Message }, statusCode: 409); }
        });

        // The to-do list's daily brief: Dismiss after reading (same as the kiosk's To-do page).
        app.MapPost("/api/tasks/brief/dismiss", () =>
        {
            if (_deps.Tasks is not { } t) return Results.NotFound();
            t.Store.Update(SideCarTasks.Actor.User, d => { if (d.Briefs.LastOrDefault() is { } b) b.Dismissed = true; return true; });
            return Results.Ok(new { ok = true });
        });
        app.MapGet("/api/tasks", () =>
        {
            var t = _deps.Tasks;
            if (t is null) return Results.Problem("The to-do list isn't available.");
            var brief = t.Store.Read().Briefs.LastOrDefault();
            return Results.Json(new
            {
                today = t.Today.ToString("yyyy-MM-dd"),
                todayLabel = t.Today.ToString("dddd, MMMM d"),
                brief = brief is { Dismissed: false } && brief.Date == t.Today ? brief.Text : null,
                views = new
                {
                    today = t.View(SideCarTasks.TaskView.Today).Select(x => TaskRow(t, x)),
                    upcoming = t.View(SideCarTasks.TaskView.Upcoming).Select(x => TaskRow(t, x)),
                    needsMe = t.View(SideCarTasks.TaskView.NeedsMe).Select(x => TaskRow(t, x)),
                    done = t.View(SideCarTasks.TaskView.Done).Take(30).Select(x => TaskRow(t, x)),
                },
            });
        });

        // Weekly plan: Mon–Sun of the week containing ?start (default: this week), plus undated and earlier-overdue tasks.
        app.MapGet("/api/tasks/week", (string? start) =>
        {
            var t = _deps.Tasks;
            if (t is null) return Results.Problem("The to-do list isn't available.");
            var today = t.Today;
            var anchor = start is not null && DateOnly.TryParse(start, out var s) ? s : today;
            var monday = anchor.AddDays(-(((int)anchor.DayOfWeek + 6) % 7));
            var all = t.All();
            bool Show(SideCarTasks.TaskItem x, DateOnly day) =>
                x.Date == day && x.Status == SideCarTasks.TodoStatus.Open; // the plan shows what's left, not what's done
            return Results.Json(new
            {
                today = today.ToString("yyyy-MM-dd"),
                weekStart = monday.ToString("yyyy-MM-dd"),
                weekLabel = $"{monday:MMM d} – {monday.AddDays(6):MMM d}",
                days = Enumerable.Range(0, 7).Select(i => monday.AddDays(i)).Select(day => new
                {
                    date = day.ToString("yyyy-MM-dd"),
                    label = day.ToString("dddd"),
                    shortLabel = day.ToString("MMM d"),
                    isToday = day == today,
                    isPast = day < today,
                    tasks = SideCarTasks.TaskService.InDayOrder(all.Where(x => Show(x, day))).Select(x => TaskRow(t, x)),
                }),
                earlier = all.Where(x => x.Status == SideCarTasks.TodoStatus.Open && x.Date is { } d && d < monday)
                             .OrderBy(x => x.Date).Select(x => TaskRow(t, x)),
                noDay = all.Where(x => x.Status == SideCarTasks.TodoStatus.Open && x.Date is null)
                           .OrderBy(x => x.Priority).Select(x => TaskRow(t, x)),
            });
        });

        app.MapGet("/api/tasks/{id}", (string id) =>
        {
            var t = _deps.Tasks;
            var x = t?.Get(id);
            if (t is null || x is null) return Results.NotFound();
            return Results.Json(TaskDetail(t, x));
        });

        app.MapPost("/api/tasks", async (HttpRequest req) =>
        {
            var t = _deps.Tasks;
            if (t is null) return Results.Problem("The to-do list isn't available.");
            var body = await JsonNode.ParseAsync(req.Body) as JsonObject ?? [];
            try
            {
                var added = await OnUiAsync(() => t.Add(SideCarTasks.Actor.User, (string?)body["title"] ?? "",
                    pinToday: body["pinToday"]?.GetValue<bool>() == true));
                return Results.Json(TaskDetail(t, added));
            }
            catch (SideCarTasks.TaskRuleException ex) { return Results.Conflict(new { error = ex.Message }); }
        });

        // One endpoint for every action, so the phone and watch stay simple: {"action": "...", ...}
        app.MapPost("/api/tasks/{id}/action", async (string id, HttpRequest req) =>
        {
            var t = _deps.Tasks;
            if (t is null) return Results.Problem("The to-do list isn't available.");
            var b = await JsonNode.ParseAsync(req.Body) as JsonObject ?? [];
            string? S(string k) => b[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            bool? B(string k) => b[k] is JsonValue v && v.TryGetValue<bool>(out var x) ? x : null;
            int? I(string k) => b[k] is JsonValue v && v.TryGetValue<int>(out var x) ? x : null;
            const SideCarTasks.Actor you = SideCarTasks.Actor.User;
            try
            {
                var action = S("action") ?? "";
                if (action == "take_pass")
                {
                    if (_deps.TakePass is null) return Results.Problem("The assistant isn't available.");
                    _ = _deps.TakePass(id);
                    return Results.Json(new { queued = true });
                }
                // Changes go through the UI thread, like the kiosk's own edits, so its views stay in sync.
                var updated = await OnUiAsync(() => action switch
                {
                    "done" => t.MarkDone(you, id),
                    "reopen" => t.Reopen(you, id),
                    "pin" => t.PinToday(you, id, true),
                    "unpin" => t.PinToday(you, id, false),
                    "help_on" => t.SetAssistantHelp(you, id, true),
                    "help_off" => t.SetAssistantHelp(you, id, false),
                    "drop_date" => t.DropDate(you, id),
                    "resume" => t.ResumeRollover(you, id),
                    "accept" => t.AcceptRevision(you, id),
                    "dismiss" => t.DismissRevision(you, id),
                    "undo" => t.UndoRollover(you, id, S("entryId") ?? ""),
                    "note" => t.AddNote(you, id, S("text") ?? ""),
                    "deliverable" => t.SaveDeliverable(you, id, S("content") ?? ""),
                    "edit" => t.Edit(you, id, I("expectedVersion"), S("title"), S("details"),
                        S("priority") is { } p ? Enum.Parse<SideCarTasks.Priority>(p, true) : null,
                        S("date") is { } d ? DateOnly.Parse(d) : null, B("clearDate") == true,
                        B("hardDeadline") is { } h ? (h ? SideCarTasks.DateKind.Hard : SideCarTasks.DateKind.Flexible) : null),
                    _ => throw new SideCarTasks.TaskRuleException($"Unknown action '{action}'."),
                });
                return Results.Json(TaskDetail(t, updated));
            }
            catch (SideCarTasks.TaskRuleException ex) { return Results.Conflict(new { error = ex.Message }); }
            catch (FormatException ex) { return Results.BadRequest(new { error = ex.Message }); }
        });
    }

    private static object TaskRow(SideCarTasks.TaskService t, SideCarTasks.TaskItem x) => new
    {
        id = x.Id,
        title = x.Title,
        priority = x.Priority.ToString(),
        status = x.Status.ToString(),
        date = x.Date?.ToString("yyyy-MM-dd"),
        dateLabel = x.Date?.ToString("ddd MMM d"),
        hard = x.DateType == SideCarTasks.DateKind.Hard,
        pinned = false, // the Today pin is gone: today means dated today
        missedDeadline = x.MissedDeadline?.ToString("ddd MMM d"),
        rolledDays = t.DaysRolled(x),
        help = x.AssistantHelp,
        overdue = t.IsOverdue(x),
        needsMe = t.NeedsMe(x),
        draftVersion = x.Deliverable.Current?.Number,
        question = x.PendingQuestionId is not null,
        revision = x.Deliverable.PendingRevision is not null,
        // SideCar is working on (or about to work on) an @SideCar note of yours on this to-do.
        sidecarWorking = SideCarTasks.TodoMentions.InProgress(x),
    };

    private static object TaskDetail(SideCarTasks.TaskService t, SideCarTasks.TaskItem x) => new
    {
        row = TaskRow(t, x),
        details = x.Details,
        link = x.Link,
        linkLabel = x.LinkLabel,
        version = x.Version,
        needsDecision = t.NeedsDecision(x),
        rolloverPaused = x.RolloverPaused,
        rolloverCount = x.RolloverCount,
        question = x.History.FirstOrDefault(e => e.Id == x.PendingQuestionId)?.Text,
        deliverable = x.Deliverable.Current is { } c
            ? new { number = c.Number, author = c.Author.ToString(), at = c.At.ToString("MMM d h:mm tt"), content = c.Content } : null,
        pendingRevision = x.Deliverable.PendingRevision?.Content,
        history = Enumerable.Reverse(x.History).Take(30).Select(e => new
        {
            id = e.Id,
            at = e.At.ToString("MMM d h:mm tt"),
            author = e.Author.ToString(),
            kind = e.Kind.ToString(),
            text = e.Text,
            canUndo = e.Rollover is { Undone: false } r && r.VersionAfter == x.Version,
            mention = e.Mention,   // your @SideCar note: queued | working | done | failed
            replyTo = e.ReplyTo,   // SideCar's reply to that note
        }),
    };

    private async Task ChatSessionAsync(WebSocket ws, CancellationToken ct)
    {
        var agent = _deps.Agent;
        var outbox = Channel.CreateUnbounded<string>();
        var myIds = new HashSet<string>();
        void Forward(string id, object msg) { lock (myIds) if (!myIds.Contains(id)) return; outbox.Writer.TryWrite(JsonSerializer.Serialize(msg)); }

        Action<string, string> onDelta = (id, text) => Forward(id, new { type = "delta", id, text });
        Action<string, string> onMessage = (id, text) => Forward(id, new { type = "message", id, text });
        Action<string, string> onTool = (id, name) => Forward(id, new { type = "tool", id, name });
        Action<string> onIdle = id => Forward(id, new { type = "idle", id });
        Action<string?, string> onError = (id, message) =>
        {
            if (id is null) outbox.Writer.TryWrite(JsonSerializer.Serialize(new { type = "error", message }));
            else Forward(id, new { type = "error", id, message });
        };

        if (agent is not null)
        {
            agent.Delta += onDelta; agent.Message += onMessage; agent.ToolStarted += onTool;
            agent.Idle += onIdle; agent.Error += onError;
        }

        var sender = Task.Run(async () =>
        {
            await foreach (var json in outbox.Reader.ReadAllAsync(ct))
                await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);
        }, ct);

        try
        {
            var buffer = new byte[16 * 1024];
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(buffer, ct);
                    if (r.MessageType == WebSocketMessageType.Close)
                    {
                        await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                        return;
                    }
                    ms.Write(buffer, 0, r.Count);
                } while (!r.EndOfMessage);

                var msg = JsonNode.Parse(ms.ToArray());
                var type = (string?)msg?["type"];
                if (agent is null)
                {
                    outbox.Writer.TryWrite(JsonSerializer.Serialize(new { type = "error", message = "The assistant isn't configured on the kiosk." }));
                    continue;
                }
                if (type == "chat")
                {
                    var text = (string?)msg?["text"] ?? "";
                    var attachments = ShareService.Ids(msg?["attachments"]).Where(Attachments.IsValidId).ToList();
                    // A saved chat (its own session, kept in Chats) and Local / Cloud; older apps send neither.
                    var conversation = ChatStore.IsValidId((string?)msg?["conversation"]) ? (string?)msg?["conversation"] : null;
                    var local = conversation is not null && (string?)msg?["model"] == "local";
                    var source = conversation is null ? null : ChatStore.CleanSource(msg?["source"] is JsonValue sv && sv.TryGetValue<string>(out var src) ? src : null);
                    try
                    {
                        // Register the id before sending so no early reply chunk is missed.
                        var id = "p" + Guid.NewGuid().ToString("N")[..7];
                        lock (myIds) myIds.Add(id);
                        outbox.Writer.TryWrite(JsonSerializer.Serialize(new { type = "accepted", id }));
                        if (local && agent.Local is { Running: false })
                            outbox.Writer.TryWrite(JsonSerializer.Serialize(new { type = "tool", id, name = "starting_local_model" }));
                        if (attachments.Count > 0 && Share is { } share)
                        {
                            // Look at the pictures first (a few seconds); the chip shows it's happening.
                            outbox.Writer.TryWrite(JsonSerializer.Serialize(new { type = "tool", id, name = "look_at_image" }));
                            var (message, said) = await share.ComposeAsync(text, attachments, ct);
                            await agent.SendChatAsync(message, ct, id, userText: said, conversation: conversation, local: local, attachments: attachments, source: source);
                        }
                        else await agent.SendChatAsync(text, ct, id, conversation: conversation, local: local, source: source);
                    }
                    catch (Exception ex)
                    {
                        outbox.Writer.TryWrite(JsonSerializer.Serialize(new { type = "error", message = ex.Message }));
                    }
                }
                else if (type == "end_conversation")
                {
                    var conversation = ChatStore.IsValidId((string?)msg?["conversation"]) ? (string?)msg?["conversation"] : null;
                    await agent.EndConversationAsync(conversation);
                }
            }
        }
        catch (Exception) when (ct.IsCancellationRequested || ws.State != WebSocketState.Open) { }
        finally
        {
            if (agent is not null)
            {
                agent.Delta -= onDelta; agent.Message -= onMessage; agent.ToolStarted -= onTool;
                agent.Idle -= onIdle; agent.Error -= onError;
            }
            outbox.Writer.TryComplete();
            try { await sender; } catch (Exception) { }
        }
    }

    // ---- Auth -------------------------------------------------------------------------------

    private async Task RequireKey(HttpContext ctx, Func<Task> next)
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        var presented = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..] : "";
        var ok = presented.Length > 0 && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(Key));
        if (!ok)
        {
            ctx.Response.StatusCode = 401;
            return;
        }
        await next();
    }

    private static string LoadOrCreateKey()
    {
        if (File.Exists(KeyPath) && File.ReadAllText(KeyPath).Trim() is { Length: >= 32 } existing) return existing;
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath)!);
        File.WriteAllText(KeyPath, key);
        return key;
    }

    // ---- TLS certificate ------------------------------------------------------------------

    private static X509Certificate2 LoadOrCreateCertificate()
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        var existing = store.Certificates
            .Find(X509FindType.FindBySubjectDistinguishedName, CertSubject, validOnly: false)
            .OfType<X509Certificate2>()
            .Where(c => c.HasPrivateKey && c.NotAfter > DateTime.Now.AddDays(30))
            .OrderByDescending(c => c.NotAfter)
            .FirstOrDefault();
        if (existing is not null) return existing;

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest(CertSubject, key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(Environment.MachineName);
        san.AddDnsName("localhost");
        if (LocalIPv4() is { } ip) san.AddIpAddress(IPAddress.Parse(ip));
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var created = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(5));

        // Re-import so the private key is persisted with the certificate in the user's store.
        var persisted = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null,
            X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.UserKeySet);
        persisted.FriendlyName = "SideCar Kiosk Gateway";
        store.Add(persisted);
        return persisted;
    }

    /// <summary>The PC's home-network IPv4 address (the one with a default gateway).</summary>
    private static string? LocalIPv4() =>
        System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
            .Select(n => n.GetIPProperties())
            .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork))
            .SelectMany(p => p.UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
            ?.ToString();

    /// <summary>This PC's Tailscale IPv4 (CGNAT range 100.64.0.0/10), or null if Tailscale isn't up.</summary>
    private static string? TailscaleIPv4() =>
        System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                                 && a.GetAddressBytes() is [100, var b, _, _] && b >= 64 && b <= 127)
            ?.ToString();

    private Task<T> OnUiAsync<T>(Func<T> fn)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_deps.Ui.TryEnqueue(() => { try { tcs.SetResult(fn()); } catch (Exception ex) { tcs.SetException(ex); } }))
            tcs.SetException(new InvalidOperationException("UI thread unavailable"));
        return tcs.Task;
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
    }
}
