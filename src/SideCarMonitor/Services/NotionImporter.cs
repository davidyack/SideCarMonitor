using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SideCarTasks;
using R = SideCarTasks.NotionImportRules;

namespace SideCarMonitor.Services;

/// <summary>
/// One-time import of a Notion "Markdown &amp; CSV" export zip into the notes folder, under a private top folder
/// <c>Notion</c> (<c>SideCarMonitor.exe --import-notion &lt;zip&gt; [--dry-run] [--out report.txt] [--target folder]</c>).
/// The zip is untrusted data: entries are read in memory with size caps, never extracted by their own paths (every
/// output name is made here), and anything odd is skipped and reported. Notes are created through
/// <see cref="NoteStore"/> (ids, history, change stamps). Notion ids are stripped from names, a page with sub-pages
/// becomes a folder holding that page as its overview note, links between pages are rewritten to the new relative
/// paths, images go to the note folder's <c>assets</c>, and each database CSV becomes a Markdown table in the
/// database's note. <c>Notion/.notion-import.json</c> maps Notion ids to notes, so a second run skips what's there.
/// </summary>
public sealed class NotionImporter
{
    public const string TopFolder = "Notion", ManifestName = ".notion-import.json";
    private const int MaxNoteName = 90, MaxFolderName = 60, MaxRelPath = 170, MaxRelFolder = 120;
    private const long MaxTextBytes = 5L << 20, MaxFileBytes = 50L << 20, MaxTotalBytes = 2L << 30, MaxNestedZip = 1L << 30;

    private sealed class Page
    {
        public required string Src, RawDir, Key;
        public string? Id;
        public string Text = "", Title = "", Body = "", H1 = "";
        public DateTimeOffset? Created;
        public string Folder = "", Name = "", WantedName = "";
        public bool OwnsFolder, Existing, Virtual;
        public string? NoteId;
        public Db? IndexOf; // this note is that database's index
        public string NotePath => $"{Folder}/{Name}.md";
        public HashSet<string> ChildSegments = new(StringComparer.Ordinal); // first parts of its relative links
    }

    private sealed class Db
    {
        public required string Src, RawDir, Name, Id;
        public List<string> Header = [];
        public List<List<string>> Rows = [];
        public Page? Index;
    }

