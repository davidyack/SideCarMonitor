namespace SideCarTasks;

/// <summary>
/// Sectors and themes for the Insights exposure view (unit tested). Stocks get their sector from Tradier's
/// fundamentals (Morningstar sector code, see <see cref="FromMorningstarCode"/>); ETFs, funds and a few common names
/// come from the small static map here; cash and CDs / bonds have their own groups; anything unknown is "Other".
/// A theme (e.g. "Midstream / MLPs", "Semiconductors") is a finer label used to name correlated clusters.
/// </summary>
public static class SectorMap
{
    public const string Other = "Other";
    public const string Cash = "Cash";
    public const string FixedIncome = "Fixed income";
    public const string BroadUs = "Broad US equity";
    public const string International = "International equity";
    public const string Bonds = "Bond funds";
    public const string Commodities = "Commodities";

    private static readonly Dictionary<string, (string Sector, string? Theme)> Static = new(StringComparer.OrdinalIgnoreCase)
    {
        // Broad US
        ["SPY"] = (BroadUs, "S&P 500"), ["VOO"] = (BroadUs, "S&P 500"), ["IVV"] = (BroadUs, "S&P 500"), ["SPLG"] = (BroadUs, "S&P 500"),
        ["VTI"] = (BroadUs, "Total US market"), ["ITOT"] = (BroadUs, "Total US market"), ["SCHB"] = (BroadUs, "Total US market"),
        ["VTSAX"] = (BroadUs, "Total US market"), ["FSKAX"] = (BroadUs, "Total US market"), ["FXAIX"] = (BroadUs, "S&P 500"), ["VFIAX"] = (BroadUs, "S&P 500"),
        ["QQQ"] = (BroadUs, "Nasdaq-100"), ["QQQM"] = (BroadUs, "Nasdaq-100"), ["DIA"] = (BroadUs, "Dow"),
        ["IWM"] = (BroadUs, "Small caps"), ["VB"] = (BroadUs, "Small caps"), ["IJR"] = (BroadUs, "Small caps"), ["IJH"] = (BroadUs, "Mid caps"), ["VO"] = (BroadUs, "Mid caps"),
        ["SCHD"] = (BroadUs, "Dividend equity"), ["VYM"] = (BroadUs, "Dividend equity"), ["DGRO"] = (BroadUs, "Dividend equity"), ["NOBL"] = (BroadUs, "Dividend equity"),
        ["VUG"] = (BroadUs, "Large growth"), ["SCHG"] = (BroadUs, "Large growth"), ["VTV"] = (BroadUs, "Large value"), ["RSP"] = (BroadUs, "S&P 500 equal weight"),
        ["JEPI"] = (BroadUs, "Covered calls"), ["JEPQ"] = (BroadUs, "Covered calls"),
        // International
        ["VXUS"] = (International, null), ["VEA"] = (International, "Developed markets"), ["EFA"] = (International, "Developed markets"),
        ["IEFA"] = (International, "Developed markets"), ["VWO"] = (International, "Emerging markets"), ["EEM"] = (International, "Emerging markets"),
        ["IEMG"] = (International, "Emerging markets"), ["VTIAX"] = (International, null),
        // Bond funds
        ["BND"] = (Bonds, "Aggregate bonds"), ["AGG"] = (Bonds, "Aggregate bonds"), ["TLT"] = (Bonds, "Long Treasuries"), ["IEF"] = (Bonds, "Treasuries"),
        ["SHY"] = (Bonds, "Short Treasuries"), ["BIL"] = (Bonds, "T-bills"), ["SGOV"] = (Bonds, "T-bills"), ["VGSH"] = (Bonds, "Short Treasuries"),
        ["TIP"] = (Bonds, "TIPS"), ["LQD"] = (Bonds, "Corporate bonds"), ["HYG"] = (Bonds, "High yield"), ["JNK"] = (Bonds, "High yield"),
        ["MUB"] = (Bonds, "Municipal bonds"), ["VBTLX"] = (Bonds, "Aggregate bonds"), ["BSV"] = (Bonds, "Short bonds"),
        // Commodities
        ["GLD"] = (Commodities, "Gold"), ["IAU"] = (Commodities, "Gold"), ["SLV"] = (Commodities, "Silver"), ["USO"] = ("Energy", "Crude oil"), ["DBC"] = (Commodities, null),
        // Sector funds
        ["XLE"] = ("Energy", null), ["VDE"] = ("Energy", null), ["XOP"] = ("Energy", "Oil & gas E&P"),
        ["AMLP"] = ("Energy", "Midstream / MLPs"), ["MLPA"] = ("Energy", "Midstream / MLPs"), ["EMLP"] = ("Energy", "Midstream / MLPs"), ["MLPX"] = ("Energy", "Midstream / MLPs"),
        ["XLK"] = ("Technology", null), ["VGT"] = ("Technology", null), ["SMH"] = ("Technology", "Semiconductors"), ["SOXX"] = ("Technology", "Semiconductors"),
        ["XLF"] = ("Financial Services", null), ["VFH"] = ("Financial Services", null), ["KRE"] = ("Financial Services", "Regional banks"),
        ["XLV"] = ("Healthcare", null), ["VHT"] = ("Healthcare", null), ["XBI"] = ("Healthcare", "Biotech"), ["IBB"] = ("Healthcare", "Biotech"),
        ["XLI"] = ("Industrials", null), ["ITA"] = ("Industrials", "Aerospace & defense"), ["XAR"] = ("Industrials", "Aerospace & defense"),
        ["XLY"] = ("Consumer Cyclical", null), ["XLP"] = ("Consumer Defensive", null), ["XLU"] = ("Utilities", null), ["VPU"] = ("Utilities", null),
        ["XLB"] = ("Basic Materials", null), ["XLRE"] = ("Real Estate", null), ["VNQ"] = ("Real Estate", "REITs"), ["XLC"] = ("Communication Services", null),
        // Common names whose theme is finer than their sector
        ["WES"] = ("Energy", "Midstream / MLPs"), ["PAGP"] = ("Energy", "Midstream / MLPs"), ["PAA"] = ("Energy", "Midstream / MLPs"),
        ["EPD"] = ("Energy", "Midstream / MLPs"), ["ET"] = ("Energy", "Midstream / MLPs"), ["MPLX"] = ("Energy", "Midstream / MLPs"),
        ["OKE"] = ("Energy", "Midstream / MLPs"), ["KMI"] = ("Energy", "Midstream / MLPs"), ["WMB"] = ("Energy", "Midstream / MLPs"),
        ["ENB"] = ("Energy", "Midstream / MLPs"), ["TRGP"] = ("Energy", "Midstream / MLPs"), ["ET-PE"] = ("Energy", "Midstream / MLPs"),
        ["NVDA"] = ("Technology", "Semiconductors"), ["AMD"] = ("Technology", "Semiconductors"), ["AVGO"] = ("Technology", "Semiconductors"),
        ["TSM"] = ("Technology", "Semiconductors"), ["INTC"] = ("Technology", "Semiconductors"), ["QCOM"] = ("Technology", "Semiconductors"),
        ["MU"] = ("Technology", "Semiconductors"), ["ASML"] = ("Technology", "Semiconductors"),
        ["LMT"] = ("Industrials", "Aerospace & defense"), ["RTX"] = ("Industrials", "Aerospace & defense"), ["NOC"] = ("Industrials", "Aerospace & defense"),
        ["GD"] = ("Industrials", "Aerospace & defense"), ["BA"] = ("Industrials", "Aerospace & defense"),
    };

