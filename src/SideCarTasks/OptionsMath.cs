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
public static class OptionsMath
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

    private static bool IsCall(string type) => type.Equals("call", StringComparison.OrdinalIgnoreCase) || type.Equals("c", StringComparison.OrdinalIgnoreCase);
}
