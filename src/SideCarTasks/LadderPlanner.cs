using System.Globalization;

namespace SideCarTasks;

/// <summary>One CD / bond in the ladder (face value, coupon %, maturity); <see cref="Account"/> is the account's name.</summary>
public sealed record LadderCd(string Symbol, string? Name, string Account, decimal Face, decimal? Rate, DateOnly Maturity, string? PortfolioId = null, string? CouponFrequency = null);

/// <summary>A yield curve point: years to maturity and yield in percent.</summary>
public sealed record CurvePoint(double Years, double Yield);

public sealed record LadderInput
{
    public DateOnly Today { get; init; }
    public IReadOnlyList<LadderCd> Cds { get; init; } = [];
    /// <summary>New money from cash the user chose to add (0 by default).</summary>
    public decimal NewCash { get; init; }
    public IReadOnlyList<CurvePoint> Curve { get; init; } = [];
    /// <summary>"treasury" (the daily par yield curve) or "holdings" (implied by the CDs held: the fallback).</summary>
    public string CurveSource { get; init; } = "treasury";
    public DateOnly? CurveAsOf { get; init; }
    /// <summary>The retirement plan's spending gap by year (what the ladder should cover), when there's a plan.</summary>
    public IReadOnlyDictionary<int, decimal>? IncomeGap { get; init; }
    /// <summary>Money maturing within this many months is free to re-ladder; later CDs stay put (no early sales).</summary>
    public int FreeMonths { get; init; } = 12;
}

public sealed record LadderMove(string Source, string? Name, DateOnly Available, decimal Amount, int RungYear, double TermYears, double Rate);
public sealed record LadderYearRow(int Year, decimal Face, decimal? AvgRate, bool Thin, bool Heavy, bool Target);
public sealed record LadderMonth(DateOnly Month, decimal Face);
public sealed record LadderShape(IReadOnlyList<LadderYearRow> Years, IReadOnlyList<LadderMonth> NextMonths, double AvgMaturityYears, decimal IncomePerYear,
    decimal MaturingNext12, double ShareWithin24Months, decimal IncomeAtRiskPerPoint);
public sealed record EarlySale(int Year, decimal Excess);
public sealed record LadderPlan(string Id, string Label, string Description, IReadOnlyList<LadderMove> Moves, LadderShape After, IReadOnlyList<EarlySale> EarlySales,
    decimal Unplaced, string Note);
public sealed record LadderTarget(string Id, string Label, string Description, int FirstOffset, int LastOffset);
public sealed record LadderResult(LadderShape Current, IReadOnlyList<LadderPlan> Plans, string Recommended, string Headline, string Why, string Confidence,
    IReadOnlyList<CurvePoint> Curve, string CurveNote, decimal FreeMoney, IReadOnlyList<string> Notes);

