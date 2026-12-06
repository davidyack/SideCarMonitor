using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SideCarMonitor.Services;

/// <summary>
/// The master copy of SideCar's notes, kept on the kiosk (default <c>D:\Dropbox\SideCar\Notes</c>, setting
/// <c>notes.folder</c>, so Dropbox backs it up). Same format as the desk and phone apps: Markdown files in real
/// folders, each starting with a short header (<c>id</c>, <c>created</c>) that keeps a note's identity through
/// renames and moves. A folder is private when it (or one above it) has <c>.folder.json</c> <c>{"private": true}</c>;
/// private notes sync but the assistant must never see them. Deleted items go to <c>.trash</c>, pasted images to an
/// <c>assets</c> folder next to the note.
/// <para>
/// Clients refer to notes by id and to folders by path relative to the root ("" or "Work/Projects"). A note's
/// <c>version</c> is a hash of the file, so an edit made anywhere (another PC through Dropbox included) changes it.
/// A save names the version it started from; if the note changed since, the save is kept as a separate
/// "(conflict from ...)" note instead of overwriting.
/// </para>
/// Temporary files are named <c>~$...tmp</c>, which Dropbox doesn't upload.
/// </summary>
public sealed class NoteStore
{
    public const string Trash = ".trash", Assets = "assets", FolderMeta = ".folder.json", History = ".history";
    private const int HistoryKept = 50;

    public sealed record NoteInfo(string Id, string Path, string Folder, string Title, string Version,
        DateTime Modified, string? Created, bool Private, long Size);

    public sealed record NoteContent(NoteInfo Info, List<KeyValuePair<string, string>> Header, string Body);

    /// <summary>The outcome of a save: saved, merged with changes made since its base version (Conflicts = places
    /// where both versions are kept in the note for you to pick), or, if that base version is unknown, kept as a
    /// separate conflict copy.</summary>
    public sealed record SaveResult(NoteInfo Note, bool Conflict, NoteInfo? ConflictCopy, bool Merged = false, int Conflicts = 0);

    private sealed record Cached(DateTime Mtime, long Size, string Id, string Version, string? Created);

    private readonly object _gate = new();
    private readonly Dictionary<string, Cached> _cache = new(StringComparer.OrdinalIgnoreCase);

    public string Root { get; }

    public NoteStore(string root)
    {
        Root = System.IO.Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        _bumpSoon = new System.Threading.Timer(_ => Bump());
        // Any change in the folder (through the API, or Dropbox bringing an edit from another PC) bumps the stamp.
        _watcher = new FileSystemWatcher(Root) { IncludeSubdirectories = true, InternalBufferSize = 64 * 1024 };
        FileSystemEventHandler changed = (_, e) =>
        {
            var rel = e.FullPath[Math.Min(e.FullPath.Length, Root.Length)..];
            if (rel.Contains($"\\{History}") || rel.Contains("\\~$")) return; // history copies and temp files aren't changes
            _bumpSoon.Change(400, Timeout.Infinite); // a burst of events (one save is several) counts once
        };
        _watcher.Created += changed;
        _watcher.Changed += changed;
        _watcher.Deleted += changed;
        _watcher.Renamed += (s, e) => changed(s, e);
        _watcher.Error += (_, _) => Bump();
        _watcher.EnableRaisingEvents = true;
    }

    // ---- Change stamp (clients wait on it instead of polling) ----

    private readonly FileSystemWatcher _watcher;
    private readonly System.Threading.Timer _bumpSoon;
    private long _stamp = DateTime.UtcNow.Ticks; // differs after a kiosk restart, so clients resync then
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Changes whenever anything in the notes folder changes.</summary>
    public long Stamp => Interlocked.Read(ref _stamp);