    /// <summary>Morningstar's sector codes (Tradier fundamentals asset_classification.morningstar_sector_code).</summary>
    public static string? FromMorningstarCode(int? code) => code switch
    {
        101 => "Basic Materials", 102 => "Consumer Cyclical", 103 => "Financial Services", 104 => "Real Estate",
        205 => "Consumer Defensive", 206 => "Healthcare", 207 => "Utilities",
        308 => "Communication Services", 309 => "Energy", 310 => "Industrials", 311 => "Technology",
        _ => null,
    };

    /// <summary>The static entry for a symbol (ETFs, funds, a few common names), or null.</summary>
    public static (string Sector, string? Theme)? Known(string symbol) => Static.TryGetValue(StockMath.NormalizeSymbol(symbol), out var e) ? e : null;

    /// <summary>The group a holding counts under: cash and CDs / bonds by kind; else the static map, then the sector
    /// from fundamentals, then "Other".</summary>
    public static string SectorFor(string symbol, string? kind, string? fundamentalsSector, string? name = null)
    {
        var k = HoldingKinds.Normalize(kind);
        if (k == HoldingKinds.Cash) return Cash;
        if (k == HoldingKinds.Fixed) return FixedIncome;
        if (Known(symbol) is { } e) return e.Sector;
        if (!string.IsNullOrWhiteSpace(fundamentalsSector)) return fundamentalsSector.Trim();
        return FromFundName(name) ?? Other;
    }

