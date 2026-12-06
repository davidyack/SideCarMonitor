namespace SideCarTasks;

/// <summary>One completed trading day (oldest first in lists).</summary>
public sealed record DailyBar(DateOnly Date, decimal Open, decimal High, decimal Low, decimal Close, long Volume);

/// <summary>Today's live figures for one symbol (from the kiosk's last quote refresh).</summary>
public sealed record LiveQuote(decimal? Last, decimal? PrevClose, decimal? Open, decimal? High, decimal? Low, long? Volume, long? AverageVolume);

/// <summary>
/// One reason to take a look: <see cref="Kind"/> move (today's return in σ of the stock's own ~60-day volatility), gap
/// (open vs previous close in ATR(14)), range (today's high-low in ATR), volume (vs its own average, scaled to how much
/// of the session has passed) or drift (5- or 20-day return in σ·√n). <see cref="Level"/> is in those units (signed for
/// move, gap and drift), <see cref="Threshold"/> what it had to reach after the position's sensitivity.
/// </summary>
public sealed record WakeSignal(string Kind, double Level, double Threshold, bool Urgent, string Text)
{
    /// <summary>"up" / "down" for signed kinds, "" otherwise: a reversal is a new wake, not a repeat.</summary>
    public string Direction => Kind is "move" or "gap" or "drift" ? (Level >= 0 ? "up" : "down") : "";
}

/// <summary>Everything one evaluation needs. <see cref="History"/> holds completed days before today, oldest first.</summary>
/// <param name="SessionFraction">How much of today's regular session has passed (0..1); 1 after the close, null when
/// the market hasn't opened today (then only drift is checked on the last close).</param>
public sealed record MonitorInput(IReadOnlyList<DailyBar> History, LiveQuote Quote, double? SessionFraction);

/// <summary>
/// Position monitoring wake-ups (pure math, unit tested). Nothing here is a fixed percent: every test is relative to the
/// stock's own behaviour (volatility, ATR, average volume), and every threshold is divided by the position's
/// sensitivity (1 = normal; 2 = wakes on half the move; 0.5 = needs twice the move), which the agent tunes in the
/// position file. A wake only means "take a look"; the agent decides whether anything is worth telling.
/// </summary>
public static class MonitorSignals
{
    /// <summary>Base thresholds at sensitivity 1.</summary>
    public const double MoveSigma = 2.0, GapAtr = 1.0, RangeAtr = 1.75, VolumeRatio = 2.5, DriftSigma = 2.5;
    /// <summary>A signal this many times its threshold is urgent (runs even when the day's budget is spent, within the reserve).</summary>
    public const double UrgentFactor = 2.0;
    public const double MinSensitivity = 0.25, MaxSensitivity = 4.0;
    /// <summary>Volume isn't judged before this share of the day's usual volume would have traded (too noisy early).</summary>
    public const double MinVolumeFraction = 0.12;

    public static double ClampSensitivity(double s) => double.IsFinite(s) && s > 0 ? Math.Clamp(s, MinSensitivity, MaxSensitivity) : 1.0;

    /// <summary>Daily log returns from consecutive closes.</summary>
    public static List<double> Returns(IReadOnlyList<decimal> closes)
    {
        var r = new List<double>(Math.Max(0, closes.Count - 1));
        for (var i = 1; i < closes.Count; i++)
            if (closes[i - 1] > 0 && closes[i] > 0) r.Add(Math.Log((double)(closes[i] / closes[i - 1])));
        return r;
    }

    /// <summary>Sample standard deviation of the last <paramref name="window"/> daily returns; null with fewer than 20.</summary>
    public static double? Volatility(IReadOnlyList<decimal> closes, int window = 60)
    {
        var r = Returns(closes);
        if (r.Count < 20) return null;
        var last = r.Skip(Math.Max(0, r.Count - window)).ToList();
        var mean = last.Average();
        var v = last.Sum(x => (x - mean) * (x - mean)) / (last.Count - 1);
        var sd = Math.Sqrt(v);
        return sd > 1e-6 ? sd : null;
    }

