using System.Globalization;
using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>Where a cash holding's yield comes from: a rate you or the import stated, a money-market fund (earns about the
/// market rate), a bank sweep / deposit program with no rate given (assumed <see cref="CashRates.AssumedSweepRate"/>),
/// or nothing to go on (rate unknown: never counted as earning nothing).</summary>
public enum CashRateSource { Stated, MarketFund, AssumedSweep, Unknown }

/// <summary>A cash holding's yield as the rules see it: <see cref="Rate"/> in percent (null for a market fund without a
/// stated rate and for unknown) and a short label ("0.5% assumed", "0.01% stated", "money-market fund", "rate unknown").</summary>
public sealed record CashRateInfo(CashRateSource Source, decimal? Rate, string Label)
{
    public bool Known => Source is CashRateSource.Stated or CashRateSource.MarketFund;
}

/// <summary>
/// Cash yields (pure, unit tested). A cash holding's yield is known only from its stated rate (<c>Holding.Rate</c>, APY
/// in percent) or because it's a money-market fund (a 5-letter ticker ending in XX, or the name says money market /
/// treasury / government). Without a rate, a name that clearly is a bank sweep or deposit program ("sweep", "bank
/// deposit program", "insured deposit", "core cash", "core position", "BDP", plain "Cash") is assumed to pay about
/// <see cref="AssumedSweepRate"/> and labelled "assumed"; anything else, including names that suggest a real savings
/// product ("savings", "preferred", "high yield", "premier", "select", "money fund", "advantage"), is "rate unknown"
/// and must not be treated as earning nothing.
/// </summary>
public static partial class CashRates
{
    /// <summary>What a bank sweep typically pays when no rate is given (percent).</summary>
    public const decimal AssumedSweepRate = 0.5m;

    private static readonly CultureInfo Us = CultureInfo.InvariantCulture;

    private static readonly string[] SavingsWords = ["savings", "saving", "preferred", "high yield", "high-yield", "premier", "select", "money fund", "advantage"];
    private static readonly string[] SweepWords =
        ["sweep", "bank deposit program", "deposit program", "insured deposit", "core cash", "core position", "fdic insured deposit", "cash & cash investments", "cash and cash investments", "cash core"];
    private static readonly HashSet<string> SweepSymbols = new(StringComparer.OrdinalIgnoreCase) { "FCASH", "CORE", "CASH" };

    [GeneratedRegex(@"\bbdp\b", RegexOptions.IgnoreCase)]
    private static partial Regex Bdp();

    /// <summary>A money-market fund: a 5-letter ticker ending in XX, or the name says money market / treasury / government / MMF.</summary>
    public static bool IsMoneyMarketFund(string? symbol, string? name)
    {
        var s = StockMath.NormalizeSymbol(symbol);
        if (s.Length == 5 && s.EndsWith("XX", StringComparison.Ordinal) && s.All(char.IsAsciiLetter)) return true;
        var n = (name ?? "").ToLowerInvariant();
        return n.Contains("money market") || n.Contains("treasury") || n.Contains("government") || Regex.IsMatch(n, @"\bmmf\b");
    }

    /// <summary>The name suggests a real savings product (a bank savings account, a preferred / premier deposit…).</summary>
    public static bool LooksLikeSavings(string? name)
    {
        var n = (name ?? "").ToLowerInvariant();
        return SavingsWords.Any(n.Contains);
    }

    /// <summary>The name (or the bare cash key) clearly is a bank sweep or deposit program.</summary>
    public static bool LooksLikeSweep(string? symbol, string? name)
    {
        var n = (name ?? "").Trim().ToLowerInvariant();
        if (SweepWords.Any(n.Contains) || Bdp().IsMatch(n)) return true;
        if (n is "cash" or "" or "--" or "cash balance" or "cash & equivalents") return n.Length > 0 || SweepSymbols.Contains(StockMath.NormalizeSymbol(symbol));
        return false;
    }

    /// <summary>
    /// A cash holding's yield (see the class summary). A stated rate always wins; then a money-market fund; then a
    /// sweep-like name without savings words (assumed); else unknown.
    /// </summary>
    public static CashRateInfo Classify(string? symbol, string? name, decimal? rate)
    {
        if (rate is { } r && r >= 0) return new CashRateInfo(CashRateSource.Stated, r, Pct(r) + " stated");
        if (IsMoneyMarketFund(symbol, name)) return new CashRateInfo(CashRateSource.MarketFund, null, "money-market fund");
        if (!LooksLikeSavings(name) && LooksLikeSweep(symbol, name))
            return new CashRateInfo(CashRateSource.AssumedSweep, AssumedSweepRate, Pct(AssumedSweepRate) + " assumed");
        return new CashRateInfo(CashRateSource.Unknown, null, "rate unknown");
    }

    /// <summary>"4.1%", "0.01%", "0.5%": up to 2 decimals, trailing zeros dropped.</summary>
    public static string Pct(decimal r) => r.ToString("0.0#", Us) + "%";

    /// <summary>"4.10% APY" for a holding's row / detail; null without a rate.</summary>
    public static string? ApyLabel(decimal? rate) => rate is { } r ? r.ToString("0.00", Us) + "% APY" : null;

    [GeneratedRegex(@"(?:apy|annual percentage yield|interest rate|yield|rate)\s*(?:of|:|=|is)?\s*(\d{1,2}(?:\.\d{1,4})?)\s*%", RegexOptions.IgnoreCase)]
    private static partial Regex RateAfter();

    [GeneratedRegex(@"(\d{1,2}(?:\.\d{1,4})?)\s*%\s*(?:apy|annual percentage yield|interest|yield)", RegexOptions.IgnoreCase)]
    private static partial Regex RateBefore();

    /// <summary>
    /// An interest rate written in a cash row's description: "Preferred Savings 4.10% APY", "APY 4.10%", "Annual
    /// Percentage Yield: 3.75%", "interest rate 0.01%". Null when there's none (a bare "4%" isn't taken: it could be
    /// anything). Only 0-25% is accepted.
    /// </summary>
    public static decimal? ParseRate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = RateBefore().Match(text);
        if (!m.Success) m = RateAfter().Match(text);
        if (!m.Success || !decimal.TryParse(m.Groups[1].Value, NumberStyles.Float, Us, out var r)) return null;
        return r is >= 0 and <= 25 ? r : null;
    }

    /// <summary>A rate given in a rate / yield column of a cash row: 0-25% ("4.10", "4.10%"); a fraction like 0.041 is
    /// left alone (brokers write percent).</summary>
    public static decimal? CleanRate(decimal? r) => r is >= 0 and <= 25 ? r : null;
}
