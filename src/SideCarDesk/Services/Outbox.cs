using System.Text.Json;

namespace SideCarDesk.Services;

/// <summary>
/// One write waiting for the kiosk: sent with <see cref="Key"/> as its Idempotency-Key. <see cref="Files"/> are
/// pictures (in the desk's attachments folder, see ImageAttachments) uploaded to /api/attachments first, their ids added to the
/// body's "attachments". <see cref="Slow"/> allows a long answer (the agent replying, share actions).
/// </summary>
public sealed record OutboxItem(string Key, string Path, string Body, DateTime At, string Label, string[]? Files = null, bool Slow = false);

/// <summary>
/// Writes saved before they're sent, so nothing is lost when the kiosk is out of reach (like the phone's
/// outbox). Kept in %LOCALAPPDATA%\SideCarDesk\outbox.json across restarts.
/// </summary>
public sealed class Outbox
{
    private static readonly string FilePath = Path.Combine(PairingStore.Folder, "outbox.json");
    private readonly object _gate = new();
    private List<OutboxItem> _items;

    public event Action? Changed;

    public Outbox()
    {
        try { _items = File.Exists(FilePath) ? JsonSerializer.Deserialize<List<OutboxItem>>(File.ReadAllText(FilePath)) ?? [] : []; }
        catch (JsonException) { _items = []; }
    }

    public IReadOnlyList<OutboxItem> Items { get { lock (_gate) return _items.ToList(); } }

    public int Count { get { lock (_gate) return _items.Count; } }

    public void Add(OutboxItem item)
    {
        lock (_gate) { _items.Add(item); Save(); }
        Changed?.Invoke();
    }

    public void Remove(string key)
    {
        lock (_gate) { if (_items.RemoveAll(i => i.Key == key) == 0) return; Save(); }
        Changed?.Invoke();
    }

    /// <summary>Updates a waiting item in place (after its pictures were uploaded), keeping its position.</summary>
    public void Replace(OutboxItem item)
    {
        lock (_gate)
        {
            var i = _items.FindIndex(x => x.Key == item.Key);
            if (i < 0) return;
            _items[i] = item;
            Save();
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(PairingStore.Folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(_items));
    }
}
