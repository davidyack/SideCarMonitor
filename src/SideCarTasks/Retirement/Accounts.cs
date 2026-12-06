namespace SideCarTasks.Retirement;

/// <summary>One position inside a linked account (for tax-loss harvesting and asset location).</summary>
public sealed record HoldingLot(string Symbol, string? Name, string Kind, double Value, double? Cost, string AssetClass);

/// <summary>An account's balance as the plan sees it: a linked Stocks portfolio or an outside asset.</summary>
public sealed record AccountBalance(
    string Id, string Name, string TaxType, int Owner, double Value, double? CostBasis,
    double Us, double Intl, double Bonds, double Cash, IReadOnlyList<HoldingLot> Holdings, bool FromStocks,
    DateOnly? EarliestMaturity = null);

/// <summary>
/// Sorts a holding into an asset class (us, intl, bonds, cash) from its kind, ticker and name. Cash and CDs are
/// obvious; common bond and international fund tickers and names ("Bond", "Treasury", "International") are
/// recognised; any other stock or fund counts as US stocks.
/// </summary>
public static class AssetClassifier
{
    private static readonly HashSet<string> BondTickers = new(StringComparer.OrdinalIgnoreCase)
    {
        "BND", "AGG", "TLT", "IEF", "SHY", "VGIT", "VGLT", "VGSH", "BSV", "BIV", "BLV", "SCHZ", "SCHO", "SCHR", "SCHQ", "VTEB", "MUB", "TIP", "SCHP", "VTIP",
        "GOVT", "VCIT", "VCSH", "VCLT", "LQD", "HYG", "JNK", "SGOV", "BIL", "USFR", "TFLO", "SPTL", "SPTI", "SPTS", "FBND", "FXNAX", "VBTLX", "VBMFX", "VBIRX",
        "VFIDX", "VWIUX", "VWITX", "BNDX", "IAGG", "EMB", "MINT", "JPST", "IUSB", "SPAB", "SPSB", "STIP", "VMBS", "MBB", "FLOT", "ICSH", "PULS",
    };
    private static readonly HashSet<string> IntlTickers = new(StringComparer.OrdinalIgnoreCase)
    {
        "VXUS", "VEA", "VWO", "IEFA", "EFA", "IXUS", "SCHF", "SCHE", "ACWX", "IEMG", "EEM", "VEU", "SPDW", "SPEM", "VTIAX", "FTIHX", "FSPSX", "VGTSX",
        "VTMGX", "VFWAX", "IDEV", "VSS", "SCZ", "EWJ", "FXI", "INDA", "EWZ", "VGK", "VPL", "AVDE", "AVEM", "DFAI", "DFAE", "FZILX",
    };
    private static readonly HashSet<string> CashTickers = new(StringComparer.OrdinalIgnoreCase)
    {
        "SPAXX", "FDRXX", "FZFXX", "VMFXX", "VMRXX", "SWVXX", "SNVXX", "SNSXX", "FCASH", "CASH", "CORE",
    };

    public static string Classify(string symbol, string? name, string kind)
    {
        var k = HoldingKinds.Normalize(kind);
        if (k == HoldingKinds.Cash) return "cash";
        if (k == HoldingKinds.Fixed) return "bonds";
        var s = (symbol ?? "").Trim();
        if (CashTickers.Contains(s)) return "cash";
        if (BondTickers.Contains(s)) return "bonds";
        if (IntlTickers.Contains(s)) return "intl";
        var n = (name ?? "").ToLowerInvariant();
        if (n.Contains("money market") || n.Contains("treasury money") || n.Contains("cash reserve")) return "cash";
        if (n.Contains("bond") || n.Contains("treasury") || n.Contains("fixed income") || n.Contains("municipal") || n.Contains("income fund") || n.Contains("tips")) return "bonds";
        if (n.Contains("international") || n.Contains("intl") || n.Contains("emerging") || n.Contains("developed markets") || n.Contains("ex-us") || n.Contains("ex us") || n.Contains("world ex")) return "intl";
        return "us";
    }

    /// <summary>Mix of a list of holdings as fractions (us, intl, bonds, cash); 60/40 when empty.</summary>
    public static (double Us, double Intl, double Bonds, double Cash) Mix(IEnumerable<HoldingLot> lots)
    {
        double us = 0, intl = 0, bonds = 0, cash = 0;
        foreach (var l in lots)
        {
            var v = Math.Max(0, l.Value);
            switch (l.AssetClass) { case "intl": intl += v; break; case "bonds": bonds += v; break; case "cash": cash += v; break; default: us += v; break; }
        }
        var t = us + intl + bonds + cash;
        return t <= 0 ? (0.45, 0.15, 0.35, 0.05) : (us / t, intl / t, bonds / t, cash / t);
    }
}
