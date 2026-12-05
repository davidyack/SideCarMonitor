using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SideCarDesk.Services;

/// <summary>A folder or a note in the notes tree.</summary>
public sealed class NoteItem
{
    public required string Path { get; init; }
    public required bool IsFolder { get; init; }
    public bool IsPrivate { get; init; }
    public List<NoteItem> Children { get; } = [];

    public string Name => IsFolder ? System.IO.Path.GetFileName(Path) : System.IO.Path.GetFileNameWithoutExtension(Path);

    public override string ToString() => (IsFolder ? IsPrivate ? "🔒 " : "📁 " : "📄 ") + Name;
}

/// <summary>An open note: its header fields (id, created, ...) and the Markdown body the editor shows.</summary>
public sealed class NoteFile
{
    public required string Path { get; set; }
    public required string Id { get; init; }
    public required List<KeyValuePair<string, string>> Header { get; init; }
    public required string Body { get; set; }
    /// <summary>The file's write time when we last read or wrote it (to notice edits made outside the app).</summary>
    public DateTime WrittenUtc { get; set; }
    /// <summary>The file had no id yet (made outside the app); <see cref="Id"/> is new and not on disk until saved.</summary>
    public bool IdIsNew { get; init; }
}

/// <summary>
/// The desk's working copy of the notes: plain Markdown files in real folders (any depth) under <see cref="Root"/>
/// (%LOCALAPPDATA%\SideCarDesk\notes). The master copy is on the kiosk; <see cref="NoteSync"/> keeps the two in step.
/// Each note starts with a short header (id, created) that keeps its identity through renames and moves.
/// A folder is private when it (or a folder above it) has <c>.folder.json</c> with <c>"private": true</c>; the
/// assistant won't see private notes. Deleted items go to <c>.trash</c>; pasted images go in an <c>assets</c>
/// folder next to the note.
/// </summary>
public sealed class NoteStore
{
    public const string Trash = ".trash", Assets = "assets", FolderMeta = ".folder.json";

    public static string DefaultRoot { get; } = System.IO.Path.Combine(PairingStore.Folder, "notes");

    /// <summary>Where notes were kept before they synced with the kiosk (copied in once, then left alone).</summary>
    public static string OldRoot { get; } = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SideCar Notes");

    public string Root { get; }

    public NoteStore(string? root = null)
    {
        Root = root ?? DefaultRoot;
        Directory.CreateDirectory(Root);
    }

