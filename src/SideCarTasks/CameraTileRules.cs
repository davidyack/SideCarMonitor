namespace SideCarTasks;

/// <summary>
/// The Cameras tile (kiosk, desk; the phone has the same rules in Kotlin) shows the latest camera event while it's
/// recent: "Person at the door · Front door · 3 min ago". After <see cref="Window"/> it goes back to "3/7 live".
/// </summary>
public static class CameraTileRules
{
    /// <summary>How long a camera event stays on the tile after it started.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    /// <summary>A start this far in the future (clocks a little apart) still counts as now.</summary>
    private static readonly TimeSpan Skew = TimeSpan.FromMinutes(2);

    /// <summary>Longest description shown on a tile before it's clipped with "…".</summary>
    public const int MaxDescription = 60;

    /// <summary>
    /// The newest camera event (source "camera") that started within <see cref="Window"/> of <paramref name="now"/>,
    /// or default. House, door, weather and system events never count, nor events cleared from Activity
    /// (<paramref name="cleared"/>: Activity's Clear empties the tile too).
    /// </summary>
    public static T? Recent<T>(IEnumerable<T> events, Func<T, string?> source, Func<T, DateTime?> start, DateTime now, Func<T, bool>? cleared = null)
    {
        T? best = default;
        DateTime bestAt = DateTime.MinValue;
        foreach (var e in events)
        {
            if (source(e) != "camera" || start(e) is not DateTime at) continue;
            if (cleared is not null && cleared(e)) continue;
            var age = now - at;
            if (age > Window || age < -Skew) continue;
            if (at > bestAt) { best = e; bestAt = at; }
        }
        return best;
    }

    /// <summary>"just now", "1 min ago", "9 min ago".</summary>
    public static string Ago(DateTime start, DateTime now)
    {
        var minutes = (int)Math.Floor((now - start).TotalMinutes);
        return minutes < 1 ? "just now" : $"{minutes} min ago";
    }

    /// <summary>
    /// What the event was: the written description's first sentence (clipped to <paramref name="max"/>), else the label.
    /// </summary>
    public static string What(string? description, string? label, int max = MaxDescription)
    {
        var d = (description ?? "").Trim();
        if (d.Length == 0) return string.IsNullOrWhiteSpace(label) ? "Motion" : label.Trim();
        // First sentence only: ". " (or the end) closes it.
        var stop = d.IndexOf(". ", StringComparison.Ordinal);
        if (stop > 0) d = d[..stop];
        d = d.TrimEnd('.', ' ');
        if (d.Length > max) d = d[..(max - 1)].TrimEnd() + "…";
        return d;
    }

    /// <summary>"Person at the door · Front door · 3 min ago".</summary>
    public static string Line(string? description, string? label, string? camera, DateTime start, DateTime now, int max = MaxDescription)
    {
        var parts = new List<string> { What(description, label, max) };
        if (!string.IsNullOrWhiteSpace(camera)) parts.Add(camera.Trim());
        parts.Add(Ago(start, now));
        return string.Join(" · ", parts);
    }
}
