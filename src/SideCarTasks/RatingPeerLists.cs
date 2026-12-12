namespace SideCarTasks;

/// <summary>
/// The peer groups the SideCar Rating grades against: about 20 large US-listed companies per Morningstar sector (late
/// 2026; these change slowly, so the lists are reference data), and a map from SEC SIC codes to those sectors for
/// companies Tradier can't classify. Unit tested in <c>StockRatingTests</c>.
/// </summary>
public static class RatingPeerLists
{
    public static readonly IReadOnlyDictionary<string, string[]> Peers = new Dictionary<string, string[]>
    {
        ["Technology"] = ["AAPL", "MSFT", "NVDA", "AVGO", "ORCL", "CRM", "ADBE", "AMD", "CSCO", "ACN", "IBM", "INTU", "QCOM", "TXN", "NOW", "AMAT", "MU", "ADI", "LRCX", "KLAC", "PANW", "SNPS", "CDNS"],
        ["Communication Services"] = ["GOOGL", "META", "NFLX", "DIS", "TMUS", "VZ", "T", "CMCSA", "CHTR", "EA", "TTWO", "WBD", "OMC", "LYV", "PINS", "SNAP", "MTCH", "FOXA", "NWSA"],
        ["Consumer Cyclical"] = ["AMZN", "TSLA", "HD", "MCD", "LOW", "NKE", "SBUX", "TJX", "BKNG", "CMG", "ORLY", "AZO", "MAR", "HLT", "GM", "F", "ROST", "YUM", "DHI", "LEN", "EBAY"],
        ["Consumer Defensive"] = ["WMT", "PG", "KO", "PEP", "COST", "PM", "MO", "MDLZ", "CL", "KMB", "GIS", "KHC", "HSY", "SYY", "KR", "STZ", "KDP", "TGT", "DG", "CHD"],
        ["Healthcare"] = ["LLY", "UNH", "JNJ", "ABBV", "MRK", "TMO", "ABT", "DHR", "PFE", "AMGN", "ISRG", "BMY", "GILD", "VRTX", "REGN", "CVS", "CI", "ELV", "MDT", "SYK", "ZTS", "BSX", "HCA"],
        ["Financial Services"] = ["JPM", "BAC", "WFC", "MS", "GS", "C", "SCHW", "BLK", "AXP", "SPGI", "CB", "PGR", "MMC", "USB", "PNC", "TFC", "MET", "AIG", "ICE", "CME", "COF"],
        ["Industrials"] = ["GE", "CAT", "HON", "UNP", "RTX", "LMT", "DE", "UPS", "BA", "ADP", "ETN", "ITW", "WM", "NOC", "GD", "EMR", "CSX", "NSC", "FDX", "PH", "MMM"],
        ["Energy"] = ["XOM", "CVX", "COP", "EOG", "SLB", "OXY", "PSX", "MPC", "VLO", "WMB", "KMI", "OKE", "DVN", "FANG", "HAL", "BKR", "CTRA", "EQT", "TRGP", "EPD", "ET"],
        ["Utilities"] = ["NEE", "SO", "DUK", "AEP", "SRE", "D", "EXC", "XEL", "PEG", "ED", "WEC", "EIX", "DTE", "ETR", "AEE", "PPL", "FE", "ES", "CMS", "CNP"],
        ["Real Estate"] = ["PLD", "AMT", "EQIX", "WELL", "SPG", "PSA", "O", "CCI", "DLR", "VICI", "AVB", "EQR", "EXR", "IRM", "SBAC", "ARE", "MAA", "INVH", "ESS", "KIM"],
        ["Basic Materials"] = ["LIN", "SHW", "APD", "ECL", "FCX", "NEM", "DOW", "DD", "NUE", "PPG", "VMC", "MLM", "CTVA", "IFF", "ALB", "LYB", "CF", "MOS", "IP", "BALL"],
    };

    public static IEnumerable<string> AllSymbols => Peers.Values.SelectMany(v => v).Distinct();

    /// <summary>The peer sector a symbol is listed under, or null.</summary>
    public static string? SectorOf(string symbol)
    {
        var s = StockMath.NormalizeSymbol(symbol);
        foreach (var (sector, list) in Peers) if (list.Contains(s)) return sector;
        return null;
    }

