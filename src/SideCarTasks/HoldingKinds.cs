using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>An upcoming (or past) CD / bond maturity.</summary>
public sealed record Maturity(string Symbol, string? Name, DateOnly Date, int Days, decimal? Value);

/// <summary>
/// What a holding is. <see cref="Stock"/> (the default, also ETFs and anything else that quotes on Tradier) is priced
/// by quotes; the others are priced by hand or by the import, "as of" a date, with no day change:
/// <see cref="Cash"/> (money market, core cash, sweep: shares = the amount, price 1), <see cref="Fixed"/> (CDs, bonds,
/// T-bills: shares = face value, price = % of par, so value = face × price / 100, plus maturity and rate) and
/// <see cref="Other"/> (anything that doesn't quote, e.g. mutual funds: shares × a price per share).
/// </summary>
public static partial class HoldingKinds
{
    public const string Stock = "stock";
    public const string Cash = "cash";
    public const string Fixed = "fixed";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [Stock, Cash, Fixed, Other];

    public const string MaturedFlag = "Matured — update or remove";

    /// <summary>A kind from what a client or the screenshot reader says; anything unknown (or nothing) is a stock.</summary>
    public static string Normalize(string? kind)
    {
        var k = new string((kind ?? "").Where(char.IsLetter).ToArray()).ToLowerInvariant();
        return k switch
        {
            "cash" or "moneymarket" or "sweep" or "cashandmoneymarket" => Cash,
            "fixed" or "fixedincome" or "cd" or "cds" or "bond" or "bonds" or "tbill" or "treasury" or "note" => Fixed,
            "other" or "mutualfund" or "fund" or "manual" => Other,
            _ => Stock,
        };
    }

    /// <summary>True for kinds whose price comes from you or the import rather than Tradier.</summary>
    public static bool IsManual(string? kind) => Normalize(kind) != Stock;

    public static string Label(string? kind) => Normalize(kind) switch
    {
        Cash => "Cash",
        Fixed => "CD/Bond",
        Other => "Other",
        _ => "Stock",
    };

    /// <summary>What one unit is worth for the math: cash 1, fixed price % / 100, other the price per share.</summary>
    public static decimal? UnitPrice(string? kind, decimal? price) => Normalize(kind) switch
    {
        Cash => 1m,
        Fixed => price is { } p ? p / 100m : null,
        Other => price,
        _ => price,
    };

    /// <summary>The price for <paramref name="value"/> of <paramref name="shares"/> units in the kind's terms (fixed: % of par).</summary>
    public static decimal? PriceFromValue(string? kind, decimal? value, decimal? shares) =>
        value is { } v && shares is { } s && s > 0
            ? Normalize(kind) switch { Cash => 1m, Fixed => Math.Round(v / s * 100m, 6), _ => Math.Round(v / s, 6) }
            : null;

    /// <summary>A CUSIP: 9 letters/digits with at least one digit and a check digit at the end (tickers never look like that).</summary>
    public static bool IsCusip(string? s)
    {
        var t = (s ?? "").Trim().ToUpperInvariant();
        return t.Length == 9 && t.All(char.IsAsciiLetterOrDigit) && char.IsAsciiDigit(t[^1]) && t.Take(8).Count(char.IsAsciiDigit) >= 2;
    }

    [GeneratedRegex(@"(\d{1,2}(?:\.\d{1,6})?)\s*%", RegexOptions.CultureInvariant)]
    private static partial Regex RateRx();

