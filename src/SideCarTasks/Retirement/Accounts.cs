namespace SideCarTasks.Retirement;

/// <summary>One position inside a linked account (for tax-loss harvesting, the cash bucket and asset location).
/// <paramref name="Shares"/>, <paramref name="Acquired"/> and <paramref name="Lots"/> feed the tax-loss harvest (the same
/// <see cref="SideCarTasks.TaxHarvest"/> rules the Stocks page uses); <paramref name="Maturity"/> decides whether a CD
/// counts toward the cash bucket.</summary>
public sealed record HoldingLot(string Symbol, string? Name, string Kind, double Value, double? Cost, string AssetClass,
    double? Shares = null, DateOnly? Acquired = null, IReadOnlyList<SideCarTasks.TaxLot>? Lots = null, DateOnly? Maturity = null);

/// <summary>An account's balance as the plan sees it: a linked Stocks portfolio or an outside asset.</summary>
public sealed record AccountBalance(
    string Id, string Name, string TaxType, int Owner, double Value, double? CostBasis,
    double Us, double Intl, double Bonds, double Cash, IReadOnlyList<HoldingLot> Holdings, bool FromStocks,
    DateOnly? EarliestMaturity = null);

/// <summary>
/// Who owns an account: 0 = the primary ("You"), 1 = the spouse, 2 = joint. IRAs, Roth IRAs, 401(k)s and HSAs belong
/// to one person by law (individual retirement accounts can't be held jointly), so only taxable and cash accounts (and
/// property) can be joint. Single households own everything as the primary. Ownership drives RMDs and QCDs (by the
/// owner's age), Roth conversions (from the owner's IRA), the spousal rollover, and the step-up at a death: the
/// decedent's half of a joint account (IRC 2040(b)) and all of the decedent's own taxable account (IRC 1014).
/// </summary>
public static class AccountOwners
{
    public const int Primary = 0, Spouse = 1, Joint = 2;

    public static bool AllowsJoint(string taxType) => taxType is not (TaxTypes.Roth or TaxTypes.PreTax or TaxTypes.Hsa);

    /// <summary>A valid owner for the account type and household (joint only for taxable / cash / property, and only when married).</summary>
    public static int Normalize(int owner, string taxType, bool married)
    {
        if (!married) return Primary;
        owner = Math.Clamp(owner, 0, 2);
        return owner == Joint && !AllowsJoint(taxType) ? Primary : owner;
    }

    /// <summary>The default for a new account: joint for taxable and cash when married, else the primary.</summary>
    public static int Default(string taxType, bool married) => married && AllowsJoint(taxType) ? Joint : Primary;

    public static string Id(int owner) => owner switch { Spouse => "spouse", Joint => "joint", _ => "you" };

    public static string Label(int owner, RetirementProfile p) => owner switch
    {
        Spouse => string.IsNullOrWhiteSpace(p.Spouse?.Name) ? "Spouse" : p.Spouse!.Name,
        Joint => "Joint",
        _ => string.IsNullOrWhiteSpace(p.Primary.Name) ? "You" : p.Primary.Name,
    };

    public const string JointNotAllowed = "IRAs, Roth IRAs, 401(k)s and HSAs are always one person's (the law doesn't allow joint retirement accounts); name the other spouse as beneficiary instead.";
}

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
