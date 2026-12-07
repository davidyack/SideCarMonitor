using System.Globalization;

namespace SideCarTasks;

/// <summary>A stocks / bonds / cash split in percent (cash = cash and short-term: what the cash bucket counts).</summary>
public sealed record AllocationMix(double Stocks, double Bonds, double Cash)
{
    public override string ToString() => AllocationTargets.Line(this);
}

/// <summary>
/// The retirement plan's allocation as Stocks Concerns, the plan's own drift / bucket cards, the risk band and the
/// agent prompts all read it: one three-way target (stocks = the glide path for this year, cash / short-term = the
/// cash bucket's target as a share of investable money, bonds = the rest) and the current mix measured on the same
/// base (the household's investable money as the plan counts it, outside accounts included). Percentages and years
/// only: never an amount, so it can't reveal a total.
/// </summary>
public sealed record PlanAllocation
{
    public AllocationMix Target { get; init; } = AllocationTargets.DefaultTarget;
    public AllocationMix Current { get; init; } = new(0, 0, 0);
    /// <summary>"bucket" when the cash target is the plan's bucket, else "reserve" (a 5% reserve until the bucket starts).</summary>
    public string CashBasis { get; init; } = "reserve";
    public double BucketYears { get; init; }
    /// <summary>Retired, or retiring within <see cref="AllocationTargets.BucketLeadYears"/> years: the bucket applies now.</summary>
    public bool BucketActive { get; init; }
    /// <summary>Years of the essential-spending gap the bucket's money covers now.</summary>
    public double BucketCoveredYears { get; init; }
    /// <summary>The year the bucket starts (the last retirement) when it isn't active yet.</summary>
    public int? BucketStartYear { get; init; }
    /// <summary>Share (0-1) of the bucket-eligible money (cash, T-bills, short CDs in taxable / cash accounts) the plan
    /// keeps for the bucket: 1 when the bucket is at or under target, less when it holds more than the target.</summary>
    public double ReservedShare { get; init; }
    /// <summary>The plan's own "Target: …" line, shown word for word on Stocks and Retirement (null = built from <see cref="Target"/>).</summary>
    public string? TargetLine { get; init; }

    /// <summary>The bucket applies now and holds under 75% of its target.</summary>
    public bool BucketShort => CashBasis == "bucket" && BucketActive && BucketYears > 0 && Target.Cash > 0 && Current.Cash < Target.Cash * AllocationTargets.ShortRatio;
}

/// <summary>
/// The shared allocation and cash-bucket rules (pure, unit tested): what counts toward the cash bucket, the three-way
/// target with or without a plan, the "too much cash" and "bucket short" tests, and how much of an account's cash is
/// spendable by the weekly pitch and options ideas once the bucket is set aside.
/// </summary>
public static class AllocationTargets
{
    public const double DefaultStocks = 60;
    /// <summary>The cash reserve without a plan (or before the bucket starts), percent of investable money.</summary>
    public const double DefaultReserve = 5;
    /// <summary>The bucket is short under this share of its target (the planner's own threshold).</summary>
    public const double ShortRatio = 0.75;
    /// <summary>Cash beyond the target plus this many points is "too much cash" once it's also <see cref="ExcessMinPts"/> over.</summary>
    public const double ReserveBufferPts = 2;
    public const double ExcessMinPts = 5;
    /// <summary>The bucket starts this many years before the (last) retirement.</summary>
    public const int BucketLeadYears = 3;
    /// <summary>CDs, bonds and T-bills maturing within this many years count toward the bucket.</summary>
    public const int BucketMaturityYears = 5;

    public static AllocationMix DefaultTarget { get; } = new(DefaultStocks, 100 - DefaultStocks - DefaultReserve, DefaultReserve);

    /// <summary>"stocks 55% · bonds 30% · cash 15%".</summary>
    public static string Line(AllocationMix m) =>
        $"stocks {m.Stocks.ToString("0", CultureInfo.InvariantCulture)}% · bonds {m.Bonds.ToString("0", CultureInfo.InvariantCulture)}% · cash {m.Cash.ToString("0", CultureInfo.InvariantCulture)}%";