    /// <summary>Average true range over the last <paramref name="period"/> days; null without period + 1 bars.</summary>
    public static double? Atr(IReadOnlyList<DailyBar> bars, int period = 14)
    {
        if (bars.Count < period + 1) return null;
        double sum = 0;
        for (var i = bars.Count - period; i < bars.Count; i++)
        {
            var b = bars[i];
            var prev = (double)bars[i - 1].Close;
            var tr = Math.Max((double)(b.High - b.Low), Math.Max(Math.Abs((double)b.High - prev), Math.Abs((double)b.Low - prev)));
            sum += tr;
        }
        var atr = sum / period;
        return atr > 0 ? atr : null;
    }

    /// <summary>Average daily volume over the last <paramref name="days"/> bars (0 volumes skipped); null when none.</summary>
    public static double? AverageVolume(IReadOnlyList<DailyBar> bars, int days = 20)
    {
        var v = bars.Skip(Math.Max(0, bars.Count - days)).Where(b => b.Volume > 0).Select(b => (double)b.Volume).ToList();
        return v.Count >= 5 ? v.Average() : null;
    }

    /// <summary>
    /// Share of a typical day's volume traded by this point of the session (U-shaped: busy open and close). Used to judge
    /// volume "for the time of day" from the daily average, since intraday volume history isn't kept.
    /// </summary>
    public static double ExpectedVolumeFraction(double sessionFraction)
    {
        var f = Math.Clamp(sessionFraction, 0, 1);
        // Cumulative of a U-shaped intensity 1 + 3(2f-1)^2 (normalized): heavier first and last half hours.
        double Cum(double x) => x + (Math.Pow(2 * x - 1, 3) + 1) / 2; // ∫0..x (1 + 3(2t-1)^2) dt = x + ((2x-1)^3 + 1)/2
        return Cum(f) / Cum(1);
    }

    public static readonly TimeOnly RegularOpen = new(9, 30), RegularClose = new(16, 0);

    /// <summary>
    /// The regular session's progress at an Eastern time (09:30 to the close): null before the open, 1 after the close.
    /// <paramref name="close"/> is the day's close from the market calendar (13:00 on an early-close day); null or
    /// unusable = 16:00.
    /// </summary>
    public static double? SessionFraction(TimeOnly eastern, TimeOnly? close = null)
    {
        var open = RegularOpen;
        var end = close is { } c && c > open.AddMinutes(30) ? c : RegularClose;
        if (eastern < open) return null;
        if (eastern >= end) return 1;
        return (eastern - open).TotalMinutes / (end - open).TotalMinutes;
    }

    /// <summary>A calendar close time like "13:00" (Tradier's open.end), or null.</summary>
    public static TimeOnly? ParseClose(string? hhmm) =>
        TimeOnly.TryParseExact(hhmm?.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var t) ? t : null;