    [GeneratedRegex(@"(?<!\d)(\d{1,2})/(\d{1,2})/(\d{4}|\d{2})(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex DateRx();

    [GeneratedRegex(@"\b(CDS?|BONDS?|NOTES?|BILLS?|T-BILLS?|TREAS\w*|DEBENTURES?|MUNI\w*|CERTIFICATE OF DEPOSIT|FDIC)\b|\d\d?CD\b|%\d\dCD", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex FixedWordRx();

    /// <summary>
    /// The coupon rate and maturity from a CD / bond description, e.g. "BANK OF AMERICA NA CD 4.50000% 03/15/2027" or
    /// Schwab's "BANK OF X 4.15%27CD FDIC INS DUE 03/15/27US". The date after DUE / MAT wins, else the last date.
    /// </summary>
    public static (decimal? Rate, DateOnly? Maturity) ParseTerms(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return (null, null);
        decimal? rate = null;
        var rm = RateRx().Match(description);
        if (rm.Success && decimal.TryParse(rm.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var r) && r is > 0 and < 30) rate = r;
        DateOnly? maturity = null;
        var dates = DateRx().Matches(description).Cast<Match>().ToList();
        if (dates.Count > 0)
        {
            var due = dates.FirstOrDefault(m =>
            {
                var before = description[..m.Index].TrimEnd().ToUpperInvariant();
                return before.EndsWith("DUE") || before.EndsWith("MAT") || before.EndsWith("MATURITY") || before.EndsWith("MATURES");
            }) ?? dates[^1];
            maturity = ToDate(due);
        }
        return (rate, maturity);
    }

    private static DateOnly? ToDate(Match m)
    {
        var month = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        var day = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        var year = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        if (year < 100) year += 2000;
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
        return new DateOnly(year, month, day);
    }

    /// <summary>A description that reads like a CD / bond / note / bill and gives a rate or a date.</summary>
    public static bool LooksFixed(string? description)
    {
        if (string.IsNullOrWhiteSpace(description) || !FixedWordRx().IsMatch(description)) return false;
        var (rate, maturity) = ParseTerms(description);
        return rate is not null || maturity is not null;
    }

    /// <summary>
    /// The key a holding is saved under (holdings are keyed by symbol, so a re-import merges into the same one): stocks
    /// and other their symbol; cash its money-market ticker, else "CASH" (or "CASH-" + a short hash of a named account);
    /// fixed its CUSIP or symbol, else "FI-" + a hash of the description; other without a symbol "OT-" + a hash.
    /// </summary>
    public static string KeyFor(string? kind, string? symbol, string? name)
    {
        var k = Normalize(kind);
        var sym = StockMath.NormalizeSymbol(symbol);
        var usable = sym.Length > 0 && StockImportReview.IsValidSymbol(sym);
        switch (k)
        {
            case Cash:
                if (usable) return sym;
                var n = CleanName(name);
                return n.Length == 0 || n is "CASH" or "--" || n.StartsWith("CASH & CASH", StringComparison.Ordinal) || n.Contains("MONEY MARKET") ? "CASH" : "CASH-" + Hash(n);
            case Fixed:
                return usable ? sym : "FI-" + Hash(CleanName(name ?? symbol));
            case Other:
                return usable ? sym : "OT-" + Hash(CleanName(name ?? symbol));
            default:
                return sym;
        }
    }

    private static string CleanName(string? s) => string.Join(' ', (s ?? "").Trim().ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>8 hex characters of FNV-1a: stable across runs and machines.</summary>
    private static string Hash(string s)
    {
        var h = 2166136261u;
        foreach (var b in Encoding.UTF8.GetBytes(s)) { h ^= b; h *= 16777619u; }
        return h.ToString("X8", CultureInfo.InvariantCulture);
    }

    /// <summary>Days from <paramref name="today"/> to the maturity (negative = matured).</summary>
    public static int? DaysToMaturity(DateOnly? maturity, DateOnly today) => maturity is { } m ? m.DayNumber - today.DayNumber : null;

    /// <summary>"Matures in 12 days", "Matures today", or <see cref="MaturedFlag"/> once it's past; null without a date.</summary>
    public static string? MaturityNote(DateOnly? maturity, DateOnly today) => DaysToMaturity(maturity, today) switch
    {
        null => null,
        < 0 => MaturedFlag,
        0 => "Matures today",
        1 => "Matures tomorrow",
        var d => $"Matures in {d:#,0} days",
    };

    public static bool IsMatured(DateOnly? maturity, DateOnly today) => DaysToMaturity(maturity, today) is < 0;

    /// <summary>Maturities within <paramref name="days"/> days (and any already matured), soonest first.</summary>
    public static IReadOnlyList<Maturity> Upcoming(IEnumerable<Maturity> all, int days = 60) =>
        all.Where(m => m.Days <= days).OrderBy(m => m.Date).ThenBy(m => m.Symbol, StringComparer.Ordinal).ToList();
}
