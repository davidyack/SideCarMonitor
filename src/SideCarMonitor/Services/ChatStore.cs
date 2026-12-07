using System.Text.Json;
using System.Text.RegularExpressions;

namespace SideCarMonitor.Services;

/// <summary>
/// Saved chats, shared by the kiosk, phone and desk: one JSON file per chat in %APPDATA%\SideCarMonitor\chats
/// (id <c>chat_</c> + 12 hex). Each chat has its own agent session, resumed when you reopen it; Delete removes
/// the file and the agent's session for good. Lines are what you said and the replies (not tool chatter).
/// </summary>
public sealed partial class ChatStore
{
    public sealed record Line(string Role, string Text, DateTime At, string? Model = null, List<string>? Attachments = null);

    public sealed class Chat
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public DateTime Created { get; set; }
        public DateTime Updated { get; set; }
        /// <summary>Local (the kiosk's own model) or Cloud, as last chosen for this chat.</summary>
        public bool Local { get; set; }
        /// <summary>Where the chat started when not in a chat screen: "car" (phone Car mode, one per drive) or "watch"
        /// (one per day); null for an ordinary chat. Older files have none.</summary>
        public string? Source { get; set; }
        public List<Line> Lines { get; set; } = [];
    }

    public sealed record Summary(string Id, string Title, DateTime Created, DateTime Updated, int Count, bool Local, string Preview, string? Source = null);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SideCarMonitor", "chats");

    private readonly object _gate = new();
    private readonly Dictionary<string, Chat> _cache = [];

    public ChatStore() => Directory.CreateDirectory(Folder);

    [GeneratedRegex("^chat_[A-Za-z0-9]{8,32}$")]
    private static partial Regex IdPattern();

    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    public static string NewId() => "chat_" + Guid.NewGuid().ToString("N")[..12];

    /// <summary>Chats with at least one line, newest first.</summary>
    public List<Summary> List()
    {
        var list = new List<Summary>();
        foreach (var f in Directory.GetFiles(Folder, "chat_*.json"))
        {
            var c = Get(Path.GetFileNameWithoutExtension(f));
            if (c is null || c.Lines.Count == 0) continue;
            var last = c.Lines.LastOrDefault(l => l.Role == "assistant") ?? c.Lines[^1];
            list.Add(new Summary(c.Id, c.Title, c.Created, c.Updated, c.Lines.Count, c.Local, Clip(last.Text, 120), c.Source));
        }
        return list.OrderByDescending(s => s.Updated).ToList();
    }

    public Chat? Get(string id)
    {
        if (!IsValidId(id)) return null;
        lock (_gate)
        {
            if (_cache.TryGetValue(id, out var c)) return c;
            var path = PathOf(id);
            if (!File.Exists(path)) return null;
            try
            {
                c = JsonSerializer.Deserialize<Chat>(File.ReadAllText(path), Json);
                if (c is not null) _cache[id] = c;
                return c;
            }
            catch (Exception) { return null; }
        }
    }

    [GeneratedRegex("^[a-z]{1,16}$")]
    private static partial Regex SourcePattern();

    /// <summary>A chat source as sent by an app ("car", "watch"), or null when missing or not a plain word.</summary>
    public static string? CleanSource(string? source)
    {
        var s = source?.Trim().ToLowerInvariant();
        return s is not null && SourcePattern().IsMatch(s) ? s : null;
    }

    /// <summary>"Car" / "Watch" for a source badge.</summary>
    public static string? SourceLabel(string? source) =>
        CleanSource(source) is { } s ? char.ToUpperInvariant(s[0]) + s[1..] : null;

    /// <summary>A chat's title: the first thing said, or for Car / Watch "Car · Sat 3:05 PM · question" /
    /// "Watch · Sat Dec 6 · question".</summary>
    public static string TitleFor(string text, string? source, DateTime now)
    {
        var said = text.ReplaceLineEndings(" ").Trim();
        var prefix = CleanSource(source) switch
        {
            null => null,
            "car" => $"Car · {now:ddd h:mm tt}",
            "watch" => $"Watch · {now:ddd MMM d}",
            var s => SourceLabel(s),
        };
        if (prefix is null) return Clip(said, 60);
        return said.Length == 0 ? prefix : prefix + " · " + Clip(said, 50);
    }

    /// <summary>Adds what you said (creating the chat on its first line). <paramref name="source"/> marks a chat started
    /// from Car mode or the watch (kept from the first line on).</summary>
    public void AddUser(string id, string text, bool local, List<string>? attachments = null, string? source = null)
    {
        if (!IsValidId(id)) return;
        source = CleanSource(source);
        lock (_gate)
        {
            var c = Get(id) ?? new Chat { Id = id, Created = DateTime.Now };
            if (c.Lines.Count == 0 && source is not null) c.Source = source;
            if (c.Lines.Count == 0 || string.IsNullOrWhiteSpace(c.Title)) c.Title = TitleFor(text, c.Source, DateTime.Now);
            c.Local = local;
            c.Lines.Add(new Line("user", text, DateTime.Now, null, attachments is { Count: > 0 } ? attachments : null));
            Save(c);
        }
    }

    /// <summary>Adds a reply (one per agent message event).</summary>
    public void AddAssistant(string id, string text, string? model)
    {
        if (!IsValidId(id) || string.IsNullOrWhiteSpace(text)) return;
        lock (_gate)
        {
            var c = Get(id);
            if (c is null) return;
            c.Lines.Add(new Line("assistant", text, DateTime.Now, model));
            Save(c);
        }
    }

    /// <summary>Permanently deletes the chat's file. (The caller also deletes the agent's session.)</summary>
    public bool Delete(string id)
    {
        if (!IsValidId(id)) return false;
        lock (_gate)
        {
            _cache.Remove(id);
            try { File.Delete(PathOf(id)); return true; }
            catch (IOException) { return false; }
        }
    }

    private void Save(Chat c)
    {
        c.Updated = DateTime.Now;
        _cache[c.Id] = c;
        var path = PathOf(c.Id);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(c, Json));
        File.Move(tmp, path, overwrite: true);
    }

    private static string PathOf(string id) => Path.Combine(Folder, id + ".json");

    private static string Clip(string s, int max)
    {
        s = s.Trim();
        return s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
    }
}