    private void Bump()
    {
        Interlocked.Increment(ref _stamp);
        Interlocked.Exchange(ref _changed, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
    }

    /// <summary>Returns the stamp as soon as it differs from <paramref name="since"/>, or after <paramref name="timeout"/>.</summary>
    public async Task<long> WaitForChangeAsync(long since, TimeSpan timeout, CancellationToken ct)
    {
        var changed = Volatile.Read(ref _changed).Task; // taken before the check, so a change in between isn't missed
        if (Stamp != since) return Stamp;
        try { await changed.WaitAsync(timeout, ct); } catch (TimeoutException) { } catch (OperationCanceledException) { }
        return Stamp;
    }

    // ---- Listing ----

    /// <summary>Every folder and note. Notes made outside the app get an id; duplicated ids (a Dropbox
    /// "conflicted copy" carries the original's header) get a new one.</summary>
    public (List<(string Path, bool Private)> Folders, List<NoteInfo> Notes) List()
    {
        lock (_gate)
        {
            var folders = new List<(string, bool)>();
            var notes = new List<NoteInfo>();
            Walk(Root, false, folders, notes);
            // The same id twice: the original keeps it (not a "conflicted copy", else the oldest file); copies get new ids.
            foreach (var dupes in notes.GroupBy(n => n.Id).Where(g => g.Count() > 1).ToList())
            {
                var keep = dupes.OrderBy(n => n.Title.Contains("conflicted copy", StringComparison.OrdinalIgnoreCase))
                                .ThenBy(n => File.GetCreationTimeUtc(Full(n.Path))).First();
                foreach (var n in dupes.Where(n => n != keep))
                {
                    var path = Full(n.Path);
                    var c = ReadFile(path);
                    SetHeader(c.Header, "id", NewId());
                    Write(path, c.Header, c.Body);
                    notes[notes.IndexOf(n)] = Info(path, n.Private);
                }
            }
            foreach (var gone in _cache.Keys.Where(k => !File.Exists(k)).ToList()) _cache.Remove(gone);
            return (folders, notes);
        }
    }

    private void Walk(string dir, bool parentPrivate, List<(string, bool)> folders, List<NoteInfo> notes)
    {
        var isPrivate = parentPrivate || OwnPrivate(dir);
        if (dir != Root) folders.Add((Rel(dir), isPrivate));
        foreach (var f in Directory.EnumerateFiles(dir, "*.md").Order(StringComparer.OrdinalIgnoreCase))
        {
            try { notes.Add(Info(f, isPrivate)); }
            catch (IOException) { /* being written (e.g. by Dropbox); next listing gets it */ }
        }
        foreach (var d in Directory.EnumerateDirectories(dir).Where(d => !Skip(d)).Order(StringComparer.OrdinalIgnoreCase))
            Walk(d, isPrivate, folders, notes);
    }

    private string Full(string rel) => System.IO.Path.Combine(Root, rel.Replace('/', '\\'));

    /// <summary>Moves a file or folder, retrying for a few seconds while Dropbox has it open (it syncs new items).</summary>
    private static void MoveItem(string from, string to, bool isFolder)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (isFolder) Directory.Move(from, to); else File.Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
            {
                Thread.Sleep(500);
            }
        }
    }

    private static bool Skip(string dir) =>
        System.IO.Path.GetFileName(dir) is var n && (n.StartsWith('.') || n.Equals(Assets, StringComparison.OrdinalIgnoreCase));

    /// <summary>A note's details, from the cache when the file hasn't changed.</summary>
    private NoteInfo Info(string path, bool isPrivate)
    {
        var fi = new FileInfo(path);
        if (!_cache.TryGetValue(path, out var c) || c.Mtime != fi.LastWriteTimeUtc || c.Size != fi.Length)
        {
            var raw = File.ReadAllBytes(path);
            var (header, body) = Parse(Encoding.UTF8.GetString(raw));
            if (Get(header, "id") is not { } hid || !ValidId(hid)) // made outside the app, or an odd hand-typed id
            {
                header.RemoveAll(h => h.Key == "id");
                header.Insert(0, new("id", NewId()));
                if (Get(header, "created") is null) header.Insert(1, new("created", fi.CreationTimeUtc.ToString("o")));
                Write(path, header, body);
                fi.Refresh();
                raw = File.ReadAllBytes(path);
            }
            c = new Cached(fi.LastWriteTimeUtc, fi.Length, Get(header, "id")!, Hash(raw), Get(header, "created"));
            _cache[path] = c;
            KeepVersion(c.Id, c.Version, raw);
        }
        return new NoteInfo(c.Id, Rel(path), Rel(System.IO.Path.GetDirectoryName(path)!),
            System.IO.Path.GetFileNameWithoutExtension(path), c.Version, c.Mtime, c.Created, isPrivate, c.Size);
    }

    private string? PathOf(string id)
    {
        var hit = _cache.FirstOrDefault(kv => kv.Value.Id == id).Key;
        if (hit is not null && File.Exists(hit) && _cache[hit].Mtime == File.GetLastWriteTimeUtc(hit)) return hit;
        List(); // refresh the index
        hit = _cache.FirstOrDefault(kv => kv.Value.Id == id).Key;
        return hit is not null && File.Exists(hit) ? hit : null;
    }

    // ---- Notes ----

    public NoteContent? Read(string id)
    {
        lock (_gate)
        {
            if (PathOf(id) is not { } path) return null;
            var c = ReadFile(path);
            return new NoteContent(Info(path, IsPrivate(System.IO.Path.GetDirectoryName(path)!)), c.Header, c.Body);
        }
    }

    /// <summary>Makes a note. A client that made it offline passes its own <paramref name="id"/>; making the same id
    /// again returns the existing note.</summary>
    public NoteInfo Create(string folder, string title, string body, string? id = null, string? created = null)
    {
        lock (_gate)
        {
            if (id is not null && !ValidId(id)) throw new ArgumentException("That note id isn't valid.");
            if (id is not null && PathOf(id) is { } existing) return Info(existing, IsPrivate(System.IO.Path.GetDirectoryName(existing)!));
            var dir = Abs(folder, mustExist: true);
            var path = Unique(dir, Clean(title), ".md");
            Write(path, [new("id", id ?? NewId()), new("created", created ?? DateTime.UtcNow.ToString("o"))], body);
            return Info(path, IsPrivate(dir));
        }
    }

    /// <summary>
    /// Saves a note's body. If the note changed since <paramref name="baseVersion"/>, the two are merged
    /// (<see cref="SideCarTasks.TextMerge"/>, using that version from <c>.history</c>): changes to different
    /// paragraphs or words both stay, and only the same words changed two ways are kept side by side in the note.
    /// If the base version isn't in the history (a first sync), the new text goes into a separate
    /// "Title (conflict from device)" note and the note itself is left as it is.
    /// </summary>
    public SaveResult? Save(string id, string body, string? baseVersion, string? device)
    {
        lock (_gate)
        {
            if (PathOf(id) is not { } path) return null;
            var dir = System.IO.Path.GetDirectoryName(path)!;
            var isPrivate = IsPrivate(dir);
            var current = Info(path, isPrivate);
            var c = ReadFile(path);
            if (c.Body == body) return new SaveResult(current, false, null);
            var who = string.IsNullOrWhiteSpace(device) ? "another device" : device.Trim();
            if (baseVersion is not null && baseVersion != current.Version)
            {
                if (OldVersion(id, baseVersion) is { } old)
                {
                    var last = Get(c.Header, "updatedBy");
                    var merged = SideCarTasks.TextMerge.Merge(Parse(old).Body, c.Body, body,
                        last is null ? "earlier elsewhere" : $"on the {last}", $"on the {who}");
                    MarkUpdatedBy(c.Header, who);
                    Write(path, c.Header, merged.Text);
                    return new SaveResult(Info(path, isPrivate), false, null, Merged: true, Conflicts: merged.Conflicts);
                }
                var copy = Unique(dir, Clean($"{current.Title} (conflict from {who})"), ".md");
                Write(copy, [new("id", NewId()), new("created", DateTime.UtcNow.ToString("o")), new("conflictOf", id)], body);
                return new SaveResult(current, true, Info(copy, isPrivate));
            }
            MarkUpdatedBy(c.Header, who);
            Write(path, c.Header, body);
            return new SaveResult(Info(path, isPrivate), false, null);
        }
    }

    public NoteInfo? Rename(string id, string title)
    {
        lock (_gate)
        {
            if (PathOf(id) is not { } path) return null;
            var dir = System.IO.Path.GetDirectoryName(path)!;
            var wanted = System.IO.Path.Combine(dir, Clean(title) + ".md");
            if (wanted != path)
            {
                var target = string.Equals(wanted, path, StringComparison.OrdinalIgnoreCase) ? wanted : Unique(dir, Clean(title), ".md");
                MoveItem(path, target, false);
                path = target;
            }
            return Info(path, IsPrivate(dir));
        }
    }

    /// <summary>Moves a note into another folder, bringing the pasted images it uses.</summary>
    public NoteInfo? Move(string id, string folder)
    {
        lock (_gate)
        {
            if (PathOf(id) is not { } path) return null;
            var from = System.IO.Path.GetDirectoryName(path)!;
            var to = Abs(folder, mustExist: true);
            if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
            {
                var target = Unique(to, System.IO.Path.GetFileNameWithoutExtension(path), ".md");
                CopyImages(path, from, to);
                MoveItem(path, target, false);
                path = target;
            }
            return Info(path, IsPrivate(to));
        }
    }

    /// <summary>Moves a note to <c>.trash</c> (kept, not erased). False if there's no such note.</summary>
    public bool Delete(string id)
    {
        lock (_gate)
        {
            if (PathOf(id) is not { } path) return false;
            ToTrash(path, isFolder: false);
            return true;
        }
    }

    // ---- Folders ----

    public string NewFolder(string parent, string name)
    {
        lock (_gate)
        {
            var path = Unique(Abs(parent, mustExist: true), Clean(name), "");
            Directory.CreateDirectory(path);
            return Rel(path);
        }
    }

    /// <summary>Makes sure a folder (and the ones above it) exists, for a client syncing its own folders.</summary>
    public string EnsureFolder(string folder)
    {
        lock (_gate)
        {
            var path = Abs(folder, mustExist: false, notRoot: true);
            if (Rel(path).Split('/').Any(p => p.Equals(Assets, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("That's an images folder, not a notes folder.");
            Directory.CreateDirectory(path);
            return Rel(path);
        }
    }

    public string RenameFolder(string folder, string name)
    {
        lock (_gate)
        {
            var path = Abs(folder, mustExist: true, notRoot: true);
            var dir = System.IO.Path.GetDirectoryName(path)!;
            var wanted = System.IO.Path.Combine(dir, Clean(name));
            if (wanted == path) return Rel(path);
            var target = string.Equals(wanted, path, StringComparison.OrdinalIgnoreCase) ? wanted : Unique(dir, Clean(name), "");
            MoveItem(path, target, true);
            return Rel(target);
        }
    }

    public string MoveFolder(string folder, string into)
    {
        lock (_gate)
        {
            var path = Abs(folder, mustExist: true, notRoot: true);
            var to = Abs(into, mustExist: true);
            if (string.Equals(System.IO.Path.GetDirectoryName(path), to, StringComparison.OrdinalIgnoreCase)) return Rel(path);
            if ((to + "\\").StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("A folder can't go inside itself.");
            var target = Unique(to, System.IO.Path.GetFileName(path), "");
            MoveItem(path, target, true);
            return Rel(target);
        }
    }

    /// <summary>Moves a folder to <c>.trash</c>. With <paramref name="onlyIfEmpty"/> it's left alone (false) when
    /// it still holds notes, so a sync never throws away notes it hasn't seen. A folder already gone is fine.</summary>
    public bool DeleteFolder(string folder, bool onlyIfEmpty = false)
    {
        lock (_gate)
        {
            var path = Abs(folder, mustExist: false, notRoot: true);
            if (!Directory.Exists(path)) return true;
            if (onlyIfEmpty && Directory.EnumerateFiles(path, "*.md", SearchOption.AllDirectories).Any()) return false;
            ToTrash(path, isFolder: true);
            return true;
        }
    }

    /// <summary>The folder's own private flag (not inherited from a folder above).</summary>
    public bool OwnPrivateFlag(string folder) => OwnPrivate(Abs(folder, mustExist: false));

    public void SetPrivate(string folder, bool value)
    {
        lock (_gate)
        {
            var f = System.IO.Path.Combine(Abs(folder, mustExist: true, notRoot: true), FolderMeta);
            if (value)
            {
                if (File.Exists(f)) File.SetAttributes(f, FileAttributes.Normal); // a hidden file can't be overwritten
                File.WriteAllText(f, "{ \"private\": true }\n");
                File.SetAttributes(f, File.GetAttributes(f) | FileAttributes.Hidden);
            }
            else if (File.Exists(f)) File.Delete(f);
        }
    }

    // ---- Images ----

    /// <summary>Saves a pasted image in the note's <c>assets</c> folder; returns the relative link for the Markdown
    /// ("assets/name.png"). A client that pasted it offline passes the file name it already used; if that file is
    /// already there, it's left alone (a resend).</summary>
    public string? SaveImage(string id, string? name, string? mime, byte[] data)
    {
        lock (_gate)
        {
            if (PathOf(id) is not { } path) return null;
            var dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, Assets);
            Directory.CreateDirectory(dir);
            string file;
            if (name is not null && Regex.IsMatch(name, @"^[\w\-. ]{1,100}\.(png|jpe?g|gif|webp|svg)$", RegexOptions.IgnoreCase) && !name.StartsWith('.'))
            {
                file = name;
                if (File.Exists(System.IO.Path.Combine(dir, file))) return $"{Assets}/{file}";
            }
            else
            {
                var ext = mime switch
                {
                    "image/jpeg" => ".jpg", "image/gif" => ".gif", "image/webp" => ".webp", "image/svg+xml" => ".svg", _ => ".png",
                };
                file = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}{ext}";
            }
            var final = System.IO.Path.Combine(dir, file);
            var tmp = System.IO.Path.Combine(dir, $"~${file}.tmp");
            File.WriteAllBytes(tmp, data);
            MoveItem(tmp, final, false);
            return $"{Assets}/{file}";
        }
    }

    /// <summary>A file under the root (an image a note links to), or null if the path isn't allowed or isn't there.</summary>
    public string? FilePath(string rel)
    {
        try
        {
            var path = Abs(rel, mustExist: false);
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".svg")) return null;
            return File.Exists(path) ? path : null;
        }
        catch (ArgumentException) { return null; }
    }

    // ---- Version history (.history/<id>/<version>.md) ----

    /// <summary>Keeps a copy of each version of a note, so a save based on an older version can be merged.</summary>
    private void KeepVersion(string id, string version, byte[] raw)
    {
        try
        {
            var dir = System.IO.Path.Combine(Root, History, id);
            var file = System.IO.Path.Combine(dir, version + ".md");
            if (File.Exists(file)) return;
            Directory.CreateDirectory(dir);
            var top = System.IO.Path.Combine(Root, History);
            File.SetAttributes(top, File.GetAttributes(top) | FileAttributes.Hidden);
            File.WriteAllBytes(file, raw);
            foreach (var old in new DirectoryInfo(dir).GetFiles("*.md").OrderByDescending(f => f.LastWriteTimeUtc).Skip(HistoryKept))
                old.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* history is a help, not required */ }
    }

    private string? OldVersion(string id, string version)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(version, "^[0-9a-f]{16}$")) return null;
        var file = System.IO.Path.Combine(Root, History, id, version + ".md");
        try { return File.Exists(file) ? File.ReadAllText(file) : null; } catch (IOException) { return null; }
    }

    /// <summary>Records which device saved last (named in merge markers).</summary>
    private static void MarkUpdatedBy(List<KeyValuePair<string, string>> header, string who)
    {
        var i = header.FindIndex(h => h.Key == "updatedBy");
        if (i >= 0) header[i] = new("updatedBy", who); else header.Add(new("updatedBy", who));
    }

    // ---- Helpers ----

    private bool OwnPrivate(string dir)
    {
        try
        {
            var f = System.IO.Path.Combine(dir, FolderMeta);
            return File.Exists(f) && JsonDocument.Parse(File.ReadAllText(f)).RootElement.TryGetProperty("private", out var p) && p.GetBoolean();
        }
        catch { return false; }
    }

    private bool IsPrivate(string dir)
    {
        for (var d = dir; d is not null && d.Length >= Root.Length; d = System.IO.Path.GetDirectoryName(d))
            if (OwnPrivate(d)) return true;
        return false;
    }

    private void ToTrash(string path, bool isFolder)
    {
        var trash = System.IO.Path.Combine(Root, Trash);
        if (!Directory.Exists(trash))
        {
            Directory.CreateDirectory(trash);
            File.SetAttributes(trash, File.GetAttributes(trash) | FileAttributes.Hidden);
        }
        var target = Unique(trash, $"{DateTime.Now:yyyy-MM-dd HHmmss} {System.IO.Path.GetFileNameWithoutExtension(path)}", isFolder ? "" : ".md");
        if (isFolder) MoveItem(path, target, true);
        else
        {
            CopyImages(path, System.IO.Path.GetDirectoryName(path)!, trash);
            MoveItem(path, target, false);
        }
    }

    private static void CopyImages(string note, string from, string to)
    {
        foreach (Match m in Regex.Matches(File.ReadAllText(note), @"\]\((assets/[^)\s]+)"))
        {
            var src = System.IO.Path.Combine(from, m.Groups[1].Value.Replace('/', '\\'));
            var dst = System.IO.Path.Combine(to, m.Groups[1].Value.Replace('/', '\\'));
            if (!File.Exists(src) || File.Exists(dst)) continue;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dst)!);
            File.Copy(src, dst);
        }
    }

    private static (List<KeyValuePair<string, string>> Header, string Body) Parse(string text)
    {
        var header = new List<KeyValuePair<string, string>>();
        var m = Regex.Match(text, @"\A---\r?\n(.*?)\r?\n---[ \t]*(\r?\n|\z)", RegexOptions.Singleline);
        if (!m.Success) return (header, text);
        foreach (var line in m.Groups[1].Value.Split('\n'))
        {
            var i = line.IndexOf(':');
            if (i > 0) header.Add(new(line[..i].Trim(), line[(i + 1)..].Trim()));
        }
        return (header, text[m.Length..]);
    }

    private static (List<KeyValuePair<string, string>> Header, string Body) ReadFile(string path) =>
        Parse(File.ReadAllText(path));

    private static string? Get(List<KeyValuePair<string, string>> header, string key) =>
        header.FirstOrDefault(h => h.Key == key).Value is { Length: > 0 } v ? v : null;

    private static void SetHeader(List<KeyValuePair<string, string>> header, string key, string value)
    {
        var i = header.FindIndex(h => h.Key == key);
        if (i >= 0) header[i] = new(key, value); else header.Insert(0, new(key, value));
    }

    /// <summary>Writes the header and body through a temporary file Dropbox ignores, then swaps it in.</summary>
    private static void Write(string path, List<KeyValuePair<string, string>> header, string body)
    {
        var sb = new StringBuilder("---\n");
        foreach (var (k, v) in header) sb.Append(k).Append(": ").Append(v).Append('\n');
        sb.Append("---\n").Append(body);
        var tmp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, $"~${System.IO.Path.GetFileName(path)}.tmp");
        File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
        // Dropbox briefly holds a file it's uploading: retry the swap for a few seconds, and never leave the temp file.
        for (var attempt = 1; ; attempt++)
        {
            try { File.Move(tmp, path, overwrite: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 10)
                {
                    try { File.Delete(tmp); } catch { }
                    throw;
                }
                Thread.Sleep(500);
            }
        }
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data))[..16].ToLowerInvariant();

    private string Rel(string path)
    {
        var rel = System.IO.Path.GetRelativePath(Root, path);
        return rel == "." ? "" : rel.Replace('\\', '/');
    }

    /// <summary>A client's relative path made absolute, refusing anything outside the root or in hidden/assets folders.</summary>
    private string Abs(string? rel, bool mustExist, bool notRoot = false)
    {
        rel = (rel ?? "").Replace('\\', '/').Trim('/');
        if (rel.Length == 0)
        {
            if (notRoot) throw new ArgumentException("That's the top folder.");
            return Root;
        }
        var parts = rel.Split('/');
        // No empty parts, no "."/".." or hidden (.trash) parts, no characters a file name can't have.
        if (parts.Any(p => p.Length == 0 || p.StartsWith('.') || p.StartsWith("~$") || p.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0))
            throw new ArgumentException("That path isn't allowed.");
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(Root, rel.Replace('/', '\\')));
        if (!full.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("That path isn't allowed.");
        if (mustExist && parts.Any(p => p.Equals(Assets, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("That's an images folder, not a notes folder.");
        if (mustExist && !Directory.Exists(full)) throw new ArgumentException("That folder doesn't exist.");
        return full;
    }

    private static bool ValidId(string id) => Regex.IsMatch(id, @"^n_[A-Za-z0-9]{6,32}$");

    private static string NewId() => "n_" + Guid.NewGuid().ToString("N")[..12];

    public static string Clean(string name)
    {
        var bad = System.IO.Path.GetInvalidFileNameChars();
        var s = new string(name.Trim().Select(c => bad.Contains(c) ? '-' : c).ToArray()).Trim('.', ' ');
        return s.Length == 0 ? "Untitled" : s.Length > 120 ? s[..120] : s;
    }

    private static string Unique(string dir, string name, string ext)
    {
        var path = System.IO.Path.Combine(dir, name + ext);
        for (var i = 2; File.Exists(path) || Directory.Exists(path); i++) path = System.IO.Path.Combine(dir, $"{name} {i}{ext}");
        return path;
    }
}
