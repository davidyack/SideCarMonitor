using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SideCarDesk.Services;

/// <summary>
/// Keeps the desk's working copy of the notes (<see cref="NoteStore"/>) in step with the kiosk's master copy
/// (<c>/api/notes</c>). It's a three-way sync, safe to stop and retry at any point: for every note (by id) and
/// folder (by path) it compares the local copy, the kiosk's copy, and what both looked like after the last sync
/// (<c>notes-sync.json</c>), then sends or fetches only what changed on one side.
/// <list type="bullet">
/// <item>Changed here: saved to the kiosk with the version it started from. Changed on both sides: the kiosk keeps
/// the desk's text as a "(conflict from desk)" note and this copy takes the kiosk's text, so nothing is lost.</item>
/// <item>Renamed or moved here: done on the kiosk; there: done here. Both: the kiosk wins.</item>
/// <item>Deleted here: deleted on the kiosk (its trash), unless it changed there, then it comes back. Deleted there:
/// deleted here (local trash), unless it changed here, then it's sent back.</item>
/// <item>Folders are made on either side as needed, and removed only once they hold no notes.</item>
/// <item>Pasted images in a note's <c>assets</c> folder go along with it.</item>
/// </list>
/// Runs at start, a few seconds after any local change, every 2 minutes, and when the kiosk comes back in reach.
/// On first run, notes from the old <c>Documents\SideCar Notes</c> are copied in (and then uploaded).
/// </summary>
public sealed class NoteSync : IDisposable
{
    private const string Device = "desk";

    private sealed record NoteState(string Path, string Version, string LocalHash);

    private sealed class State
    {
        public Dictionary<string, NoteState> Notes { get; set; } = [];
        /// <summary>Folder path → its own private flag.</summary>
        public Dictionary<string, bool> Folders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public DateTime? LastSync { get; set; }
    }

    private sealed record Remote(Dictionary<string, (string Path, string Version)> Notes, Dictionary<string, bool> Folders);
    private sealed record Local(Dictionary<string, (string Path, string Hash)> Notes, Dictionary<string, bool> Folders);

    private static readonly string StatePath = Path.Combine(PairingStore.Folder, "notes-sync.json");
    private static readonly string MigratedFlag = Path.Combine(PairingStore.Folder, "notes-migrated.txt");

    private readonly KioskClient _client;
    private readonly SemaphoreSlim _running = new(1, 1);
    private readonly FileSystemWatcher _watcher;
    private readonly System.Threading.Timer _timer;
    private readonly System.Threading.Timer _soon;
    private State _state;
    private DateTime _quietUntil;
    private bool _again;

    public NoteStore Store { get; }

    /// <summary>A short line for the notes page ("Synced with the kiosk 3:42 PM").</summary>
    public string Status { get; private set; } = "Not synced yet";
    public event Action? StatusChanged;

    /// <summary>Local files changed by a sync (the page redraws).</summary>
    public event Action? Changed;

    /// <summary>A note was moved or renamed here by a sync (old full path, new full path).</summary>
    public event Action<string, string>? Moved;

    /// <summary>A note was changed here and elsewhere in a way that needs you (a message to show).</summary>
    public event Action<string>? Conflict;

    public NoteSync(KioskClient client, NoteStore? store = null)
    {
        _client = client;
        Store = store ?? new NoteStore();
        CopyOldNotes();
        _state = LoadState();
        _watcher = new FileSystemWatcher(Store.Root) { IncludeSubdirectories = true };
        FileSystemEventHandler changed = (_, e) =>
        {
            if (DateTime.UtcNow < _quietUntil || e.FullPath.EndsWith(".saving") || e.FullPath.Contains($"\\{NoteStore.Trash}")) return;
            SyncSoon();
        };
        _watcher.Created += changed;
        _watcher.Changed += changed;
        _watcher.Deleted += changed;
        _watcher.Renamed += (s, e) => changed(s, e);
        _watcher.EnableRaisingEvents = true;
        _soon = new System.Threading.Timer(_ => _ = SyncAsync());
        // A fallback: changes on the kiosk normally arrive through WatchKioskAsync within a second or two.
        _timer = new System.Threading.Timer(_ => _ = SyncAsync(), null, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(10));
        _ = Task.Run(() => WatchKioskAsync(_stop.Token));
    }

