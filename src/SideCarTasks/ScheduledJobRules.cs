using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>
/// One piece of work the assistant scheduled for itself ("check the weather for my drive on Sunday afternoon"):
/// the kiosk runs it as a background agent turn at <see cref="NextRun"/> and delivers the result to Workstream.
/// Stored by the kiosk in %APPDATA%\SideCarMonitor\scheduled-jobs.json.
/// </summary>
public sealed class ScheduledJob
{
    public string Id { get; set; } = "";
    /// <summary>A short name for lists and the Workstream card title.</summary>
    public string Title { get; set; } = "";
    public DateTime Created { get; set; }
    /// <summary>The chat turn that asked for it, and the device it came from (kiosk, phone/desk, phone queued).</summary>
    public string CreatedTurn { get; set; } = "";
    public string CreatedDevice { get; set; } = "";
    /// <summary>First run, local time. Repeats keep its clock time (and day of the month for monthly).</summary>
    public DateTime When { get; set; }
    /// <summary>"" (once), "hourly", "daily", "weekdays", "weekly:sun,wed" or "monthly".</summary>
    public string Repeat { get; set; } = "";
    /// <summary>What the assistant should do when it runs (written by the assistant).</summary>
    public string Instructions { get; set; } = "";
    /// <summary>What the user actually said when asking for it.</summary>
    public string OriginalRequest { get; set; } = "";
    /// <summary>"workstream", "workstream+phone", "workstream+speak" or "workstream+phone+speak"; research briefs:
    /// "note" plus any of "+workstream", "+phone", "+speak".</summary>
    public string Deliver { get; set; } = "workstream";
    /// <summary>active, done (a one-time job that ran), cancelled, missed (a one-time job the kiosk was off for).</summary>
    public string Status { get; set; } = "active";
    /// <summary>The next run, local wall-clock time (for lists and the phone).</summary>
    public DateTime? NextRun { get; set; }
    /// <summary>The same instant in UTC: what the kiosk compares with the clock, so the repeated hour when daylight saving
    /// ends is neither skipped nor run twice. Null on jobs saved before it existed (derived from <see cref="NextRun"/>).</summary>
    public DateTime? NextRunUtc { get; set; }
    public DateTime? LastRun { get; set; }
    /// <summary>ok, late (ran late, ok), error, missed, cancelled (cancelled while it ran; nothing delivered), running.</summary>
    public string LastStatus { get; set; } = "";
    /// <summary>One line: the result's title, or why it failed.</summary>
    public string LastResult { get; set; } = "";
    /// <summary>The start of the last result's text (for the phone's notification), at most 600 characters.</summary>
    public string LastBody { get; set; } = "";
    /// <summary>Where the last result went: "workstream", "activity" (Workstream was down), plus "+phone" / "+speak".</summary>
    public string LastDeliveredTo { get; set; } = "";
    /// <summary>Changes on every run, so the phone notifies once per result.</summary>
    public string LastRunId { get; set; } = "";
    public int Runs { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string CancelledBy { get; set; } = "";
    /// <summary>"" for the user's own jobs; "monitor" for a follow-up the position monitor booked for itself (one-time,
    /// for one monitored <see cref="Symbol"/>, delivered back into the monitor rather than to Workstream).</summary>
    public string Kind { get; set; } = "";
    public string Symbol { get; set; } = "";
    /// <summary>Research briefs (<see cref="Kind"/> "brief"): the topic and optional focus the user asked about.</summary>
    public string Topic { get; set; } = "";
    public string Focus { get; set; } = "";
    /// <summary>Research briefs: the note the last run saved in Notes › Agent briefs (kiosk note id and path), and when.</summary>
    public string LastNoteId { get; set; } = "";
    public string LastNotePath { get; set; } = "";
    public DateTime? LastBriefAt { get; set; }

    public bool IsMonitorFollowUp => Kind == "monitor";
    public bool IsBrief => Kind == ResearchBriefRules.Kind;

    public bool Active => Status == "active";
    public bool Repeats => Repeat.Length > 0;
    public bool ToPhone => Deliver.Contains("phone", StringComparison.Ordinal);
    public bool Spoken => Deliver.Contains("speak", StringComparison.Ordinal);
}

/// <summary>The pure rules for scheduled jobs (unit tested): repeats, next run (DST-safe), caps, late/missed, the result envelope.</summary>
public static class ScheduledJobRules
{
    /// <summary>Most jobs that can be waiting at once (the position monitor's own follow-ups aren't counted).</summary>
    public const int MaxActive = 20;
    /// <summary>The position monitor may keep this many follow-ups waiting per monitored symbol...</summary>
    public const int MaxMonitorPerSymbol = 3;
    /// <summary>...each at most this far ahead.</summary>
    public static readonly TimeSpan MonitorMaxAhead = TimeSpan.FromDays(120);