    private readonly string _zip, _root;
    private readonly bool _dry;
    private readonly List<string> _skipped = [], _collisions = [], _odd = [], _unresolved = [];
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal); // attachments by source path
    private readonly List<Page> _pages = [];
    private readonly List<Db> _dbs = [];
    private readonly Dictionary<string, Page> _byId = new(StringComparer.OrdinalIgnoreCase), _bySrc = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _dirMap = new(StringComparer.Ordinal); // raw dir -> notes folder
    private readonly Dictionary<string, Page?> _dirOwner = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _taken = new(StringComparer.OrdinalIgnoreCase); // folder -> names
    private readonly Dictionary<string, string> _assetPlaced = new(StringComparer.Ordinal); // "folder|src" -> file name
    private readonly List<(string Folder, string File, string Src)> _assetWrites = [];
    private readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);
    private JsonObject _manifest = new();
    private int _entries, _truncatedCells, _namedFromText, _shortened;

    private NotionImporter(string zip, string root, bool dry) { _zip = zip; _root = Path.GetFullPath(root); _dry = dry; }

    /// <summary>Runs the import (or just plans it with <paramref name="dryRun"/>) and returns the report.</summary>
    public static (string Report, bool Ok) Run(string zipPath, string targetRoot, bool dryRun)
    {
        var imp = new NotionImporter(zipPath, targetRoot, dryRun);
        try
        {
            imp.Read();
            imp.Plan();
            if (!dryRun) imp.Write();
            return (imp.Report(null), true);
        }
        catch (Exception ex)
        {
            return (imp.Report($"{ex.GetType().Name}: {ex.Message}"), false);
        }
    }

    // ---- Reading the zip (in memory, capped) ----

    private void Read()
    {
        using var fs = File.OpenRead(_zip);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        long total = 0;
        ReadArchive(zip, ref total, nested: false);

        foreach (var (path, data) in _texts)
        {
            var dir = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
            var file = path[(path.LastIndexOf('/') + 1)..];
            if (file.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                var (stripped, id, _) = R.StripId(Path.GetFileNameWithoutExtension(file));
                var text = Encoding.UTF8.GetString(data);
                var (title, body) = R.SplitTitle(text);
                var p = new Page { Src = path, RawDir = dir, Key = id ?? "src:" + path, Id = id, Text = text, Body = body };
                p.H1 = title ?? stripped;
                if (title is not null && !title.Any(char.IsLetterOrDigit)) title = null; // e.g. "# /"
                p.Title = title ?? (stripped.Length > 0 && stripped.Any(char.IsLetterOrDigit) ? stripped : "Untitled");
                if (p.Title.Equals("Untitled", StringComparison.OrdinalIgnoreCase) && R.TitleFromBody(body) is { } first)
                {
                    p.Title = first;
                    _namedFromText++;
                }
                p.WantedName = R.SafeName(p.Title);
                var props = R.Properties(body);
                p.Created = R.CreatedFrom(props) ?? (p.Title.StartsWith('@') ? R.ParseNotionDate(p.Title[1..]) : null);
                R.RewriteLinks(text, t =>
                {
                    if (!R.IsExternal(t) && !t.StartsWith("..") && R.Unescape(t).Split('/') is { Length: > 1 } parts) p.ChildSegments.Add(parts[0]);
                    return null;
                });
                if (id is not null && _byId.ContainsKey(id)) { _odd.Add($"Two pages with the same Notion id {id}: {path} (imported without an id key)"); p.Id = null; p.Key = "src:" + path; }
                if (p.Id is not null) _byId[p.Id] = p;
                _bySrc[path] = p;
                _pages.Add(p);
            }
            else // .csv
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var all = name.EndsWith("_all", StringComparison.OrdinalIgnoreCase);
                if (all) name = name[..^4];
                var (stripped, id, _) = R.StripId(name);
                if (id is null) { _odd.Add($"Database CSV without a Notion id, skipped: {path}"); continue; }
                var existing = _dbs.FirstOrDefault(d => d.Id == id);
                if (existing is not null && (!all || existing.Src.EndsWith("_all.csv", StringComparison.OrdinalIgnoreCase))) continue; // prefer _all.csv
                if (existing is not null) _dbs.Remove(existing);
                var rows = R.ParseCsv(Encoding.UTF8.GetString(data));
                _dbs.Add(new Db { Src = path, RawDir = dir, Name = stripped.Length > 0 ? stripped : "Database", Id = id, Header = rows.FirstOrDefault() ?? [], Rows = rows.Skip(1).ToList() });
            }
        }
    }

    private readonly List<(string Path, byte[] Data)> _texts = [];

    private void ReadArchive(ZipArchive zip, ref long total, bool nested)
    {
        foreach (var e in zip.Entries)
        {
            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) continue; // folder entry
            _entries++;
            var raw = e.FullName.Replace('\\', '/');
            var parts = raw.Split('/').ToList();
            if (raw.StartsWith('/') || raw.Contains(':') || parts.Any(p => p is "" or "." or ".." || p.Any(char.IsControl)))
            {
                _skipped.Add($"unsafe path: {raw}");
                continue;
            }
            if (parts[0].Equals("__MACOSX", StringComparison.OrdinalIgnoreCase) || parts[^1].StartsWith("._") || parts[^1].Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)) continue;
            if (parts.Count > 1 && R.IsExportRoot(parts[0])) parts.RemoveAt(0);
            if (parts.Count > 40) { _skipped.Add($"too deep: {raw}"); continue; }
            var path = string.Join('/', parts);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var isText = ext is ".md" or ".csv";
            var isZip = ext == ".zip";
            if (isZip && nested) { _skipped.Add($"zip inside a zip inside a zip: {raw}"); continue; }
            var cap = isText ? MaxTextBytes : isZip ? MaxNestedZip : MaxFileBytes;
            if (e.Length > cap) { _skipped.Add($"too big ({e.Length / 1024:N0} KB): {raw}"); continue; }
            var data = ReadCapped(e, cap);
            if (data is null) { _skipped.Add($"too big when unpacked: {raw}"); continue; }
            total += data.Length;
            if (total > MaxTotalBytes) throw new InvalidOperationException("The export unpacks to more than 2 GB; stopped.");
            if (isZip)
            {
                using var inner = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
                ReadArchive(inner, ref total, nested: true);
            }
            else if (isText) _texts.Add((path, data));
            else _files[path] = data;
        }
    }

    private static byte[]? ReadCapped(ZipArchiveEntry e, long cap)
    {
        using var s = e.Open();
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = s.Read(buf, 0, buf.Length)) > 0)
        {
            if (ms.Length + n > cap) return null;
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }

    // ---- Planning (names, folders, links); nothing written ----

    private string ManifestPath => Path.Combine(_root, TopFolder, ManifestName);

    private void Plan()
    {
        if (File.Exists(ManifestPath))
        {
            try { _manifest = JsonNode.Parse(File.ReadAllText(ManifestPath)) as JsonObject ?? new(); }
            catch (JsonException) { throw new InvalidOperationException($"{ManifestPath} isn't valid JSON; fix or move it first."); }
        }
        var mPages = _manifest["pages"] as JsonObject;
        var mFolders = _manifest["folders"] as JsonObject;
        if (mFolders is not null)
            foreach (var (raw, v) in mFolders)
                if (v?.GetValue<string>() is { } f) { _dirMap[raw] = f; Take(Parent(f), Leaf(f)); _folders.Add(f); }

        // Pages already imported (their note still there): keep their path, don't write them again.
        foreach (var p in _pages)
            if (mPages?[p.Key] is JsonObject m && m["path"]?.GetValue<string>() is { } path && File.Exists(Full(path)))
            {
                p.Existing = true;
                p.Folder = Parent(path);
                p.Name = Path.GetFileNameWithoutExtension(path);
                p.NoteId = m["noteId"]?.GetValue<string>();
                Take(p.Folder, p.Name);
            }

        // Every folder level in the export, parents first.
        var dirs = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in _pages.Select(p => p.RawDir).Concat(_dbs.Select(d => d.RawDir)).Concat(_files.Keys.Select(k => k.Contains('/') ? k[..k.LastIndexOf('/')] : "")))
            for (var d = path; d.Length > 0; d = d.Contains('/') ? d[..d.LastIndexOf('/')] : "") dirs.Add(d);
        foreach (var d in dirs.Where(d => !d.Split('/').Contains("attachments") || _pages.Any(p => p.RawDir == d))) MapDir(d);

        // Notes: overview pages sit in their own folder; the rest in their folder.
        foreach (var p in _pages.OrderBy(p => p.Src, StringComparer.Ordinal))
        {
            if (p.Existing) continue;
            if (p.OwnsFolder && p.Name.Length > 0) continue; // named with its folder
            if (!p.OwnsFolder) p.Folder = MapDir(p.RawDir);
            p.Name = AllocateName(p.Folder, p.WantedName, p.Src, isNote: true);
        }

        // Databases: the database's own page is its index; without one, a new note named after it.
        foreach (var db in _dbs)
        {
            if (_byId.TryGetValue(db.Id, out var page)) { db.Index = page; page.IndexOf = db; continue; }
            var rowsDir = RowsDirs(db, null).FirstOrDefault();
            var folder = rowsDir is not null ? MapDir(rowsDir) : MapDir(db.RawDir);
            var key = "db:" + db.Id;
            var v = new Page { Src = db.Src, RawDir = db.RawDir, Key = key, Title = db.Name, WantedName = R.SafeName(db.Name), Virtual = true, IndexOf = db };
            if (mPages?[key] is JsonObject m && m["path"]?.GetValue<string>() is { } path && File.Exists(Full(path)))
            {
                v.Existing = true; v.Folder = Parent(path); v.Name = Path.GetFileNameWithoutExtension(path); Take(v.Folder, v.Name);
            }
            else { v.Folder = folder; v.Name = AllocateName(folder, v.WantedName, db.Src, isNote: true); }
            db.Index = v;
            _pages.Add(v);
        }

        // Bodies: links rewritten, database tables added.
        foreach (var p in _pages.Where(p => !p.Existing))
        {
            var body = p.Virtual ? "" : p.Body;
            const string Slot = "\u0001notion-table\u0001";
            if (p.IndexOf is not null)
            {
                // The database page's link to its own CSV becomes the table (put in after the links are rewritten).
                var lines = body.Split('\n').ToList();
                var at = lines.FindIndex(l => l.Trim().StartsWith('[') && l.Contains(".csv)", StringComparison.OrdinalIgnoreCase));
                if (at >= 0) lines[at] = Slot;
                else lines.AddRange(["", Slot]);
                body = string.Join('\n', lines).TrimStart('\n');
            }
            body = R.RewriteLinks(body, t => Resolve(p, t));
            if (p.IndexOf is { } db) body = body.Replace(Slot, Table(db, p.Folder).TrimEnd('\n'));
            // A title cut short for the file name stays in full as the note's first heading.
            var baseName = System.Text.RegularExpressions.Regex.Replace(p.Name, @" \(\d+\)$", "");
            if (!p.Virtual && R.SafeName(p.Title).Length > baseName.Length) body = $"# {p.Title}\n\n{body}";
            p.Body = body.TrimEnd() + "\n";
        }
    }

    private string Table(Db db, string folder)
    {
        var dbPage = db.Index is { Virtual: false } ip ? ip : null;
        var candidates = RowsDirs(db, dbPage).SelectMany(d => _pages.Where(p => p.RawDir == d && !p.Virtual && p != dbPage)).ToList();
        var used = new HashSet<Page>();
        var links = new Dictionary<int, string>();
        for (var r = 0; r < db.Rows.Count; r++)
        {
            var title = db.Rows[r].FirstOrDefault()?.Trim() ?? "";
            if (title.Length == 0) continue;
            var hit = candidates.FirstOrDefault(p => !used.Contains(p) && (p.Title == title || p.H1 == title))
                   ?? candidates.FirstOrDefault(p => !used.Contains(p) && string.Equals(p.Title, title, StringComparison.OrdinalIgnoreCase))
                   ?? candidates.FirstOrDefault(p => !used.Contains(p) && p.WantedName == R.SafeName(title))
                   ?? candidates.FirstOrDefault(p => !used.Contains(p) && R.StripId(Path.GetFileNameWithoutExtension(p.Src)).Name is { Length: >= 20 } s && title.StartsWith(s, StringComparison.Ordinal));
            if (hit is null) continue;
            used.Add(hit);
            links[r] = R.RelativeLink(folder, hit.NotePath);
        }
        var unmatched = db.Rows.Count(r => r.FirstOrDefault()?.Trim() is { Length: > 0 }) - links.Count;
        if (unmatched > 0 && candidates.Count > 0) _odd.Add($"Database '{db.Name}': {unmatched} of {db.Rows.Count} rows have no matching page (listed without a link)");
        _truncatedCells += db.Rows.Sum(r => r.Count(c => c.Length > 160)) + db.Header.Count(h => h.Length > 160);
        var head = $"*Notion database, {db.Rows.Count} row{(db.Rows.Count == 1 ? "" : "s")}.*\n\n";
        return db.Header.Count == 0 ? "*Notion database (empty).*\n" : head + R.MarkdownTable(db.Header, db.Rows, r => links.GetValueOrDefault(r));
    }

    /// <summary>The export folders holding a database's row pages.</summary>
    private IEnumerable<string> RowsDirs(Db db, Page? dbPage) =>
        _dirOwner.Where(kv => (dbPage is not null && kv.Value == dbPage)
                              || (Parent(kv.Key) == db.RawDir && R.StripId(Leaf(kv.Key)).Name == db.Name))
                 .Select(kv => kv.Key).Distinct();

    /// <summary>The notes folder for an export folder. An id-only level is dropped; a folder of sub-pages takes its
    /// page's title (that page goes inside as the overview note); otherwise the cleaned folder name.</summary>
    private string MapDir(string raw)
    {
        if (raw.Length == 0) return TopFolder;
        if (_dirMap.TryGetValue(raw, out var known))
        {
            if (!_dirOwner.ContainsKey(raw)) // from the manifest: still find its page so the page goes inside
            {
                var o = FindOwner(Parent(raw), Leaf(raw));
                _dirOwner[raw] = o;
                if (o is not null && !o.Existing) { o.OwnsFolder = true; o.Folder = known; }
            }
            return known;
        }
        var parent = Parent(raw);
        var seg = Leaf(raw);
        var parentFolder = MapDir(parent);
        string folder;
        if (R.IsIdOnly(seg)) { folder = parentFolder; _dirOwner[raw] = null; }
        else
        {
            var owner = FindOwner(parent, seg);
            _dirOwner[raw] = owner;
            if (owner is not null && owner.OwnsFolder && owner.Folder.Length > 0) folder = owner.Folder; // a second folder of the same page
            else if (owner is { Existing: true }) folder = owner.Folder; // imported before: its folder is where its note is
            else if (owner is not null)
            {
                var folderName = AllocateName(parentFolder, owner.WantedName, raw, isNote: false);
                folder = $"{parentFolder}/{folderName}";
                owner.OwnsFolder = true;
                owner.Folder = folder;
                owner.Name = folderName; // the overview note keeps the folder's name, reserved before any child takes it
                Take(folder, folderName);
            }
            else
            {
                var name = R.SafeName(R.StripId(seg).Name);
                folder = $"{parentFolder}/{name}"; // plain folders with the same name merge
                Take(parentFolder, name);
                if (!_pages.Any(p => p.RawDir == raw || p.RawDir.StartsWith(raw + "/", StringComparison.Ordinal)) && !_dbs.Any(d => d.RawDir == raw))
                    _odd.Add($"Folder without pages: {raw}");
                else if (parent.Length > 0 && !R.IsIdOnly(Leaf(parent)) && R.StripId(seg).ShortId is not null)
                    _odd.Add($"Folder whose page wasn't found (kept as a plain folder): {raw}");
            }
        }
        _dirMap[raw] = folder;
        _folders.Add(folder);
        return folder;
    }

    /// <summary>The page a folder of sub-pages belongs to: in the parent folder, the page that links into it, else
    /// the one with the same name (Notion cuts long folder names and sometimes adds a short "1234-abcd" id).</summary>
    private Page? FindOwner(string parentRaw, string seg)
    {
        var (name, id, shortId) = R.StripId(seg);
        var here = _pages.Where(p => p.RawDir == parentRaw && !p.Virtual).ToList();
        if (id is not null && here.FirstOrDefault(p => p.Id == id) is { } byId) return byId;
        var linked = here.Where(p => p.ChildSegments.Contains(seg)).ToList();
        if (linked.Count == 1) return linked[0];
        var pool = linked.Count > 1 ? linked : here;
        string StrippedOf(Page p) => R.StripId(Path.GetFileNameWithoutExtension(p.Src)).Name;
        if (shortId is { } sid && pool.FirstOrDefault(p => p.Id is not null && R.ShortIdMatches(sid, p.Id) && StrippedOf(p).StartsWith(name, StringComparison.Ordinal)) is { } bs) return bs;
        if (pool.Where(p => StrippedOf(p) == name).ToList() is { Count: > 0 } exact)
        {
            if (exact.Count > 1) _odd.Add($"Folder '{seg}' in '{parentRaw}' matches {exact.Count} pages; used {exact[0].Src}");
            return exact[0];
        }
        if (name.Length >= 15 && pool.Where(p => StrippedOf(p).StartsWith(name, StringComparison.Ordinal) || p.Title.StartsWith(name, StringComparison.Ordinal)).ToList() is { Count: > 0 } pre)
        {
            if (pre.Count > 1) _odd.Add($"Folder '{seg}' in '{parentRaw}' matches {pre.Count} pages by its cut name; used {pre[0].Src}");
            return pre[0];
        }
        return null;
    }

    private void Take(string folder, string name)
    {
        if (!_taken.TryGetValue(folder, out var set)) _taken[folder] = set = new(StringComparer.OrdinalIgnoreCase);
        set.Add(name);
    }

    /// <summary>A name not used by another planned folder or note in that folder (or an existing note on disk).</summary>
    private string AllocateName(string folder, string wanted, string src, bool isNote)
    {
        if (!_taken.TryGetValue(folder, out var set)) _taken[folder] = set = new(StringComparer.OrdinalIgnoreCase);
        var dir = Full(folder);
        // Keep paths short: the desk's copy lives under %LOCALAPPDATA%\SideCarDesk\notes, Dropbox under D:\Dropbox\...
        var max = Math.Max(30, isNote ? Math.Min(MaxNoteName, MaxRelPath - folder.Length - 9)
                                      : Math.Min(MaxFolderName, MaxRelFolder - folder.Length - 1));
        var fitted = R.FitName(wanted, max);
        if (fitted != wanted) _shortened++;
        var name = R.Unique(fitted, n => set.Contains(n) || (isNote && File.Exists(Path.Combine(dir, n + ".md"))));
        if (name != fitted) _collisions.Add($"{folder}/{name}{(isNote ? ".md" : "/")}  <-  {src}");
        set.Add(name);
        return name;
    }

    /// <summary>A link's new target from note <paramref name="p"/>, or null to leave it (unresolved ones are listed).</summary>
    private string? Resolve(Page p, string target)
    {
        if (R.IsExternal(target))
        {
            if ((target.Contains("notion.so/") || target.Contains("notion.site/")) && R.FindId(target) is { } nid && _byId.TryGetValue(nid, out var np))
                return R.RelativeLink(p.Folder, np.NotePath);
            return null;
        }
        var hash = target.IndexOf('#');
        var path = hash >= 0 ? target[..hash] : target;
        var frag = hash >= 0 ? target[hash..] : "";
        var decoded = R.Unescape(path);
        var ext = Path.GetExtension(decoded).ToLowerInvariant();
        var joined = R.JoinRelative(p.RawDir, decoded);
        if (ext == ".md")
        {
            var hit = (R.FindId(decoded) is { } id && _byId.TryGetValue(id, out var byId)) ? byId
                    : joined is not null && _bySrc.TryGetValue(joined, out var bySrc) ? bySrc : null;
            if (hit is not null) return R.RelativeLink(p.Folder, hit.NotePath) + frag;
        }
        else if (ext == ".csv")
        {
            if (R.FindId(decoded) is { } id && _dbs.FirstOrDefault(d => d.Id == id) is { Index: { } ix })
                return R.RelativeLink(p.Folder, ix.NotePath);
        }
        else if (joined is not null && _files.TryGetValue(joined, out var data))
            return $"{NoteStore.Assets}/{PlaceAsset(p.Folder, joined, data)}";
        _unresolved.Add($"{p.Folder}/{p.Name}.md  ->  {decoded}");
        return null;
    }

    /// <summary>Puts an attachment in the note folder's assets (once per folder) and returns its file name.</summary>
    private string PlaceAsset(string folder, string src, byte[] data)
    {
        var key = folder + "|" + src;
        if (_assetPlaced.TryGetValue(key, out var done)) return done;
        if ((_manifest["assets"] as JsonObject)?[key]?.GetValue<string>() is { } prev && File.Exists(Path.Combine(Full(folder), NoteStore.Assets, prev)))
            return _assetPlaced[key] = prev;
        var file = Path.GetFileName(src);
        var sniffed = Sniff(data);
        var name = R.SafeAssetName(file, sniffed);
        if (sniffed is null && Path.GetExtension(name) is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".svg"))
            _odd.Add($"Attachment that isn't an image (copied, but the kiosk won't show it): {src}");
        var taken = _assetPlaced.Where(kv => kv.Key.StartsWith(folder + "|", StringComparison.Ordinal)).Select(kv => kv.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var assets = Path.Combine(Full(folder), NoteStore.Assets);
        name = R.UniqueFile(name, n => taken.Contains(n) || File.Exists(Path.Combine(assets, n)));
        _assetPlaced[key] = name;
        _assetWrites.Add((folder, name, src));
        return name;
    }

    private static string? Sniff(byte[] d) =>
        d.Length >= 8 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47 ? ".png"
        : d.Length >= 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF ? ".jpg"
        : d.Length >= 6 && d[0] == 'G' && d[1] == 'I' && d[2] == 'F' ? ".gif"
        : d.Length >= 12 && d[0] == 'R' && d[1] == 'I' && d[2] == 'F' && d[3] == 'F' && d[8] == 'W' && d[9] == 'E' && d[10] == 'B' && d[11] == 'P' ? ".webp"
        : null;

    // ---- Writing (through NoteStore) ----

    private void Write()
    {
        var store = new NoteStore(_root);
        store.EnsureFolder(TopFolder);
        if (!store.OwnPrivateFlag(TopFolder)) store.SetPrivate(TopFolder, true); // before any note, so nothing is ever visible to the assistant
        foreach (var f in _folders.OrderBy(f => f.Length)) store.EnsureFolder(f);

        var pages = _manifest["pages"] as JsonObject ?? new JsonObject();
        var assets = _manifest["assets"] as JsonObject ?? new JsonObject();
        var folders = new JsonObject();
        foreach (var (raw, f) in _dirMap) folders[raw] = f;
        _manifest["version"] = 1;
        _manifest["folders"] = folders;
        _manifest["pages"] = pages;
        _manifest["assets"] = assets;
        var made = 0;
        try
        {
            foreach (var (folder, file, src) in _assetWrites)
            {
                var dir = Path.Combine(Full(folder), NoteStore.Assets);
                Directory.CreateDirectory(dir);
                var final = Path.Combine(dir, file);
                if (!File.Exists(final))
                {
                    var tmp = Path.Combine(dir, $"~${file}.tmp");
                    File.WriteAllBytes(tmp, _files[src]);
                    File.Move(tmp, final);
                }
                assets[folder + "|" + src] = file;
            }
            foreach (var p in _pages.Where(p => !p.Existing))
            {
                var created = (p.Created ?? DateTimeOffset.Now).UtcDateTime.ToString("o");
                var info = store.Create(p.Folder, p.Name, p.Body, created: created);
                if (!string.Equals(info.Path, p.NotePath, StringComparison.OrdinalIgnoreCase))
                    _odd.Add($"Saved under a different name than planned (links to it may be off): {p.NotePath} -> {info.Path}");
                p.NoteId = info.Id;
                pages[p.Key] = new JsonObject { ["path"] = info.Path, ["noteId"] = info.Id, ["source"] = p.Src };
                made++;
            }
        }
        finally
        {
            var runs = _manifest["imports"] as JsonArray ?? new JsonArray();
            runs.Add(new JsonObject { ["at"] = DateTimeOffset.Now.ToString("o"), ["zip"] = Path.GetFileName(_zip), ["notes"] = made });
            _manifest["imports"] = runs;
            var tmp = ManifestPath + ".tmp";
            File.WriteAllText(tmp, _manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, ManifestPath, overwrite: true);
            File.SetAttributes(ManifestPath, File.GetAttributes(ManifestPath) | FileAttributes.Hidden);
        }
    }

    // ---- Report ----

    private string Report(string? error)
    {
        var sb = new StringBuilder();
        var fresh = _pages.Where(p => !p.Existing).ToList();
        sb.AppendLine($"Notion import {(_dry ? "DRY RUN (nothing written)" : "")}".TrimEnd());
        sb.AppendLine($"Zip:    {_zip}");
        sb.AppendLine($"Target: {Path.Combine(_root, TopFolder)} (private)");
        if (error is not null) sb.AppendLine($"\nSTOPPED: {error}");
        sb.AppendLine();
        sb.AppendLine($"Zip entries:          {_entries}");
        sb.AppendLine($"Pages (.md):          {_pages.Count(p => !p.Virtual)}");
        sb.AppendLine($"Notes {(_dry ? "to create" : "created")}:     {fresh.Count} ({fresh.Count(p => p.IndexOf is not null)} database indexes, {fresh.Count(p => p.OwnsFolder)} overview notes of folders)");
        sb.AppendLine($"Already imported:     {_pages.Count(p => p.Existing)} (skipped)");
        sb.AppendLine($"Databases (CSV):      {_dbs.Count}");
        sb.AppendLine($"Images/attachments:   {_assetWrites.Count} copies ({_assetWrites.Select(a => a.Src).Distinct().Count()} files, {_files.Count} in the zip, {_files.Keys.Count(k => !_assetWrites.Any(a => a.Src == k) && !_assetPlaced.Keys.Any(p => p.EndsWith("|" + k)))} not linked from any new note)");
        sb.AppendLine($"Names cut short:      {_shortened} (long titles; the full title stays as the note's first heading)");
        sb.AppendLine($"Folders:              {_folders.Count}");
        sb.AppendLine($"Empty notes:          {fresh.Count(p => p.Body.Trim().Length == 0)}");
        sb.AppendLine($"Untitled pages named from their first line: {_namedFromText}");
        sb.AppendLine($"Names made unique:    {_collisions.Count}");
        sb.AppendLine($"Unresolved links:     {_unresolved.Distinct().Count()}");
        sb.AppendLine($"Skipped zip entries:  {_skipped.Count}");
        if (_truncatedCells > 0) sb.AppendLine($"Table cells shortened: {_truncatedCells} (over 160 characters)");

        sb.AppendLine("\nFolder tree (notes in each folder, new + already there):");
        var counts = _pages.GroupBy(p => p.Folder, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var all = new SortedSet<string>(_folders.Append(TopFolder), StringComparer.OrdinalIgnoreCase);
        foreach (var f in all)
        {
            var depth = f.Count(c => c == '/');
            var own = counts.GetValueOrDefault(f);
            var deep = counts.Where(kv => kv.Key.Equals(f, StringComparison.OrdinalIgnoreCase) || kv.Key.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase)).Sum(kv => kv.Value);
            sb.AppendLine($"{new string(' ', depth * 2)}{Leaf(f)}/  {own}{(deep != own ? $" ({deep} incl. subfolders)" : "")}");
        }
        void List(string title, List<string> items, int max = 400)
        {
            if (items.Count == 0) return;
            sb.AppendLine($"\n{title} ({items.Count}):");
            foreach (var i in items.Take(max)) sb.AppendLine("  " + i);
            if (items.Count > max) sb.AppendLine($"  ... and {items.Count - max} more");
        }
        List("Names made unique", _collisions);
        List("Unresolved links (left as they were)", _unresolved.Distinct().ToList());
        List("Skipped zip entries", _skipped);
        List("Worth a look", _odd.Distinct().ToList());
        return sb.ToString();
    }

    // ---- Paths ----

    private string Full(string rel) => Path.Combine(_root, rel.Replace('/', '\\'));
    private static string Parent(string p) => p.Contains('/') ? p[..p.LastIndexOf('/')] : "";
    private static string Leaf(string p) => p[(p.LastIndexOf('/') + 1)..];
}
