using System.Globalization;
using System.Text.Json.Nodes;

namespace SideCarTasks.Retirement;

// ---- The year-by-year budget (profile.budget; null = the simple essential + discretionary numbers) ----

/// <summary>Budget categories (for grouping and the template). Health is out-of-pocket only: health insurance, Medicare and
/// IRMAA are added by the plan's Healthcare section, so they don't belong in the budget.</summary>
public static class BudgetCategories
{
    public static readonly string[] All = ["housing", "utilities", "food", "transport", "travel", "health", "insurance", "gifts", "personal", "entertainment", "upkeep", "other"];

    public static string Label(string c) => c switch
    {
        "housing" => "Housing", "utilities" => "Utilities", "food" => "Food", "transport" => "Transport / cars", "travel" => "Travel",
        "health" => "Health (out-of-pocket)", "insurance" => "Insurance (home, auto, umbrella)", "gifts" => "Gifts", "personal" => "Personal",
        "entertainment" => "Entertainment", "upkeep" => "Home upkeep", _ => "Other",
    };

    public static string Normalize(string? c) => All.Contains((c ?? "").Trim().ToLowerInvariant()) ? c!.Trim().ToLowerInvariant() : "other";
}

/// <summary>How an item's amount grows: cpi (general inflation, i.e. flat in today's dollars), healthcare (healthcare
/// inflation, like the plan's healthcare costs) or real (a fixed growth above inflation, <see cref="BudgetItem.RealGrowth"/>).</summary>
public static class BudgetInflation
{
    public const string Cpi = "cpi", Healthcare = "healthcare", Real = "real";
    public static string Normalize(string? s) => s is Healthcare or Real ? s : Cpi;
}

/// <summary>A point in time: a person's age (person 0 = you, 1 = spouse; a single household always uses person 0) or a
/// calendar year (the year wins when both are set).</summary>
public sealed class BudgetWhen
{
    public int Person { get; set; }
    public int? Age { get; set; }
    public int? Year { get; set; }
}

/// <summary>A life-stage change: from this age (of <see cref="Person"/>) or year on, the item costs <see cref="Amount"/> a
/// year (today's dollars) instead. Later steps win.</summary>
public sealed class BudgetStep
{
    public int Person { get; set; }
    public int? FromAge { get; set; }
    public int? FromYear { get; set; }
    public double Amount { get; set; }
    public string Label { get; set; } = "";
}

/// <summary>A cost that comes back every few years (a car every 8 years), on top of the item's yearly amount, while the
/// item is in effect. First at <see cref="FirstYear"/>, else when <see cref="Person"/> reaches <see cref="FirstAge"/>, else
/// when the item starts.</summary>
public sealed class BudgetRepeat
{
    public int EveryYears { get; set; } = 8;
    public double Amount { get; set; }
    public int Person { get; set; }
    public int? FirstAge { get; set; }
    public int? FirstYear { get; set; }
}

public sealed class BudgetItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "other";
    /// <summary>Today's dollars a year (before steps).</summary>
    public double Amount { get; set; }
    /// <summary>Required (essential) or discretionary (guardrails cut only discretionary).</summary>
    public bool Essential { get; set; } = true;
    public string Inflation { get; set; } = BudgetInflation.Cpi;
    /// <summary>With inflation "real": growth a year above inflation (0.01 = 1%).</summary>
    public double RealGrowth { get; set; }
    /// <summary>From (null = from now).</summary>
    public BudgetWhen? Start { get; set; }
    /// <summary>Until (the first age / year it no longer applies; null = to the end of the plan).</summary>
    public BudgetWhen? End { get; set; }
    /// <summary>Share that continues after the first death (0-1); null = the profile's survivor spending share.</summary>
    public double? SurvivorShare { get; set; }
    public BudgetRepeat? Repeat { get; set; }
    public List<BudgetStep> Steps { get; set; } = [];
    /// <summary>One-cell overrides: calendar year → that year's amount (today's dollars), replacing the computed one.</summary>
    public Dictionary<int, double> Overrides { get; set; } = [];
    public string Note { get; set; } = "";
}

