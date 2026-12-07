namespace SideCarTasks;

/// <summary>One option contract from a chain (market data only).</summary>
public sealed record OptionContract(string Type, decimal Strike, DateOnly Expiration, long Volume, long OpenInterest, decimal? Last);

/// <summary>A day's option totals for one symbol, kept so later summaries can compare with the symbol's own average.</summary>
public sealed record OptionsDay(DateOnly Date, long CallVolume, long PutVolume, long CallOi, long PutOi);

public sealed record UnusualStrike(string Type, decimal Strike, DateOnly Expiration, long Volume, long OpenInterest, double VolumeToOi, double ShareOfVolume);

public sealed record OptionsSummary(
    int Contracts, IReadOnlyList<DateOnly> Expirations, long CallVolume, long PutVolume, long CallOi, long PutOi,
    double? PutCallVolume, double? PutCallOi, double? VolumeVsAverage, double? PutCallVsAverage, int AverageDays,
    IReadOnlyList<UnusualStrike> Unusual);

/// <summary>
/// Summarizes option chains for the monitor (unit tested): put/call volume and open interest, how today's volume and
/// put/call ratio compare with the symbol's own recent days (once a few have been seen), and strikes where volume is
/// unusual relative to their own open interest and to the day's flow (no fixed contract counts).
/// </summary>
public static partial class OptionsMath
{
    /// <summary>A strike is unusual when its volume is over this many times its open interest...</summary>
    public const double UnusualVolumeToOi = 1.5;
    /// <summary>...and it carries at least this share of the day's volume across the chains looked at.</summary>
    public const double UnusualShare = 0.03;

    public static OptionsSummary Summarize(IReadOnlyList<OptionContract> contracts, IReadOnlyList<OptionsDay> history, DateOnly today)
    {
        long cv = 0, pv = 0, coi = 0, poi = 0;
        foreach (var c in contracts)
        {
            if (IsCall(c.Type)) { cv += c.Volume; coi += c.OpenInterest; }
            else { pv += c.Volume; poi += c.OpenInterest; }
        }
        var total = cv + pv;
        var unusual = total == 0 ? [] : contracts
            .Where(c => c.Volume > 0 && (double)c.Volume / Math.Max(1, c.OpenInterest) >= UnusualVolumeToOi && (double)c.Volume / total >= UnusualShare)
            .OrderByDescending(c => c.Volume)
            .Take(8)
            .Select(c => new UnusualStrike(IsCall(c.Type) ? "call" : "put", c.Strike, c.Expiration, c.Volume, c.OpenInterest,
                Math.Round((double)c.Volume / Math.Max(1, c.OpenInterest), 2), Math.Round((double)c.Volume / total, 3)))
            .ToList();
        var past = history.Where(d => d.Date < today && d.CallVolume + d.PutVolume > 0).OrderByDescending(d => d.Date).Take(20).ToList();
        double? volVsAvg = null, pcVsAvg = null;
        if (past.Count >= 3)
        {
            var avgVol = past.Average(d => (double)(d.CallVolume + d.PutVolume));
            if (avgVol > 0) volVsAvg = Math.Round(total / avgVol, 2);
            var ratios = past.Where(d => d.CallVolume > 0).Select(d => (double)d.PutVolume / d.CallVolume).ToList();
            if (ratios.Count >= 3 && cv > 0 && ratios.Average() > 0) pcVsAvg = Math.Round((double)pv / cv / ratios.Average(), 2);
        }
        return new OptionsSummary(contracts.Count, contracts.Select(c => c.Expiration).Distinct().Order().ToList(), cv, pv, coi, poi,
            cv > 0 ? Math.Round((double)pv / cv, 2) : null, coi > 0 ? Math.Round((double)poi / coi, 2) : null,
            volVsAvg, pcVsAvg, past.Count, unusual);
    }

    /// <summary>Adds (or replaces) today's totals in the history, keeping the last 30 days.</summary>
    public static List<OptionsDay> Remember(IReadOnlyList<OptionsDay> history, OptionsDay today) =>
        history.Where(d => d.Date != today.Date).Append(today).OrderBy(d => d.Date).TakeLast(30).ToList();

    internal static bool IsCall(string type) => type.Equals("call", StringComparison.OrdinalIgnoreCase) || type.Equals("c", StringComparison.OrdinalIgnoreCase);

