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
    /// <summary>Save this much more a year until retirement (today's dollars): 401(k) room first for whoever still works,
    /// the rest to taxable (<see cref="SavingsSplit"/>).</summary>
    public double? ExtraSavings { get; set; }
    /// <summary>Part-time pay a year after retiring (today's dollars), for <see cref="PartTimeYears"/> years.</summary>
    public double? PartTimeIncome { get; set; }
    public int? PartTimeYears { get; set; }
    /// <summary>Sell the largest property this year (the loan on it is paid off from the sale) and buy a smaller home for
    /// <see cref="DownsizePct"/> of the price (0.5 default; 0 = sell and rent).</summary>
    public int? SellHomeYear { get; set; }
    public double? DownsizePct { get; set; }
    /// <summary>Buy an inflation-adjusted income annuity with this premium (today's dollars) at retirement (illustrative
    /// payout, <see cref="AnnuityPayout"/>).</summary>
    public double? AnnuityAmount { get; set; }

    /// <summary>Fields that only change one run (not the profile): a what-if with them can't become the plan.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool HasOneOffs => ConvertThisYear is not null || OneTimeExpense is not null;

    [System.Text.Json.Serialization.JsonIgnore] public bool IsEmpty => GetType().GetProperties().Where(p => p.CanWrite).All(p => p.GetValue(this) is null);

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
        if (ExtraSavings is { } es && es > 0) parts.Add($"save {M(es)} more a year until retirement");
        if (PartTimeIncome is { } pt && pt > 0) parts.Add($"earn {M(pt)} a year part-time for {Math.Clamp(PartTimeYears ?? 5, 1, 15)} years after retiring");
        if (SellHomeYear is { } sy) parts.Add($"sell the home in {sy}" + ((DownsizePct ?? 0.5) > 0 ? $" and buy one for {(DownsizePct ?? 0.5) * 100:0}% of the price" : " and rent"));
        if (AnnuityAmount is { } aa && aa > 0) parts.Add($"buy a {M(aa)} income annuity at retirement");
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
        var infl = x.Assumptions.Inflation ?? Tables.Market.InflationMean;
        if (ExtraSavings is { } es && es > 0)
            foreach (var (who, account, amount) in SavingsSplit(x, es, thisYear))
            {
                var person = who == 1 && x.Spouse is not null ? x.Spouse : x.Primary;
                if (account == "401k") person.Deferral401k += amount; else person.TaxableSavings += amount;
            }
        if (PartTimeIncome is { } pt && pt > 0)
        {
            var years = Math.Clamp(PartTimeYears ?? 5, 1, 15);
            var age = thisYear - (x.Primary.BirthDate?.Year ?? thisYear - 55);
            var start = Math.Max(age, (int)Math.Ceiling(x.Primary.RetireAge));
            // Streams are nominal from their start; payroll tax is taken off the pay (the earnings test isn't modeled).
            x.Income.Add(new IncomeStream
            {
                Id = "in_parttime", Name = "Part-time work", Kind = "other", Owner = 0, Annual = Math.Round(pt * (1 - 0.0765) * Math.Pow(1 + infl, start - age)),
                StartAge = start, EndAge = start + years - 1, Cola = infl, Taxable = true, Guaranteed = false,
            });
        }
        if (SellHomeYear is { } sy && x.OutsideAssets.Where(a => a.Type == "realEstate" && a.Value > 0).OrderByDescending(a => a.Value).FirstOrDefault() is { } home)
        {
            home.SaleYear = Math.Max(thisYear, sy);
            var pct = Math.Clamp(DownsizePct ?? 0.5, 0, 1);
            if (pct > 0)
            {
                // The next home costs a share of this one's price then (grown at the home's own rate, in today's dollars),
                // bought in cash from the proceeds; it stays a property afterwards (Household.Purchase). An older plan's
                // "Next home" goal is dropped so it isn't paid for twice.
                var amount = home.Value * pct * Math.Pow((1 + home.Growth) / (1 + infl), home.SaleYear - thisYear);
                x.Goals.RemoveAll(g => g.Id == "g_downsize");
                home.ReplaceWith = new HomePurchase { Price = Money.Round(amount, -2), Growth = home.ReplaceWith?.Growth };
            }
            else home.ReplaceWith = null; // sell and rent
        }
        if (AnnuityAmount is { } aa && aa > 0)
        {
            var age = thisYear - (x.Primary.BirthDate?.Year ?? thisYear - 55);
            var start = Math.Max(age, (int)Math.Ceiling(x.Primary.RetireAge));
            x.Income.Add(new IncomeStream
            {
                Id = "in_annuity", Name = "Income annuity (inflation-adjusted)", Kind = "annuity", Owner = 0,
                Annual = Math.Round(aa * AnnuityPayout(start, x.Married) * Math.Pow(1 + infl, start - age)), StartAge = start, EndAge = 0, Cola = infl,
                SurvivorPct = x.Married ? 1 : 0, Taxable = false, Guaranteed = true,
            });
            x.Goals.Add(new Goal { Id = "g_annuity", Name = "Income annuity purchase", Kind = "other", Amount = Money.Round(aa, -2), Year = thisYear + start - age, Essential = true });
        }
        x.Normalize();
        return x;
    }

    /// <summary>An illustrative first-year payout rate of an inflation-adjusted (CPI) single-premium income annuity bought at
    /// <paramref name="age"/>: about 5% at 65 for one life, a little more each year older, less for two lives. Real quotes
    /// vary by insurer and rates; the apps say so.</summary>
    public static double AnnuityPayout(int age, bool joint) => Math.Clamp(0.05 + 0.002 * (age - 65) - (joint ? 0.007 : 0), 0.03, 0.09);

    /// <summary>Where extra savings go: each person still working with pay fills their 401(k) room first (this year's
    /// elective limit plus catch-up, minus what they already defer), the rest goes to taxable savings.</summary>
    public static List<(int Who, string Account, double Amount)> SavingsSplit(RetirementProfile p, double amount, int thisYear)
    {
        var list = new List<(int, string, double)>();
        var fed = Tables.Federal(Math.Min(thisYear, Tables.LatestFederalYear));
        var left = amount;
        var people = new[] { p.Primary, p.Married ? p.Spouse : null };
        var firstWorking = -1;
        for (var i = 0; i < 2 && left > 0; i++)
        {
            if (people[i] is not { } x || x.Wages + x.BusinessIncome <= 0) continue;
            var age = x.BirthDate is { } bd ? thisYear - bd.Year : 55;
            if (age >= x.RetireAge) continue;
            if (firstWorking < 0) firstWorking = i;
            var limit = fed.Limit("deferral401k") + (age is >= 60 and <= 63 ? fed.Limit("catchUp60to63") : age >= 50 ? fed.Limit("catchUp50") : 0);
            var room = Math.Max(0, Math.Min(limit - x.Deferral401k, x.Wages + x.BusinessIncome - x.Deferral401k));
            var add = Math.Min(left, room);
            if (add > 0) { list.Add((i, "401k", add)); left -= add; }
        }
        if (left > 0) list.Add((Math.Max(0, firstWorking), "taxable", left));
        return list;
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
        c.ExtraSavings = D("extraSavings"); c.PartTimeIncome = D("partTimeIncome"); c.PartTimeYears = D("partTimeYears") is { } pty ? (int)pty : null;
        c.SellHomeYear = D("sellHomeYear") is { } shy ? (int)shy : null; c.DownsizePct = D("downsizePct"); c.AnnuityAmount = D("annuityAmount");
        if (c.DownsizePct is { } dp && dp > 1) c.DownsizePct = dp / 100;
        // Return adjustments given in points (e.g. -1) rather than fractions.
        if (c.ReturnAdjust is { } ra && Math.Abs(ra) >= 0.2) c.ReturnAdjust = ra / 100;
        if (c.Inflation is { } inf && inf >= 0.2) c.Inflation = inf / 100;
        if (c.ConversionBracket is { } cb && cb >= 1) c.ConversionBracket = cb / 100;
        return c;
    }
}