    /// <summary>A Morningstar-style sector from an SEC Standard Industrial Classification code, or null when unknown.</summary>
    public static string? FromSic(int? sic)
    {
        if (sic is not { } c || c <= 0) return null;
        return c switch
        {
            < 1000 => "Consumer Defensive",
            >= 1000 and < 1100 => "Basic Materials",
            >= 1200 and < 1300 => "Energy",
            >= 1300 and < 1400 => "Energy",
            >= 1400 and < 1500 => "Basic Materials",
            1531 => "Consumer Cyclical",
            >= 1500 and < 1800 => "Industrials",
            >= 2000 and < 2200 => "Consumer Defensive",
            >= 2200 and < 2400 => "Consumer Cyclical",
            >= 2400 and < 2500 => "Basic Materials",
            >= 2500 and < 2600 => "Consumer Cyclical",
            >= 2600 and < 2700 => "Basic Materials",
            >= 2700 and < 2800 => "Communication Services",
            >= 2830 and < 2840 => "Healthcare",
            >= 2840 and < 2845 => "Consumer Defensive",
            >= 2800 and < 2900 => "Basic Materials",
            >= 2900 and < 3000 => "Energy",
            3021 => "Consumer Cyclical",
            >= 3000 and < 3100 => "Basic Materials",
            >= 3100 and < 3200 => "Consumer Cyclical",
            >= 3200 and < 3400 => "Basic Materials",
            >= 3400 and < 3500 => "Industrials",
            >= 3570 and < 3580 => "Technology",
            >= 3500 and < 3600 => "Industrials",
            >= 3630 and < 3640 => "Consumer Cyclical",
            >= 3600 and < 3700 => "Technology",
            >= 3711 and <= 3716 => "Consumer Cyclical",
            3751 => "Consumer Cyclical",
            >= 3700 and < 3800 => "Industrials",
            3812 => "Industrials",
            >= 3841 and <= 3851 => "Healthcare",
            >= 3800 and < 3900 => "Technology",
            >= 3900 and < 4000 => "Consumer Cyclical",
            >= 4000 and < 4800 => "Industrials",
            >= 4800 and < 4900 => "Communication Services",
            >= 4922 and <= 4925 => "Energy",
            >= 4900 and < 5000 => "Utilities",
            5122 => "Healthcare",
            >= 5140 and < 5150 => "Consumer Defensive",
            >= 5171 and <= 5172 => "Energy",
            >= 5000 and < 5200 => "Industrials",
            5331 => "Consumer Defensive",
            >= 5400 and < 5500 => "Consumer Defensive",
            5912 => "Consumer Defensive",
            >= 5200 and < 6000 => "Consumer Cyclical",
            6798 => "Real Estate",
            >= 6500 and < 6600 => "Real Estate",
            >= 6000 and < 6800 => "Financial Services",
            >= 7000 and < 7100 => "Consumer Cyclical",
            >= 7200 and < 7300 => "Consumer Cyclical",
            >= 7370 and < 7380 => "Technology",
            >= 7300 and < 7400 => "Industrials",
            >= 7800 and < 7990 => "Communication Services",
            >= 7990 and < 8000 => "Consumer Cyclical",
            >= 8000 and < 8100 => "Healthcare",
            >= 8700 and < 8800 => "Industrials",
            _ => null,
        };
    }

    private static readonly HashSet<string> NameSuffixes = new(StringComparer.Ordinal)
    {
        "inc", "incorporated", "corp", "corporation", "co", "company", "holdings", "holding", "group", "plc", "ltd", "limited",
        "llc", "lp", "the", "sa", "nv", "ag", "se", "de", "new",
    };

    /// <summary>
    /// A company name reduced for matching filers: lower case, letters and digits only, corporate words (Inc, Corp,
    /// Holdings, Group, …) and "&amp;" dropped, spaces removed — "ExxonMobil Holdings Corp" and "Exxon Mobil Corporation"
    /// are both "exxonmobil".
    /// </summary>
    public static string CompanyKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var words = System.Text.RegularExpressions.Regex.Split(name.ToLowerInvariant().Replace("&", " "), "[^a-z0-9]+")
            .Where(w => w.Length > 0 && !NameSuffixes.Contains(w));
        return string.Concat(words);
    }
}