    /// <summary>The target split: stocks from the glide path, cash = the bucket's share of investable money while the
    /// bucket applies (else the 5% reserve), bonds the rest (never below zero: cash gives way to stocks first).</summary>
    public static AllocationMix TargetFor(double glideStocks, double bucketTargetPct, bool bucketActive)
    {
        var stocks = Math.Clamp(glideStocks, 0, 100);
        var cash = Math.Clamp(bucketActive ? bucketTargetPct : DefaultReserve, 0, 100 - stocks);
        return new AllocationMix(Math.Round(stocks, 1), Math.Round(Math.Max(0, 100 - stocks - cash), 1), Math.Round(cash, 1));
    }

    /// <summary>
    /// Counts toward the cash bucket: cash and money-market funds, T-bill / ultra-short Treasury funds, and CDs / bonds /
    /// T-bills maturing within <see cref="BucketMaturityYears"/> years, held in a taxable or cash account (or one whose
    /// tax type isn't known). Money in IRAs, Roths and HSAs isn't spendable without tax, so it never counts.
    /// </summary>
    public static bool Counts(string kind, string symbol, string? name, DateOnly? maturity, string? taxType, DateOnly today)
    {
        if (taxType is "pretax" or "roth" or "hsa") return false;
        return IsShortTerm(kind, symbol, name, maturity, today);
    }

    /// <summary>Cash-like or short-term whatever the account (the "cash" sleeve of the three-way split).</summary>
    public static bool IsShortTerm(string kind, string symbol, string? name, DateOnly? maturity, DateOnly today)
    {
        var k = HoldingKinds.Normalize(kind);
        if (k == HoldingKinds.Cash) return true;
        if (k == HoldingKinds.Fixed) return maturity is not { } m || m <= today.AddYears(BucketMaturityYears);
        var s = StockMath.NormalizeSymbol(symbol);
        if (ShortTreasuryFunds.Contains(s) || SectorMap.Known(s)?.Theme == "T-bills") return true;
        if (s.Length == 5 && s.EndsWith("XX", StringComparison.Ordinal) && s.All(char.IsAsciiLetter)) return true;
        var n = (name ?? "").ToLowerInvariant();
        return n.Contains("money market") || n.Contains("treasury money") || n.Contains("cash reserve");
    }

    /// <summary>T-bill and ultra-short Treasury funds the bucket counts like cash.</summary>
    public static readonly HashSet<string> ShortTreasuryFunds = new(StringComparer.OrdinalIgnoreCase)
    {
        "SGOV", "BIL", "USFR", "TFLO", "BILS", "CLIP", "TBIL", "XBIL", "GBIL", "SHV", "ICSH", "VBIL",
    };

    /// <summary>Points of cash beyond the target plus a small reserve (0 when not over).</summary>
    public static double ExcessCashPts(AllocationMix current, AllocationMix target) => Math.Max(0, current.Cash - target.Cash - ReserveBufferPts);

    /// <summary>Too much cash: at least <see cref="ExcessMinPts"/> points beyond target + reserve, and never while the bucket is short.</summary>
    public static bool TooMuchCash(PlanAllocation? plan, AllocationMix current, AllocationMix target) =>
        plan is not { BucketShort: true } && ExcessCashPts(current, target) >= ExcessMinPts;

    /// <summary>The share of the bucket-eligible money the plan keeps (1 = all of it; 0 without a plan or before the bucket starts).</summary>
    public static double ReservedShare(double bucketTarget, double bucketHeld, bool active) =>
        !active || bucketTarget <= 0 ? 0 : bucketHeld <= 0 ? 1 : Math.Clamp(bucketTarget / bucketHeld, 0, 1);

    /// <summary>What an account's cash can fund (a pitch, a cash-secured put) once the plan's bucket share of it is set
    /// aside: only taxable / cash / untagged accounts hold the bucket; IRA cash is never reserved.</summary>
    public static decimal SpendableCash(decimal accountCash, string? taxType, PlanAllocation? plan)
    {
        if (accountCash <= 0) return 0;
        if (plan is null || plan.ReservedShare <= 0 || taxType is "pretax" or "roth" or "hsa") return accountCash;
        return Math.Round(accountCash * (decimal)(1 - Math.Clamp(plan.ReservedShare, 0, 1)), 2);
    }

    /// <summary>One line on why cash was held back for the bucket ("" when nothing was).</summary>
    public static string ReserveNote(PlanAllocation? plan) =>
        plan is { ReservedShare: > 0 } p
            ? $"cash in taxable and cash accounts is your plan's {p.BucketYears.ToString("0.#", CultureInfo.InvariantCulture)}-year cash bucket" +
              (p.ReservedShare >= 0.999 ? "" : $" (about {p.ReservedShare * 100:0}% of it is reserved)")
            : "";
}
