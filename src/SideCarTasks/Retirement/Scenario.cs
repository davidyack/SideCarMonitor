using System.Globalization;
using System.Text.Json.Nodes;

namespace SideCarTasks.Retirement;

/// <summary>
/// A what-if ("retire at 62", "spend $10k more", "claim SS at 70", "convert $50k this year"), from the apps' sliders
/// (POST /api/retirement/whatif) or the agent's retirement_scenario tool. Fields left null keep the plan's value.
/// </summary>
public sealed class ScenarioChanges
{
    public double? RetireAge { get; set; }
    public double? SpouseRetireAge { get; set; }
    /// <summary>Change in yearly spending (today's dollars; discretionary first when negative).</summary>
    public double? SpendingDelta { get; set; }
    public double? Essential { get; set; }
    public double? Discretionary { get; set; }
    public double? SsAge { get; set; }
    public double? SpouseSsAge { get; set; }
    /// <summary>Change to every risky class's expected return (e.g. -0.01).</summary>
    public double? ReturnAdjust { get; set; }
    public double? Inflation { get; set; }
    /// <summary>Convert this much this calendar year (today's dollars).</summary>
    public double? ConvertThisYear { get; set; }
    /// <summary>Convert this much every year in the window.</summary>
    public double? ConvertEachYear { get; set; }
    public string? ConversionStrategy { get; set; }
    public double? ConversionBracket { get; set; }
    public string? Withdrawal { get; set; }
    public bool? Guardrails { get; set; }
    public double? BucketYears { get; set; }
    public double? OneTimeExpense { get; set; }
    public int? OneTimeYear { get; set; }
    public int? LifeExpectancy { get; set; }
    public double? StockPctAtRetirement { get; set; }

    public bool IsEmpty => GetType().GetProperties().Where(p => p.CanWrite).All(p => p.GetValue(this) is null);

    /// <summary>A short line saying what changed.</summary>
    public string Describe()
    {
        var parts = new List<string>();
        string M(double v) => "$" + Math.Round(Math.Abs(v)).ToString("N0", CultureInfo.InvariantCulture);
        if (RetireAge is { } r) parts.Add($"retire at {r:0.#}");
        if (SpouseRetireAge is { } sr) parts.Add($"spouse retires at {sr:0.#}");
        if (SpendingDelta is { } sd && sd != 0) parts.Add($"spend {M(sd)} {(sd > 0 ? "more" : "less")} a year");
        if (Essential is { } e) parts.Add($"essential spending {M(e)}");
        if (Discretionary is { } d) parts.Add($"discretionary spending {M(d)}");
        if (SsAge is { } s) parts.Add($"claim Social Security at {s:0.#}");
        if (SpouseSsAge is { } ss) parts.Add($"spouse claims at {ss:0.#}");
        if (ReturnAdjust is { } ra && ra != 0) parts.Add($"returns {(ra > 0 ? "+" : "")}{ra * 100:0.#} points");
        if (Inflation is { } inf) parts.Add($"inflation {inf * 100:0.#}%");
        if (ConvertThisYear is { } c) parts.Add($"convert {M(c)} to Roth this year");
        if (ConvertEachYear is { } ce) parts.Add($"convert {M(ce)} a year");
        if (ConversionStrategy is { } cs) parts.Add($"conversion strategy {cs}");
        if (Withdrawal is { } w) parts.Add($"{w} withdrawals");
        if (Guardrails is { } g) parts.Add(g ? "guardrails on" : "guardrails off");
        if (BucketYears is { } b) parts.Add($"{b:0.#}-year cash bucket");
        if (OneTimeExpense is { } o) parts.Add($"one-time {M(o)}" + (OneTimeYear is { } oy ? $" in {oy}" : ""));
        if (LifeExpectancy is { } le) parts.Add($"plan to {le}");
        if (StockPctAtRetirement is { } sp) parts.Add($"{sp:0}% stocks at retirement");
        return parts.Count == 0 ? "No changes" : string.Join(", ", parts);
    }

