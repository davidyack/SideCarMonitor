using System.Text;
using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>
/// The monitor's brief on one monitored security (one per symbol, shared by every portfolio holding it), kept by the
/// kiosk in %APPDATA%\SideCarMonitor\position-files\&lt;SYMBOL&gt;.json. The agent writes and maintains it from monitor
/// turns; <see cref="UserNotes"/> are the user's own corrections ("I hold WES for the distribution"), which the agent
/// can read but never change or remove, and must respect.
/// </summary>
public sealed class PositionFile
{
    public string Symbol { get; set; } = "";
    public DateTime Created { get; set; }
    public DateTime? Updated { get; set; }
    /// <summary>Why own it (one short paragraph).</summary>
    public string Thesis { get; set; } = "";
    /// <summary>What matters for this name (drivers, metrics, macro links).</summary>
    public string WhatMatters { get; set; } = "";
    /// <summary>What would change the view.</summary>
    public string WhatWouldChange { get; set; } = "";
    public List<KeyDate> KeyDates { get; set; } = [];
    /// <summary>Price levels worth watching and why (per-share prices, never account dollars).</summary>
    public string Levels { get; set; } = "";
    /// <summary>Wake-up sensitivity: 1 normal, 2 = wakes on half the usual move, 0.5 = needs twice the move (0.25-4).</summary>
    public double Sensitivity { get; set; } = 1.0;
    /// <summary>Why the sensitivity is what it is (the agent records its reasoning).</summary>
    public string SensitivityWhy { get; set; } = "";
    public DateTime? LastReviewed { get; set; }
    /// <summary>What the last review looked at (filings, news, options, peers...).</summary>
    public string Reviewed { get; set; } = "";
    /// <summary>When and why to look next (the agent's own note; follow-ups are booked as scheduled monitor checks).</summary>
    public string NextCheck { get; set; } = "";
    public List<UserNote> UserNotes { get; set; } = [];
    /// <summary>Newest last; the last <see cref="PositionFiles.MaxLog"/> are kept.</summary>
    public List<LogEntry> Log { get; set; } = [];

    public sealed class KeyDate
    {
        public string Date { get; set; } = "";
        public string What { get; set; } = "";
    }

    public sealed class UserNote
    {
        public DateTime At { get; set; }
        public string Text { get; set; } = "";
        public string Device { get; set; } = "";
    }

    public sealed class LogEntry
    {
        public DateTime At { get; set; }
        /// <summary>Why the monitor looked (setup, signal, filing, earnings, sweep, weekly, follow-up, user).</summary>
        public string Reason { get; set; } = "";
        /// <summary>One or two lines on what it found.</summary>
        public string Summary { get; set; } = "";
        /// <summary>none, prepared, signal or decision.</summary>
        public string Published { get; set; } = "none";
    }

    public bool IsEmpty => Thesis.Length == 0 && WhatMatters.Length == 0 && WhatWouldChange.Length == 0;
}

/// <summary>Rules for position files (unit tested): what an update may change, caps, and the Markdown view.</summary>
public static class PositionFiles
{
    public const int MaxLog = 80;
    public const int MaxUserNotes = 30;
    public const int MaxKeyDates = 20;

    private static readonly Regex SymbolPattern = new(@"^[A-Z0-9.\-]{1,15}$", RegexOptions.CultureInvariant);

    /// <summary>The file name for a symbol, or null when the symbol isn't safe to use as one.</summary>
    public static string? FileName(string symbol)
    {
        var s = symbol.Trim().ToUpperInvariant().Replace('/', '.');
        return SymbolPattern.IsMatch(s) && !s.StartsWith('.') ? s + ".json" : null;
    }

    /// <summary>What an agent update carries; null fields are left as they are.</summary>
    public sealed record Update(string? Thesis, string? WhatMatters, string? WhatWouldChange, IReadOnlyList<PositionFile.KeyDate>? KeyDates,
        string? Levels, double? Sensitivity, string? SensitivityWhy, string? Reviewed, string? NextCheck, string? LogSummary, string? LogReason,
        bool MarkReviewed);

    /// <summary>Applies an agent update. User notes are never touched. Returns what changed (for the tool's answer).</summary>
    public static List<string> Apply(PositionFile file, Update u, DateTime now)
    {
        var changed = new List<string>();
        void Set(string? value, int max, Func<string> get, Action<string> set, string name)
        {
            if (value is null) return;
            var v = Clean(value, max);
            if (v == get()) return;
            set(v);
            changed.Add(name);
        }
        Set(u.Thesis, 2000, () => file.Thesis, v => file.Thesis = v, "thesis");
        Set(u.WhatMatters, 2000, () => file.WhatMatters, v => file.WhatMatters = v, "whatMatters");
        Set(u.WhatWouldChange, 2000, () => file.WhatWouldChange, v => file.WhatWouldChange = v, "whatWouldChange");
        Set(u.Levels, 1000, () => file.Levels, v => file.Levels = v, "levels");
        Set(u.SensitivityWhy, 600, () => file.SensitivityWhy, v => file.SensitivityWhy = v, "sensitivityWhy");
        Set(u.Reviewed, 1500, () => file.Reviewed, v => file.Reviewed = v, "reviewed");
        Set(u.NextCheck, 400, () => file.NextCheck, v => file.NextCheck = v, "nextCheck");
        if (u.Sensitivity is { } s)
        {
            var c = Math.Round(MonitorSignals.ClampSensitivity(s), 2);
            if (Math.Abs(c - file.Sensitivity) > 0.001) { file.Sensitivity = c; changed.Add("sensitivity"); }
        }
        if (u.KeyDates is { } dates)
        {
            file.KeyDates = dates.Where(d => d.What.Trim().Length > 0)
                .Select(d => new PositionFile.KeyDate { Date = Clean(d.Date, 40), What = Clean(d.What, 200) })
                .Take(MaxKeyDates).ToList();
            changed.Add("keyDates");
        }
        if (u.MarkReviewed) file.LastReviewed = now;
        if (u.LogSummary is { } log && log.Trim().Length > 0)
        {
            file.Log.Add(new PositionFile.LogEntry { At = now, Reason = Clean(u.LogReason ?? "review", 80), Summary = Clean(log, 600) });
            changed.Add("log");
        }
        TrimLog(file);
        if (changed.Count > 0 || u.MarkReviewed) file.Updated = now;
        return changed;
    }