    // ---- Pricing (Black-Scholes-Merton with a continuous dividend yield) ----

    public static double NormCdf(double x)
    {
        // Abramowitz-Stegun 7.1.26 via erf, accurate to ~1e-7.
        var t = 1.0 / (1.0 + 0.3275911 * Math.Abs(x) / Math.Sqrt(2));
        var y = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-x * x / 2);
        return x >= 0 ? 0.5 * (1 + y) : 0.5 * (1 - y);
    }

    public static double NormPdf(double x) => Math.Exp(-x * x / 2) / Math.Sqrt(2 * Math.PI);

    private static (double D1, double D2) D(double s, double k, double t, double r, double sigma, double q)
    {
        var d1 = (Math.Log(s / k) + (r - q + sigma * sigma / 2) * t) / (sigma * Math.Sqrt(t));
        return (d1, d1 - sigma * Math.Sqrt(t));
    }

    /// <summary>Price of a European call / put. <paramref name="t"/> in years, rates and vol as fractions.</summary>
    public static double Price(string type, double s, double k, double t, double r, double sigma, double q = 0)
    {
        if (t <= 0 || sigma <= 0) return Math.Max(0, IsCall(type) ? s - k : k - s);
        var (d1, d2) = D(s, k, t, r, sigma, q);
        return IsCall(type)
            ? s * Math.Exp(-q * t) * NormCdf(d1) - k * Math.Exp(-r * t) * NormCdf(d2)
            : k * Math.Exp(-r * t) * NormCdf(-d2) - s * Math.Exp(-q * t) * NormCdf(-d1);
    }

    /// <summary>Delta, gamma, theta (per calendar day) and vega (per 1 vol point) of one option on one share.</summary>
    public static OptionGreeks Greeks(string type, double s, double k, double t, double r, double sigma, double q = 0)
    {
        if (t <= 0 || sigma <= 0) return new OptionGreeks(IsCall(type) ? (s > k ? 1 : 0) : (s < k ? -1 : 0), 0, 0, 0);
        var (d1, d2) = D(s, k, t, r, sigma, q);
        var call = IsCall(type);
        var delta = call ? Math.Exp(-q * t) * NormCdf(d1) : -Math.Exp(-q * t) * NormCdf(-d1);
        var gamma = Math.Exp(-q * t) * NormPdf(d1) / (s * sigma * Math.Sqrt(t));
        var vega = s * Math.Exp(-q * t) * NormPdf(d1) * Math.Sqrt(t) / 100;
        var common = -s * Math.Exp(-q * t) * NormPdf(d1) * sigma / (2 * Math.Sqrt(t));
        var theta = call
            ? common - r * k * Math.Exp(-r * t) * NormCdf(d2) + q * s * Math.Exp(-q * t) * NormCdf(d1)
            : common + r * k * Math.Exp(-r * t) * NormCdf(-d2) - q * s * Math.Exp(-q * t) * NormCdf(-d1);
        return new OptionGreeks(delta, gamma, theta / 365, vega);
    }

    /// <summary>The volatility that prices the option at <paramref name="price"/> (bisection, 1%-400%); null when the
    /// price is below intrinsic or out of range.</summary>
    public static double? ImpliedVol(string type, double price, double s, double k, double t, double r, double q = 0)
    {
        if (price <= 0 || t <= 0 || s <= 0 || k <= 0) return null;
        double lo = 0.01, hi = 4.0;
        if (price < Price(type, s, k, t, r, lo, q) - 1e-6 || price > Price(type, s, k, t, r, hi, q)) return null;
        for (var i = 0; i < 80; i++)
        {
            var mid = (lo + hi) / 2;
            if (Price(type, s, k, t, r, mid, q) > price) hi = mid; else lo = mid;
        }
        return (lo + hi) / 2;
    }

    /// <summary>Probability the price ends above <paramref name="k"/> at expiry (lognormal, drift r − q; N(d2)).</summary>
    public static double ProbAbove(double s, double k, double t, double sigma, double r = 0, double q = 0)
    {
        if (k <= 0) return 1;
        if (t <= 0 || sigma <= 0) return s > k ? 1 : 0;
        return NormCdf(D(s, k, t, r, sigma, q).D2);
    }

    // ---- Quotes and liquidity ----

    public static decimal? Mid(decimal? bid, decimal? ask) =>
        bid is >= 0 && ask is > 0 && ask >= bid ? Math.Round((bid.Value + ask.Value) / 2, 3) : null;

    /// <summary>Bid/ask spread as a share of the mid (0.08 = 8%); null without both sides.</summary>
    public static double? SpreadPct(decimal? bid, decimal? ask) =>
        Mid(bid, ask) is { } m && m > 0 ? (double)((ask!.Value - bid!.Value) / m) : null;

    /// <summary>Tradeable: both sides quoted, spread at most 10% of the mid (or 5¢ on cheap options), open interest ≥ 100.</summary>
    public static bool Liquid(OptionQuote q, double maxSpread = 0.10, long minOi = 100) =>
        q.Bid is > 0 && q.Ask is > 0 && q.OpenInterest >= minOi && (SpreadPct(q.Bid, q.Ask) <= maxSpread || q.Ask - q.Bid <= 0.05m);

    /// <summary>At-the-money implied volatility: the average IV of the call and put at the strike nearest the price.</summary>
    public static double? AtmIv(IReadOnlyList<OptionQuote> chain, decimal spot)
    {
        var withIv = chain.Where(c => c.Iv is > 0.01 and < 5).ToList();
        if (withIv.Count == 0 || spot <= 0) return null;
        var strike = withIv.MinBy(c => Math.Abs(c.Strike - spot))!.Strike;
        var at = withIv.Where(c => c.Strike == strike).Select(c => c.Iv!.Value).ToList();
        return at.Count > 0 ? Math.Round(at.Average(), 4) : null;
    }

    /// <summary>IV rank (0-100: where today's IV sits between its low and high) and percentile (share of days below) over
    /// the kept history; null with fewer than <paramref name="minDays"/> days.</summary>
    public static (double? Rank, double? Percentile, int Days) IvRank(IReadOnlyList<double> history, double current, int minDays = 20)
    {
        var h = history.Where(x => x > 0).ToList();
        if (h.Count < minDays) return (null, null, h.Count);
        var lo = Math.Min(h.Min(), current);
        var hi = Math.Max(h.Max(), current);
        var rank = hi - lo < 1e-9 ? 50 : (current - lo) / (hi - lo) * 100;
        var pct = h.Count(x => x < current) * 100.0 / h.Count;
        return (Math.Round(rank, 0), Math.Round(pct, 0), h.Count);
    }

    /// <summary>Annualized volatility of daily log returns over the last <paramref name="days"/> closes.</summary>
    public static double? HistoricalVol(IReadOnlyList<decimal> closes, int days = 30)
    {
        var c = closes.Where(x => x > 0).TakeLast(days + 1).Select(x => (double)x).ToList();
        if (c.Count < 10) return null;
        var r = c.Zip(c.Skip(1), (a, b) => Math.Log(b / a)).ToList();
        var mean = r.Average();
        var sd = Math.Sqrt(r.Sum(x => (x - mean) * (x - mean)) / (r.Count - 1));
        return Math.Round(sd * Math.Sqrt(252), 4);
    }

    /// <summary>Keeps one IV reading a day (the last of the day wins), at most a year.</summary>
    public static List<IvDay> RememberIv(IReadOnlyList<IvDay> history, IvDay today) =>
        history.Where(d => d.Date != today.Date).Append(today).OrderBy(d => d.Date).TakeLast(260).ToList();
}

/// <summary>One option with its quote and (Tradier/ORATS or computed) greeks. IV as a fraction (0.32 = 32%).</summary>
public sealed record OptionQuote(string Symbol, string Type, decimal Strike, DateOnly Expiration, decimal? Bid, decimal? Ask, decimal? Last,
    long Volume, long OpenInterest, double? Iv = null, double? Delta = null, double? Gamma = null, double? Theta = null, double? Vega = null)
{
    public decimal? Mid => OptionsMath.Mid(Bid, Ask);
}

public sealed record OptionGreeks(double Delta, double Gamma, double Theta, double Vega);

/// <summary>A day's at-the-money IV for one symbol.</summary>
public sealed record IvDay(DateOnly Date, double Iv);
