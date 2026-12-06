namespace SideCarTasks;

/// <summary>
/// The one place that says which Tradier calls SideCar may make. The token can't be scoped (it can trade), so the
/// client refuses anything that isn't a GET of a market-data path, before sending. Account, order, watchlist and
/// streaming-session endpoints are never allowed here; anything beyond reading market data has to go through a
/// CoWorkStream approval card and its own reviewed code path, never through this client.
/// </summary>
public static class TradierPolicy
{
    /// <summary>Exact market-data paths (relative to /v1/).</summary>
    public static readonly IReadOnlyList<string> ExactPaths =
    [
        "markets/quotes", "markets/clock", "markets/calendar", "markets/history",
        "markets/timesales", "markets/lookup", "markets/search",
    ];

    /// <summary>Path prefixes whose reads are all market data.</summary>
    public static readonly IReadOnlyList<string> PrefixPaths = ["markets/options/", "beta/markets/fundamentals/"];

    /// <summary>True only for a GET of an allowed market-data path. <paramref name="path"/> may start with "/" or
    /// "/v1/" and may carry a query string; anything odd (dots, backslashes, encoded characters, a scheme) is refused.</summary>
    public static bool IsAllowed(string? method, string? path)
    {
        if (!string.Equals(method, "GET", StringComparison.Ordinal)) return false;
        if (string.IsNullOrWhiteSpace(path)) return false;
        var p = path.Trim();
        var q = p.IndexOf('?');
        if (q >= 0) p = p[..q];
        if (p.Contains("..") || p.Contains('\\') || p.Contains('%') || p.Contains(':') || p.Contains("//") || p.Contains('#')) return false;
        p = p.TrimStart('/');
        if (p.StartsWith("v1/", StringComparison.Ordinal)) p = p[3..];
        p = p.ToLowerInvariant().TrimEnd('/');
        if (ExactPaths.Contains(p)) return true;
        foreach (var prefix in PrefixPaths)
            if (p.StartsWith(prefix, StringComparison.Ordinal) && p.Length > prefix.Length) return true;
        return false;
    }
}