public sealed class BudgetProfile
{
    public List<BudgetItem> Items { get; set; } = [];
    /// <summary>Started from the typical template (<see cref="Budget.Seed"/>).</summary>
    public bool Seeded { get; set; }
    /// <summary>Changed by the user since (the accuracy checklist notes an untouched template).</summary>
    public bool Edited { get; set; }
    /// <summary>The first-year essential / discretionary totals the profile's spending numbers were last synced to, and that
    /// year (0 = never synced). A what-if that changes the spending numbers scales the budget by number / ref.</summary>
    public double RefEssential { get; set; }
    public double RefDiscretionary { get; set; }
    public int RefYear { get; set; }
}

// ---- Output (PlanResult.Budget) ----

public sealed class BudgetSegment
{
    public int FromYear { get; set; }
    public int ToYear { get; set; }
    public int FromAge { get; set; }
    public int ToAge { get; set; }
    public double Amount { get; set; }
}

public sealed class BudgetRowOut
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public bool Essential { get; set; }
    public string Inflation { get; set; } = "";
    public double SurvivorShare { get; set; }
    /// <summary>Today's dollars (entered prices) by year, aligned with <see cref="BudgetYearsOut.Years"/>.</summary>
    public double[] Amounts { get; set; } = [];
    /// <summary>Years whose amount is a one-cell override.</summary>
    public int[] OverrideYears { get; set; } = [];
    /// <summary>The item's timeline as runs of the same amount (repeats and overrides show as one-year runs).</summary>
    public List<BudgetSegment> Timeline { get; set; } = [];
    /// <summary>The timeline in words ("$9,000 until 80, $5,000 until 87, then none").</summary>
    public string Summary { get; set; } = "";
}

/// <summary>The budget expanded year by year (today's dollars; healthcare-inflation items are shown at today's prices and
/// grow faster than inflation in the plan). Spending, not wealth: never masked.</summary>
public sealed class BudgetYearsOut
{
    public int[] Years { get; set; } = [];
    /// <summary>The older person's age each year (the template's life stages follow it).</summary>
    public int[] Ages { get; set; } = [];
    public List<BudgetRowOut> Items { get; set; } = [];
    public double[] Essential { get; set; } = [];
    public double[] Discretionary { get; set; } = [];
    public double[] Total { get; set; } = [];
    public bool Seeded { get; set; }
    public bool Edited { get; set; }
    public string Note { get; set; } = "";
    public string Source { get; set; } = "";
}

/// <summary>The budget compiled for the projection: per plan year, today's dollars, by required / discretionary, by
/// inflation class (cpi incl. real growth vs healthcare) and for the couple vs the survivor.</summary>
public sealed class BudgetArrays
{
    public double[] Ec = [], Eh = [], Dc = [], Dh = [], EcS = [], EhS = [], DcS = [], DhS = [];
    public double RefE, RefD;
}

