using System.Text.Json;
using System.Text.Json.Serialization;
using SideCarMonitor.Models;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// Position files: the monitor's brief per monitored security, one JSON file per symbol in
/// %APPDATA%\SideCarMonitor\position-files\&lt;SYMBOL&gt;.json (written atomically). One file per symbol, not per
/// portfolio holding: the thesis is about the security, and the same symbol held in two accounts shares it (weights are
/// given per portfolio and in total). The agent writes them from monitor turns (and user chats); the user adds
/// corrections from any device ("edit note"), which the agent must respect and can't remove.
/// </summary>
public sealed class PositionFileStore
{
    public static string Folder { get; } = Path.Combine(AppSettings.SettingsDirectory, "position-files");

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Lock _lock = new();
    private readonly double _defaultSensitivity;

    /// <summary>Raised (any thread) when a file changed: the symbol.</summary>
    public event Action<string>? Changed;

    public PositionFileStore(double defaultSensitivity = 1.0) => _defaultSensitivity = MonitorSignals.ClampSensitivity(defaultSensitivity);

    /// <summary>
    /// The account totals (total across portfolios, each portfolio's value) that must never show in a position file.
    /// Everything the agent wrote is masked with them (<see cref="PositionFiles.Redact"/>) when a file is read, so the
    /// kiosk page, the phone / desk (gateway) and the agent's own prompt never see one, whatever an older file holds.
    /// </summary>
    public Func<IReadOnlyList<decimal>>? Sensitive { get; set; }

    private IReadOnlyList<decimal> _amounts = [];
    private DateTime _amountsAt = DateTime.MinValue;

    /// <summary>The totals, recomputed at most every 30 seconds (Get is called per holding in some lists).</summary>
    private IReadOnlyList<decimal> Amounts()
    {
        if (Sensitive is null) return [];
        if (DateTime.UtcNow - _amountsAt < TimeSpan.FromSeconds(30)) return _amounts;
        try { _amounts = Sensitive(); } catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { }
        _amountsAt = DateTime.UtcNow;
        return _amounts;
    }

    private static string? PathFor(string symbol) => PositionFiles.FileName(symbol) is { } name ? Path.Combine(Folder, name) : null;

    /// <summary>The file for a symbol (account totals masked), or null when there's none yet.</summary>
    public PositionFile? Get(string symbol)
    {
        if (PathFor(symbol) is not { } path) return null;
        var amounts = Amounts(); // outside the lock: it reads the stocks snapshot
        PositionFile? f;
        lock (_lock)
        {
            try { f = File.Exists(path) ? JsonSerializer.Deserialize<PositionFile>(File.ReadAllText(path), Json) : null; }
            catch (Exception ex) when (ex is JsonException or IOException) { return null; }
        }
        if (f is not null && amounts.Count > 0) PositionFiles.Redact(f, amounts);
        return f;
    }

    /// <summary>The file for a symbol, a new empty one when there's none (not saved until changed).</summary>
    public PositionFile GetOrNew(string symbol) =>
        Get(symbol) ?? new PositionFile { Symbol = StockMath.NormalizeSymbol(symbol), Created = DateTime.Now, Sensitivity = _defaultSensitivity };

    /// <summary>Loads (or starts) the file, applies <paramref name="change"/> and saves it.</summary>
    public PositionFile Edit(string symbol, Action<PositionFile> change)
    {
        if (PathFor(symbol) is not { } path) throw new ArgumentException("Not a symbol");
        PositionFile f;
        var amounts = Amounts();
        lock (_lock)
        {
            f = GetOrNew(symbol);
            change(f);
            PositionFiles.TrimLog(f);
            if (amounts.Count > 0) PositionFiles.Redact(f, amounts); // saved masked, not only shown masked
            Directory.CreateDirectory(Folder);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(f, Json));
            File.Move(tmp, path, overwrite: true);
        }
        Changed?.Invoke(f.Symbol);
        return f;
    }

    /// <summary>For the gateway and apps: the file's fields plus a Markdown view (no dollar amounts are ever stored here).</summary>
    public static object ToJson(PositionFile? f, string symbol, bool monitored) => f is null
        ? new { symbol = StockMath.NormalizeSymbol(symbol), exists = false, monitored }
        : new
        {
            symbol = f.Symbol, exists = true, monitored, created = f.Created, updated = f.Updated,
            thesis = f.Thesis, whatMatters = f.WhatMatters, whatWouldChange = f.WhatWouldChange,
            keyDates = f.KeyDates.Select(d => new { date = d.Date, what = d.What }), levels = f.Levels,
            sensitivity = f.Sensitivity, sensitivityWhy = f.SensitivityWhy,
            lastReviewed = f.LastReviewed, reviewed = f.Reviewed, nextCheck = f.NextCheck,
            userNotes = f.UserNotes.Select(n => new { at = n.At, text = n.Text, device = n.Device }),
            log = f.Log.AsEnumerable().Reverse().Take(20).Select(l => new { at = l.At, reason = l.Reason, summary = l.Summary, published = l.Published }),
            markdown = PositionFiles.Markdown(f, 10),
        };
}