    /// <summary>The wake-ups for one symbol now. Empty when nothing is unusual for this stock (or there's too little history).</summary>
    public static List<WakeSignal> Evaluate(MonitorInput input, double sensitivity = 1.0)
    {
        var s = ClampSensitivity(sensitivity);
        var result = new List<WakeSignal>();
        var bars = input.History;
        if (bars.Count < 21) return result;
        var closes = bars.Select(b => b.Close).ToList();
        var sigma = Volatility(closes);
        var atr = Atr(bars);
        var q = input.Quote;
        var prevClose = q.PrevClose ?? bars[^1].Close;
        var sessionOn = input.SessionFraction is not null;

        void Add(string kind, double level, double baseThreshold, string text)
        {
            var threshold = baseThreshold / s;
            if (Math.Abs(level) < threshold) return;
            result.Add(new WakeSignal(kind, Math.Round(level, 2), Math.Round(threshold, 2), Math.Abs(level) >= threshold * UrgentFactor, text));
        }

        if (sessionOn && q.Last is { } last && last > 0 && prevClose > 0 && sigma is { } sd)
        {
            var ret = Math.Log((double)(last / prevClose));
            var z = ret / sd;
            Add("move", z, MoveSigma, $"today {Pct(ret)} = {z:+0.0;-0.0}σ of its daily volatility ({Pct(sd, false)} a day over ~60 days)");
        }
        if (sessionOn && q.Open is { } open && open > 0 && prevClose > 0 && atr is { } a1)
        {
            var gap = (double)(open - prevClose) / a1;
            Add("gap", gap, GapAtr, $"opened {Pct(Math.Log((double)(open / prevClose)))} from the last close = {gap:+0.0;-0.0} ATR(14)");
        }
        if (sessionOn && q.High is { } hi && q.Low is { } lo && hi > lo && atr is { } a2)
        {
            var range = (double)(hi - lo) / a2;
            Add("range", range, RangeAtr, $"today's high-low range is {range:0.0}× its ATR(14)");
        }
        if (sessionOn && q.Volume is { } vol && vol > 0)
        {
            var avg = q.AverageVolume is > 0 ? (double)q.AverageVolume.Value : AverageVolume(bars);
            var expected = ExpectedVolumeFraction(input.SessionFraction!.Value);
            if (avg is { } av && expected >= MinVolumeFraction)
            {
                var ratio = vol / (av * expected);
                Add("volume", ratio, VolumeRatio, $"volume {vol:N0} is {ratio:0.0}× normal for this point of the session (avg {av:N0}/day)");
            }
        }
        if (sigma is { } sd2)
        {
            var nowPrice = sessionOn && q.Last is > 0 ? q.Last.Value : bars[^1].Close;
            WakeSignal? best = null;
            foreach (var n in new[] { 5, 20 })
            {
                if (closes.Count < n + 1) continue;
                // With today's live price the window ends today, so start n-1 completed days back.
                var startClose = sessionOn ? closes[^n] : closes[^(n + 1)];
                if (startClose <= 0 || nowPrice <= 0) continue;
                var ret = Math.Log((double)(nowPrice / startClose));
                var level = ret / (sd2 * Math.Sqrt(n));
                var threshold = DriftSigma / s;
                if (Math.Abs(level) < threshold) continue;
                var sig = new WakeSignal("drift", Math.Round(level, 2), Math.Round(threshold, 2), Math.Abs(level) >= threshold * UrgentFactor,
                    $"{n}-day move {Pct(ret)} = {level:+0.0;-0.0}σ·√{n}");
                if (best is null || Math.Abs(sig.Level) > Math.Abs(best.Level)) best = sig;
            }
            if (best is not null) result.Add(best);
        }
        return result;
    }

    private static string Pct(double logReturn, bool signed = true)
    {
        var p = (Math.Exp(logReturn) - 1) * 100;
        return signed ? $"{p:+0.0;-0.0}%" : $"{Math.Abs(logReturn) * 100:0.0}%";
    }
}

/// <summary>What was last woken for one symbol and signal kind (so the same move doesn't wake twice).</summary>
public sealed record WakeMemory(DateOnly Date, string Direction, double Level);

/// <summary>De-duplication, budget, priorities and weekly spreading for the position monitor (unit tested).</summary>
public static class MonitorRules
{
    /// <summary>Drift wakes are remembered this many days (it's a slow signal; the same drift shouldn't wake daily).</summary>
    public const int DriftMemoryDays = 5;

    /// <summary>
    /// Wake again for the same kind only when it's a new day (intraday kinds), the direction reversed, or the signal grew
    /// clearly beyond what was already looked at: by at least half its threshold and at least 1 unit.
    /// </summary>
    public static bool ShouldWake(WakeMemory? previous, DateOnly today, WakeSignal signal)
    {
        if (previous is null) return true;
        var sameWindow = signal.Kind == "drift"
            ? today.DayNumber - previous.Date.DayNumber < DriftMemoryDays
            : previous.Date == today;
        if (!sameWindow) return true;
        if (previous.Direction != signal.Direction) return true;
        return Math.Abs(signal.Level) >= Math.Abs(previous.Level) + Math.Max(1.0, signal.Threshold * 0.5);
    }

    /// <summary>Urgent work may run past the daily budget by this many turns (at least 2, about 10% of the budget).</summary>
    public static int Reserve(int dailyTurns) => Math.Max(2, (int)Math.Ceiling(dailyTurns * 0.1));

    public enum BudgetDecision { Run, Defer }