    public static void TrimLog(PositionFile file)
    {
        if (file.Log.Count > MaxLog) file.Log.RemoveRange(0, file.Log.Count - MaxLog);
        if (file.UserNotes.Count > MaxUserNotes) file.UserNotes.RemoveRange(0, file.UserNotes.Count - MaxUserNotes);
    }

    /// <summary>Adds the user's correction (kept even when the agent rewrites the rest).</summary>
    public static bool AddUserNote(PositionFile file, string text, string device, DateTime now)
    {
        var t = Clean(text, 1000);
        if (t.Length == 0) return false;
        file.UserNotes.Add(new PositionFile.UserNote { At = now, Text = t, Device = Clean(device, 20) });
        file.Updated = now;
        TrimLog(file);
        return true;
    }

    /// <summary>
    /// Masks the account totals (<see cref="MonitorPrivacy"/>) in everything the agent wrote: thesis, what matters, what
    /// would change, key dates, levels, sensitivity reason, what was reviewed, next check and the log. The user's own
    /// notes are left as written. Returns true when anything changed.
    /// </summary>
    public static bool Redact(PositionFile f, IEnumerable<decimal> sensitive)
    {
        var amounts = sensitive.ToList();
        if (amounts.Count == 0) return false;
        var changed = false;
        string R(string s)
        {
            var r = MonitorPrivacy.Redact(s, amounts);
            if (r != s) changed = true;
            return r;
        }
        f.Thesis = R(f.Thesis);
        f.WhatMatters = R(f.WhatMatters);
        f.WhatWouldChange = R(f.WhatWouldChange);
        f.Levels = R(f.Levels);
        f.SensitivityWhy = R(f.SensitivityWhy);
        f.Reviewed = R(f.Reviewed);
        f.NextCheck = R(f.NextCheck);
        foreach (var d in f.KeyDates) d.What = R(d.What);
        foreach (var l in f.Log) l.Summary = R(l.Summary);
        return changed;
    }

    /// <summary>Text cleaned of control characters, trimmed and cut to <paramref name="max"/>.</summary>
    public static string Clean(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var t = new string(s.Where(c => c == '\n' || !char.IsControl(c)).ToArray()).Trim();
        return t.Length > max ? t[..(max - 1)] + "…" : t;
    }

    /// <summary>The file as Markdown, for the agent's prompt and the apps' holding detail.</summary>
    public static string Markdown(PositionFile f, int logEntries = 8)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {f.Symbol} position file");
        if (f.UserNotes.Count > 0)
        {
            sb.AppendLine("## The user's notes (always respect these)");
            foreach (var n in f.UserNotes) sb.AppendLine($"- {n.At:yyyy-MM-dd}: {n.Text}");
        }
        void Section(string title, string text) { if (text.Length > 0) { sb.AppendLine($"## {title}"); sb.AppendLine(text); } }
        Section("Thesis", f.Thesis);
        Section("What matters", f.WhatMatters);
        Section("What would change the view", f.WhatWouldChange);
        if (f.KeyDates.Count > 0)
        {
            sb.AppendLine("## Key dates");
            foreach (var d in f.KeyDates) sb.AppendLine($"- {d.Date}: {d.What}");
        }
        Section("Levels", f.Levels);
        sb.AppendLine("## Sensitivity");
        sb.AppendLine($"{f.Sensitivity:0.##}" + (f.SensitivityWhy.Length > 0 ? $" ({f.SensitivityWhy})" : ""));
        if (f.LastReviewed is { } lr) sb.AppendLine($"Last reviewed: {lr:yyyy-MM-dd HH:mm}");
        Section("What was reviewed", f.Reviewed);
        Section("Next check", f.NextCheck);
        if (f.Log.Count > 0 && logEntries > 0)
        {
            sb.AppendLine("## Recent log");
            foreach (var l in f.Log.TakeLast(logEntries).Reverse())
                sb.AppendLine($"- {l.At:yyyy-MM-dd HH:mm} [{l.Reason}{(l.Published != "none" ? ", published " + l.Published : "")}] {l.Summary}");
        }
        return sb.ToString().TrimEnd();
    }
}