    /// <summary>Applies the profile-level changes to a copy of <paramref name="p"/>; one-off events go to <paramref name="ov"/>.</summary>
    public RetirementProfile Apply(RetirementProfile p, Overrides ov, int thisYear)
    {
        var x = p.Clone();
        if (RetireAge is { } r)
        {
            var delta = r - x.Primary.RetireAge;
            x.Primary.RetireAge = r;
            if (SpouseRetireAge is null && x.Spouse is not null) x.Spouse.RetireAge = Math.Clamp(x.Spouse.RetireAge + delta, 40, 80);
        }
        if (SpouseRetireAge is { } sr && x.Spouse is not null) x.Spouse.RetireAge = sr;
        if (Essential is { } e) x.EssentialSpending = Math.Max(0, e);
        if (Discretionary is { } d) x.DiscretionarySpending = Math.Max(0, d);
        if (SpendingDelta is { } sd)
        {
            if (sd >= 0) x.DiscretionarySpending += sd;
            else
            {
                var cut = Math.Min(-sd, x.DiscretionarySpending);
                x.DiscretionarySpending -= cut;
                x.EssentialSpending = Math.Max(0, x.EssentialSpending - (-sd - cut));
            }
        }
        if (SsAge is { } s) x.Primary.SsClaimAge = Math.Clamp(s, 62, 70);
        if (SpouseSsAge is { } ss && x.Spouse is not null) x.Spouse.SsClaimAge = Math.Clamp(ss, 62, 70);
        if (ReturnAdjust is { } ra) x.Assumptions.ReturnAdjust = Math.Clamp(x.Assumptions.ReturnAdjust + ra, -0.06, 0.06);
        if (Inflation is { } inf) x.Assumptions.Inflation = Math.Clamp(inf, 0, 0.12);
        if (ConvertThisYear is { } c) ov.ConversionByYear[thisYear] = Math.Max(0, c);
        if (ConvertEachYear is { } ce) { x.Strategy.RothConversion = "fixed"; x.Strategy.ConversionAmount = Math.Max(0, ce); }
        if (ConversionStrategy is { } cs) x.Strategy.RothConversion = cs;
        if (ConversionBracket is { } cb) x.Strategy.ConversionBracket = cb;
        if (Withdrawal is { } w) x.Strategy.Withdrawal = w;
        if (Guardrails is { } g) x.Strategy.Guardrails = g;
        if (BucketYears is { } b) x.Strategy.BucketYears = b;
        if (OneTimeExpense is { } o && o > 0) ov.ExtraExpense[OneTimeYear ?? thisYear] = o;
        if (LifeExpectancy is { } le) { x.Primary.LifeExpectancy = le; if (x.Spouse is not null) x.Spouse.LifeExpectancy = le; }
        if (StockPctAtRetirement is { } sp) { x.Assumptions.StockPctAtRetirement = Math.Clamp(sp, 0, 100); if (x.Assumptions.StockPctAt85 <= 0) x.Assumptions.StockPctAt85 = Math.Max(20, sp - 15); }
        x.Normalize();
        return x;
    }

    /// <summary>Reads a what-if from JSON (camelCase field names; numbers may be strings like "50000").</summary>
    public static ScenarioChanges FromJson(JsonObject? j)
    {
        var c = new ScenarioChanges();
        if (j is null) return c;
        double? D(string k) => j[k] switch
        {
            JsonValue v when v.TryGetValue<double>(out var d) => d,
            JsonValue v when v.TryGetValue<string>(out var s) && double.TryParse(s.Replace("$", "").Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var d2) => d2,
            _ => null,
        };
        string? S(string k) => j[k] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim().ToLowerInvariant() : null;
        bool? B(string k) => j[k] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
        c.RetireAge = D("retireAge"); c.SpouseRetireAge = D("spouseRetireAge"); c.SpendingDelta = D("spendingDelta");
        c.Essential = D("essential"); c.Discretionary = D("discretionary"); c.SsAge = D("ssAge"); c.SpouseSsAge = D("spouseSsAge");
        c.ReturnAdjust = D("returnAdjust"); c.Inflation = D("inflation"); c.ConvertThisYear = D("convertThisYear"); c.ConvertEachYear = D("convertEachYear");
        c.ConversionStrategy = S("conversionStrategy"); c.ConversionBracket = D("conversionBracket"); c.Withdrawal = S("withdrawal");
        c.Guardrails = B("guardrails"); c.BucketYears = D("bucketYears"); c.OneTimeExpense = D("oneTimeExpense");
        c.OneTimeYear = D("oneTimeYear") is { } y ? (int)y : null; c.LifeExpectancy = D("lifeExpectancy") is { } le ? (int)le : null;
        c.StockPctAtRetirement = D("stockPctAtRetirement");
        // Return adjustments given in points (e.g. -1) rather than fractions.
        if (c.ReturnAdjust is { } ra && Math.Abs(ra) >= 0.2) c.ReturnAdjust = ra / 100;
        if (c.Inflation is { } inf && inf >= 0.2) c.Inflation = inf / 100;
        if (c.ConversionBracket is { } cb && cb >= 1) c.ConversionBracket = cb / 100;
        return c;
    }
}