    /// <summary>Whether one more turn may run today: anything while under budget; urgent work also within the reserve.</summary>
    public static BudgetDecision Budget(int usedToday, int dailyTurns, bool urgent)
    {
        if (dailyTurns <= 0) return BudgetDecision.Defer;
        if (usedToday < dailyTurns) return BudgetDecision.Run;
        return urgent && usedToday < dailyTurns + Reserve(dailyTurns) ? BudgetDecision.Run : BudgetDecision.Defer;
    }

    /// <summary>Kinds of monitor work, most important first (the queue runs in this order, urgent before everything).</summary>
    public static readonly string[] Priority = ["signal", "event", "followup", "setup", "sweep", "weekly", "portfolio"];

    public static int Rank(string kind, bool urgent) => urgent ? -1 : Array.IndexOf(Priority, kind) is var i and >= 0 ? i : Priority.Length;

    private static readonly string[] DayNames = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];

    /// <summary>Parses "mon,tue,wed" (three-letter or full names) into days; empty / unreadable → Monday to Friday.</summary>
    public static List<DayOfWeek> ParseDays(string? text)
    {
        var days = (text ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.Trim().ToLowerInvariant())
            .Select(d => Array.FindIndex(DayNames, n => d.StartsWith(n, StringComparison.Ordinal)))
            .Where(i => i >= 0).Distinct().Order().Select(i => (DayOfWeek)i).ToList();
        return days.Count > 0 ? days : [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];
    }

    /// <summary>The weekly review day for a symbol: the review days spread by a stable hash of the symbol.</summary>
    public static DayOfWeek WeeklyDay(string symbol, IReadOnlyList<DayOfWeek> days)
    {
        if (days.Count == 0) return DayOfWeek.Saturday;
        uint h = 2166136261;
        foreach (var c in symbol.ToUpperInvariant()) { h ^= c; h *= 16777619; }
        return days[(int)(h % (uint)days.Count)];
    }

    /// <summary>Spreads symbols evenly over the review days (sorted, round robin), so a handful of names doesn't land on one day.</summary>
    public static Dictionary<string, DayOfWeek> WeeklyPlan(IEnumerable<string> symbols, IReadOnlyList<DayOfWeek> days)
    {
        var list = symbols.Select(s => s.ToUpperInvariant()).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
        var plan = new Dictionary<string, DayOfWeek>(StringComparer.OrdinalIgnoreCase);
        if (days.Count == 0) return plan;
        // Start from the hash day of the first symbol so adding a name doesn't reshuffle everything onto Monday.
        var offset = list.Count > 0 ? days.ToList().IndexOf(WeeklyDay(list[0], days)) : 0;
        for (var i = 0; i < list.Count; i++) plan[list[i]] = days[(offset + i) % days.Count];
        return plan;
    }

    /// <summary>The day the weekly portfolio note runs: the last review day of the week.</summary>
    public static DayOfWeek PortfolioDay(IReadOnlyList<DayOfWeek> days) => days.Count == 0 ? DayOfWeek.Saturday : days[^1];

    /// <summary>CD / bond maturity wake-ups: 30 and 7 days before, and once matured.</summary>
    public static string? MaturityStage(int daysToMaturity) => daysToMaturity switch
    {
        <= 0 => "matured",
        <= 7 => "7d",
        <= 30 => "30d",
        _ => null,
    };

    /// <summary>SEC forms worth a look for a holding (others, like 13F filed BY the company or 11-K, are ignored).</summary>
    public static bool IsInterestingForm(string form)
    {
        var f = form.Trim().ToUpperInvariant();
        if (f.EndsWith("/A", StringComparison.Ordinal)) f = f[..^2];
        return f is "8-K" or "10-Q" or "10-K" or "6-K" or "20-F" or "40-F" or "3" or "4" or "5" or "144" or "SC 13D" or "SC 13G" or "SCHEDULE 13D" or "SCHEDULE 13G"
            or "S-3" or "S-3ASR" or "S-1" or "DEF 14A" or "DEFA14A" or "PRE 14A" or "SC TO-T" or "SC 14D9" or "425" or "NT 10-K" or "NT 10-Q"
            || f.StartsWith("424B", StringComparison.Ordinal);
    }

    /// <summary>Insider and routine forms (and their amendments, "/A") don't need their own turn: they're batched into
    /// the next look at the name.</summary>
    public static bool IsBatchedForm(string form)
    {
        var f = form.Trim().ToUpperInvariant();
        if (f.EndsWith("/A", StringComparison.Ordinal)) f = f[..^2].TrimEnd();
        return f is "3" or "4" or "5" or "144" or "SC 13G" or "SCHEDULE 13G" or "DEFA14A" or "424B2" or "424B3";
    }

    /// <summary>A booked follow-up must be at least this far ahead ("now" or a past time would run at once and could loop).</summary>
    public static readonly TimeSpan FollowUpMinAhead = TimeSpan.FromHours(1);

    /// <summary>How many follow-ups one monitor turn may book: a follow-up turn one (so follow-ups can't fan out), others two.</summary>
    public static int FollowUpsPerTurn(bool fromFollowUp) => fromFollowUp ? 1 : 2;

    /// <summary>
    /// The position monitor's own check on a follow-up a monitor turn wants to book (on top of the scheduler's rules):
    /// at least <see cref="FollowUpMinAhead"/> ahead, and at most <see cref="FollowUpsPerTurn"/> per turn. Null = fine.
    /// <paramref name="when"/> null (unreadable) is left to the scheduler, which explains the format.
    /// </summary>
    public static string? CheckFollowUpBooking(DateTime? when, DateTime now, int bookedThisTurn, bool fromFollowUp)
    {
        if (bookedThisTurn >= FollowUpsPerTurn(fromFollowUp))
            return fromFollowUp
                ? "This follow-up already booked its one next follow-up; put anything else in the position file's next check or key dates."
                : $"This look already booked {FollowUpsPerTurn(false)} follow-ups; put anything else in the position file's key dates.";
        if (when is { } w && w < now + FollowUpMinAhead)
            return "Follow-ups must be at least an hour ahead (a check for now belongs in this look). Pick a later time, e.g. the day after the event.";
        return null;
    }
}

