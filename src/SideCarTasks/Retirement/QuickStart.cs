using System.Text.Json.Nodes;

namespace SideCarTasks.Retirement;

/// <summary>What Quick start asks: birth month / year (and the spouse's when married), the retirement age and one
/// spending number (null = a typical figure). Pay is optional and only sharpens the typical spending and the Social
/// Security estimate.</summary>
public sealed class QuickStartInput
{
    public bool Married { get; set; }
    public int BirthYear { get; set; }
    public int BirthMonth { get; set; }
    public int? SpouseBirthYear { get; set; }
    public int? SpouseBirthMonth { get; set; }
    public double RetireAge { get; set; } = 65;
    /// <summary>The spouse's retirement age (null = the same as yours).</summary>
    public double? SpouseRetireAge { get; set; }
    /// <summary>Spending a year in retirement, today's dollars, before taxes and healthcare (null or 0 = typical).</summary>
    public double? Spending { get; set; }
    /// <summary>Pay a year (optional, today's dollars).</summary>
    public double? Income { get; set; }
    public double? SpouseIncome { get; set; }

    public static QuickStartInput FromJson(JsonObject o)
    {
        static double? D(JsonNode? n) => n is JsonValue v && (v.TryGetValue<double>(out var d) || (v.TryGetValue<string>(out var s) && double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d))) && double.IsFinite(d) ? d : null;
        static int? I(JsonNode? n) => D(n) is { } d ? (int)Math.Round(d) : null;
        return new QuickStartInput
        {
            Married = o["married"] is JsonValue m && m.TryGetValue<bool>(out var mb) && mb,
            BirthYear = I(o["birthYear"]) ?? 0, BirthMonth = I(o["birthMonth"]) ?? 0,
            SpouseBirthYear = I(o["spouseBirthYear"]), SpouseBirthMonth = I(o["spouseBirthMonth"]),
            RetireAge = D(o["retireAge"]) ?? 65, SpouseRetireAge = D(o["spouseRetireAge"]),
            Spending = D(o["spending"]), Income = D(o["income"]), SpouseIncome = D(o["spouseIncome"]),
        };
    }
}

/// <summary>
/// Quick start: one screen instead of a wizard. It fills a profile from <see cref="QuickStartInput"/> with clearly
/// labelled assumptions (typical spending split 2/3 essential, a typical Social Security benefit when there's no pay to
/// estimate from, default healthcare and returns); the Stocks portfolios link themselves with tax types guessed from
/// their names. <see cref="Accuracy"/> then lists what to add over time. Unit tested.
/// </summary>
public static class QuickStart
{
    public const double DefaultSpendingMarried = 90000, DefaultSpendingSingle = 60000;
    /// <summary>Share of pay assumed spent in retirement (before taxes and healthcare, which the plan adds itself).</summary>
    public const double ReplacementRate = 0.7;

    /// <summary>A typical yearly spending figure: 70% of pay when given, else $90k married / $60k single.</summary>
    public static double TypicalSpending(double income, bool married) =>
        income > 0 ? Math.Max(20000, Money.Round(income * ReplacementRate, -3)) : married ? DefaultSpendingMarried : DefaultSpendingSingle;

    public static string TypicalSpendingNote(double income, bool married) =>
        income > 0 ? $"about 70% of pay (${TypicalSpending(income, married):N0} a year)" : $"a typical ${TypicalSpending(0, married):N0} a year for a {(married ? "couple" : "single person")}";

    /// <summary>What's wrong with the input (empty = fine).</summary>
    public static List<string> Validate(QuickStartInput q, DateOnly today)
    {
        var errors = new List<string>();
        bool ok(int? y, int? m) => y is { } yy && m is { } mm && mm is >= 1 and <= 12 && yy >= today.Year - 110 && yy <= today.Year - 15;
        if (!ok(q.BirthYear, q.BirthMonth)) errors.Add($"Enter your birth month and a year between {today.Year - 110} and {today.Year - 15}.");
        if (q.Married && !ok(q.SpouseBirthYear, q.SpouseBirthMonth)) errors.Add("Enter your spouse's birth month and year (or choose Single).");
        if (q.RetireAge is < 40 or > 80) errors.Add("Retirement age must be between 40 and 80.");
        if (q.Spending is { } s && s is < 0 or > 5_000_000) errors.Add("Spending must be between $0 and $5,000,000 a year.");
        return errors;
    }

    /// <summary>The profile after Quick start (from <paramref name="existing"/> when there is one, so nothing already
    /// entered is lost). Call <see cref="Validate"/> first.</summary>
    public static RetirementProfile Apply(RetirementProfile? existing, QuickStartInput q, DateOnly today)
    {
        var p = existing?.Clone() ?? RetirementProfile.Default();
        p.Normalize();
        p.Filing = q.Married ? "married" : "single";
        p.Primary.BirthDate = new DateOnly(q.BirthYear, Math.Clamp(q.BirthMonth, 1, 12), 1);
        p.Primary.RetireAge = Math.Clamp(q.RetireAge, 40, 80);
        if (q.Income is { } inc && inc > 0) p.Primary.Wages = inc;
        if (q.Married)
        {
            p.Spouse ??= new PersonProfile { Name = "Spouse" };
            if (q.SpouseBirthYear is { } sy && q.SpouseBirthMonth is { } sm) p.Spouse.BirthDate = new DateOnly(sy, Math.Clamp(sm, 1, 12), 1);
            p.Spouse.RetireAge = Math.Clamp(q.SpouseRetireAge ?? q.RetireAge, 40, 80);
            if (q.SpouseIncome is { } si && si > 0) p.Spouse.Wages = si;
        }
        var pay = (q.Income ?? 0) + (q.Married ? q.SpouseIncome ?? 0 : 0);
        var typical = q.Spending is not > 0;
        var total = typical ? TypicalSpending(pay, q.Married) : q.Spending!.Value;
        p.EssentialSpending = Money.Round(total * 2 / 3, -2);
        p.DiscretionarySpending = Math.Max(0, total - p.EssentialSpending);
        p.SpendingTypical = typical;
        p.Confirmed.Remove(Accuracy.Spending); // the split is assumed until the spending section is saved
        // With no statement, typed figure or pay, assume a typical benefit (flagged) rather than none.
        foreach (var x in new[] { p.Primary, q.Married ? p.Spouse : null }.OfType<PersonProfile>()) x.SsTypical = true;
        p.SetupDone = true;
        p.SetupMode = "quick";
        p.Normalize();
        return p;
    }

    /// <summary>Marks a checklist item: skip (use the estimate), unskip, or done (the section was saved).</summary>
    public static bool Mark(RetirementProfile p, string item, string action)
    {
        item = (item ?? "").Trim();
        if (item.Length == 0 || item.Length > 40) return false;
        switch (action)
        {
            case "skip": if (!p.Skipped.Contains(item)) p.Skipped.Add(item); return true;
            case "unskip": p.Skipped.Remove(item); return true;
            case "done": if (!p.Confirmed.Contains(item)) p.Confirmed.Add(item); p.Skipped.Remove(item); return true;
            case "undone": p.Confirmed.Remove(item); return true;
            default: return false;
        }
    }
}