    /// <summary>...and at least this far ahead (a follow-up "now" would just re-run the check that booked it).</summary>
    public static readonly TimeSpan MonitorMinAhead = TimeSpan.FromHours(1);

    /// <summary>Why a monitor follow-up can't be booked, or null. Only one-time checks for a monitored symbol, 1 hour to 120 days ahead.</summary>
    public static string? CheckMonitorFollowUp(DateTime when, string repeat, bool symbolMonitored, int activeForSymbol, DateTime now)
    {
        if (!symbolMonitored) return "Follow-ups can only be booked for a monitored symbol (pass symbol).";
        if (repeat.Length > 0) return "Monitor follow-ups are one-time checks (no repeat); the daily sweep and weekly review already repeat.";
        if (activeForSymbol >= MaxMonitorPerSymbol) return $"There are already {MaxMonitorPerSymbol} follow-ups waiting for this symbol; cancel one (list_scheduled) or fold this into it.";
        if (when < now.AddMinutes(-1)) return "That time is in the past.";
        if (when < now + MonitorMinAhead) return "Follow-ups must be at least an hour ahead; anything sooner belongs in this check.";
        if (when > now + MonitorMaxAhead) return "That's more than 120 days ahead; note it in the position file's key dates instead.";
        return null;
    }
    /// <summary>How far ahead a job can be scheduled.</summary>
    public static readonly TimeSpan MaxAhead = TimeSpan.FromDays(366);
    /// <summary>Up to this late it still counts as on time (the kiosk checks about every minute).</summary>
    public static readonly TimeSpan OnTimeGrace = TimeSpan.FromMinutes(5);
    /// <summary>A run the kiosk was off for still happens (saying it ran late) up to this late; after that it's missed.</summary>
    public static readonly TimeSpan LateWindow = TimeSpan.FromHours(12);

    public const string IdPrefix = "job_";
    private static readonly Regex IdPattern = new("^job_[0-9a-f]{8,32}$", RegexOptions.CultureInvariant);
    public static bool IsValidId(string? id) => id is not null && IdPattern.IsMatch(id);
    public static string NewId() => IdPrefix + Guid.NewGuid().ToString("N")[..12];

    private static readonly string[] Days = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];

