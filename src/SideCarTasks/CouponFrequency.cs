using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>
/// How often a CD / bond pays interest (pure, unit tested): monthly, quarterly, semiannual (the default for terms over
/// a year), annual or at maturity (the default for a year or less). Read from a description ("Interest paid monthly",
/// "Pays at maturity"), else inferred from the term (issue → maturity when known, else time left to maturity).
/// Payment dates are counted back from maturity.
/// </summary>
public static partial class CouponFrequency
{
    public const string Monthly = "monthly";
    public const string Quarterly = "quarterly";
    public const string Semiannual = "semiannual";
    public const string Annual = "annual";
    public const string AtMaturity = "maturity";
    public static readonly string[] All = [Monthly, Quarterly, Semiannual, Annual, AtMaturity];

    /// <summary>A stored or typed value → one of <see cref="All"/>, or null when blank / unknown.</summary>
    public static string? Normalize(string? f)
    {
        var t = (f ?? "").Trim().ToLowerInvariant().Replace("-", "").Replace(" ", "").Replace("_", "");
        return t switch
        {
            "monthly" or "month" or "m" or "12" => Monthly,
            "quarterly" or "quarter" or "q" or "4" => Quarterly,
            "semiannual" or "semiannually" or "semi" or "s" or "2" or "biannual" => Semiannual,
            "annual" or "annually" or "yearly" or "a" or "1" => Annual,
            "maturity" or "atmaturity" or "0" or "zero" => AtMaturity,
            _ => null,
        };
    }

    public static int PerYear(string f) => f switch { Monthly => 12, Quarterly => 4, Semiannual => 2, Annual => 1, _ => 0 };

    public static string Label(string f) => f switch
    {
        Monthly => "Monthly", Quarterly => "Quarterly", Semiannual => "Semiannual", Annual => "Annual", _ => "At maturity",
    };

    [GeneratedRegex(@"(?:interest|coupon|pays?|paid)[^.;]{0,30}?\b(monthly|quarterly|semi-?annual(?:ly)?|annual(?:ly)?|at maturity)\b|\b(monthly|quarterly|semi-?annual(?:ly)?|annual(?:ly)?)\s+(?:interest|coupon|pay)", RegexOptions.IgnoreCase)]
    private static partial Regex Said();

    /// <summary>What a description says ("Interest paid monthly", "Pays at maturity", "semi-annual coupon"), or null.</summary>
    public static string? Infer(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return null;
        var m = Said().Match(description);
        if (m.Success) return Normalize((m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Replace("ly", "").Replace("at maturity", "maturity"));
        if (description.Contains("at maturity", StringComparison.OrdinalIgnoreCase)) return AtMaturity;
        return null;
    }

    /// <summary>The frequency to use: the holding's own, else by term: a year or less pays at maturity, longer semiannually.</summary>
    public static string Effective(string? stored, DateOnly? maturity, DateOnly? issued = null, DateOnly? today = null)
    {
        if (Normalize(stored) is { } s) return s;
        if (maturity is not { } m) return Semiannual;
        var from = issued ?? today ?? DateOnly.FromDateTime(DateTime.Today);
        return m.DayNumber - from.DayNumber <= 366 ? AtMaturity : Semiannual;
    }

    /// <summary>Interest payments between <paramref name="from"/> and <paramref name="to"/> (inclusive): dates counted back
    /// from maturity every 12 ÷ n months, each face × rate ÷ n; at maturity one payment of face × rate × term (term =
    /// issue → maturity when known, else a year (or the time left when longer)).</summary>
    public static IEnumerable<(DateOnly Date, decimal PerHundred, decimal Amount)> Payments(decimal face, decimal ratePct, DateOnly maturity, string frequency,
        DateOnly from, DateOnly to, DateOnly? issued = null)
    {
        var n = PerYear(frequency);
        if (n == 0)
        {
            if (maturity < from || maturity > to) yield break;
            // Without the issue date, a CD paying at maturity is assumed to be a 1-year CD (the usual term), or the time left when longer.
            var years = issued is { } i ? Math.Max(0.0, (maturity.DayNumber - i.DayNumber) / 365.25) : Math.Max(1.0, Math.Round((maturity.DayNumber - from.DayNumber) / 365.25, 2));
            yield return (maturity, ratePct * (decimal)years, face * ratePct / 100m * (decimal)years);
            yield break;
        }
        var months = 12 / n;
        for (var k = 0; k < 2000; k++)
        {
            var pay = maturity.AddMonths(-months * k);
            if (pay < from) yield break;
            if (issued is { } iss && pay <= iss) yield break;
            if (pay <= to) yield return (pay, ratePct / n, face * ratePct / 100m / n);
        }
    }
}