/// <summary>One piece of position-monitor work waiting in its queue (persisted in the monitor's state file).</summary>
public sealed class MonitorWork
{
    public string Id { get; set; } = "";
    /// <summary>signal, event, followup, setup, sweep, weekly, portfolio.</summary>
    public string Kind { get; set; } = "";
    public List<string> Symbols { get; set; } = [];
    public List<string> Reasons { get; set; } = [];
    public bool Urgent { get; set; }
    public DateTime Created { get; set; }
    /// <summary>Set when the budget pushed it to a later day.</summary>
    public DateTime? DeferredAt { get; set; }
    public int Attempts { get; set; }
}

/// <summary>A routine filing (Form 4, 144...) waiting to ride along with the next look at its symbol or the sweep.</summary>
public sealed record PendingNote(string Symbol, string Reason, DateTime Added);

/// <summary>
/// The position monitor's queue rules (unit tested): one item per kind and symbol (new reasons join it), a scheduled
/// sweep / portfolio note merges with any earlier one still waiting (yesterday's deferred sweep and today's become one
/// look, not two stale duplicates), routine filings waiting in <see cref="PendingNote"/>s join the next look at their
/// symbol, and the queue is capped (the least important, oldest work goes first).
/// </summary>
public static class MonitorQueue
{
    public const int MaxItems = 60;
    public const int MaxReasons = 40;
    public const int MaxPending = 120;
    public static readonly TimeSpan PendingMaxAge = TimeSpan.FromDays(7);

    private static bool IsLook(string kind) => kind is "signal" or "event" or "followup";