    /// <summary>"" for once; null when not understood. Nothing more often than hourly.</summary>
    public static string? NormalizeRepeat(string? s)
    {
        s = (s ?? "").Trim().ToLowerInvariant();
        if (s is "" or "none" or "once" or "no") return "";
        if (s is "hourly" or "daily" or "weekdays" or "monthly") return s;
        if (s is "weekly") return null; // which day? (weekly:sun)
        if (s.StartsWith("weekly:", StringComparison.Ordinal))
        {
            var days = s[7..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(d => d.Length >= 3 ? d[..3] : d).ToList();
            return days.Count > 0 && days.All(Days.Contains)
                ? "weekly:" + string.Join(",", Days.Where(days.Contains))
                : null;
        }
        return null;
    }

    /// <summary>workstream (default), workstream+phone, workstream+speak, workstream+phone+speak; null when not understood.</summary>
    public static string? NormalizeDeliver(string? s)
    {
        s = (s ?? "").Trim().ToLowerInvariant().Replace(" ", "");
        if (s.Length == 0) return "workstream";
        var parts = s.Split(['+', ',', '&'], StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        if (parts.Count == 0 || parts.Any(p => p is not ("workstream" or "phone" or "speak"))) return null;
        return "workstream" + (parts.Contains("phone") ? "+phone" : "") + (parts.Contains("speak") ? "+speak" : "");
    }

    public static string RepeatText(string repeat, DateTime when) => repeat switch
    {
        "" => "",
        "hourly" => "every hour",
        "daily" => $"every day at {when:h:mm tt}",
        "weekdays" => $"every weekday at {when:h:mm tt}",
        "monthly" => $"every month on the {when.Day} at {when:h:mm tt}",
        _ when repeat.StartsWith("weekly:", StringComparison.Ordinal) =>
            "every " + string.Join(", ", repeat[7..].Split(',').Select(d => char.ToUpperInvariant(d[0]) + d[1..])) + $" at {when:h:mm tt}",
        _ => repeat,
    };

    public static string DeliverText(string deliver) => deliver.StartsWith("note", StringComparison.Ordinal) ? ResearchBriefRules.DeliverText(deliver) :
        "Workstream" + (deliver.Contains("phone") ? " and a phone notification" : "") + (deliver.Contains("speak") ? (deliver.Contains("phone") ? ", and" : " and") + " spoken on the kiosk" : "");

    /// <summary>Why a new job can't be scheduled, or null when it can.</summary>
    public static string? CheckNew(DateTime when, int activeCount, DateTime now)
    {
        if (activeCount >= MaxActive) return $"There are already {MaxActive} scheduled jobs; cancel one first.";
        if (when < now.AddMinutes(-1)) return "That time is in the past.";
        if (when > now + MaxAhead) return "That's more than a year ahead.";
        return null;
    }

    public enum Timing { NotDue, OnTime, Late, Missed }

    /// <summary>Whether a run due at <paramref name="due"/> should happen now, happen late, or count as missed.</summary>
    public static Timing TimingOf(DateTime due, DateTime now)
    {
        if (due > now) return Timing.NotDue;
        var late = now - due;
        return late <= OnTimeGrace ? Timing.OnTime : late <= LateWindow ? Timing.Late : Timing.Missed;
    }

    /// <summary>
    /// The first run strictly after <paramref name="after"/> for a job first due at <paramref name="first"/>, or null
    /// for a one-time job. Daily, weekly and monthly runs keep the wall-clock time across DST changes (a time that
    /// doesn't exist on the spring-forward day moves forward by the gap); hourly runs are every 60 real minutes.
    /// </summary>
    public static DateTime? NextAfter(DateTime first, string repeat, DateTime after, TimeZoneInfo? tz = null)
    {
        tz ??= TimeZoneInfo.Local;
        first = DateTime.SpecifyKind(first, DateTimeKind.Unspecified);
        after = DateTime.SpecifyKind(after, DateTimeKind.Unspecified);
        if (repeat.Length == 0) return null;
        if (first > after) return Valid(first, tz);

        if (repeat == "hourly")
        {
            var firstUtc = TimeZoneInfo.ConvertTimeToUtc(Valid(first, tz), tz);
            var afterUtc = TimeZoneInfo.ConvertTimeToUtc(Valid(after, tz), tz);
            var hours = Math.Floor((afterUtc - firstUtc).TotalHours) + 1;
            var next = TimeZoneInfo.ConvertTimeFromUtc(firstUtc.AddHours(hours), tz);
            return DateTime.SpecifyKind(next, DateTimeKind.Unspecified);
        }

        var at = first.TimeOfDay;
        for (var day = after.Date; day <= after.Date.AddDays(400); day = day.AddDays(1))
        {
            var ok = repeat switch
            {
                "daily" => true,
                "weekdays" => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
                "monthly" => day.Day == Math.Min(first.Day, DateTime.DaysInMonth(day.Year, day.Month)),
                _ when repeat.StartsWith("weekly:", StringComparison.Ordinal) => repeat[7..].Split(',').Contains(Days[(int)day.DayOfWeek]),
                _ => false,
            };
            if (!ok) continue;
            var candidate = Valid(day + at, tz);
            if (candidate > after) return candidate;
        }
        return null;
    }

    /// <summary>
    /// <see cref="NextAfter"/> on the real clock: the first run strictly after the instant <paramref name="afterUtc"/>, as
    /// UTC. Hourly runs are every 60 real minutes from the first run, so the hour repeated when daylight saving ends runs
    /// twice (once per real hour) instead of being skipped; the other repeats keep their wall-clock time, and a time that
    /// happens twice that night runs at its first occurrence after <paramref name="afterUtc"/>.
    /// </summary>
    public static DateTime? NextAfterUtc(DateTime first, string repeat, DateTime afterUtc, TimeZoneInfo? tz = null)
    {
        tz ??= TimeZoneInfo.Local;
        afterUtc = DateTime.SpecifyKind(afterUtc, DateTimeKind.Utc);
        if (repeat.Length == 0) return null;
        var firstUtc = ToUtc(first, tz);
        if (firstUtc > afterUtc) return firstUtc;
        if (repeat == "hourly") return firstUtc.AddHours(Math.Floor((afterUtc - firstUtc).TotalHours) + 1);

        var afterLocal = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(afterUtc, tz), DateTimeKind.Unspecified);
        // At most two tries: a wall-clock time the repeated hour has already passed moves on to the next run.
        for (var i = 0; i < 2; i++)
        {
            if (NextAfter(first, repeat, afterLocal, tz) is not { } local) return null;
            if (FirstUtcAfter(local, afterUtc, tz) is { } u) return u;
            afterLocal = local;
        }
        return null;
    }

    /// <summary>A local wall-clock time as UTC (past a spring-forward gap; the earlier instant when it happens twice).</summary>
    public static DateTime ToUtc(DateTime local, TimeZoneInfo? tz = null)
    {
        tz ??= TimeZoneInfo.Local;
        local = Valid(local, tz);
        if (tz.IsAmbiguousTime(local))
            return DateTime.SpecifyKind(local - tz.GetAmbiguousTimeOffsets(local).Max(), DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeToUtc(local, tz);
    }

    /// <summary>A UTC instant as local wall-clock time (kind Unspecified, as jobs store it).</summary>
    public static DateTime ToLocal(DateTime utc, TimeZoneInfo? tz = null) =>
        DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), tz ?? TimeZoneInfo.Local), DateTimeKind.Unspecified);

    /// <summary>When a job is next due, in UTC (older saved jobs only have the local time).</summary>
    public static DateTime? DueUtc(ScheduledJob job, TimeZoneInfo? tz = null) =>
        job.NextRunUtc is { } u ? DateTime.SpecifyKind(u, DateTimeKind.Utc) : job.NextRun is { } n ? ToUtc(n, tz) : null;

    /// <summary>The first instant of a wall-clock time that's after <paramref name="afterUtc"/>, or null.</summary>
    private static DateTime? FirstUtcAfter(DateTime local, DateTime afterUtc, TimeZoneInfo tz)
    {
        local = Valid(local, tz);
        if (tz.IsAmbiguousTime(local))
        {
            foreach (var offset in tz.GetAmbiguousTimeOffsets(local).OrderByDescending(o => o))
            {
                var u = DateTime.SpecifyKind(local - offset, DateTimeKind.Utc);
                if (u > afterUtc) return u;
            }
            return null;
        }
        var utc = TimeZoneInfo.ConvertTimeToUtc(local, tz);
        return utc > afterUtc ? utc : null;
    }

    /// <summary>A wall-clock time that exists in <paramref name="tz"/> (moved past a spring-forward gap).</summary>
    private static DateTime Valid(DateTime t, TimeZoneInfo tz)
    {
        t = DateTime.SpecifyKind(t, DateTimeKind.Unspecified);
        for (var i = 0; i < 16 && tz.IsInvalidTime(t); i++) t = t.AddMinutes(15);
        return t;
    }

    // ---- The job turn's reply -------------------------------------------------------------------

    public sealed record Option(string Id, string Label, string Description);

    /// <summary>
    /// What a scheduled run produced: a prepared result (<see cref="Kind"/> "prepared") or a decision the user should
    /// make ("decision", with 2-10 options).
    /// </summary>
    public sealed record Envelope(string Kind, string Title, string Body, IReadOnlyList<Option> Options, string? Recommended,
        string Urgency, IReadOnlyList<(string Title, string Url)> Sources);

    private static readonly Regex OptionId = new("^[A-Za-z0-9._:\\-]{1,64}$", RegexOptions.CultureInvariant);
    private static readonly Regex MdLink = new(@"\[([^\]\n]{1,200})\]\((https?://[^\s)]{1,2000})\)", RegexOptions.CultureInvariant);

    /// <summary>
    /// Reads the job turn's JSON envelope {kind, title, body, options?, recommended?, urgency?, sources?}. Anything
    /// else (plain text, broken JSON, a decision with fewer than two options) becomes a prepared result titled
    /// <paramref name="fallbackTitle"/> with the reply as its body.
    /// </summary>
    public static Envelope ParseEnvelope(string? reply, string fallbackTitle)
    {
        reply = (reply ?? "").Trim();
        var fallback = Short(fallbackTitle.Trim().Length > 0 ? fallbackTitle.Trim() : "Scheduled job result", 200);
        JsonObject? o = null;
        var start = reply.IndexOf('{');
        var end = reply.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            try { o = JsonNode.Parse(reply[start..(end + 1)]) as JsonObject; }
            catch (JsonException) { }
        }
        if (o is null || S(o, "body") is not { Length: > 0 } body)
        {
            var text = StripFences(reply);
            return new Envelope("prepared", fallback, text.Length > 0 ? text : "(The scheduled job finished without a result.)", [], null, "medium", Links(text));
        }

        var title = S(o, "title") is { Length: > 0 } t ? Short(t, 200) : fallback;
        var urgency = S(o, "urgency")?.ToLowerInvariant() is { } u && u is "low" or "medium" or "high" or "critical" ? u : "medium";
        var sources = new List<(string, string)>();
        foreach (var n in o["sources"] as JsonArray ?? [])
        {
            if (n is JsonObject so && S(so, "url") is { } url && IsWeb(url)) sources.Add((S(so, "title") is { Length: > 0 } st ? Short(st, 200) : new Uri(url).Host, url));
            else if (n is JsonValue v && v.TryGetValue<string>(out var su) && IsWeb(su)) sources.Add((new Uri(su).Host, su));
        }
        if (sources.Count == 0) sources.AddRange(Links(body));

        var options = new List<Option>();
        foreach (var n in o["options"] as JsonArray ?? [])
        {
            string label, id, desc = "";
            if (n is JsonValue v && v.TryGetValue<string>(out var ls)) { label = ls; id = ""; }
            else if (n is JsonObject oo) { label = S(oo, "label") ?? S(oo, "title") ?? ""; id = S(oo, "id") ?? ""; desc = S(oo, "description") ?? ""; }
            else continue;
            if (label.Trim().Length == 0) continue;
            if (!OptionId.IsMatch(id) || options.Any(x => x.Id == id)) id = $"opt{options.Count + 1}";
            options.Add(new Option(id, Short(label.Trim(), 200), Short(desc.Trim(), 1000)));
            if (options.Count == 10) break;
        }
        var kind = S(o, "kind")?.ToLowerInvariant() == "decision" && options.Count >= 2 ? "decision" : "prepared";
        if (kind == "prepared" && options.Count > 0) // a "decision" without enough options: keep what it said
            body += "\n\n" + string.Join("\n", options.Select(x => $"- {x.Label}" + (x.Description.Length > 0 ? $": {x.Description}" : "")));
        string? recommended = null;
        if (kind == "decision" && S(o, "recommended") is { Length: > 0 } rec)
            recommended = options.FirstOrDefault(x => x.Id == rec || string.Equals(x.Label, rec, StringComparison.OrdinalIgnoreCase))?.Id;
        return new Envelope(kind, title, body.Trim(), kind == "decision" ? options : [], recommended, urgency, sources.Take(10).ToList());
    }

    private static string? S(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static bool IsWeb(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";
    private static List<(string, string)> Links(string text) =>
        MdLink.Matches(text).Select(m => (m.Groups[1].Value, m.Groups[2].Value)).DistinctBy(l => l.Item2).Take(10).ToList();

    private static string StripFences(string s)
    {
        s = s.Trim();
        if (!s.StartsWith("```", StringComparison.Ordinal)) return s;
        var firstLine = s.IndexOf('\n');
        s = firstLine < 0 ? "" : s[(firstLine + 1)..];
        if (s.EndsWith("```", StringComparison.Ordinal)) s = s[..^3];
        return s.Trim();
    }

    public static string Short(string s, int max) => s.Length > max ? s[..(max - 1)] + "…" : s;
}