    private static readonly (string[] Words, string Sector)[] NameRules =
    [
        (["treasury", "bond", "fixed income", "tips", "aggregate", "municipal", "muni", "corporate", "t-bill", "income securities", "high yield", "mortgage", "inflation-protected", "preferred"], Bonds),
        (["gold", "silver", "commodity", "bitcoin", "ether"], Commodities),
        (["international", "developed", "emerging", "ex-us", "ex us", "world", "eafe", "global", "europe", "japan", "china", "foreign"], International),
        (["real estate", "reit"], "Real Estate"),
        (["energy", "oil", "midstream", "mlp", "uranium", "nuclear"], "Energy"),
        (["semiconductor", "technology", "tech ", "cyber", "software", "internet", "fintech", "blockchain", "robotics", "innovation", "autonomous"], "Technology"),
        (["health", "biotech", "pharma"], "Healthcare"),
        (["infrastructure", "aerospace", "defense", "industrial", "transport"], "Industrials"),
        (["financial", "bank"], "Financial Services"),
        (["utilities", "utility"], "Utilities"),
        (["materials", "metals", "mining"], "Basic Materials"),
        (["s&p", "s & p", "total stock", "total market", "russell", "nasdaq", "dow jones", "500", "large cap", "large-cap", "mid cap", "mid-cap", "small cap", "small-cap", "value", "growth", "dividend", "esg", "equity", "stock market", "covered call"], BroadUs),
    ];

    /// <summary>A fund's group from its name (a quote's description) when nothing else knows it: bond / Treasury words
    /// first, then commodities, international, sector words, then broad US equity words; null when nothing matches.</summary>
    public static string? FromFundName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = " " + name.ToLowerInvariant() + " ";
        foreach (var (words, sector) in NameRules)
            if (words.Any(w => n.Contains(w, StringComparison.Ordinal))) return sector;
        return null;
    }

    /// <summary>A cluster's name: the theme most of its weight shares (with "Sector:" when the sector says more), else its
    /// main sector, else "Mixed: A, B".</summary>
    public static string ClusterLabel(IReadOnlyList<(string Symbol, decimal Weight, string Sector)> members)
    {
        if (members.Count == 0) return Other;
        var total = members.Sum(m => m.Weight);
        var theme = members.Select(m => (m.Weight, Theme: Known(m.Symbol)?.Theme)).Where(x => x.Theme is not null)
            .GroupBy(x => x.Theme!).Select(g => (g.Key, W: g.Sum(x => x.Weight))).OrderByDescending(x => x.W).FirstOrDefault();
        var sector = members.GroupBy(m => m.Sector).Select(g => (g.Key, W: g.Sum(x => x.Weight))).OrderByDescending(x => x.W).First();
        if (theme.Key is not null && theme.W >= total / 2)
            return sector.Key == BroadUs || theme.Key.Contains(sector.Key, StringComparison.OrdinalIgnoreCase) ? theme.Key : $"{sector.Key}: {theme.Key}";
        if (sector.W >= total / 2) return sector.Key;
        return "Mixed: " + string.Join(", ", members.Select(m => m.Sector).Distinct().Take(3));
    }
}