/// <summary>
/// The CD ladder planner (pure, unit tested): today's ladder by year and month; target ladders (equal 1–5 years,
/// 1–3 years for liquidity, 2–7 years to lock rates longer, and "match your retirement income needs" sized by the
/// plan's spending gap when there is one); for each, a concrete plan that only uses money that frees up naturally
/// (CDs maturing within <see cref="LadderInput.FreeMonths"/> months plus any new cash you add): each maturing CD rolls
/// into the rungs furthest below target that it can reach (at least 3 months away), splitting when needed; nothing is
/// sold early (rungs already over target are listed as an optional early sale with its cost caveat). Each plan's
/// resulting ladder, average maturity, income per year at the curve's rates, what matures each year and its
/// reinvestment-rate risk; and a rule-based recommendation. Per-holding amounts only (never an account total).
/// </summary>
public static class LadderPlanner
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    public static readonly LadderTarget[] Targets =
    [
        new("1-5", "1–5 years, equal rungs", "The classic ladder: a fifth matures every year", 1, 5),
        new("1-3", "1–3 years", "More liquidity, less rate lock", 1, 3),
        new("2-7", "2–7 years", "Lock today's rates longer", 2, 7),
        new("income", "Match your retirement income", "Rungs sized to the plan's spending gap each year", 1, 10),
    ];

    /// <summary>Linear interpolation on the curve (flat beyond the ends); null without points.</summary>
    public static double? RateAt(IReadOnlyList<CurvePoint> curve, double years)
    {
        if (curve.Count == 0) return null;
        var pts = curve.OrderBy(p => p.Years).ToList();
        if (years <= pts[0].Years) return pts[0].Yield;
        if (years >= pts[^1].Years) return pts[^1].Yield;
        for (var i = 1; i < pts.Count; i++)
            if (years <= pts[i].Years)
            {
                var a = pts[i - 1];
                var b = pts[i];
                return a.Yield + (b.Yield - a.Yield) * (years - a.Years) / (b.Years - a.Years);
            }
        return pts[^1].Yield;
    }

    /// <summary>The fallback curve implied by the CDs held: each CD's coupon at its years to maturity (averaged per
    /// whole year), so a plan still has rates when the Treasury curve can't be read.</summary>
    public static List<CurvePoint> ImpliedCurve(IEnumerable<LadderCd> cds, DateOnly today) =>
        cds.Where(c => c.Rate is > 0 && c.Maturity > today)
            .GroupBy(c => Math.Max(0.25, Math.Round((c.Maturity.DayNumber - today.DayNumber) / 365.25)))
            .Select(g => new CurvePoint(g.Key, (double)(g.Sum(c => c.Rate!.Value * c.Face) / Math.Max(1m, g.Sum(c => c.Face)))))
            .OrderBy(p => p.Years).ToList();

    private static DateOnly RungDate(int year) => new(year, 7, 1);

    public static double Years(DateOnly from, DateOnly to) => (to.DayNumber - from.DayNumber) / 365.25;

    /// <summary>The shape of a set of (maturity, face, rate) holdings.</summary>
    public static LadderShape Shape(IReadOnlyList<(DateOnly Maturity, decimal Face, double? Rate)> items, DateOnly today, (int First, int Last)? target = null)
    {
        var future = items.Where(i => i.Face > 0).ToList();
        var byYear = future.GroupBy(i => Math.Max(today.Year, i.Maturity.Year)).ToDictionary(g => g.Key, g => g.ToList());
        var years = new List<LadderYearRow>();
        if (byYear.Count > 0 || target is not null)
        {
            var first = Math.Min(byYear.Count > 0 ? byYear.Keys.Min() : int.MaxValue, target is { } t1 ? today.Year + t1.First : int.MaxValue);
            var last = Math.Max(byYear.Count > 0 ? byYear.Keys.Max() : int.MinValue, target is { } t2 ? today.Year + t2.Last : int.MinValue);
            var span = Enumerable.Range(first, last - first + 1).ToList();
            var inner = span.Where(y => y > today.Year).ToList();
            var avg = inner.Count > 0 ? inner.Average(y => byYear.TryGetValue(y, out var l) ? l.Sum(i => i.Face) : 0m) : 0m;
            foreach (var y in span)
            {
                var l = byYear.GetValueOrDefault(y) ?? [];
                var face = l.Sum(i => i.Face);
                var rated = l.Where(i => i.Rate is not null).ToList();
                decimal? rate = rated.Count > 0 ? Math.Round((decimal)rated.Sum(i => i.Rate!.Value * (double)i.Face) / Math.Max(1m, rated.Sum(i => i.Face)), 2) : null;
                var isTarget = target is { } t && y >= today.Year + t.First && y <= today.Year + t.Last;
                years.Add(new LadderYearRow(y, Math.Round(face, 0), rate, y > today.Year && avg > 0 && face < avg * 0.5m, y > today.Year && avg > 0 && face > avg * 1.75m, isTarget));
            }
        }
        var months = new List<LadderMonth>();
        var m0 = new DateOnly(today.Year, today.Month, 1);
        for (var k = 0; k < 12; k++)
        {
            var m = m0.AddMonths(k);
            months.Add(new LadderMonth(m, Math.Round(future.Where(i => (i.Maturity < today ? today : i.Maturity) is var d && d.Year == m.Year && d.Month == m.Month).Sum(i => i.Face), 0)));
        }
        var total = future.Sum(i => i.Face);
        var avgMat = total > 0 ? (double)future.Sum(i => (decimal)Math.Max(0, Years(today, i.Maturity)) * i.Face) / (double)total : 0;
        var income = future.Sum(i => i.Face * (decimal)(i.Rate ?? 0) / 100m);
        var next12 = future.Where(i => i.Maturity <= today.AddMonths(12)).Sum(i => i.Face);
        var within24 = future.Where(i => i.Maturity <= today.AddMonths(24)).Sum(i => i.Face);
        return new LadderShape(years, months, Math.Round(avgMat, 2), Math.Round(income, 0), Math.Round(next12, 0),
            total > 0 ? Math.Round((double)(within24 / total) * 100, 0) : 0, Math.Round(within24 * 0.01m, 0));
    }

    public static LadderResult Plan(LadderInput input)
    {
        var today = input.Today;
        var notes = new List<string>();
        var cds = input.Cds.Where(c => c.Face > 0).ToList();
        var curve = input.Curve.Count > 0 ? input.Curve.ToList() : ImpliedCurve(cds, today);
        var curveNote = input.CurveSource == "treasury" && input.Curve.Count > 0
            ? $"Treasury par yields{(input.CurveAsOf is { } a ? " as of " + a.ToString("MMM d, yyyy", Us) : "")} (estimate: brokered CDs usually pay close to these)"
            : curve.Count > 0 ? "Treasury curve unavailable: rates implied by the CDs you hold (estimate)" : "No rates available: income figures assume 0%";
        var cashRate = RateAt(curve, 0.25) ?? 0;
        var current = Shape(cds.Select(c => (c.Maturity, c.Face, c.Rate is { } r ? (double?)(double)r : null)).ToList(), today);
        var horizon = today.AddMonths(input.FreeMonths);
        var free = cds.Where(c => c.Maturity <= horizon).OrderBy(c => c.Maturity).ToList();
        var stay = cds.Where(c => c.Maturity > horizon).ToList();
        var sources = free.Select(c => (Source: c.Symbol, c.Name, Available: c.Maturity < today ? today : c.Maturity, Amount: c.Face)).ToList();
        if (input.NewCash > 0) sources.Insert(0, ("Cash", "New money from cash", today, input.NewCash));
        var freeMoney = sources.Sum(s => s.Amount);
        if (free.Any(c => c.Maturity < today)) notes.Add("Matured CDs still listed are treated as cash available today.");

        var plans = new List<LadderPlan>();
        // Leave as is: what's freed lands in the sweep at the short rate.
        {
            var items = stay.Select(c => (c.Maturity, c.Face, c.Rate is { } r ? (double?)(double)r : null)).ToList();
            var after = Shape(items, today);
            var sweepIncome = freeMoney * (decimal)cashRate / 100m;
            after = after with { IncomePerYear = Math.Round(after.IncomePerYear + sweepIncome, 0) };
            plans.Add(new LadderPlan("asis", "Leave as is", "Maturing CDs land in the sweep", [], after, [], freeMoney,
                freeMoney > 0 ? $"{Money(freeMoney)} frees up in the next {input.FreeMonths} months and would sit in cash at ~{cashRate:0.0#}% until you act." : "Nothing frees up soon."));
        }
        foreach (var t in Targets)
        {
            Dictionary<int, decimal> weights;
            if (t.Id == "income")
            {
                if (input.IncomeGap is null || input.IncomeGap.Count == 0) continue;
                weights = input.IncomeGap.Where(kv => kv.Key >= today.Year + 1 && kv.Key <= today.Year + 10 && kv.Value > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
                if (weights.Count == 0) continue;
            }
            else weights = Enumerable.Range(today.Year + t.FirstOffset, t.LastOffset - t.FirstOffset + 1).ToDictionary(y => y, _ => 1m);
            plans.Add(PlanFor(t, weights, stay, sources, curve, today, input.IncomeGap is not null && t.Id == "income"));
        }
        var (rec, headline, why, conf) = Recommend(input, plans, curve, current);
        return new LadderResult(current, plans, rec, headline, why, conf, curve.Select(p => new CurvePoint(p.Years, Math.Round(p.Yield, 2))).ToList(), curveNote, Math.Round(freeMoney, 0), notes);
    }

    private static LadderPlan PlanFor(LadderTarget t, Dictionary<int, decimal> weights, List<LadderCd> stay,
        List<(string Source, string? Name, DateOnly Available, decimal Amount)> sources, List<CurvePoint> curve, DateOnly today, bool income)
    {
        var rungs = weights.Keys.Order().ToList();
        var placed = rungs.ToDictionary(y => y, y => stay.Where(c => c.Maturity.Year == y).Sum(c => c.Face));
        var wsum = weights.Values.Sum();
        var money = stay.Where(c => rungs.Contains(c.Maturity.Year)).Sum(c => c.Face) + sources.Sum(s => s.Amount);
        // Income target: each rung aims at that year's gap (capped by the money); equal targets otherwise.
        var target = income && wsum <= money
            ? rungs.ToDictionary(y => y, y => weights[y])
            : rungs.ToDictionary(y => y, y => money * weights[y] / wsum);
        var moves = new List<LadderMove>();
        decimal unplaced = 0;
        foreach (var s in sources)
        {
            var eligible = rungs.Where(y => Years(s.Available, RungDate(y)) >= 0.25).ToList();
            if (eligible.Count == 0) { unplaced += s.Amount; continue; }
            var left = s.Amount;
            var chunk = Math.Max(100m, Math.Round(s.Amount / 200m, 0));
            var alloc = new Dictionary<int, decimal>();
            while (left > 0)
            {
                var amt = Math.Min(chunk, left);
                // The rung furthest below its target (relative), earliest first on ties.
                var y = eligible.OrderBy(r => target[r] > 0 ? placed[r] / target[r] : decimal.MaxValue).ThenBy(r => r).First();
                if (target[y] > 0 && placed[y] >= target[y] && eligible.All(r => placed[r] >= target[r]) && income)
                {
                    // Income target filled: the rest goes to the furthest rung (keeps the money laddered).
                    y = eligible.Max();
                }
                placed[y] += amt;
                alloc[y] = alloc.GetValueOrDefault(y) + amt;
                left -= amt;
            }
            foreach (var (y, amt) in alloc.OrderBy(kv => kv.Key))
            {
                var term = Years(s.Available, RungDate(y));
                moves.Add(new LadderMove(s.Source, s.Name, s.Available, Math.Round(amt, 0), y, Math.Round(term, 1), Math.Round(RateAt(curve, term) ?? 0, 2)));
            }
        }
        var items = stay.Select(c => (c.Maturity, c.Face, c.Rate is { } r ? (double?)(double)r : null))
            .Concat(moves.Select(m => (RungDate(m.RungYear), m.Amount, (double?)m.Rate))).ToList();
        var after = Shape(items, today, (rungs[0] - today.Year, rungs[^1] - today.Year));
        if (unplaced > 0) after = after with { IncomePerYear = Math.Round(after.IncomePerYear + unplaced * (decimal)(RateAt(curve, 0.25) ?? 0) / 100m, 0) };
        var early = rungs.Where(y => target[y] > 0 && stay.Where(c => c.Maturity.Year == y).Sum(c => c.Face) > target[y] * 1.25m)
            .Select(y => new EarlySale(y, Math.Round(stay.Where(c => c.Maturity.Year == y).Sum(c => c.Face) - target[y], 0))).ToList();
        var outside = stay.Where(c => !rungs.Contains(c.Maturity.Year)).Sum(c => c.Face);
        var note = (moves.Count == 0 ? "Nothing frees up soon enough to reshape this ladder; it changes as CDs mature." : $"{moves.Select(m => m.Source).Distinct().Count()} source{(moves.Select(m => m.Source).Distinct().Count() == 1 ? "" : "s")} roll into {moves.Select(m => m.RungYear).Distinct().Count()} rung{(moves.Select(m => m.RungYear).Distinct().Count() == 1 ? "" : "s")}.") +
                   (outside > 0 ? $" {Money(outside)} matures outside {rungs[0]}–{rungs[^1]} and stays where it is." : "") +
                   (income && weights.Values.Sum() > money ? " The ladder can't cover the whole gap; the rungs are scaled down." : "");
        return new LadderPlan(t.Id, t.Label, t.Description, moves, after, early, Math.Round(unplaced, 0), note);
    }

    private static (string Id, string Headline, string Why, string Confidence) Recommend(LadderInput input, List<LadderPlan> plans, List<CurvePoint> curve, LadderShape current)
    {
        var y1 = RateAt(curve, 1);
        var y5 = RateAt(curve, 5);
        var y7 = RateAt(curve, 7);
        var slope = y1 is { } a && y5 is { } b ? b - a : 0;
        var free = plans.First(p => p.Id == "asis").Unplaced;
        var thin = current.Years.Where(y => y.Thin).Select(y => y.Year).ToList();
        var heavy = current.Years.Where(y => y.Heavy).Select(y => y.Year).ToList();
        var shape = (thin.Count > 0 ? $" Thin years now: {string.Join(", ", thin)}." : "") + (heavy.Count > 0 ? $" Heavy: {string.Join(", ", heavy)}." : "");
        if (plans.Any(p => p.Id == "income") && input.IncomeGap is { Count: > 0 } gap && gap.Count(kv => kv.Key <= input.Today.Year + 5 && kv.Value > 0) >= 2)
            return ("income", "Match the ladder to your retirement income",
                "Your plan needs money from savings in the coming years: sizing each rung to that year's gap means every CD matures when you'll spend it, so you never sell anything at a bad time. It beats an equal ladder when spending is uneven." + shape, "medium");
        if (slope >= 0.4 && y7 is { } r7)
            return ("2-7", "Go 2–7 years and lock today's rates longer",
                $"The curve pays you to extend: ~{y5:0.00}% at 5 years and ~{r7:0.00}% at 7 vs ~{y1:0.00}% at 1. A 2–7 year ladder captures that term premium; keep near-term spending money in T-bills or the 1-year rung outside the ladder." + shape, "medium");
        if (slope <= -0.4)
            return ("1-5", "Keep a 1–5 year equal ladder; don't chase the short rate",
                $"Short rates (~{y1:0.00}% at 1 year) are above 5 years (~{y5:0.00}%), which usually means the market expects cuts: piling into short CDs means reinvesting more of it lower soon. An equal ladder locks part of today's yields while a fifth stays liquid every year." + shape, "medium");
        return ("1-5", "Even it out into a 1–5 year equal ladder",
            $"With a fairly flat curve (~{y1:0.00}% at 1 year, ~{y5:0.00}% at 5) there's little reason to bet on direction: equal rungs give a fifth back every year for spending or reinvesting, average out rate risk, and avoid a big lump renewing at one rate." +
            (free > 0 ? $" {Money(free)} frees up in the next year to do it with, no early sales needed." : "") + shape, free > 0 ? "medium" : "low");
    }

    public static string Money(decimal v) => (v < 0 ? "-" : "") + "$" + Math.Abs(Math.Round(v)).ToString("#,0", Us);

    /// <summary>
    /// The U.S. Treasury's daily par yield curve CSV (home.treasury.gov, "Date","1 Mo","1.5 Month","2 Mo","3 Mo",…,"30 Yr";
    /// newest row first): the newest dated row as curve points (years, yield %). Null when nothing parses.
    /// </summary>
    public static (DateOnly Date, List<CurvePoint> Points)? ParseTreasuryCsv(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv)) return null;
        var lines = csv.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2) return null;
        static string[] Cells(string l) => l.Split(',').Select(c => c.Trim().Trim('"')).ToArray();
        var head = Cells(lines[0]);
        var years = head.Select(h =>
        {
            var parts = h.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return (double?)null;
            var unit = parts[1].ToLowerInvariant();
            return unit.StartsWith("mo") ? n / 12 : unit.StartsWith("yr") || unit.StartsWith("year") ? n : unit.StartsWith("wk") || unit.StartsWith("week") ? n / 52 : null;
        }).ToArray();
        (DateOnly, List<CurvePoint>)? best = null;
        foreach (var line in lines.Skip(1))
        {
            var c = Cells(line);
            if (c.Length == 0 || !DateTime.TryParse(c[0], CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var dt)) continue;
            var pts = new List<CurvePoint>();
            for (var i = 1; i < c.Length && i < years.Length; i++)
                if (years[i] is { } y && double.TryParse(c[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 && v < 25)
                    pts.Add(new CurvePoint(Math.Round(y, 4), v));
            if (pts.Count < 3) continue;
            var d = DateOnly.FromDateTime(dt);
            if (best is null || d > best.Value.Item1) best = (d, pts.OrderBy(p => p.Years).ToList());
        }
        return best;
    }
}