    /// <summary>
    /// Adds work (merging as above) and returns the item it landed in. Pending notes for the item's symbols are moved
    /// into its reasons. The queue is trimmed to <see cref="MaxItems"/> afterwards.
    /// </summary>
    public static MonitorWork Add(List<MonitorWork> queue, string kind, IEnumerable<string> symbols, IEnumerable<string> reasons, bool urgent,
        DateTime now, List<PendingNote>? pending = null)
    {
        var syms = symbols.Distinct().ToList();
        var why = reasons.Where(r => r.Trim().Length > 0).Distinct().ToList();
        MonitorWork? existing = null;
        if (kind is "sweep" or "portfolio")
            existing = queue.FirstOrDefault(w => w.Kind == kind);
        else if (syms.Count == 1 && (IsLook(kind) || kind is "setup" or "weekly"))
            existing = queue.FirstOrDefault(w => w.Symbols.Count == 1 && w.Symbols[0] == syms[0] && (w.Kind == kind || (IsLook(w.Kind) && IsLook(kind))));

        MonitorWork item;
        if (existing is null)
        {
            item = new MonitorWork { Id = Guid.NewGuid().ToString("N")[..8], Kind = kind, Symbols = syms, Reasons = why, Urgent = urgent, Created = now };
            queue.Add(item);
        }
        else
        {
            item = existing;
            if (kind is "sweep" or "portfolio" && (item.Created.Date < now.Date || item.DeferredAt is not null))
            {
                // An earlier sweep / note still waiting (usually deferred by the budget): today's replaces it, keeping
                // whatever extra it carried, so one current look runs instead of a stale one plus today's.
                var from = (item.DeferredAt ?? item.Created).ToString("ddd MMM d", System.Globalization.CultureInfo.InvariantCulture);
                var carried = item.Reasons.Where(r => !why.Contains(r) && !r.StartsWith("Also covers the ", StringComparison.Ordinal)).ToList();
                item.Reasons = [.. why, .. carried];
                if (item.Created.Date < now.Date) item.Reasons.Add($"Also covers the {kind} waiting since {from} (it was deferred).");
                item.Symbols = syms.Count > 0 ? syms : item.Symbols;
                item.Created = now;
                item.DeferredAt = null;
                item.Attempts = 0;
            }
            else
            {
                foreach (var r in why) if (!item.Reasons.Contains(r)) item.Reasons.Add(r);
                foreach (var s in syms) if (!item.Symbols.Contains(s)) item.Symbols.Add(s);
            }
            item.Urgent |= urgent;
            if (urgent) item.DeferredAt = null; // an urgent wake can use the reserve today
            // A signal outranks an event or follow-up in the same item.
            if (MonitorRules.Rank(kind, false) < MonitorRules.Rank(item.Kind, false)) item.Kind = kind;
        }
        if (pending is not null)
            foreach (var note in TakePending(pending, item.Symbols.Contains))
                if (!item.Reasons.Contains(note)) item.Reasons.Add(note);
        if (item.Reasons.Count > MaxReasons) item.Reasons.RemoveRange(1, item.Reasons.Count - MaxReasons); // keep the first (the main reason) and the newest
        Trim(queue);
        return item;
    }

    /// <summary>Caps the queue: drops non-urgent work first, the least important kind first, oldest first. Returns what was dropped.</summary>
    public static List<MonitorWork> Trim(List<MonitorWork> queue, int max = MaxItems)
    {
        var dropped = new List<MonitorWork>();
        while (queue.Count > Math.Max(0, max))
        {
            var victim = queue.OrderBy(w => w.Urgent).ThenByDescending(w => MonitorRules.Rank(w.Kind, false)).ThenBy(w => w.Created).First();
            queue.Remove(victim);
            dropped.Add(victim);
        }
        return dropped;
    }

    /// <summary>Keeps routine-filing notes for later: de-duplicated, at most a week old and <see cref="MaxPending"/> in all.</summary>
    public static void AddPending(List<PendingNote> pending, string symbol, IEnumerable<string> reasons, DateTime now)
    {
        pending.RemoveAll(p => now - p.Added > PendingMaxAge);
        foreach (var r in reasons)
            if (r.Trim().Length > 0 && !pending.Any(p => p.Symbol == symbol && p.Reason == r)) pending.Add(new PendingNote(symbol, r, now));
        if (pending.Count > MaxPending) pending.RemoveRange(0, pending.Count - MaxPending);
    }

    /// <summary>Removes and returns ("SYMBOL: reason") the notes whose symbol matches.</summary>
    public static List<string> TakePending(List<PendingNote> pending, Func<string, bool> symbol)
    {
        var taken = pending.Where(p => symbol(p.Symbol)).ToList();
        pending.RemoveAll(taken.Contains);
        return taken.Select(p => $"{p.Symbol}: {p.Reason}").ToList();
    }
}