    /// <summary>The same hash the kiosk uses as a note's version (first 16 hex of SHA-256 of the file).</summary>
    public static string Hash(byte[] data) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data))[..16].ToLowerInvariant();

    /// <summary>The whole tree: folders first, then notes, each by name.</summary>
    public NoteItem Tree() => ReadFolder(Root, false);

    private NoteItem ReadFolder(string dir, bool parentPrivate)
    {
        var item = new NoteItem { Path = dir, IsFolder = true, IsPrivate = parentPrivate || OwnPrivate(dir) };
        foreach (var d in Directory.EnumerateDirectories(dir).Where(d => !Skip(d)).Order(StringComparer.OrdinalIgnoreCase))
            item.Children.Add(ReadFolder(d, item.IsPrivate));
        foreach (var f in Directory.EnumerateFiles(dir, "*.md").Order(StringComparer.OrdinalIgnoreCase))
            item.Children.Add(new NoteItem { Path = f, IsFolder = false, IsPrivate = item.IsPrivate });
        return item;
    }

    private static bool Skip(string dir) => System.IO.Path.GetFileName(dir) is var n && (n.StartsWith('.') || n.Equals(Assets, StringComparison.OrdinalIgnoreCase));

    public static IEnumerable<NoteItem> AllNotes(NoteItem folder) =>
        folder.Children.SelectMany(c => c.IsFolder ? AllNotes(c) : [c]);

    // ---- Private folders ----

    private static bool OwnPrivate(string dir)
    {
        try
        {
            var f = System.IO.Path.Combine(dir, FolderMeta);
            return File.Exists(f) && JsonDocument.Parse(File.ReadAllText(f)).RootElement.TryGetProperty("private", out var p) && p.GetBoolean();
        }
        catch { return false; }
    }

    /// <summary>Private through itself or a folder above it.</summary>
    public bool IsPrivate(string dir)
    {
        for (var d = dir; d is not null && d.Length >= Root.Length; d = System.IO.Path.GetDirectoryName(d))
            if (OwnPrivate(d)) return true;
        return false;
    }

    public bool IsOwnPrivate(string dir) => OwnPrivate(dir);

    public void SetPrivate(string dir, bool value)
    {
        var f = System.IO.Path.Combine(dir, FolderMeta);
        if (value)
        {
            File.WriteAllText(f, "{ \"private\": true }\n");
            File.SetAttributes(f, File.GetAttributes(f) | FileAttributes.Hidden);
        }
        else if (File.Exists(f)) File.Delete(f);
    }

    // ---- Notes ----

    public NoteFile Read(string path)
    {
        var text = File.ReadAllText(path);
        var header = new List<KeyValuePair<string, string>>();
        var body = text;
        // "---\n key: value \n---\n" at the very top.
        var m = Regex.Match(text, @"\A---\r?\n(.*?)\r?\n---[ \t]*(\r?\n|\z)", RegexOptions.Singleline);
        if (m.Success)
        {
            foreach (var line in m.Groups[1].Value.Split('\n'))
            {
                var i = line.IndexOf(':');
                if (i > 0) header.Add(new(line[..i].Trim(), line[(i + 1)..].Trim()));
            }
            body = text[m.Length..];
        }
        var id = header.FirstOrDefault(h => h.Key == "id").Value;
        var note = new NoteFile { Path = path, Id = id ?? NewId(), Header = header, Body = body, WrittenUtc = File.GetLastWriteTimeUtc(path), IdIsNew = id is null };
        if (id is null) // a file made outside the app: give it an identity
        {
            header.Insert(0, new("id", note.Id));
            header.Insert(1, new("created", File.GetCreationTimeUtc(path).ToString("o")));
        }
        return note;
    }

    public void Save(NoteFile note, string body)
    {
        note.Body = body;
        var sb = new StringBuilder("---\n");
        foreach (var (k, v) in note.Header) sb.Append(k).Append(": ").Append(v).Append('\n');
        sb.Append("---\n").Append(body);
        var tmp = note.Path + ".saving";
        File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
        File.Move(tmp, note.Path, overwrite: true);
        note.WrittenUtc = File.GetLastWriteTimeUtc(note.Path);
    }

    public string NewNote(string folder, string title = "Untitled", string body = "")
    {
        var path = Unique(folder, Clean(title), ".md");
        var note = new NoteFile
        {
            Path = path, Id = NewId(), Body = body,
            Header = [new("id", ""), new("created", DateTime.UtcNow.ToString("o"))],
        };
        note.Header[0] = new("id", note.Id);
        Save(note, body);
        return path;
    }

    public string NewFolder(string parent, string name = "New folder")
    {
        var path = Unique(parent, Clean(name), "");
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Renames a note or folder in place; returns the new path.</summary>
    public string Rename(string path, string name, bool isFolder)
    {
        var dir = System.IO.Path.GetDirectoryName(path)!;
        var wanted = System.IO.Path.Combine(dir, Clean(name) + (isFolder ? "" : ".md"));
        if (string.Equals(wanted, path, StringComparison.OrdinalIgnoreCase))
        {
            if (wanted != path) Move(path, wanted, isFolder); // case-only change
            return wanted;
        }
        var target = Unique(dir, Clean(name), isFolder ? "" : ".md");
        Move(path, target, isFolder);
        return target;
    }

    /// <summary>Moves a note or folder into another folder. A note brings the pasted images it uses.</summary>
    public string MoveTo(string path, string folder, bool isFolder)
    {
        var from = System.IO.Path.GetDirectoryName(path)!;
        if (string.Equals(from, folder, StringComparison.OrdinalIgnoreCase)) return path;
        if (isFolder && (folder + "\\").StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A folder can't go inside itself.");
        var name = isFolder ? System.IO.Path.GetFileName(path) : System.IO.Path.GetFileNameWithoutExtension(path);
        var target = Unique(folder, name, isFolder ? "" : ".md");
        if (!isFolder) CopyImages(path, from, folder);
        Move(path, target, isFolder);
        return target;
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

    private static void Move(string from, string to, bool isFolder)
    {
        if (isFolder) Directory.Move(from, to);
        else File.Move(from, to);
    }

    /// <summary>Moves a note or folder to <c>.trash</c> (kept, not erased).</summary>
    public void Delete(string path, bool isFolder)
    {
        var trash = System.IO.Path.Combine(Root, Trash);
        if (!Directory.Exists(trash))
        {
            Directory.CreateDirectory(trash);
            File.SetAttributes(trash, File.GetAttributes(trash) | FileAttributes.Hidden);
        }
        var name = $"{DateTime.Now:yyyy-MM-dd HHmmss} {System.IO.Path.GetFileName(path)}";
        if (!isFolder) CopyImages(path, System.IO.Path.GetDirectoryName(path)!, trash);
        Move(path, System.IO.Path.Combine(trash, name), isFolder);
    }

    /// <summary>Saves a pasted image next to the note; returns the relative path for the Markdown.</summary>
    public string SaveImage(string notePath, string name, string? mime, byte[] data)
    {
        var ext = mime switch
        {
            "image/png" => ".png", "image/jpeg" => ".jpg", "image/gif" => ".gif", "image/webp" => ".webp", "image/svg+xml" => ".svg",
            _ => System.IO.Path.GetExtension(name) is { Length: > 1 } e ? e.ToLowerInvariant() : ".png",
        };
        var dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(notePath)!, Assets);
        Directory.CreateDirectory(dir);
        var file = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}{ext}";
        File.WriteAllBytes(System.IO.Path.Combine(dir, file), data);
        return $"{Assets}/{file}";
    }

    /// <summary>The note's folder relative to <see cref="Root"/>, as a URL path ("" or "Work/Projects/").</summary>
    public string RelativeFolderUrl(string notePath)
    {
        var rel = System.IO.Path.GetRelativePath(Root, System.IO.Path.GetDirectoryName(notePath)!);
        if (rel == ".") return "";
        return string.Join('/', rel.Split('\\').Select(Uri.EscapeDataString)) + "/";
    }

    /// <summary>Notes whose title or text contains <paramref name="query"/>.</summary>
    public IEnumerable<NoteItem> Search(string query) =>
        AllNotes(Tree()).Where(n => n.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                    SafeRead(n.Path).Contains(query, StringComparison.OrdinalIgnoreCase));

    private static string SafeRead(string path)
    {
        try { return File.ReadAllText(path); } catch { return ""; }
    }

    private static string NewId() => "n_" + Guid.NewGuid().ToString("N")[..12];

    /// <summary>A name that's valid as a file name.</summary>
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