    private readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// Waits on the kiosk (<c>/api/notes/wait</c>, a long poll answered as soon as anything in its notes changes)
    /// and syncs right away, so edits from the phone or another PC show up here within a second or two.
    /// </summary>
    private async Task WatchKioskAsync(CancellationToken ct)
    {
        long seen = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var (status, node) = await _client.SendLiveAsync(HttpMethod.Get, $"/api/notes/wait?since={seen}", ct: ct);
                if (status >= 400 || node?["stamp"] is not JsonValue v || !v.TryGetValue<long>(out var stamp))
                {
                    await Task.Delay(TimeSpan.FromMinutes(1), ct); // an older kiosk without it: the timer still syncs
                    continue;
                }
                if (stamp != seen)
                {
                    var first = seen == 0;
                    seen = stamp;
                    if (!first) await SyncAsync();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception) { await Task.Delay(TimeSpan.FromSeconds(15), ct).ContinueWith(_ => { }); }
        }
    }

    /// <summary>Syncs in a few seconds (typing keeps pushing it back).</summary>
    public void SyncSoon() => _soon.Change(TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);

    public void Dispose()
    {
        _stop.Cancel();
        _watcher.Dispose();
        _timer.Dispose();
        _soon.Dispose();
    }

    private void SetStatus(string text)
    {
        Status = text;
        StatusChanged?.Invoke();
    }

    /// <summary>One sync. If one is already running, another runs right after it.</summary>
    public async Task SyncAsync()
    {
        if (!await _running.WaitAsync(0)) { _again = true; return; }
        try
        {
            do
            {
                _again = false;
                var changedHere = await SyncOnceAsync();
                if (changedHere) Changed?.Invoke();
            } while (_again);
        }
        catch (KioskOfflineException)
        {
            SetStatus(_state.LastSync is { } at ? $"Kiosk out of reach · last synced {Ago(at)} · changes sync when it's back" : "Kiosk out of reach · changes sync when it's back");
        }
        catch (Exception ex)
        {
            SetStatus($"Sync problem: {ex.Message}");
        }
        finally { _running.Release(); }
    }

    private static string Ago(DateTime at) => at.Date == DateTime.Today ? at.ToString("h:mm tt") : at.ToString("MMM d h:mm tt");

    // ---- The sync ----

    /// <summary>Returns true when local files changed.</summary>
    private async Task<bool> SyncOnceAsync()
    {
        var remote = await ListRemoteAsync();
        if (remote is null) { SetStatus("The kiosk doesn't keep notes yet (update it)"); return false; }
        var local = ScanLocal();
        var s = _state;
        var touched = false;

        // 1. Folders that are new on one side, and private flags.
        foreach (var (path, own) in local.Folders.OrderBy(f => f.Key.Length))
        {
            if (!s.Folders.ContainsKey(path) && !remote.Folders.ContainsKey(path))
            {
                await PostAsync("/api/notes/folder/new", new JsonObject { ["path"] = path, ["ensure"] = true });
                remote.Folders[path] = false;
            }
        }
        foreach (var (path, _) in remote.Folders.OrderBy(f => f.Key.Length))
            if (!s.Folders.ContainsKey(path) && !local.Folders.ContainsKey(path))
            {
                Quiet(); Directory.CreateDirectory(Full(path)); local.Folders[path] = false; touched = true;
            }
        foreach (var path in local.Folders.Keys.Intersect(remote.Folders.Keys, StringComparer.OrdinalIgnoreCase).ToList())
        {
            bool l = local.Folders[path], r = remote.Folders[path];
            if (l == r) continue;
            var had = s.Folders.TryGetValue(path, out var was);
            if (had && l != was && r == was || !had && l) // changed here (or first sync: private wins)
            {
                await PostAsync("/api/notes/folder/private", new JsonObject { ["path"] = path, ["private"] = l });
                remote.Folders[path] = l;
            }
            else { Quiet(); Store.SetPrivate(Full(path), r); local.Folders[path] = r; touched = true; }
        }

        // 2. Notes.
        var ids = local.Notes.Keys.Union(remote.Notes.Keys).Union(s.Notes.Keys).ToList();
        var next = new Dictionary<string, NoteState>();
        foreach (var id in ids)
        {
            var inL = local.Notes.TryGetValue(id, out var l);
            var inR = remote.Notes.TryGetValue(id, out var r);
            var inS = s.Notes.TryGetValue(id, out var was);
            var result = await SyncNoteAsync(id, inL ? l : null, inR ? r : null, inS ? was : null);
            if (result.Touched) touched = true;
            if (result.State is { } st) next[id] = st;
        }
        s.Notes = next;

        // 3. Folders removed on one side, once they hold no notes.
        var after = await ListRemoteAsync() ?? remote;
        var localNow = ScanLocal();
        foreach (var path in s.Folders.Keys.OrderByDescending(p => p.Length).ToList())
        {
            var hereL = localNow.Folders.ContainsKey(path);
            var hereR = after.Folders.ContainsKey(path);
            if (!hereL && hereR)
            {
                var r = await PostAsync("/api/notes/folder/delete", new JsonObject { ["path"] = path, ["onlyIfEmpty"] = true });
                if (r?["deleted"]?.GetValue<bool>() == true) after.Folders.Remove(path);
            }
            else if (hereL && !hereR)
            {
                var dir = Full(path);
                if (!Directory.EnumerateFiles(dir, "*.md", SearchOption.AllDirectories).Any())
                {
                    Quiet();
                    try { Store.Delete(dir, isFolder: true); localNow.Folders.Remove(path); touched = true; } catch (IOException) { }
                }
            }
        }
        // Local folders still missing on the kiosk (made after step 1, or restored notes need them) come next round.
        s.Folders = new Dictionary<string, bool>(
            localNow.Folders.Where(f => after.Folders.ContainsKey(f.Key)).ToDictionary(f => f.Key, f => f.Value), StringComparer.OrdinalIgnoreCase);
        s.LastSync = DateTime.Now;
        SaveState();
        SetStatus($"Synced with the kiosk {Ago(DateTime.Now)}");
        return touched;
    }

    private sealed record NoteResult(NoteState? State, bool Touched);

    private async Task<NoteResult> SyncNoteAsync(string id, (string Path, string Hash)? l, (string Path, string Version)? r, NoteState? was)
    {
        // Only here.
        if (l is { } lo && r is null)
        {
            if (was is not null && lo.Hash == was.LocalHash)
            {
                // Deleted on the kiosk and unchanged here: delete here too.
                Quiet();
                Store.Delete(Full(lo.Path), isFolder: false);
                return new(null, true);
            }
            // New here (or changed here after the kiosk deleted it): send it, keeping its id.
            return await CreateRemoteAsync(id, lo);
        }
        // Only on the kiosk.
        if (r is { } ro && l is null)
        {
            if (was is not null && ro.Version == was.Version)
            {
                // Deleted here and unchanged there: delete on the kiosk.
                await PostAsync($"/api/notes/{id}/delete", new JsonObject());
                return new(null, false);
            }
            return await PullAsync(id, ro.Path, null);
        }
        if (l is null || r is null) return new(null, false); // gone on both sides

        var (lp, lh) = l.Value;
        var (rp, rv) = r.Value;
        var touched = false;

        // Where it lives.
        var movedHere = was is not null && !SameRel(lp, was.Path);
        var movedThere = was is null ? !SameRel(lp, rp) : !SameRel(rp, was.Path);
        if (!SameRel(lp, rp))
        {
            if (movedHere && !movedThere)
            {
                var node = await MoveRemoteAsync(id, rp, lp);
                rp = Str(node, "path") ?? rp;
                rv = Str(node, "version") ?? rv;
            }
            if (!SameRel(lp, rp)) { lp = MoveLocal(lp, rp); touched = true; }
        }

        // What it says. No record of an earlier sync and the files differ: the header may be all that differs.
        if (was is null && lh != rv)
        {
            var (status, node) = await _client.SendLiveAsync(HttpMethod.Get, $"/api/notes/{id}");
            if (status < 400 && Str(node, "body") == ReadLocal(lp).Body) return new(new NoteState(lp, rv, lh), touched);
        }
        var changedHere = was is null ? lh != rv : lh != was.LocalHash;
        var changedThere = was is null ? lh != rv : rv != was.Version;
        if (changedHere)
        {
            var (body, _) = ReadLocal(lp);
            await UploadImagesAsync(id, lp, body);
            var res = await PostAsync($"/api/notes/{id}/save", new JsonObject
            {
                // First sync of a note on both sides with different text: an unknown base makes the kiosk keep both.
                ["body"] = body, ["baseVersion"] = was?.Version ?? "unknown", ["device"] = Device,
            });
            if (res?["merged"]?.GetValue<bool>() == true)
            {
                // Changed on the kiosk too: it merged both; take the merged text.
                var parts = res["conflicts"]?.GetValue<int>() ?? 0;
                if (parts > 0)
                    Conflict?.Invoke($"\"{Path.GetFileNameWithoutExtension(lp)}\" was also changed elsewhere. Everything was merged, but " +
                        (parts == 1 ? "one part was" : $"{parts} parts were") + " changed both ways: both versions are in the note, marked ⚠, for you to keep one.");
                return await PullAsync(id, Str(res["note"], "path") ?? rp, lp, lh, was);
            }
            if (res?["conflict"]?.GetValue<bool>() == true)
            {
                if (Str(res["conflictCopy"], "title") is { } title)
                    Conflict?.Invoke($"A note was also changed elsewhere, so your edit was kept as \"{title}\".");
                var copy = res["conflictCopy"];
                if (Str(copy, "id") is { } cid && Str(copy, "path") is { } cpath) await PullAsync(cid, cpath, null);
                return await PullAsync(id, rp, lp, lh, was);
            }
            if (Str(res?["note"], "version") is { } v) return new(new NoteState(lp, v, HashOf(lp)), touched);
            return new(was, touched);
        }
        if (changedThere) return await PullAsync(id, rp, lp, lh, was);
        return new(new NoteState(lp, rv, lh), touched);
    }

    private async Task<NoteResult> CreateRemoteAsync(string id, (string Path, string Hash) l)
    {
        var (body, header) = ReadLocal(l.Path);
        var folder = FolderOf(l.Path);
        if (folder.Length > 0) await PostAsync("/api/notes/folder/new", new JsonObject { ["path"] = folder, ["ensure"] = true });
        var res = await PostAsync("/api/notes", new JsonObject
        {
            ["id"] = id, ["folder"] = folder, ["title"] = Path.GetFileNameWithoutExtension(l.Path), ["body"] = body,
            ["created"] = header.GetValueOrDefault("created"),
        });
        var path = Str(res?["note"], "path") ?? l.Path;
        var version = Str(res?["note"], "version") ?? "";
        await UploadImagesAsync(id, l.Path, body); // images are saved next to the note, so after it exists
        // A resend finds the note already there (the kiosk returns it as it is): make sure it has this text.
        // The kiosk skips a save whose text it already has.
        var saved = await PostAsync($"/api/notes/{id}/save", new JsonObject { ["body"] = body, ["baseVersion"] = version, ["device"] = Device });
        if (saved?["conflict"]?.GetValue<bool>() == true) return await PullAsync(id, path, l.Path, l.Hash);
        var touched = false;
        var lp = l.Path;
        if (!SameRel(lp, path)) { lp = MoveLocal(lp, path); touched = true; }
        return new(new NoteState(lp, Str(saved?["note"], "version") ?? version, HashOf(lp)), touched);
    }

    /// <summary>Takes the kiosk's copy of a note into <paramref name="remotePath"/> (moving the local file there first).</summary>
    private async Task<NoteResult> PullAsync(string id, string remotePath, string? localPath, string? expectHash = null, NoteState? keep = null)
    {
        var (status, node) = await _client.SendLiveAsync(HttpMethod.Get, $"/api/notes/{id}");
        if (status == 404) return new(null, false);
        if (status >= 400 || node is null) throw new InvalidOperationException($"couldn't read a note (HTTP {status})");
        // Edited here since the scan (typing): leave it, the next round sends it.
        if (localPath is not null && expectHash is not null && File.Exists(Full(localPath)) && HashOf(localPath) != expectHash)
        {
            _again = true;
            return new(keep, false);
        }
        var version = Str(node["note"], "version") ?? "";
        var path = Str(node["note"], "path") ?? remotePath;
        var body = Str(node, "body") ?? "";
        var header = (node["header"] as JsonObject)?.Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value?.ToString() ?? "")).ToList() ?? [];
        if (!header.Any(h => h.Key == "id")) header.Insert(0, new("id", id));

        Quiet();
        if (localPath is not null && !SameRel(localPath, path)) localPath = MoveLocal(localPath, path);
        var full = Full(localPath ?? path);
        if (localPath is null && File.Exists(full)) full = Full(UniqueRel(path));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var note = new NoteFile { Path = full, Id = id, Header = header, Body = body };
        Store.Save(note, body);
        await DownloadImagesAsync(Rel(full), body);
        return new(new NoteState(Rel(full), version, HashOf(Rel(full))), true);
    }

    /// <summary>Moves/renames the kiosk's note to match a local move; returns the kiosk's note after.</summary>
    private async Task<JsonNode?> MoveRemoteAsync(string id, string remotePath, string localPath)
    {
        JsonNode? note = null;
        var folder = FolderOf(localPath);
        if (!string.Equals(FolderOf(remotePath), folder, StringComparison.OrdinalIgnoreCase))
        {
            if (folder.Length > 0) await PostAsync("/api/notes/folder/new", new JsonObject { ["path"] = folder, ["ensure"] = true });
            note = (await PostAsync($"/api/notes/{id}/move", new JsonObject { ["folder"] = folder }))?["note"];
        }
        var title = Path.GetFileNameWithoutExtension(localPath);
        if (!string.Equals(Path.GetFileNameWithoutExtension(Str(note, "path") ?? remotePath), title, StringComparison.Ordinal))
            note = (await PostAsync($"/api/notes/{id}/rename", new JsonObject { ["title"] = title }))?["note"] ?? note;
        return note;
    }

    // ---- Images ----

    private static IEnumerable<string> ImageLinks(string body) =>
        Regex.Matches(body, @"\]\((assets/[^)\s]+)").Select(m => Uri.UnescapeDataString(m.Groups[1].Value)).Distinct();

    private async Task UploadImagesAsync(string id, string notePath, string body)
    {
        foreach (var link in ImageLinks(body))
        {
            var file = Path.Combine(Path.GetDirectoryName(Full(notePath))!, link.Replace('/', '\\'));
            if (!File.Exists(file)) continue;
            var bytes = await File.ReadAllBytesAsync(file);
            var name = Path.GetFileName(file);
            var mime = Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", ".svg" => "image/svg+xml", _ => "image/png",
            };
            await _client.SendLiveAsync(HttpMethod.Post, $"/api/notes/{id}/image?name={Uri.EscapeDataString(name)}", () =>
            {
                var c = new ByteArrayContent(bytes);
                c.Headers.ContentType = new MediaTypeHeaderValue(mime);
                return c;
            });
        }
    }

    private async Task DownloadImagesAsync(string notePath, string body)
    {
        var folder = FolderOf(notePath);
        foreach (var link in ImageLinks(body))
        {
            var file = Path.Combine(Path.GetDirectoryName(Full(notePath))!, link.Replace('/', '\\'));
            if (File.Exists(file)) continue;
            try
            {
                var bytes = await _client.GetBytesAsync($"/api/notes/file?path={Uri.EscapeDataString(folder.Length > 0 ? $"{folder}/{link}" : link)}");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllBytesAsync(file, bytes);
            }
            catch (InvalidOperationException) { /* not on the kiosk */ }
        }
    }

    // ---- Kiosk calls ----

    private async Task<Remote?> ListRemoteAsync()
    {
        var (status, node) = await _client.SendLiveAsync(HttpMethod.Get, "/api/notes");
        if (status >= 400 && status != 404) throw new InvalidOperationException($"the kiosk returned HTTP {status}");
        if (status == 404 || node?["available"]?.GetValue<bool>() != true) return null;
        var notes = new Dictionary<string, (string, string)>();
        foreach (var n in node["notes"]?.AsArray() ?? [])
            if (Str(n, "id") is { } id) notes[id] = (Str(n, "path") ?? "", Str(n, "version") ?? "");
        var folders = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in node["folders"]?.AsArray() ?? [])
            if (Str(f, "path") is { } p) folders[p] = f?["own"]?.GetValue<bool>() == true;
        return new Remote(notes, folders);
    }

    private async Task<JsonNode?> PostAsync(string path, JsonObject body)
    {
        var json = body.ToJsonString();
        var (status, node) = await _client.SendLiveAsync(HttpMethod.Post, path, () => new StringContent(json, Encoding.UTF8, "application/json"));
        if (status == 404) return null;
        if (status >= 400) throw new InvalidOperationException(Str(node, "error") ?? $"the kiosk returned HTTP {status}");
        return node;
    }

    // ---- Local files ----

    /// <summary>Every local note (id → path, hash) and folder (path → own private flag). Notes without an id get
    /// one; a copied note (same id twice) keeps it where the last sync saw it and the copy gets a new one.</summary>
    private Local ScanLocal()
    {
        var notes = new Dictionary<string, (string Path, string Hash)>();
        var folders = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        void Walk(string dir)
        {
            if (dir != Store.Root) folders[Rel(dir)] = Store.IsOwnPrivate(dir);
            foreach (var f in Directory.EnumerateFiles(dir, "*.md"))
            {
                try
                {
                    var rel = Rel(f);
                    var note = Store.Read(f);
                    if (note.IdIsNew) { Quiet(); Store.Save(note, note.Body); } // give it its id on disk
                    if (notes.TryGetValue(note.Id, out var other))
                    {
                        // Same id twice (a copied file): the one where the last sync saw it keeps the id.
                        var thisKeeps = _state.Notes.TryGetValue(note.Id, out var st) && SameRel(st.Path, rel);
                        var loser = thisKeeps ? other.Path : rel;
                        var fresh = GiveNewId(loser);
                        notes[fresh] = (loser, HashOf(loser));
                        if (!thisKeeps) continue;
                    }
                    notes[note.Id] = (rel, HashOf(rel));
                }
                catch (IOException) { /* being written; next round */ }
            }
            foreach (var d in Directory.EnumerateDirectories(dir))
            {
                var n = Path.GetFileName(d);
                if (n.StartsWith('.') || n.Equals(NoteStore.Assets, StringComparison.OrdinalIgnoreCase)) continue;
                Walk(d);
            }
        }
        Walk(Store.Root);
        return new Local(notes, folders);
    }

    private string GiveNewId(string rel)
    {
        var n = Store.Read(Full(rel));
        var fresh = "n_" + Guid.NewGuid().ToString("N")[..12];
        var i = n.Header.FindIndex(h => h.Key == "id");
        if (i >= 0) n.Header[i] = new("id", fresh); else n.Header.Insert(0, new("id", fresh));
        Quiet();
        Store.Save(new NoteFile { Path = n.Path, Id = fresh, Header = n.Header, Body = n.Body }, n.Body);
        return fresh;
    }

    private (string Body, Dictionary<string, string> Header) ReadLocal(string rel)
    {
        var n = Store.Read(Full(rel));
        return (n.Body, n.Header.GroupBy(h => h.Key).ToDictionary(g => g.Key, g => g.First().Value));
    }

    /// <summary>Moves a local note to another relative path (making folders, avoiding taken names); returns where it went.</summary>
    private string MoveLocal(string from, string to)
    {
        var src = Full(from);
        if (!File.Exists(src)) return from;
        var targetRel = File.Exists(Full(to)) ? UniqueRel(to) : to;
        var dst = Full(targetRel);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        // Bring the pasted images it uses.
        foreach (var link in ImageLinks(File.ReadAllText(src)))
        {
            var a = Path.Combine(Path.GetDirectoryName(src)!, link.Replace('/', '\\'));
            var b = Path.Combine(Path.GetDirectoryName(dst)!, link.Replace('/', '\\'));
            if (File.Exists(a) && !File.Exists(b)) { Directory.CreateDirectory(Path.GetDirectoryName(b)!); File.Copy(a, b); }
        }
        Quiet();
        File.Move(src, dst);
        Moved?.Invoke(src, dst);
        return targetRel;
    }

    private string UniqueRel(string rel)
    {
        var folder = FolderOf(rel);
        var name = Path.GetFileNameWithoutExtension(rel);
        for (var i = 2; ; i++)
        {
            var candidate = (folder.Length > 0 ? folder + "/" : "") + $"{name} {i}.md";
            if (!File.Exists(Full(candidate))) return candidate;
        }
    }

    private string HashOf(string rel) => NoteStore.Hash(File.ReadAllBytes(Full(rel)));

    private string Full(string rel) => Path.Combine(Store.Root, rel.Replace('/', '\\'));

    private string Rel(string full)
    {
        var rel = Path.GetRelativePath(Store.Root, full);
        return rel == "." ? "" : rel.Replace('\\', '/');
    }

    private static string FolderOf(string rel) => rel.Contains('/') ? rel[..rel.LastIndexOf('/')] : "";

    private static bool SameRel(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string? Str(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>Our own file changes shouldn't start another sync.</summary>
    private void Quiet() => _quietUntil = DateTime.UtcNow.AddSeconds(2);

    // ---- Saved state and the one-time copy ----

    private static State LoadState()
    {
        try { return File.Exists(StatePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    private void SaveState()
    {
        var tmp = StatePath + ".saving";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_state));
        File.Move(tmp, StatePath, overwrite: true);
    }

    /// <summary>Copies notes from the old Documents\SideCar Notes into the working copy once (the old folder stays).</summary>
    private void CopyOldNotes()
    {
        if (File.Exists(MigratedFlag)) return;
        try
        {
            if (Directory.Exists(NoteStore.OldRoot))
            {
                foreach (var file in Directory.EnumerateFiles(NoteStore.OldRoot, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(NoteStore.OldRoot, file);
                    if (rel.Split('\\').Any(p => p == NoteStore.Trash) || file.EndsWith(".saving")) continue;
                    var dst = Path.Combine(Store.Root, rel);
                    if (File.Exists(dst)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    File.Copy(file, dst);
                }
            }
            File.WriteAllText(MigratedFlag, $"Copied from {NoteStore.OldRoot} on {DateTime.Now:o}\n");
        }
        catch (IOException) { /* try again next start */ }
    }
}