/// <summary>
/// The year-by-year budget (unit tested in RetirementBudgetTests): items, each required or discretionary, with start / end
/// ages or years, life-stage steps, repeats and one-cell overrides, expanded to a year grid. The projection uses it in place
/// of the flat essential / discretionary numbers (and the 75+ decline). The profile's spending numbers stay equal to the
/// budget's first year (<see cref="Sync"/>), so everything that reads or changes them keeps working: a what-if or a Get on
/// track lever that changes them scales the budget by new / old (discretionary items for "spend less"), and
/// <see cref="Bake"/> writes such a change into the items when it's adopted.
/// </summary>
public static class Budget
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private static string M(double v) => "$" + Math.Round(Math.Abs(v)).ToString("N0", Us);

    public static bool On(RetirementProfile p) => p.Budget is { Items.Count: > 0 };

    // ---- Expansion ----

    /// <summary>Birth year per person (a single household maps person 1 to person 0).</summary>
    private static int[] BirthYears(RetirementProfile p, int fallbackYear)
    {
        var b0 = p.Primary?.BirthDate?.Year ?? fallbackYear - 55;
        var b1 = p.Married && p.Spouse?.BirthDate is { } d ? d.Year : b0;
        return [b0, b1];
    }

    /// <summary>The older person (index), whose age the template's life stages follow.</summary>
    public static int Older(RetirementProfile p, int year)
    {
        var b = BirthYears(p, year);
        return p.Married && b[1] < b[0] ? 1 : 0;
    }

    private static int? YearOf(BudgetWhen? w, int[] born) =>
        w is null ? null : w.Year ?? (w.Age is { } a ? born[Math.Clamp(w.Person, 0, 1)] + a : null);

    /// <summary>One item's amounts (today's dollars, real growth applied) for years start..start+years-1.</summary>
    public static double[] ExpandItem(BudgetItem it, int startYear, int years, int[] born)
    {
        var a = new double[years];
        var sY = YearOf(it.Start, born) ?? int.MinValue;
        var eY = YearOf(it.End, born) ?? int.MaxValue;
        var steps = it.Steps.Select(s => (Y: s.FromYear ?? (s.FromAge is { } fa ? born[Math.Clamp(s.Person, 0, 1)] + fa : (int?)null), s.Amount))
            .Where(s => s.Y is not null).OrderBy(s => s.Y).ToList();
        int? first = null;
        if (it.Repeat is { EveryYears: > 0 } r)
            first = r.FirstYear ?? (r.FirstAge is { } ra ? born[Math.Clamp(r.Person, 0, 1)] + ra : Math.Max(startYear, sY));
        for (var t = 0; t < years; t++)
        {
            var y = startYear + t;
            double v = 0;
            if (y >= sY && y < eY)
            {
                v = it.Amount;
                foreach (var s in steps) if (s.Y <= y) v = s.Amount;
                if (it.Repeat is { EveryYears: > 0 } rr && first is { } f && y >= f && (y - f) % rr.EveryYears == 0) v += rr.Amount;
                if (it.Inflation == BudgetInflation.Real && it.RealGrowth != 0) v *= Math.Pow(1 + it.RealGrowth, y - startYear);
            }
            if (it.Overrides.TryGetValue(y, out var o)) v = o;
            a[t] = Math.Max(0, v);
        }
        return a;
    }

    /// <summary>The first-year (calendar <paramref name="year"/>) required and discretionary totals, for the couple.</summary>
    public static (double Essential, double Discretionary) FirstYear(RetirementProfile p, int year)
    {
        if (p.Budget is null) return (p.EssentialSpending, p.DiscretionarySpending);
        var born = BirthYears(p, year);
        double e = 0, d = 0;
        foreach (var it in p.Budget.Items)
        {
            var v = ExpandItem(it, year, 1, born)[0];
            if (it.Essential) e += v; else d += v;
        }
        return (e, d);
    }

    private static double Survivor(BudgetItem it, RetirementProfile p) => Math.Clamp(it.SurvivorShare ?? p.SurvivorSpendingPct, 0, 1);

    /// <summary>The budget compiled for the projection (null when there's no budget).</summary>
    public static BudgetArrays? Arrays(RetirementProfile p, int startYear, int years)
    {
        if (!On(p)) return null;
        var born = BirthYears(p, startYear);
        var b = new BudgetArrays
        {
            Ec = new double[years], Eh = new double[years], Dc = new double[years], Dh = new double[years],
            EcS = new double[years], EhS = new double[years], DcS = new double[years], DhS = new double[years],
            RefE = p.Budget!.RefEssential, RefD = p.Budget.RefDiscretionary,
        };
        foreach (var it in p.Budget.Items)
        {
            var a = ExpandItem(it, startYear, years, born);
            var s = p.Married ? Survivor(it, p) : 1;
            var health = it.Inflation == BudgetInflation.Healthcare;
            var (c, cs) = (it.Essential, health) switch
            {
                (true, false) => (b.Ec, b.EcS), (true, true) => (b.Eh, b.EhS), (false, false) => (b.Dc, b.DcS), _ => (b.Dh, b.DhS),
            };
            for (var t = 0; t < years; t++) { c[t] += a[t]; cs[t] += a[t] * s; }
        }
        return b;
    }

    /// <summary>The grid for the apps and the export: every item by year, the totals, each item's timeline.</summary>
    public static BudgetYearsOut? Expand(RetirementProfile p, int startYear, int years)
    {
        if (p.Budget is null) return null;
        var born = BirthYears(p, startYear);
        var older = Older(p, startYear);
        var o = new BudgetYearsOut
        {
            Years = Enumerable.Range(startYear, years).ToArray(),
            Ages = Enumerable.Range(startYear, years).Select(y => y - born[older]).ToArray(),
            Essential = new double[years], Discretionary = new double[years], Total = new double[years],
            Seeded = p.Budget.Seeded, Edited = p.Budget.Edited,
            Note = "Today's dollars. Health items grow with healthcare inflation in the plan; health insurance and Medicare are added by the plan's Healthcare section, and mortgage payments by Liabilities.",
            Source = p.Budget.Seeded ? Tables.BudgetTemplate["source"]?.ToString() ?? "" : "",
        };
        foreach (var it in p.Budget.Items)
        {
            var a = ExpandItem(it, startYear, years, born);
            for (var t = 0; t < years; t++)
            {
                a[t] = Math.Round(a[t]);
                if (it.Essential) o.Essential[t] += a[t]; else o.Discretionary[t] += a[t];
                o.Total[t] += a[t];
            }
            var row = new BudgetRowOut
            {
                Id = it.Id, Name = it.Name, Category = it.Category, Essential = it.Essential, Inflation = it.Inflation,
                SurvivorShare = Survivor(it, p), Amounts = a,
                OverrideYears = it.Overrides.Keys.Where(y => y >= startYear && y < startYear + years).OrderBy(y => y).ToArray(),
            };
            row.Timeline = Segments(a, startYear, o.Ages);
            // The words describe the yearly amount; a repeat and hand-set years are added at the end.
            var baseItem = new BudgetItem { Amount = it.Amount, Inflation = it.Inflation, RealGrowth = it.RealGrowth, Start = it.Start, End = it.End, Steps = it.Steps };
            var baseAmounts = ExpandItem(baseItem, startYear, years, born).Select(v => Math.Round(v)).ToArray();
            var words = baseAmounts.Any(v => v > 0.5) ? Describe(Segments(baseAmounts, startYear, o.Ages), startYear + years - 1) : "";
            if (it.Repeat is { EveryYears: > 0, Amount: > 0 } rp)
            {
                var firstHit = Enumerable.Range(0, years).FirstOrDefault(t => a[t] > baseAmounts[t] + 0.5, -1);
                var rep = $"{M(rp.Amount)} every {rp.EveryYears} years" + (firstHit >= 0 ? $" from {startYear + firstHit}" : "");
                if (YearOf(it.End, born) is { } endY && endY < startYear + years) rep += $" until {o.Ages[Math.Clamp(endY - startYear, 0, years - 1)]}";
                words = words.Length == 0 ? rep : words + " + " + rep;
            }
            if (row.OverrideYears.Length > 0) words += (words.Length > 0 ? " · " : "") + $"{row.OverrideYears.Length} year{(row.OverrideYears.Length == 1 ? "" : "s")} set by hand";
            row.Summary = words.Length > 0 ? words : "none";
            o.Items.Add(row);
        }
        return o;
    }

    private static List<BudgetSegment> Segments(double[] a, int startYear, int[] ages)
    {
        var list = new List<BudgetSegment>();
        for (var t = 0; t < a.Length; t++)
        {
            if (list.Count > 0 && Math.Abs(list[^1].Amount - a[t]) < 0.5) { list[^1].ToYear = startYear + t; list[^1].ToAge = ages[t]; continue; }
            list.Add(new BudgetSegment { FromYear = startYear + t, ToYear = startYear + t, FromAge = ages[t], ToAge = ages[t], Amount = a[t] });
        }
        return list;
    }

    /// <summary>"$9,000 a year until 80, then $5,000 until 87, then none" (ages of the older person); repeats and overrides
    /// (one-year runs among others) are summarized as "+ occasional amounts".</summary>
    public static string Describe(List<BudgetSegment> segs, int lastYear)
    {
        if (segs.Count == 0) return "";
        var main = segs.Where(s => s.ToYear > s.FromYear || segs.Count <= 2).ToList();
        if (main.Count == 0) main = segs;
        var lumps = segs.Count(s => s.ToYear == s.FromYear && !main.Contains(s) && s.Amount > 0);
        var parts = new List<string>();
        for (var i = 0; i < main.Count; i++)
        {
            var s = main[i];
            var amt = s.Amount < 0.5 ? "none" : M(s.Amount) + (i == 0 ? " a year" : "");
            var until = s.ToYear >= lastYear ? "" : $" until {s.ToAge + 1}";
            parts.Add(i == 0 ? amt + until : "then " + amt + until);
        }
        var text = string.Join(", ", parts);
        if (lumps > 0) text += $" (+ {lumps} occasional amount{(lumps == 1 ? "" : "s")})";
        return text;
    }

    // ---- Keeping the profile's spending numbers in step ----

    /// <summary>Called by Normalize: when the profile's spending numbers still equal the last sync (nothing scaled them),
    /// they become the budget's first year again (so editing items moves them). A what-if that changed them is left alone:
    /// the projection scales the budget by number / ref.</summary>
    public static void Sync(RetirementProfile p, int year)
    {
        if (p.Budget is not { } b) return;
        var untouched = b.RefYear == 0 || (Math.Abs(p.EssentialSpending - b.RefEssential) < 0.01 && Math.Abs(p.DiscretionarySpending - b.RefDiscretionary) < 0.01);
        if (!untouched) return;
        var (e, d) = FirstYear(p, year);
        b.RefEssential = p.EssentialSpending = Math.Round(e, 2);
        b.RefDiscretionary = p.DiscretionarySpending = Math.Round(d, 2);
        b.RefYear = year;
    }

    /// <summary>Writes a change to the profile's spending numbers into the items (Make it my plan, Quick start over a
    /// budget): required items are scaled by essential / ref and discretionary ones by discretionary / ref (an empty side
    /// gets an "Other" line), then the numbers are synced again. True when something changed.</summary>
    public static bool Bake(RetirementProfile p, int year)
    {
        if (p.Budget is not { RefYear: > 0 } b) { Sync(p, year); return false; }
        var fe = Math.Abs(p.EssentialSpending - b.RefEssential) >= 0.01;
        var fd = Math.Abs(p.DiscretionarySpending - b.RefDiscretionary) >= 0.01;
        if (!fe && !fd) return false;
        void Apply(bool essential, double now, double reference)
        {
            if (reference > 0)
            {
                var f = Math.Max(0, now / reference);
                foreach (var it in b.Items.Where(i => i.Essential == essential)) Scale(it, f);
            }
            else if (now > 0)
                b.Items.Add(new BudgetItem { Id = NewId(), Name = essential ? "Other required spending" : "Other discretionary spending", Category = "other", Amount = Math.Round(now), Essential = essential });
        }
        if (fe) Apply(true, p.EssentialSpending, b.RefEssential);
        if (fd) Apply(false, p.DiscretionarySpending, b.RefDiscretionary);
        b.Edited = true;
        b.RefYear = 0;
        Sync(p, year);
        return true;
    }

    /// <summary>Scales an item's amounts (yearly, steps, repeat, overrides) by <paramref name="f"/>.</summary>
    public static void Scale(BudgetItem it, double f)
    {
        it.Amount = Math.Round(it.Amount * f);
        foreach (var s in it.Steps) s.Amount = Math.Round(s.Amount * f);
        if (it.Repeat is { } r) r.Amount = Math.Round(r.Amount * f);
        foreach (var y in it.Overrides.Keys.ToList()) it.Overrides[y] = Math.Round(it.Overrides[y] * f);
    }

    public static string NewId() => "bi_" + Guid.NewGuid().ToString("N")[..10];

    /// <summary>Normalize's part: ids, categories, ranges, sorted steps, sane years; at most 100 items.</summary>
    public static void Clean(BudgetProfile b)
    {
        b.Items ??= [];
        b.Items.RemoveAll(i => i is null);
        if (b.Items.Count > 100) b.Items = b.Items.Take(100).ToList();
        static double Num(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 10_000_000) : 0;
        static int? Age(int? a) => a is { } x ? Math.Clamp(x, 0, 120) : null;
        static int? Year(int? y) => y is { } x ? Math.Clamp(x, 1950, 2200) : null;
        static BudgetWhen? When(BudgetWhen? w) => w is null || (w.Age is null && w.Year is null) ? null : new BudgetWhen { Person = Math.Clamp(w.Person, 0, 1), Age = Age(w.Age), Year = Year(w.Year) };
        var ids = new HashSet<string>();
        foreach (var it in b.Items)
        {
            if (string.IsNullOrWhiteSpace(it.Id) || !ids.Add(it.Id)) { it.Id = NewId(); ids.Add(it.Id); }
            it.Name = string.IsNullOrWhiteSpace(it.Name) ? "Item" : it.Name.Trim();
            if (it.Name.Length > 80) it.Name = it.Name[..80];
            it.Category = BudgetCategories.Normalize(it.Category);
            it.Inflation = BudgetInflation.Normalize(it.Inflation);
            it.Amount = Num(it.Amount);
            it.RealGrowth = double.IsFinite(it.RealGrowth) ? Math.Clamp(it.RealGrowth, -0.1, 0.1) : 0;
            if (it.Inflation != BudgetInflation.Real) it.RealGrowth = 0;
            it.Start = When(it.Start); it.End = When(it.End);
            it.SurvivorShare = it.SurvivorShare is { } s && double.IsFinite(s) ? Math.Clamp(s, 0, 1) : null;
            it.Note ??= "";
            it.Steps = (it.Steps ?? []).Where(s => s is not null && (s.FromAge is not null || s.FromYear is not null))
                .Select(s => new BudgetStep { Person = Math.Clamp(s.Person, 0, 1), FromAge = Age(s.FromAge), FromYear = Year(s.FromYear), Amount = Num(s.Amount), Label = (s.Label ?? "").Trim() })
                .Take(20).ToList();
            if (it.Repeat is { } r)
            {
                if (!(r.Amount > 0) || !double.IsFinite(r.Amount)) it.Repeat = null;
                else { r.EveryYears = Math.Clamp(r.EveryYears, 1, 40); r.Amount = Num(r.Amount); r.Person = Math.Clamp(r.Person, 0, 1); r.FirstAge = Age(r.FirstAge); r.FirstYear = Year(r.FirstYear); }
            }
            it.Overrides = (it.Overrides ?? []).Where(kv => kv.Key is >= 1950 and <= 2200 && double.IsFinite(kv.Value)).ToDictionary(kv => kv.Key, kv => Num(kv.Value));
        }
    }

    // ---- The typical template ----

    /// <summary>
    /// A typical retiree budget from the BLS Consumer Expenditure Survey shares for households headed by someone 65+ (the
    /// table and what's left out are in RetirementTables/budget-template.json), with life stages on the older person's age:
    /// travel full to 75, half to 85, 15% after; two cars until 80, one until 87, then rideshare; a car replaced every 7 years
    /// (10 for a single) until 85; more help at home and out-of-pocket health from 75 / 85 (health at healthcare inflation).
    /// A single household starts with one car. Required items are scaled so the first year's required total equals the
    /// current essential spending and discretionary ones to the discretionary spending, so switching changes nothing on day
    /// one; later years follow the life stages. A car replacement isn't added when the plan already has a car goal.
    /// </summary>
    public static BudgetProfile Seed(RetirementProfile p, DateOnly today)
    {
        var year = today.Year;
        var t = Tables.BudgetTemplate;
        var ls = t["lifeStages"]!;
        var born = BirthYears(p, year);
        var older = Older(p, year);
        var single = !p.Married;
        var items = new List<BudgetItem>();
        double D(JsonNode? n) => n?.GetValue<double>() ?? 0;
        int I(JsonNode? n) => (int)D(n);
        var twoToOne = I(ls["carsTwoToOneAge"]);
        var none = I(ls["carsNoneAge"]);
        var oneCar = D(ls["oneCarShare"]);
        foreach (var l in (t["lines"] as JsonArray)!)
        {
            var id = l!["id"]!.ToString();
            var w = D(l["weight"]);
            var it = new BudgetItem
            {
                Id = "bi_" + id, Name = l["name"]!.ToString(), Category = l["category"]!.ToString(), Amount = w,
                Essential = l["essential"]!.GetValue<bool>(), SurvivorShare = single ? null : D(l["survivor"]),
                Note = "Template: " + l["bls"],
            };
            if (id == "healthOop") it.Inflation = BudgetInflation.Healthcare;
            if (ls[id] is JsonArray stages)
                foreach (var s in stages)
                    it.Steps.Add(new BudgetStep { Person = older, FromAge = I(s!["fromAge"]), Amount = w * D(s["factor"]), Label = s["label"]?.ToString() ?? "" });
            if (id is "carRunning" or "autoIns")
            {
                if (single) it.Amount = w * oneCar;
                else it.Steps.Add(new BudgetStep { Person = older, FromAge = twoToOne, Amount = w * oneCar, Label = "One car" });
                it.Steps.Add(new BudgetStep { Person = older, FromAge = none, Amount = 0, Label = "No car" });
            }
            items.Add(it);
        }
        var rs = ls["rideshare"]!;
        items.Add(new BudgetItem
        {
            Id = "bi_rideshare", Name = rs["name"]!.ToString(), Category = "transport", Amount = D(rs["weight"]), Essential = true,
            SurvivorShare = single ? null : D(rs["survivor"]), Start = new BudgetWhen { Person = older, Age = none }, Note = "Template: after giving up driving",
        });
        var cr = ls["carReplacement"]!;
        if (!p.Goals.Any(g => g.Kind == "car"))
            items.Add(new BudgetItem
            {
                Id = "bi_carReplace", Name = cr["name"]!.ToString(), Category = "transport", Amount = 0, Essential = false,
                SurvivorShare = single ? null : 0.6, End = new BudgetWhen { Person = older, Age = I(cr["lastAge"]) },
                Repeat = new BudgetRepeat { EveryYears = single ? I(cr["everyYearsSingle"]) : I(cr["everyYearsCouple"]), Amount = D(cr["amount"]), FirstYear = year + I(cr["firstInYears"]) },
                Note = "Template: a car every few years until 85",
            });

        // Scale each side so the first year matches the current numbers.
        var tmp = new RetirementProfile { Filing = p.Filing, Primary = p.Primary, Spouse = p.Spouse, Budget = new BudgetProfile { Items = items } };
        var (e0, d0) = FirstYear(tmp, year);
        var fe = e0 > 0 ? p.EssentialSpending / e0 : 0;
        var fd = d0 > 0 ? p.DiscretionarySpending / d0 : 0;
        // The car's price follows the overall spending level (not the discretionary share), within a sane range.
        var fCar = e0 + d0 > 0 ? Math.Clamp((p.EssentialSpending + p.DiscretionarySpending) / (e0 + d0), D(cr["scaleMin"]), D(cr["scaleMax"])) : 1;
        foreach (var it in items)
        {
            var f = it.Essential ? fe : fd;
            it.Amount *= f;
            foreach (var s in it.Steps) s.Amount *= f;
            if (it.Repeat is { } r) r.Amount = Money.Round(r.Amount * fCar, -2);
        }
        // Round to dollars, putting the rounding difference on the biggest line so day one matches to the dollar.
        foreach (var side in new[] { true, false })
        {
            var group = items.Where(i => i.Essential == side).ToList();
            foreach (var it in group) { it.Amount = Math.Round(it.Amount); foreach (var s in it.Steps) s.Amount = Math.Round(s.Amount); }
            var target = side ? p.EssentialSpending : p.DiscretionarySpending;
            var (ee, dd) = FirstYear(tmp, year);
            var diff = Math.Round(target) - (side ? ee : dd);
            if (Math.Abs(diff) >= 0.5 && group.Where(i => i.Amount > 0 && i.Steps.Count == 0 && i.Start is null).MaxBy(i => i.Amount) is { } big)
                big.Amount = Math.Max(0, big.Amount + diff);
        }
        return new BudgetProfile { Items = items, Seeded = true, Edited = false };
    }

    /// <summary>Switches a profile to a budget (from the template); the spending numbers stay what they were.</summary>
    public static void StartBudget(RetirementProfile p, DateOnly today)
    {
        p.Budget = Seed(p, today);
        Sync(p, today.Year);
    }

    /// <summary>Back to the simple numbers: they keep the budget's first-year totals.</summary>
    public static void StopBudget(RetirementProfile p, int year)
    {
        if (p.Budget is null) return;
        var (e, d) = FirstYear(p, year);
        p.EssentialSpending = Math.Round(e);
        p.DiscretionarySpending = Math.Round(d);
        p.Budget = null;
    }

    // ---- Spending less, item by item ----

    /// <summary>A yearly cut of <paramref name="cut"/> spread over the discretionary items in proportion to their first-year
    /// amounts (then the required ones, past the discretionary total), as the projection applies it: biggest first.</summary>
    public static List<(string Name, double Cut)> CutByItem(RetirementProfile p, double cut, int year)
    {
        var list = new List<(string, double)>();
        if (!On(p) || cut <= 0) return list;
        var born = BirthYears(p, year);
        var rows = p.Budget!.Items.Select(i => (Item: i, V: ExpandItem(i, year, 1, born)[0])).ToList();
        var disc = rows.Where(r => !r.Item.Essential).Sum(r => r.V);
        var ess = rows.Where(r => r.Item.Essential).Sum(r => r.V);
        var fromDisc = Math.Min(cut, disc);
        var fromEss = Math.Min(ess, cut - fromDisc);
        foreach (var (it, v) in rows)
        {
            var c = it.Essential ? (ess > 0 ? v / ess * fromEss : 0) : (disc > 0 ? v / disc * fromDisc : 0);
            if (c >= 1) list.Add((it.Name, c));
        }
        return list.OrderByDescending(x => x.Item2).ToList();
    }

    /// <summary>"travel −$6,000, dining out −$2,000, entertainment −$1,800 and 3 more".</summary>
    public static string DescribeCut(RetirementProfile p, double cut, int year)
    {
        var list = CutByItem(p, cut, year);
        if (list.Count == 0) return "";
        var top = list.Take(4).Select(x => $"{x.Name.ToLowerInvariant()} −{M(Money.Round(x.Cut, x.Cut >= 1000 ? -2 : 0))}").ToList();
        return string.Join(", ", top) + (list.Count > 4 ? $" and {list.Count - 4} more" : "");
    }
}
