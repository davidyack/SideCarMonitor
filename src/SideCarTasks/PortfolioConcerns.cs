using System.Globalization;
using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>One holding as the concern rules see it (all per-holding; nothing here is an account total).</summary>
public sealed record ConcernHolding
{
    public string Symbol { get; init; } = "";
    public string? Name { get; init; }
    /// <summary><see cref="HoldingKinds"/>: stock, cash, fixed or other.</summary>
    public string Kind { get; init; } = HoldingKinds.Stock;
    public decimal Shares { get; init; }
    /// <summary>Market value today (null = unpriced).</summary>
    public decimal? Value { get; init; }
    /// <summary>Total cost basis (null = unknown).</summary>
    public decimal? Cost { get; init; }
    public decimal? Price { get; init; }
    /// <summary><see cref="SectorMap.SectorFor"/>.</summary>
    public string Sector { get; init; } = SectorMap.Other;
    public ConcentrationClass Class { get; init; } = ConcentrationClass.Single;
    /// <summary>CD / bond coupon or cash interest rate, percent.</summary>
    public decimal? Rate { get; init; }
    public DateOnly? Maturity { get; init; }
    /// <summary>When a manual price was set.</summary>
    public DateOnly? AsOf { get; init; }
    public decimal? Week52High { get; init; }
    /// <summary>About a year of daily closes, oldest first (stocks / ETFs only).</summary>
    public IReadOnlyList<(DateOnly Date, decimal Close)> Closes { get; init; } = [];
    public IReadOnlyList<DividendRecord> Dividends { get; init; } = [];
    public DateOnly? NextEarnings { get; init; }
    public DateOnly? NextExDate { get; init; }
    /// <summary>When bought and the tax lots (for the tax-loss rule, which is <see cref="TaxHarvest.Candidates"/>).</summary>
    public DateOnly? Acquired { get; init; }
    public IReadOnlyList<TaxLot> Lots { get; init; } = [];
}

/// <summary>One account (a Stocks portfolio). <see cref="TaxType"/>: a <c>TaxTypes</c> value (taxable, pretax, roth, hsa,
/// cash) or null when not known (rules then say "if taxable").</summary>
public sealed record ConcernAccount(string Id, string Name, string? TaxType, IReadOnlyList<ConcernHolding> Holdings);

/// <summary>Everything the concern rules look at.</summary>
public sealed record ConcernInput
{
    public DateOnly Today { get; init; }
    public IReadOnlyList<ConcernAccount> Accounts { get; init; } = [];
    /// <summary>Target stock share of the invested money (percent): the retirement plan's glide path when it has one.</summary>
    public double? TargetStockPct { get; init; }
    /// <summary>True when <see cref="TargetStockPct"/> comes from the retirement plan (else the default is assumed).</summary>
    public bool TargetFromPlan { get; init; }
    public int? Age { get; init; }
    /// <summary>What money-market funds / T-bills pay now (percent): measured from BIL's distributions when available.</summary>
    public decimal CashYield { get; init; } = PortfolioConcerns.AssumedCashYield;
    public bool CashYieldMeasured { get; init; }
    /// <summary>The equity sleeve's returns (stocks and stock funds, today's holdings at past prices) and the S&amp;P's.</summary>
    public PeriodReturns? EquityReturns { get; init; }
    public PeriodReturns? SpyReturns { get; init; }
    /// <summary>The equity sleeve's biggest detractors year to date and over a year (points of the sleeve).</summary>
    public IReadOnlyList<Contribution> EquityDetractorsYtd { get; init; } = [];
    public IReadOnlyList<Contribution> EquityDetractors1y { get; init; } = [];
    /// <summary>Correlated clusters (weights in percent of everything).</summary>
    public IReadOnlyList<Cluster> Clusters { get; init; } = [];
    /// <summary>The risk model (<see cref="RiskBudget"/>) and its target band, when computed: the second lens beside stock %.</summary>
    public RiskResult? Risk { get; init; }
    public RiskTarget? RiskTarget { get; init; }
    /// <summary>The retirement plan's three-way target and household mix (<see cref="PlanAllocation"/>): when set, the
    /// allocation and cash rules compare these (the same numbers the plan shows), with the Stocks-only mix as a second line.</summary>
    public PlanAllocation? Plan { get; init; }
    /// <summary>Tax rates for the tax-loss rule: the plan's (<see cref="TaxRates.FromMarginal"/>), else assumed (null).</summary>
    public TaxRates? Rates { get; init; }    /// <summary>The SideCar Rating of held names (<see cref="StockRating"/>), by symbol: a held stock rated Sell or Strong
    /// Sell is a finding.</summary>
    public IReadOnlyDictionary<string, RatingMark> Ratings { get; init; } = new Dictionary<string, RatingMark>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A held name's SideCar Rating for the concern rules: the rating, its score, the one-line why, the rating before
/// the last change and when it changed.</summary>
public sealed record RatingMark(string Rating, double? Score, string Why, string? Previous = null, DateOnly? ChangedOn = null);

/// <summary>The allocation the concerns compare: the target, the current mix on the same base, the Stocks-only mix, and
/// whether it came from the retirement plan (the household as the plan counts it) or the default (what's in Stocks).</summary>
public sealed record ConcernMix(AllocationMix Target, AllocationMix Current, AllocationMix StocksOnly, bool FromPlan, string CashBasis, double BucketYears, string? PlanLine = null)
{
    public string TargetLine => PlanLine is { Length: > 0 } pl ? pl : "Target: " + AllocationTargets.Line(Target) +
        (FromPlan ? CashBasis == "bucket" ? $" (your plan; cash = your {BucketYears.ToString("0.#", CultureInfo.InvariantCulture)}-year bucket)" : " (your plan; 5% cash reserve)" : " (default: no retirement plan yet)");
}

public sealed record ConcernOption(string Id, string Label, string Description);
/// <summary>A holding a concern is about; <see cref="PortfolioId"/> the account to open it in (null = any).</summary>
public sealed record ConcernRef(string Symbol, string? PortfolioId);

/// <summary>
/// One finding: a stable <see cref="Id"/> (letters, digits, '.', '_' and '-' only, so it fits a URL), severity (high,
/// medium, low, info), category, a one-line title, the numbers behind it (<see cref="Detail"/>), a concrete, opinionated
/// <see cref="Recommendation"/>, the holdings and account names it touches, confidence (high, medium, low), the main
/// number (<see cref="Magnitude"/>: a dismissal holds until it changes materially), Workstream decision options with the
/// recommended one, and <see cref="Score"/> (0-100) to order findings of the same severity.
/// </summary>
public sealed record Concern(
    string Id, string Severity, string Category, string Title, string Detail, string Recommendation,
    IReadOnlyList<ConcernRef> Holdings, IReadOnlyList<string> Accounts, string Confidence, decimal Magnitude,
    IReadOnlyList<ConcernOption> Options, string Recommended, double Score);

/// <summary>What the user did with a finding: dismissed (hidden 30 days unless its number changes materially) or sent to
/// Workstream (not sent again until its number changes materially), with the magnitude at that moment.</summary>
public sealed class ConcernMark
{
    public DateTime? DismissedAt { get; set; }
    public decimal? DismissedMagnitude { get; set; }
    public DateTime? SentAt { get; set; }
    public decimal? SentMagnitude { get; set; }
}

/// <summary>
/// Portfolio concerns (pure, unit tested): rule-based findings a wealth manager would raise, each with an opinionated,
/// specific recommendation (target weight, how much as a share of the position, what to buy instead, alternatives) and
/// Workstream decision options. Thresholds are relative where possible. Privacy: no rule states an account or portfolio
/// total (nor a $ figure next to a share of an account, from which a total could be worked out): position sizes are in
/// percent and trims as a share of the position; dollar figures are per holding (a loss, a gain, a CD's face, a sweep
/// balance, income) and never paired with that holding's weight.
/// Reference data (approximate, documented): S&amp;P 500 / Nasdaq-100 / large-growth sector weights and top holdings
/// (late 2025), bond fund durations. These move slowly; findings say "about".
/// </summary>
public static partial class PortfolioConcerns
{
    /// <summary>The money-market / T-bill yield assumed when it can't be measured (percent).</summary>
    public const decimal AssumedCashYield = 3.5m;
    /// <summary>Default stock share when there's no retirement plan target.</summary>
    public const double DefaultTargetStockPct = 60;
    /// <summary>Cash reserve kept on purpose (percent of everything).</summary>
    public const decimal CashReservePct = 5m;
    public const int DismissDays = 30;

    public static readonly string[] Severities = ["high", "medium", "low", "info"];
    public static int SeverityRank(string s) => Array.IndexOf(Severities, s) is var i and >= 0 ? i : Severities.Length;

    private static readonly CultureInfo Us = CultureInfo.InvariantCulture;

    // ---- Reference data ----

    /// <summary>S&amp;P 500 sector weights (Morningstar sectors, percent, approximate late 2025).</summary>
    public static readonly IReadOnlyDictionary<string, decimal> SpSectors = new Dictionary<string, decimal>
    {
        ["Technology"] = 33, ["Financial Services"] = 13, ["Communication Services"] = 10, ["Consumer Cyclical"] = 10, ["Healthcare"] = 9,
        ["Industrials"] = 8, ["Consumer Defensive"] = 5, ["Energy"] = 3, ["Utilities"] = 2.5m, ["Real Estate"] = 2, ["Basic Materials"] = 2,
    };

    private static readonly IReadOnlyDictionary<string, decimal> NasdaqSectors = new Dictionary<string, decimal>
    {
        ["Technology"] = 52, ["Communication Services"] = 16, ["Consumer Cyclical"] = 14, ["Healthcare"] = 6, ["Consumer Defensive"] = 5,
        ["Industrials"] = 4, ["Utilities"] = 1.5m, ["Financial Services"] = 1, ["Basic Materials"] = 0.5m,
    };

    private static readonly IReadOnlyDictionary<string, decimal> GrowthSectors = new Dictionary<string, decimal>
    {
        ["Technology"] = 50, ["Consumer Cyclical"] = 15, ["Communication Services"] = 13, ["Financial Services"] = 7, ["Healthcare"] = 6,
        ["Industrials"] = 5, ["Consumer Defensive"] = 2, ["Real Estate"] = 1, ["Basic Materials"] = 1,
    };

    /// <summary>Index families of common US equity funds and their biggest holdings (percent, approximate late 2025).</summary>
    private static readonly Dictionary<string, (string Family, string Label)> Families = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SPY"] = ("sp", "S&P 500"), ["VOO"] = ("sp", "S&P 500"), ["IVV"] = ("sp", "S&P 500"), ["SPLG"] = ("sp", "S&P 500"), ["FXAIX"] = ("sp", "S&P 500"), ["VFIAX"] = ("sp", "S&P 500"),
        ["SCHX"] = ("sp", "US large caps"), ["IWB"] = ("sp", "US large caps"), ["SCHK"] = ("sp", "US large caps"),
        ["VTI"] = ("total", "Total US market"), ["ITOT"] = ("total", "Total US market"), ["SCHB"] = ("total", "Total US market"),
        ["VTSAX"] = ("total", "Total US market"), ["FSKAX"] = ("total", "Total US market"),
        ["QQQ"] = ("ndx", "Nasdaq-100"), ["QQQM"] = ("ndx", "Nasdaq-100"),
        ["VUG"] = ("growth", "Large growth"), ["SCHG"] = ("growth", "Large growth"), ["IWF"] = ("growth", "Large growth"),
        ["XLK"] = ("tech", "Technology sector"), ["VGT"] = ("tech", "Technology sector"),
    };

    private static readonly Dictionary<string, (string Symbol, decimal Weight)[]> TopHoldings = new()
    {
        ["sp"] = [("NVDA", 7.5m), ("MSFT", 6.5m), ("AAPL", 6.5m), ("AMZN", 4m), ("GOOGL", 3.8m), ("META", 3m), ("AVGO", 2.6m), ("TSLA", 2m), ("BRK.B", 1.6m), ("JPM", 1.5m)],
        ["total"] = [("NVDA", 6.4m), ("MSFT", 5.5m), ("AAPL", 5.5m), ("AMZN", 3.4m), ("GOOGL", 3.2m), ("META", 2.6m), ("AVGO", 2.2m), ("TSLA", 1.7m), ("BRK.B", 1.4m), ("JPM", 1.3m)],
        ["ndx"] = [("NVDA", 9.5m), ("MSFT", 8.5m), ("AAPL", 8m), ("AMZN", 5.5m), ("GOOGL", 5.5m), ("AVGO", 5m), ("META", 3.6m), ("TSLA", 3m), ("COST", 2.4m), ("NFLX", 2.2m)],
        ["growth"] = [("NVDA", 12m), ("MSFT", 11m), ("AAPL", 10m), ("GOOGL", 7m), ("AMZN", 6.5m), ("META", 4.5m), ("AVGO", 4.2m), ("TSLA", 3.5m), ("LLY", 2.2m), ("V", 1.8m)],
        ["tech"] = [("NVDA", 15m), ("AAPL", 13m), ("MSFT", 12m), ("AVGO", 5m), ("ORCL", 2.5m), ("AMD", 2m), ("CRM", 2m), ("CSCO", 1.8m)],
    };

    private static readonly HashSet<string> MegaCaps = ["NVDA", "MSFT", "AAPL", "AMZN", "GOOGL", "META", "AVGO", "TSLA"];

    /// <summary>Approximate effective duration (years) of common bond funds; others by theme / name.</summary>
    private static readonly Dictionary<string, decimal> Durations = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BIL"] = 0.1m, ["SGOV"] = 0.1m, ["USFR"] = 0.05m, ["TFLO"] = 0.05m,
        ["SHY"] = 1.9m, ["VGSH"] = 1.9m, ["SCHO"] = 1.9m, ["BSV"] = 2.6m, ["VCSH"] = 2.7m, ["IGSB"] = 2.6m, ["JPST"] = 0.8m, ["STIP"] = 2.4m, ["VTIP"] = 2.5m,
        ["IEF"] = 7.1m, ["VGIT"] = 5.1m, ["SCHR"] = 5.1m, ["GOVT"] = 5.8m, ["BND"] = 5.8m, ["AGG"] = 5.9m, ["SCHZ"] = 5.9m, ["IUSB"] = 5.9m, ["VBTLX"] = 5.8m,
        ["VCIT"] = 6.1m, ["LQD"] = 8.3m, ["TIP"] = 6.5m, ["SCHP"] = 6.5m, ["MUB"] = 6.2m, ["HYG"] = 3.2m, ["JNK"] = 3.2m,
        ["BNDX"] = 7m, ["IAGG"] = 7m, ["EMB"] = 7m, ["VWOB"] = 6.8m,
        ["TLT"] = 16.3m, ["VGLT"] = 14.5m, ["SPTL"] = 14.5m, ["EDV"] = 23m, ["ZROZ"] = 26m,
    };

    [GeneratedRegex(@"[^A-Za-z0-9._-]")]
    private static partial Regex IdUnsafe();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,120}$")]
    private static partial Regex IdPattern();

    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    private static string Id(params string[] parts) => string.Join("-", parts.Select(p => IdUnsafe().Replace(p, "_")));

    // ---- Formatting (no account totals) ----

    private static string P(decimal v) => Math.Abs(v) >= 10 ? v.ToString("0", Us) + "%" : v.ToString("0.#", Us) + "%";
    private static string P(double v) => P((decimal)v);
    private static string Pts(decimal v) => (v >= 0 ? "+" : "−") + Math.Abs(v).ToString(Math.Abs(v) >= 10 ? "0" : "0.#", Us) + " pts";
    private static string M(decimal v) => PortfolioAnalytics.ShortMoney(v);
    private static string D(DateOnly d) => d.ToString("MMM d", Us);
    private static string List(IEnumerable<string> items)
    {
        var l = items.ToList();
        return l.Count switch { 0 => "", 1 => l[0], 2 => $"{l[0]} and {l[1]}", _ => string.Join(", ", l.Take(l.Count - 1)) + " and " + l[^1] };
    }

    // ---- Classification ----

    public static bool IsTBillFund(string symbol) => SectorMap.Known(symbol)?.Theme == "T-bills";
    public static bool IsCashLike(ConcernHolding h) => h.Kind == HoldingKinds.Cash || IsTBillFund(h.Symbol);
    public static bool IsBond(ConcernHolding h) => !IsCashLike(h) && (h.Kind == HoldingKinds.Fixed || h.Sector == SectorMap.Bonds);
    public static bool IsEquity(ConcernHolding h) => !IsCashLike(h) && !IsBond(h) && h.Sector != SectorMap.Commodities;

    /// <summary>A cash holding's yield (<see cref="CashRates.Classify"/>): stated, a money-market fund, an assumed bank
    /// sweep, or unknown.</summary>
    public static CashRateInfo CashRate(ConcernHolding h) => CashRates.Classify(h.Symbol, h.Name, h.Rate);

    /// <summary>A cash holding that already earns a market rate: a money-market fund, or a stated rate within a point of
    /// <paramref name="cashYield"/>. Not a drag either: a holding whose rate is unknown (see <see cref="IsCashDrag"/>).</summary>
    public static bool EarnsMarketRate(ConcernHolding h, decimal cashYield)
    {
        if (h.Kind != HoldingKinds.Cash) return true;
        var info = CashRate(h);
        return info.Source == CashRateSource.MarketFund || (info.Source == CashRateSource.Stated && info.Rate >= cashYield - 1m);
    }

    /// <summary>Cash the cash-drag rule counts: a stated rate more than a point under <paramref name="cashYield"/>, or a
    /// bank sweep with no rate (assumed <see cref="CashRates.AssumedSweepRate"/>). A rate-unknown holding is never counted.</summary>
    public static bool IsCashDrag(ConcernHolding h, decimal cashYield)
    {
        if (h.Kind != HoldingKinds.Cash) return false;
        var info = CashRate(h);
        return info.Source == CashRateSource.AssumedSweep || (info.Source == CashRateSource.Stated && info.Rate < cashYield - 1m);
    }

    /// <summary>Approximate duration in years: CDs / bonds by time to maturity, bond funds from the table, by theme, or
    /// by name ("short", "long"); intermediate (6) otherwise.</summary>
    public static decimal Duration(ConcernHolding h, DateOnly today)
    {
        if (h.Kind == HoldingKinds.Fixed)
            return h.Maturity is { } m ? Math.Max(0m, (m.DayNumber - today.DayNumber) / 365.25m) : 2m;
        if (Durations.TryGetValue(StockMath.NormalizeSymbol(h.Symbol), out var d)) return d;
        var theme = SectorMap.Known(h.Symbol)?.Theme ?? "";
        if (theme.Contains("Long")) return 15m;
        if (theme.Contains("Short") || theme == "T-bills") return 2m;
        if (theme == "High yield") return 3.2m;
        var n = (h.Name ?? "").ToLowerInvariant();
        if (n.Contains("long") || n.Contains("20+") || n.Contains("25+")) return 15m;
        if (n.Contains("short") || n.Contains("ultra") || n.Contains("0-") || n.Contains("1-3")) return 2m;
        return 6m;
    }

    /// <summary>
    /// The allocation the concerns compare, the same numbers the retirement plan shows: with a plan, its three-way
    /// target and the household's current mix (<see cref="ConcernInput.Plan"/>); without one, the default target
    /// (60% stocks, 5% cash) against what's in Stocks. Cash / short-term is counted as the cash bucket counts it
    /// (<see cref="AllocationTargets.Counts"/>) plus idle cash anywhere. The Stocks-only mix is always returned too.
    /// </summary>
    public static ConcernMix Mix(ConcernInput input)
    {
        var held = input.Accounts.SelectMany(a => a.Holdings.Where(h => h.Value is > 0).Select(h => (A: a, H: h))).ToList();
        var total = held.Sum(x => x.H.Value!.Value);
        bool Short(ConcernAccount a, ConcernHolding h) => IsCashLike(h) || AllocationTargets.Counts(h.Kind, h.Symbol, h.Name, h.Maturity, a.TaxType, input.Today);
        double P(Func<(ConcernAccount A, ConcernHolding H), bool> f) => total > 0 ? Math.Round((double)(held.Where(f).Sum(x => x.H.Value!.Value) / total * 100m), 1) : 0;
        var stocksOnly = new AllocationMix(P(x => !Short(x.A, x.H) && IsEquity(x.H)), P(x => !Short(x.A, x.H) && IsBond(x.H)), P(x => Short(x.A, x.H)));
        if (input.Plan is { } p) return new ConcernMix(p.Target, p.Current, stocksOnly, true, p.CashBasis, p.BucketYears, p.TargetLine);
        var target = input.TargetStockPct is { } t ? AllocationTargets.TargetFor(t, 0, false) : AllocationTargets.DefaultTarget;
        return new ConcernMix(target, stocksOnly, stocksOnly, input.TargetFromPlan && input.TargetStockPct is not null, "reserve", 0);
    }

    private sealed record Pos(ConcernAccount Account, ConcernHolding H, decimal Value, decimal WAccount, decimal WTotal);

    // ---- The rules ----

    /// <summary>Every finding the data supports, sorted by severity then score.</summary>
    public static IReadOnlyList<Concern> Evaluate(ConcernInput input)
    {
        var accounts = input.Accounts.Where(a => a.Holdings.Count > 0).ToList();
        var total = accounts.Sum(a => a.Holdings.Sum(h => h.Value is > 0 ? h.Value.Value : 0m));
        var list = new List<Concern>();
        if (total <= 0)
        {
            list.AddRange(DataIssues(input, accounts));
            return Sort(list);
        }
        var positions = new List<Pos>();
        foreach (var a in accounts)
        {
            var av = a.Holdings.Sum(h => h.Value is > 0 ? h.Value.Value : 0m);
            foreach (var h in a.Holdings.Where(h => h.Value is > 0))
                positions.Add(new Pos(a, h, h.Value!.Value, av > 0 ? h.Value!.Value / av * 100m : 0m, h.Value!.Value / total * 100m));
        }
        var ctx = new Ctx(input, accounts, positions, total);
        list.AddRange(Concentration(ctx));
        list.AddRange(SectorTilt(ctx, out var tiltSymbols));
        list.AddRange(FundOverlap(ctx));
        list.AddRange(Clusters(ctx, tiltSymbols));
        list.AddRange(CashDrag(ctx));
        list.AddRange(CashLadder(ctx));
        list.AddRange(Bonds(ctx));
        list.AddRange(AllocationVsTarget(ctx));
        list.AddRange(RiskConcerns(ctx));
        list.AddRange(Underperformance(ctx));
        list.AddRange(Drawdowns(ctx));
        list.AddRange(TaxLosses(ctx));
        list.AddRange(EmbeddedGains(ctx));
        list.AddRange(Income(ctx));
        list.AddRange(Events(ctx));
        list.AddRange(RatedSell(ctx));
        list.AddRange(DataIssues(input, accounts));
        return Sort(list);
    }

    private static IReadOnlyList<Concern> Sort(List<Concern> list) =>
        list.GroupBy(c => c.Id).Select(g => g.First())
            .OrderBy(c => SeverityRank(c.Severity)).ThenByDescending(c => c.Score).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();

    private sealed class Ctx(ConcernInput input, List<ConcernAccount> accounts, List<Pos> positions, decimal total)
    {
        public ConcernInput Input { get; } = input;
        public DateOnly Today => Input.Today;
        public List<ConcernAccount> Accounts { get; } = accounts;
        public List<Pos> Positions { get; } = positions;
        public decimal Total { get; } = total;

        /// <summary>Weight of a symbol across everything (the same symbol in several accounts added up).</summary>
        public decimal WTotal(string symbol) => Positions.Where(p => Same(p.H.Symbol, symbol)).Sum(p => p.WTotal);

        public decimal Pct(Func<ConcernHolding, bool> f) => Positions.Where(p => f(p.H)).Sum(p => p.WTotal);
        /// <summary>Stocks as a share of what's in Stocks (sector and risk rules work on these holdings).</summary>
        public decimal StockPct => Pct(IsEquity);
        /// <summary>The allocation compared with the target: the plan's household mix when there's a plan.</summary>
        public ConcernMix Mix { get; } = PortfolioConcerns.Mix(input);
        public double Target => Mix.Target.Stocks;
        public decimal PrimaryStockPct => (decimal)Mix.Current.Stocks;
        public string BucketYears => Mix.BucketYears.ToString("0.#", Us);
        public bool BucketActive => Input.Plan is { CashBasis: "bucket", BucketActive: true, BucketYears: > 0 };

        /// <summary>Where trim proceeds should go: bonds when stocks are over target, a broad index otherwise.</summary>
        public string ProceedsTo => (double)PrimaryStockPct > Target + 5
            ? "short Treasuries (SGOV / VGSH) — you're over your stock target anyway"
            : "a broad index fund (VTI or VOO), so you keep the market exposure without the single-name risk";

        public IEnumerable<ConcernAccount> TaxAdvantaged => Accounts.Where(a => a.TaxType is "pretax" or "roth" or "hsa");
    }

    private static bool Same(string a, string b) => StockMath.NormalizeSymbol(a) == StockMath.NormalizeSymbol(b);
    private static string Sym(ConcernHolding h) => StockMath.NormalizeSymbol(h.Symbol);
    private static string Sev(bool high, bool medium) => high ? "high" : medium ? "medium" : "low";
    private static ConcernOption O(string id, string label, string description = "") => new(id, label, description);

    private static string TaxLabel(string? taxType) => taxType switch
    {
        "pretax" => "pre-tax", "roth" => "Roth", "hsa" => "HSA", "taxable" => "taxable", "cash" => "cash", _ => "tax type not set",
    };

    // Single-stock concentration: an individual stock over 10% of its account or 5% of everything.
    private static IEnumerable<Concern> Concentration(Ctx c)
    {
        var singles = c.Positions.Where(p => p.H.Class == ConcentrationClass.Single && IsEquity(p.H)).GroupBy(p => Sym(p.H));
        foreach (var g in singles)
        {
            var sym = g.Key;
            var wTotal = g.Sum(p => p.WTotal);
            var heavy = g.Where(p => p.WAccount > 10m && p.Account.Holdings.Count(h => h.Value is > 0) >= 2).OrderByDescending(p => p.WAccount).ToList();
            if (heavy.Count == 0 && wTotal <= 5m) continue;
            var top = heavy.FirstOrDefault();
            var wAcct = top?.WAccount ?? 0m;
            var high = wAcct > 20m || wTotal > 15m;
            var medium = wAcct > 15m || wTotal > 7.5m;
            var target = top is not null ? 7m : 4m;
            var current = top is not null ? wAcct : wTotal;
            var trimShare = Math.Clamp(1m - target / current, 0.05m, 0.95m);
            var where = top is not null ? $"of {top.Account.Name}" : "of everything";
            var detail = top is not null
                ? $"{sym} is {P(wAcct)} of {top.Account.Name}" + (heavy.Count > 1 ? $" (and {List(heavy.Skip(1).Select(p => $"{P(p.WAccount)} of {p.Account.Name}"))})" : "") + $", {P(wTotal)} of everything you hold here."
                : $"{sym} is {P(wTotal)} of everything you hold here.";
            detail += $" One company's bad quarter, lawsuit or guidance cut would move the whole account: a 30% drop in {sym} costs about {P(current * 0.3m)} of the account.";
            var gain = g.Sum(p => p.H.Value is { } v && p.H.Cost is { } cb ? v - cb : 0m);
            var taxableGain = g.Where(p => p.Account.TaxType is "taxable" or null).Sum(p => p.H.Value is { } v && p.H.Cost is { } cb ? v - cb : 0m);
            var shelteredCopy = g.FirstOrDefault(p => p.Account.TaxType is "pretax" or "roth" or "hsa");
            var tax = shelteredCopy is not null
                ? $" Do the trimming in {shelteredCopy.Account.Name} first ({TaxLabel(shelteredCopy.Account.TaxType)}: no tax on the sale)."
                : taxableGain > 0
                    ? $" In a taxable account that's an embedded gain of {M(taxableGain)}: sell the highest-cost lots first and split it across two tax years (this December and January) so less of it lands in a higher bracket."
                    : gain < 0 ? " It's below cost, so trimming also banks a loss." : "";
            var rec = $"Trim {sym} from {P(current)} to about {P(target)} {where} — sell roughly {P(trimShare * 100m)} of the position — and put the proceeds in {c.ProceedsTo}.{tax} " +
                      $"Keep a 7% core position if you still like the story; that's plenty to matter if it works.";
            var confidence = top?.Account.TaxType is null && taxableGain > 0 ? "medium" : "high";
            yield return new Concern(Id("conc", sym), Sev(high, medium), "concentration", $"{sym} is too big a bet: {P(current)} {where}",
                detail, rec, g.Select(p => new ConcernRef(sym, p.Account.Id)).ToList(), g.Select(p => p.Account.Name).Distinct().ToList(), confidence,
                Math.Round(current, 1),
                [O("a", $"Trim {sym} to {P(target)}", "Sell about " + P(trimShare * 100m) + " of the position"),
                 O("b", $"Trim {sym} to {P(target + 3m)}", "A smaller first step"),
                 O("c", "Hold — I accept the risk", "Revisit if it grows further")], "a", (double)Math.Min(100m, current * 3m));
        }
    }

    // A held single stock the SideCar Rating calls Sell or Strong Sell (≥ 0.5% of everything).
    private static IEnumerable<Concern> RatedSell(Ctx c)
    {
        if (c.Input.Ratings.Count == 0) yield break;
        foreach (var g in c.Positions.Where(p => p.H.Class == ConcentrationClass.Single && IsEquity(p.H)).GroupBy(p => Sym(p.H)))
        {
            if (!c.Input.Ratings.TryGetValue(g.Key, out var r) || StockRating.Rank(r.Rating) is < 0 or > 1) continue;
            var w = g.Sum(p => p.WTotal);
            if (w < 0.5m) continue;
            var strong = r.Rating == StockRating.StrongSell;
            var sev = Sev(strong && w >= 3m, strong || w >= 3m);
            var changed = r.Previous is { } prev && prev != r.Rating && StockRating.Rank(prev) >= 0
                ? $" It was {prev}{(r.ChangedOn is { } on ? " until " + D(on) : "")}." : "";
            var top = g.OrderByDescending(p => p.WAccount).First();
            var detail = $"SideCar rates {g.Key} {r.Rating}{(r.Score is { } sc ? $" (score {sc.ToString("0", Us)} of 100)" : "")}.{changed} {r.Why} It's {P(w)} of everything you hold here.";
            var rec = strong
                ? $"Cut {g.Key} in half now and set an exit level for the rest; if you still believe the story, write down why in its position file so the monitor can hold it to that."
                : $"Review {g.Key}: either trim it by a third or write down what would make you sell, and turn on Monitor so a further slide wakes it up.";
            if (top.Account.TaxType is "taxable" or null && top.H.Value is { } v && top.H.Cost is { } cb && v < cb)
                rec += " It's below cost in a taxable account, so selling also banks a loss.";
            yield return new Concern(Id("rating", g.Key), sev, "rating", $"{g.Key} is rated {r.Rating}", detail, rec,
                g.Select(p => new ConcernRef(g.Key, p.Account.Id)).ToList(), g.Select(p => p.Account.Name).Distinct().ToList(), "medium",
                (4 - StockRating.Rank(r.Rating)) * 10m,
                strong
                    ? [O("a", $"Cut {g.Key} in half", "Sell about half the position"), O("b", "Exit the position", "Sell all of it"), O("c", "Hold and monitor", "Keep it; Monitor on")]
                    : [O("a", "Hold and monitor", "Keep it; Monitor on"), O("b", $"Trim {g.Key} by a third", "Sell about a third of the position"), O("c", "Exit the position", "Sell all of it")],
                "a", (double)Math.Min(100m, w * 5m + (strong ? 30m : 10m)));
        }
    }

    /// <summary>The equity sleeve's sector weights with broad index funds looked through (approximate index weights).</summary>
    public static Dictionary<string, decimal> EquitySectors(IEnumerable<(ConcernHolding H, decimal Value)> holdings)
    {
        var sums = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var list = holdings.Where(x => IsEquity(x.H) && x.Value > 0).ToList();
        var eq = list.Sum(x => x.Value);
        if (eq <= 0) return sums;
        void Add(string s, decimal v) => sums[s] = sums.GetValueOrDefault(s) + v;
        foreach (var (h, v) in list)
        {
            if (h.Sector == SectorMap.BroadUs)
            {
                var fam = Families.TryGetValue(Sym(h), out var f) ? f.Family : SectorMap.Known(h.Symbol)?.Theme == "Large growth" ? "growth" : "sp";
                var weights = fam switch { "ndx" => NasdaqSectors, "growth" => GrowthSectors, _ => SpSectors };
                var sum = weights.Values.Sum();
                foreach (var (s, w) in weights) Add(s, v * w / sum);
            }
            else Add(h.Sector, v);
        }
        return sums.ToDictionary(kv => kv.Key, kv => kv.Value / eq * 100m, StringComparer.OrdinalIgnoreCase);
    }

    // Sector overweight vs the S&P 500 (look-through of broad funds), e.g. an energy / MLP cluster.
    private static IEnumerable<Concern> SectorTilt(Ctx c, out HashSet<string> tiltSymbols)
    {
        tiltSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<Concern>();
        var eqPct = c.StockPct;
        if (eqPct < 10m) return result;
        var sectors = EquitySectors(c.Positions.Select(p => (p.H, p.Value)));
        foreach (var (sector, w) in sectors.OrderByDescending(kv => kv.Value))
        {
            if (!SpSectors.TryGetValue(sector, out var bench)) continue; // International, Other: no S&P comparison
            var excess = w - bench;
            if (excess < 10m || w < bench * 1.75m) continue;
            var members = c.Positions.Where(p => IsEquity(p.H) && p.H.Sector.Equals(sector, StringComparison.OrdinalIgnoreCase))
                .GroupBy(p => Sym(p.H)).Select(g => (Symbol: g.Key, W: g.Sum(p => p.WTotal), Theme: SectorMap.Known(g.Key)?.Theme, Refs: g.Select(p => new ConcernRef(g.Key, p.Account.Id)).ToList()))
                .OrderByDescending(x => x.W).ToList();
            if (members.Count == 0) continue;
            foreach (var m in members) tiltSymbols.Add(m.Symbol);
            var theme = members.Where(m => m.Theme is not null).GroupBy(m => m.Theme!).Select(g => (g.Key, W: g.Sum(x => x.W))).OrderByDescending(x => x.W).FirstOrDefault();
            var label = theme.Key is not null && theme.W >= members.Sum(m => m.W) / 2 ? $"{sector} ({theme.Key})" : sector;
            var target = Math.Round(bench + 5m);
            var cut = Math.Clamp(1m - target / w, 0.05m, 0.95m);
            var high = excess >= 25m;
            var detail = $"{label} is {P(w)} of your stocks vs about {P(bench)} of the S&P 500 ({Pts(excess)}). Biggest pieces: " +
                         List(members.Take(4).Select(m => $"{m.Symbol} {P(m.W)} of everything")) + ". " +
                         (sector == "Energy" ? "Energy and midstream names fall together when oil, rates or a pipeline ruling turns; their distributions are not a cushion when prices gap." :
                          sector == "Technology" ? "Tech already dominates the index; doubling it means one valuation reset hits most of your stocks at once." :
                          "When the sector falls out of favour, most of these drop together.");
            var rec = $"Bring {label} down to about {P(target)} of your stocks — trim roughly {P(cut * 100m)} of it, starting with the largest and the weakest names" +
                      $" — and move the money to a broad index (VTI / VOO){(sector == "Energy" ? "; if you own these for income, SCHD or a short Treasury ladder replaces most of the yield with far less sector risk" : "")}." +
                      " If the tilt is deliberate, write down the cap and stick to it.";
            result.Add(new Concern(Id("sector", sector), Sev(high, true), "sector", $"Overweight {label}: {P(w)} of stocks vs {P(bench)} in the S&P",
                detail, rec, members.SelectMany(m => m.Refs).ToList(), [], "medium", Math.Round(excess, 1),
                [O("a", $"Trim {sector} to ~{P(target)} of stocks", "Into VTI / VOO"),
                 O("b", $"Trim {sector} to ~{P(Math.Round(bench + 10m))} of stocks", "Keep a deliberate tilt"),
                 O("c", "Keep the tilt", "I own it on purpose")], "a", (double)Math.Min(100m, excess * 2.5m)));
        }
        return result;
    }

    /// <summary>Look-through exposure (percent of everything) to the biggest index names: direct holdings plus each
    /// fund's approximate weight in them.</summary>
    public static Dictionary<string, decimal> LookThrough(IEnumerable<(ConcernHolding H, decimal WTotal)> holdings)
    {
        var r = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var (h, w) in holdings)
        {
            var s = Sym(h);
            if (Families.TryGetValue(s, out var f))
                foreach (var (name, pct) in TopHoldings[f.Family]) r[name] = r.GetValueOrDefault(name) + w * pct / 100m;
            else if (h.Kind == HoldingKinds.Stock) r[s] = r.GetValueOrDefault(s) + w;
        }
        return r;
    }

    // Fund overlap: QQQ + SCHG + VOO holding the same mega-caps.
    private static IEnumerable<Concern> FundOverlap(Ctx c)
    {
        var funds = c.Positions.Where(p => Families.ContainsKey(Sym(p.H))).GroupBy(p => Sym(p.H))
            .Select(g => (Symbol: g.Key, Family: Families[g.Key].Family, W: g.Sum(p => p.WTotal), Refs: g.Select(p => new ConcernRef(g.Key, p.Account.Id)).ToList(), Accounts: g.Select(p => p.Account).ToList()))
            .OrderByDescending(x => x.W).ToList();
        var families = funds.Select(f => f.Family).Distinct().ToList();
        var combined = funds.Sum(f => f.W);
        // Two tickers of the same index in one account is pure duplication.
        var dupes = c.Accounts.Select(a => (a, Syms: funds.Where(f => f.Accounts.Contains(a)).GroupBy(f => f.Family).Where(g => g.Count() > 1).SelectMany(g => g.Select(x => x.Symbol)).ToList()))
            .Where(x => x.Syms.Count > 1).ToList();
        if ((families.Count < 2 && dupes.Count == 0) || combined < 10m) yield break;
        var look = LookThrough(c.Positions.Select(p => (p.H, p.WTotal)));
        var mega = look.Where(kv => MegaCaps.Contains(kv.Key)).OrderByDescending(kv => kv.Value).ToList();
        var megaPct = mega.Sum(kv => kv.Value);
        var growthOnCore = families.Any(f => f is "ndx" or "growth" or "tech") && families.Any(f => f is "sp" or "total");
        var names = funds.Select(f => f.Symbol).ToList();
        var detail = $"{string.Join(" + ", names)} = {P(combined)} of everything, and they hold the same companies: through them (plus any direct shares) about {P(megaPct)} of the portfolio sits in eight mega-caps — " +
                     List(mega.Take(4).Select(kv => $"{kv.Key} {P(kv.Value)}")) + "." +
                     (dupes.Count > 0 ? $" {List(dupes.Select(d => $"{List(d.Syms)} in {d.a.Name}"))} track the same index twice." : "") +
                     " Index top holdings are approximate.";
        var core = names.FirstOrDefault(n => Families[n].Family is "sp" or "total") ?? "VTI";
        var tilt = names.FirstOrDefault(n => Families[n].Family is "ndx" or "growth" or "tech");
        var taxable = funds.SelectMany(f => f.Accounts).Any(a => a.TaxType is "taxable" or null);
        var rec = (tilt is not null
                      ? $"You're paying for overlap: this is one bet on mega-cap tech held {names.Count} times. I'd make {core} the core and either drop {tilt} or keep it as a deliberate growth tilt capped at about 10% of everything."
                      : $"Pick one core fund ({core}) and fold the others into it.") +
                  (taxable ? " In taxable accounts do it with new money and dividends rather than selling gains; inside IRAs just consolidate." : " These are tax-sheltered, so consolidating costs nothing.");
        yield return new Concern(Id("overlap", string.Join("_", names.Order())), Sev(false, growthOnCore && combined >= 20m || megaPct >= 20m), "overlap",
            $"Fund overlap: {string.Join(" + ", names.Take(4))} are largely the same stocks", detail, rec,
            funds.SelectMany(f => f.Refs).ToList(), funds.SelectMany(f => f.Accounts.Select(a => a.Name)).Distinct().ToList(), "medium", Math.Round(megaPct, 1),
            [O("a", $"Consolidate into {core}", tilt is not null ? $"Drop {tilt}" : "One core fund"),
             O("b", tilt is not null ? $"Keep {tilt} capped at ~10%" : "Consolidate over time with new money", "A deliberate tilt"),
             O("c", "Keep as is", "The overlap is intentional")], "a", (double)Math.Min(100m, megaPct * 3m));
    }

    // Correlated clusters (not already explained by a sector tilt or index-fund overlap).
    private static IEnumerable<Concern> Clusters(Ctx c, HashSet<string> tiltSymbols)
    {
        foreach (var cl in c.Input.Clusters.Where(x => x.Weight >= 15m))
        {
            if (cl.Symbols.Count(s => tiltSymbols.Contains(s)) * 2 >= cl.Symbols.Count) continue;
            // Bond funds moving together is what bonds do: only equity clusters are a concentration worry.
            var members = c.Positions.Where(p => cl.Symbols.Any(s => Same(s, p.H.Symbol))).ToList();
            if (members.Count == 0 || members.Count(p => IsEquity(p.H)) * 2 < members.Count) continue;
            if (cl.Symbols.All(s => Families.ContainsKey(StockMath.NormalizeSymbol(s)) || SectorMap.Known(s)?.Sector is SectorMap.BroadUs)) continue;
            var refs = c.Positions.Where(p => cl.Symbols.Any(s => Same(s, p.H.Symbol))).Select(p => new ConcernRef(Sym(p.H), p.Account.Id)).ToList();
            yield return new Concern(Id("cluster", string.Join("_", cl.Symbols.Order())), cl.Weight >= 25m ? "medium" : "low", "correlation",
                $"{List(cl.Symbols.Take(4))} move as one: {P(cl.Weight)} of everything",
                $"{cl.Label}: over six months every pair moved together (average correlation {cl.Correlation.ToString("0.00", Us)}). Diversification on paper, one position in a selloff.",
                $"Treat these as one position and size them together: I'd cap the group at about 15% of everything (trim the largest member first) and add something that zigs when they zag — short Treasuries or an international fund (VXUS).",
                refs, [], "medium", Math.Round(cl.Weight, 1),
                [O("a", "Cap the group at ~15%", "Trim the largest member"), O("b", "Cap at ~20%", "A smaller step"), O("c", "Keep as is", "")], "a", (double)cl.Weight);
        }
    }

    // Cash drag: sweep cash earning far below money-market / T-bill rates; excess cash beyond a reserve.
    private static IEnumerable<Concern> CashDrag(Ctx c)
    {
        var y = c.Input.CashYield;
        var rateNote = c.Input.CashYieldMeasured ? $"~{y.ToString("0.0", Us)}% (T-bill funds now)" : $"~{y.ToString("0.0", Us)}% (assumed; check today's rate)";
        // Only cash whose low yield is known (a stated rate) or near-certain (a bank sweep, assumed ~0.5%); a holding
        // whose rate is unknown (a savings account, say) is never counted: the data card asks for its rate instead.
        var sweeps = c.Positions.Where(p => IsCashDrag(p.H, y)).ToList();
        var sweepPct = sweeps.Sum(p => p.WTotal);
        var sweep = sweeps.Sum(p => p.Value);
        if (sweeps.Count > 0 && sweepPct >= 2m && sweep >= 5_000m)
        {
            // The gap per holding: what it would earn at the money-market rate less what it earns at its own rate.
            var gain = sweeps.Sum(p => p.Value * Math.Max(0m, y - (CashRate(p.H).Rate ?? CashRates.AssumedSweepRate)) / 100m);
            var assumed = sweeps.Any(p => CashRate(p.H).Source == CashRateSource.AssumedSweep);
            var allStated = !assumed;
            var lowest = sweeps.Max(p => CashRate(p.H).Rate ?? CashRates.AssumedSweepRate) < 1m;
            // Dollars only here (never next to a share of the account).
            yield return new Concern("cash-drag", gain >= 1_000m ? "medium" : "low", "cash",
                lowest ? $"{M(sweep)} of cash is earning next to nothing" : $"{M(sweep)} of cash is earning well under money-market rates",
                $"{List(sweeps.Select(p => $"{M(p.Value)} in {p.H.Name ?? p.H.Symbol} ({p.Account.Name}): {CashRate(p.H).Label}"))}, while money-market funds and T-bills pay {rateNote}. That's roughly {M(gain)} a year left on the table." +
                (assumed ? $" \"Assumed\" means it looks like a bank sweep with no rate set, so ~{CashRates.Pct(CashRates.AssumedSweepRate)} is assumed: set the real rate on the holding if it pays more." : ""),
                (c.BucketActive
                    ? $"Keep the cash — it's part of your plan's {c.BucketYears}-year cash bucket — but hold it in a Treasury money-market fund or SGOV / BIL (same liquidity, ~{y.ToString("0.0", Us)}%) instead of where it sits now; the part you won't touch for a year or more goes in T-bill / CD rungs inside the bucket. This is the easiest win on the page."
                    : $"Move all but a month or two of spending into a Treasury money-market fund or SGOV / BIL (same liquidity, ~{y.ToString("0.0", Us)}%); anything you won't need for a year or more goes in a T-bill or CD ladder. This is the easiest win on the page."),
                sweeps.Select(p => new ConcernRef(Sym(p.H), p.Account.Id)).ToList(), sweeps.Select(p => p.Account.Name).Distinct().ToList(),
                c.Input.CashYieldMeasured && allStated ? "high" : "medium", Math.Round(gain),
                [O("a", "Move this cash to SGOV / a Treasury MMF", $"~{M(gain)} a year more"), O("b", "Move half now", "Keep more at hand"), O("c", "Leave it", "I need it where it is")], "a",
                (double)Math.Min(100m, gain / 50m));
        }
        // Cash against the target: the plan's bucket (years of the essential-spending gap) or the 5% reserve.
        var mix = c.Mix;
        var cashNow = (decimal)mix.Current.Cash;
        var cashTarget = (decimal)mix.Target.Cash;
        var basis = mix.FromPlan ? "of your investments (household, as your retirement plan counts them)" : "of what's in Stocks";
        var stocksLine = mix.FromPlan ? $" In Stocks alone cash and short-term are {P((decimal)mix.StocksOnly.Cash)}." : "";
        var cashRefs = c.Positions.Where(p => IsCashLike(p.H) || AllocationTargets.Counts(p.H.Kind, p.H.Symbol, p.H.Name, p.H.Maturity, p.Account.TaxType, c.Today))
            .Select(p => new ConcernRef(Sym(p.H), p.Account.Id)).DistinctBy(r => r.Symbol).ToList();
        if (c.Input.Plan is { BucketShort: true } plan)
        {
            // Agree with the plan: the bucket is under 75% of its target.
            var need = cashTarget - cashNow;
            yield return new Concern("cash-bucket", need >= 10m ? "high" : "medium", "cash",
                $"Build the cash bucket: {plan.BucketCoveredYears.ToString("0.#", Us)} of {c.BucketYears} years covered",
                $"Your plan keeps {c.BucketYears} years of the essential-spending gap (spending Social Security and pensions don't cover) in cash and a T-bill / CD ladder, " +
                $"so a bad year for stocks never forces a sale. Cash and short-term holdings are {P(cashNow)} {basis} vs the {P(cashTarget)} target: about {plan.BucketCoveredYears.ToString("0.#", Us)} years.{stocksLine} {mix.TargetLine}.",
                $"Move about {P(need)} of your investments into the bucket — a Treasury money-market fund or SGOV for the first year, T-bill / CD rungs maturing in each of the next {c.BucketYears} years for the rest — " +
                $"from bonds first, then by trimming stocks above the {P((decimal)mix.Target.Stocks)} target. Keep it in a taxable or cash account so you can spend it without tax. Refill it after up years; spend from it after down years.",
                cashRefs, [], "high", Math.Round(need, 1),
                [O("a", $"Build the bucket (~{P(need)} of investments)", "Bonds first, then trims"), O("b", "Build half now", "The rest over the next year"), O("c", "Not now", "I have other money for it")], "a",
                (double)Math.Min(100m, need * 4m));
            yield break;
        }
        if (!AllocationTargets.TooMuchCash(c.Input.Plan, mix.Current, mix.Target)) yield break;
        var excess = (decimal)(mix.Current.Cash - mix.Target.Cash);
        var under = (double)c.PrimaryStockPct < c.Target - 5;
        var bucket = c.BucketActive;
        var keep = bucket ? $"your {c.BucketYears}-year cash bucket ({P(cashTarget)}) plus a small reserve" : $"~{P(cashTarget)} as a reserve";
        yield return new Concern("cash-excess", cashNow >= 30m ? "high" : "medium", "cash",
            $"Too much cash: {P(cashNow)} vs a {P(cashTarget)} target",
            $"Cash, sweeps, T-bill funds and short CDs are {P(cashNow)} {basis} vs {(bucket ? $"the {P(cashTarget)} your plan's {c.BucketYears}-year bucket needs" : $"the ~{P(cashTarget)} reserve")}.{stocksLine} " +
            $"{mix.TargetLine}. Over 10 years, cash has trailed a balanced portfolio by several points a year." +
            (mix.FromPlan ? c.Input.Plan is { CashBasis: "reserve", BucketStartYear: { } sy } ? $" Your plan's cash bucket starts in {sy}; until then a 5% reserve is enough." : ""
                          : " Set up your retirement plan and the target becomes your own (its cash bucket may justify more)."),
            $"Keep {keep} and put the other {P(excess)} to work: " +
            (under ? "into stocks per your target (VTI, plus VXUS for ~25% international), in 3-4 monthly steps if a lump sum makes you nervous." : "into an intermediate bond fund (VGIT / BND) to lock today's yields.") +
            (bucket ? " Take it from what sits beyond the bucket; the bucket itself stays in T-bills / CDs." : ""),
            cashRefs, [], mix.FromPlan ? "high" : "medium", Math.Round(cashNow, 1),
            [O("a", $"Invest the excess {P(excess)}", under ? "Into stocks over 3-4 months" : "Into bonds"), O("b", "Ladder it in T-bills / CDs", "Stay safe, earn more"), O("c", "Keep the cash", "I have a near-term use")], "a",
            (double)Math.Min(100m, excess * 3m));
    }

    // CD ladder: maturities in the next 30 / 90 days, gaps and lumps, reinvestment-rate risk.
    private static IEnumerable<Concern> CashLadder(Ctx c)
    {
        var cds = c.Positions.Where(p => p.H.Kind == HoldingKinds.Fixed && p.H.Maturity is not null).ToList();
        if (cds.Count == 0) yield break;
        var today = c.Today;
        var future = cds.Where(p => p.H.Maturity!.Value >= today).ToList();
        var years = future.GroupBy(p => p.H.Maturity!.Value.Year).ToDictionary(g => g.Key, g => g.Sum(p => p.H.Shares > 0 ? p.H.Shares : p.Value));
        // With the plan's bucket on, maturing CDs stay in the bucket: roll into its thinnest year, never out of it.
        var horizon = c.BucketActive ? Math.Clamp((int)Math.Ceiling(c.Mix.BucketYears), 1, 4) : 4;
        var thinnest = Enumerable.Range(today.Year + 1, horizon).OrderBy(yr => years.GetValueOrDefault(yr)).ThenBy(yr => yr).First();
        var y = c.Input.CashYield;
        foreach (var (key, from, to, sev) in new[] { ("30", 0, 30, "medium"), ("90", 31, 90, "low") })
        {
            var due = future.Where(p => p.H.Maturity!.Value.DayNumber - today.DayNumber is var d && d >= from && d <= to).OrderBy(p => p.H.Maturity).ToList();
            if (due.Count == 0) continue;
            var face = due.Sum(p => p.H.Shares > 0 ? p.H.Shares : p.Value);
            var rated = due.Where(p => p.H.Rate is not null).ToList();
            var avgRate = rated.Count > 0 ? rated.Sum(p => p.H.Rate!.Value * p.H.Shares) / Math.Max(1m, rated.Sum(p => p.H.Shares)) : (decimal?)null;
            var drop = avgRate is { } ar && ar > y + 0.5m ? face * (ar - y) / 100m : 0m;
            var first = due[0].H.Maturity!.Value;
            yield return new Concern(Id("cd-maturing", key), sev, "ladder",
                $"{M(face)} of CDs mature {(key == "30" ? "within 30 days" : "in 31–90 days")} — first on {D(first)}",
                $"{List(due.Select(p => $"{p.H.Name ?? p.H.Symbol} {M(p.H.Shares)}{(p.H.Rate is { } r ? $" at {r.ToString("0.##", Us)}%" : "")} on {D(p.H.Maturity!.Value)}"))}." +
                (drop > 0 ? $" Renewing at today's ~{y.ToString("0.0", Us)}% instead of {avgRate!.Value.ToString("0.0#", Us)}% means about {M(drop)} a year less income: plan for it." : ""),
                c.BucketActive
                    ? $"Decide before {D(first)} or it lands in the sweep at near zero. This money is part of your plan's {c.BucketYears}-year cash bucket{(c.Input.Plan is { BucketShort: true } ? ", which is already short" : "")}: roll it into a CD / T-bill rung maturing in {thinnest} (the bucket's thinnest year), or park it in SGOV / T-bills if you'll spend it within a year. Don't move it into stocks or long bonds."
                    : $"Decide before {D(first)} or it lands in the sweep at near zero. My pick: roll it into a new 2-3-year rung maturing in {thinnest} (your thinnest year), which locks today's rate for longer. If you'll spend it within a year, park it in SGOV / T-bills instead.",
                due.Select(p => new ConcernRef(Sym(p.H), p.Account.Id)).ToList(), due.Select(p => p.Account.Name).Distinct().ToList(), "high", Math.Round(face),
                [O("a", $"Roll into a {thinnest} rung", c.BucketActive ? "CD or Treasury inside the bucket" : "2-3-year CD or Treasury"), O("b", "Park in SGOV / T-bills", "Keep it liquid"),
                 O("c", c.BucketActive ? "Spend it" : "Spend / move it", c.BucketActive ? "It's what the bucket is for" : "I have a use for it")], "a",
                key == "30" ? 70 : 40);
        }
        // Ladder shape: gaps between the first and last year, or one year holding most of it.
        var spanYears = years.Keys.Where(k => k > today.Year).Order().ToList();
        if (future.Count >= 3 && spanYears.Count >= 2)
        {
            var gaps = Enumerable.Range(spanYears[0], spanYears[^1] - spanYears[0] + 1).Where(yr => !years.ContainsKey(yr)).ToList();
            var sum = years.Values.Sum();
            var lump = years.Where(kv => sum > 0 && kv.Value / sum > 0.5m).Select(kv => kv.Key).FirstOrDefault();
            if (gaps.Count > 0 || lump != 0)
                yield return new Concern("ladder-shape", "low", "ladder",
                    gaps.Count > 0 ? $"CD ladder has gaps: nothing matures in {List(gaps.Select(g => g.ToString(Us)))}" : $"CD ladder is lumpy: most of it matures in {lump}",
                    $"Maturities by year: {string.Join(", ", years.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key} {M(kv.Value)}"))}. A ladder works when roughly the same amount comes due every year, so you're never forced to reinvest a big lump at one rate.",
                    gaps.Count > 0 ? $"When the next CDs mature, put them into {List(gaps.Select(g => g.ToString(Us)))} rungs until every year has a share." : $"When the {lump} CDs come due, split them across the following 3-4 years instead of rolling them as one block.",
                    future.Select(p => new ConcernRef(Sym(p.H), p.Account.Id)).DistinctBy(r => r.Symbol).Take(12).ToList(), [], "high", gaps.Count * 10 + (lump != 0 ? 5 : 0),
                    [O("a", "Fill the gaps as CDs mature", ""), O("b", "Keep the ladder as is", "")], "a", 20);
        }
    }

    // Bonds: interest-rate sensitivity by fund type, all-short reinvestment risk, junk share.
    private static IEnumerable<Concern> Bonds(Ctx c)
    {
        var bonds = c.Positions.Where(p => IsBond(p.H)).ToList();
        var sleeve = bonds.Sum(p => p.WTotal);
        if (bonds.Count == 0 || sleeve < 10m) yield break;
        var dur = bonds.Sum(p => p.WTotal * Duration(p.H, c.Today)) / sleeve;
        var longOnes = bonds.Where(p => Duration(p.H, c.Today) >= 10m).GroupBy(p => Sym(p.H)).Select(g => (Symbol: g.Key, W: g.Sum(p => p.WTotal), Dur: Duration(g.First().H, c.Today), Refs: g.Select(p => new ConcernRef(g.Key, p.Account.Id)).ToList())).ToList();
        var longShare = longOnes.Sum(l => l.W) / sleeve * 100m;
        if (longShare >= 30m || dur >= 8m)
        {
            yield return new Concern("bonds-duration", longShare >= 50m ? "medium" : "low", "bonds",
                $"Bond side is rate-sensitive: duration ~{dur.ToString("0.#", Us)} years",
                $"Your bonds and CDs average about {dur.ToString("0.#", Us)} years of duration: a 1-point rise in rates is roughly −{P(dur)} on that side." +
                (longOnes.Count > 0 ? $" Long funds are {P(longShare)} of it ({List(longOnes.Select(l => $"{l.Symbol} ~{l.Dur.ToString("0", Us)}y"))}; {longOnes[0].Symbol} alone moves about {P(longOnes[0].Dur)} per point)." : "") +
                " Durations are approximate.",
                $"Cut long Treasuries to no more than ~20% of your bonds and move the rest to intermediate funds (VGIT / SCHR, ~5 years): you keep most of the yield with about a third of the rate risk. Keep the long piece only as a deliberate recession hedge.",
                longOnes.SelectMany(l => l.Refs).ToList(), [], "medium", Math.Round(dur, 1),
                [O("a", "Shift long bonds to intermediate", "VGIT / SCHR"), O("b", "Trim long bonds by half", ""), O("c", "Keep — it's my recession hedge", "")], "a", (double)dur * 5);
        }
        else if (dur < 2.5m && sleeve >= 20m)
        {
            yield return new Concern("bonds-short", "low", "bonds",
                $"All your bond money is short-term (~{dur.ToString("0.#", Us)} years)",
                $"Bonds and CDs are {P(sleeve)} of everything but average only ~{dur.ToString("0.#", Us)} years: when rates fall, this income resets lower within months.",
                c.BucketActive
                    ? $"Keep your {c.BucketYears}-year cash bucket short (that's its job); extend about a third of what's beyond it to 3-7 years (VGIT / SCHR, or CD rungs past the bucket) to lock today's yields."
                    : "Extend about a third of it to 3-7 years (VGIT / SCHR, or CD rungs out to 2029-2031) to lock today's yields; keep the rest short for flexibility.",
                bonds.Select(p => new ConcernRef(Sym(p.H), p.Account.Id)).DistinctBy(r => r.Symbol).Take(10).ToList(), [], "medium", Math.Round(dur, 1),
                [O("a", "Extend a third to 3-7 years", ""), O("b", "Stay short", "I want flexibility")], "a", 15);
        }
        var junk = bonds.Where(p => SectorMap.Known(p.H.Symbol)?.Theme == "High yield" || (p.H.Name ?? "").Contains("high yield", StringComparison.OrdinalIgnoreCase)).ToList();
        var junkShare = junk.Sum(p => p.WTotal) / sleeve * 100m;
        if (junkShare >= 25m)
            yield return new Concern("bonds-credit", "low", "bonds", $"High-yield is {P(junkShare)} of your bonds",
                "Junk bonds fall with stocks in a selloff, exactly when you want the bond side to hold up.",
                "Keep high-yield under ~15% of bonds; swap the rest into Treasuries or an aggregate fund (BND / AGG) so bonds stay the ballast.",
                junk.Select(p => new ConcernRef(Sym(p.H), p.Account.Id)).ToList(), [], "medium", Math.Round(junkShare, 1),
                [O("a", "Cut high-yield to ~15% of bonds", "Into BND / AGG"), O("b", "Keep", "")], "a", 15);
    }

    // Stocks vs the target for your age (retirement glide path) or a stated default.
    private static IEnumerable<Concern> AllocationVsTarget(Ctx c)
    {
        // The plan's household mix against its three-way target (the numbers the Retirement tab shows); the
        // Stocks-only mix is the second line.
        var mix = c.Mix;
        var stocks = (decimal)mix.Current.Stocks;
        var bonds = (decimal)mix.Current.Bonds;
        var cash = (decimal)mix.Current.Cash;
        var target = (decimal)mix.Target.Stocks;
        var gap = stocks - target;
        if (Math.Abs(gap) < 10m) yield break;
        var fromPlan = mix.FromPlan;
        var high = fromPlan && Math.Abs(gap) >= 20m;
        var sev = fromPlan ? Sev(high, true) : Math.Abs(gap) >= 20m ? "medium" : "low";
        var age = c.Input.Age is { } a ? $" at {a}" : "";
        var sheltered = c.TaxAdvantaged.Select(x => x.Name).ToList();
        var where = sheltered.Count > 0 ? $"Do the rebalancing inside {List(sheltered.Take(2))} (no tax on trades there)." : "Rebalance with new money and dividends first; sell in taxable accounts only where the gain is small.";
        var title = gap < 0
            ? $"Too defensive{age}: {P(stocks)} stocks vs ~{P(target)} {(fromPlan ? "on your plan's glide path" : "I'd target")}"
            : $"More stock risk than {(fromPlan ? "your plan calls for" : "a typical target")}: {P(stocks)} vs ~{P(target)}";
        var detail = c.Input.Plan is not null
            ? $"Stocks {P(stocks)}, bonds {P(bonds)}, cash and short-term {P(cash)} of your investments (the whole household, outside accounts included, as your retirement plan counts them). {mix.TargetLine}: stocks from the plan's glide path for this year." +
              $" In Stocks alone: {AllocationTargets.Line(mix.StocksOnly)}."
            : $"Stocks {P(stocks)}, bonds and CDs {P(bonds)}, cash and short-term {P(cash)} of what's in Stocks. {mix.TargetLine}" +
              (fromPlan ? " (the target is your retirement plan's glide path for this year)." : ": no retirement plan target yet, so this uses a plain 60/40 default.");
        if (RiskLens(c, gap) is { } lens) detail += " " + lens;
        var rec = gap < 0
            ? $"Move about {P(-gap)} of the portfolio from {(c.BucketActive ? $"bonds and any cash beyond your {c.BucketYears}-year bucket (leave the bucket alone)" : cash > bonds ? "cash" : "bonds and cash")} into stocks — VTI with ~25% in VXUS — in 3-4 monthly steps. {where}"
            : $"Move about {P(gap)} of the portfolio from stocks into bonds — trim the most overweight positions first, into VGIT / BND. {where}";
        if (!fromPlan) rec += " Set your real target in Retirement so this is about you, not a default.";
        if (c.Input.Risk is { } rk && RiskBudget.RiskHogs(rk).Take(3).ToList() is { Count: > 0 } hogs && gap < 0)
            rec += $" Add risk the efficient way — broad equity — not more of {List(hogs.Select(h => h.Symbol))}, which already carry {P((decimal)hogs.Sum(h => h.RiskShare))} of your risk.";
        yield return new Concern("allocation", sev, "allocation", title, detail, rec, [], [], fromPlan ? "high" : "low", Math.Round(gap, 1),
            gap < 0
                ? [O("a", $"Shift ~{P(-gap)} into stocks over 3-4 months", "VTI + VXUS"), O("b", $"Shift ~{P(Math.Round(-gap / 2))} now", "Halfway"), O("c", "Stay defensive", "I want the lower risk")]
                : [O("a", $"Shift ~{P(gap)} into bonds", "Trim the overweights first"), O("b", $"Shift ~{P(Math.Round(gap / 2))}", "Halfway"), O("c", "Keep the risk", "I have a long horizon")],
            "a", (double)Math.Min(100m, Math.Abs(gap) * 3m));
    }

    /// <summary>The second lens for the allocation finding: beta-adjusted exposure and volatility against the target band.</summary>
    private static string? RiskLens(Ctx c, decimal gap)
    {
        if (c.Input.Risk is not { } r || r.Vol <= 0) return null;
        var lens = "Risk lens: " + RiskBudget.EquityLens(c.StockPct, r.EquityEquivalentPct);
        if (c.Input.RiskTarget is { } t)
        {
            var band = $"{t.Low:0.#}–{t.High:0.#}%";
            lens += r.Vol < t.Low
                ? $" Portfolio volatility is {r.Vol:0.0}% vs a {band} target: {(gap < 0 ? "your risk is even lower than the stock % suggests, so you can take more" : "despite the stock %, the risk is below target")}."
                : r.Vol > t.High
                    ? $" Portfolio volatility is {r.Vol:0.0}% vs a {band} target: {(gap > 0 ? "the risk is even higher than the stock % suggests" : "despite the low stock %, the risk is above target because a few volatile names carry it")}."
                    : $" Portfolio volatility is {r.Vol:0.0}%, inside the {band} target: by risk you're closer to right than the stock % says.";
        }
        return lens;
    }

    // Risk concentration (a position or cluster carrying far more of the risk than of the money) and portfolio
    // volatility outside the target band.
    private static IEnumerable<Concern> RiskConcerns(Ctx c)
    {
        if (c.Input.Risk is not { } r || r.Vol <= 0) yield break;
        // Broad diversified funds carry equity risk by design: a risk-concentration finding is about single names and narrow bets.
        bool Broad(PositionRisk h) => c.Positions.FirstOrDefault(p => Same(p.H.Symbol, h.Symbol))?.H is { Class: not ConcentrationClass.Single } ch
                                      && ch.Sector is SectorMap.BroadUs or SectorMap.International or SectorMap.Bonds;
        foreach (var h in RiskBudget.RiskHogs(r).Where(h => !Broad(h)).Take(3))
        {
            var ratio = h.RiskShare / Math.Max(0.1, h.Weight);
            yield return new Concern(Id("riskconc", h.Symbol), h.RiskShare >= 15 ? "medium" : "low", "risk",
                $"{h.Symbol} is {P((decimal)h.Weight)} of the money but {P((decimal)h.RiskShare)} of the risk",
                $"{h.Symbol}: volatility {h.Vol:0}% a year{(h.Beta is { } b ? $", beta {b:0.00}" : "")}, 1-year max drawdown {h.MaxDrawdown:0}%. It carries {ratio:0.#}× its share of the money in portfolio risk (portfolio volatility {r.Vol:0.0}%).",
                $"Size positions by risk, not dollars. Keep {h.Symbol} at this size only if it earns its risk budget (a thesis you'd defend); otherwise trim it by a third to a half and put the proceeds in {c.ProceedsTo}. Its Scenarios show each action's effect on portfolio risk.",
                [new ConcernRef(h.Symbol, null)], [], "medium", (decimal)Math.Round(h.RiskShare, 1),
                [O("a", $"Trim {h.Symbol} by a third", "Bring its risk share toward its weight"), O("b", $"Cut {h.Symbol} in half", ""), O("c", "Keep it: it earns its risk", "")], "a",
                Math.Min(90, h.RiskShare * 3));
        }
        // Broad-market clusters are just "the equity part" (most of the risk in any balanced portfolio): only narrower bets count.
        foreach (var g in r.Clusters.Where(g => g.Name is not (SectorMap.BroadUs or SectorMap.International or SectorMap.Bonds) &&
                                                g.RiskShare >= 15 && g.RiskShare >= 1.75 * Math.Max(0.1, g.Weight)).Take(2))
            yield return new Concern(Id("riskcluster", g.Name), "low", "risk",
                $"{g.Name}: {P((decimal)g.Weight)} of the money, {P((decimal)g.RiskShare)} of the risk",
                $"These holdings move together, so their risk adds up: {P((decimal)g.RiskShare)} of portfolio variance from {P((decimal)g.Weight)} of the money.",
                "Treat the group as one position when sizing. Trim the most volatile member first, or balance it with something that moves differently (bonds, another sector).",
                [], [], "medium", (decimal)Math.Round(g.RiskShare, 1), [O("a", "Trim the most volatile member", ""), O("b", "Keep as is", "")], "a", g.RiskShare * 2);
        if (c.Input.RiskTarget is { } t && (r.Vol < t.Low - 1 || r.Vol > t.High + 1))
        {
            var low = r.Vol < t.Low;
            var off = low ? t.Low - r.Vol : r.Vol - t.High;
            yield return new Concern("riskband", off >= 3 ? "medium" : "low", "risk",
                low ? $"Portfolio risk below your target: {r.Vol:0.0}% volatility vs {t.Low:0.#}–{t.High:0.#}%" : $"Portfolio risk above your target: {r.Vol:0.0}% volatility vs {t.Low:0.#}–{t.High:0.#}%",
                $"From a year of daily returns with a shrunk covariance: volatility {r.Vol:0.0}%, beta {r.Beta:0.00}, equity-equivalent {r.EquityEquivalentPct:0}%, 1-year 95% VaR about {r.Var95:0}% of the portfolio. Target: {t.Label}.",
                low
                    ? "You're taking less risk than your plan can carry, which costs expected return. Add broad equity (VTI / VXUS) in steps rather than more single names; the allocation card says how much."
                    : $"Bring it down where it's least efficient: the top risk contributors ({List(r.Positions.Where(p => !p.ZeroVol).Take(3).Select(p => $"{p.Symbol} {p.RiskShare:0}%"))} of the risk) before broad funds.",
                [], [], t.Source == "plan" ? "medium" : "low", (decimal)Math.Round(r.Vol, 1),
                low ? [O("a", "Add broad equity in steps", "VTI / VXUS"), O("b", "Stay below target", "I prefer the lower risk")] : [O("a", "Trim the top risk contributors", ""), O("b", "Keep the risk", "")],
                "a", off * 10);
        }
    }

    // Underperformance of the equity sleeve vs the S&P 500, with what caused it.
    private static IEnumerable<Concern> Underperformance(Ctx c)
    {
        if (c.Input.EquityReturns is not { } eq || c.Input.SpyReturns is not { } spy) yield break;
        (string Key, string Label, decimal? Gap, IReadOnlyList<Contribution> Det)? pick = null;
        if (eq.YearToDate is { } ey && spy.YearToDate is { } sy && c.Today.DayOfYear >= 60 && ey - sy <= -5m) pick = ("ytd", "this year", ey - sy, c.Input.EquityDetractorsYtd);
        else if (eq.OneYear is { } e1 && spy.OneYear is { } s1 && e1 - s1 <= -7m) pick = ("1y", "over the last year", e1 - s1, c.Input.EquityDetractors1y);
        if (pick is not { } p) yield break;
        var det = p.Det.Where(d => d.Points < 0).Take(3).ToList();
        var detail = $"Your stocks are {Pts(p.Gap!.Value)} behind the S&P 500 {p.Label} (today's holdings at past prices)." +
                     (det.Count > 0 ? $" Biggest drags: {List(det.Select(d => $"{d.Symbol} {Pts(d.Points)} ({(d.ReturnPercent is { } r ? (r >= 0 ? "+" : "") + r.ToString("0", Us) + "%" : "n/a")})"))}." : "");
        var rec = det.Count > 0
            ? $"The lag is concentrated in {List(det.Select(d => d.Symbol))}. Re-underwrite those: if you can't say why each beats the index from here, move that money to VOO / VTI and stop paying for active risk that isn't paying you. Keep what's working."
            : "The lag is spread out, which usually means the tilts (sector, size, value) are working against you. Simplify toward a core index fund and keep only the tilts you believe in.";
        yield return new Concern(Id("lag", p.Key), p.Gap <= -15m ? "high" : "medium", "performance", $"Stocks lag the S&P by {Pts(p.Gap!.Value).TrimStart('+')} {p.Label}",
            detail, rec, det.Select(d => new ConcernRef(d.Symbol, null)).ToList(), [], "medium", Math.Round(p.Gap!.Value, 1),
            [O("a", "Replace the laggards with VOO / VTI", ""), O("b", "Review the laggards one by one", ""), O("c", "Stay the course", "The thesis is intact")], "b", (double)Math.Min(100m, -p.Gap!.Value * 3m));
    }

    /// <summary>Simple moving average of the last <paramref name="n"/> closes (null with fewer).</summary>
    public static decimal? Sma(IReadOnlyList<(DateOnly Date, decimal Close)> closes, int n) =>
        n <= 0 || closes.Count < n ? null : closes.Skip(closes.Count - n).Average(x => x.Close);

    // Positions far below cost or their 52-week high with a deteriorating trend: flag for review, not "sell".
    private static IEnumerable<Concern> Drawdowns(Ctx c)
    {
        foreach (var g in c.Positions.Where(p => p.H.Kind == HoldingKinds.Stock && IsEquity(p.H) && p.H.Price is > 0 && p.H.Sector != SectorMap.BroadUs && p.H.Sector != SectorMap.International)
                     .GroupBy(p => Sym(p.H)))
        {
            var h = g.First().H;
            var w = g.Sum(p => p.WTotal);
            var wAcct = g.Max(p => p.WAccount);
            if (w < 1m && wAcct < 3m) continue;
            var closes = h.Closes.OrderBy(x => x.Date).ToList();
            var high = new[] { h.Week52High ?? 0m, closes.Where(x => x.Date >= c.Today.AddDays(-365)).Select(x => x.Close).DefaultIfEmpty(0m).Max() }.Max();
            var price = h.Price!.Value;
            var dd = high > 0 ? (price - high) / high * 100m : 0m;
            var cost = g.Sum(p => p.H.Cost ?? 0m);
            var value = g.Sum(p => p.Value);
            var belowCost = g.All(p => p.H.Cost is > 0) && cost > 0 ? (value - cost) / cost * 100m : (decimal?)null;
            var sma50 = Sma(closes, 50);
            var sma200 = Sma(closes, 200) ?? Sma(closes, Math.Min(closes.Count, 150));
            var falling = sma50 is { } s50 && sma200 is { } s200 && price < s200 && s50 < s200;
            if (!falling || (dd > -25m && belowCost is not <= -30m)) continue;
            var medium = w >= 3m || wAcct >= 8m;
            var taxable = g.Any(p => p.Account.TaxType is "taxable" or null) && belowCost < 0;
            yield return new Concern(Id("drawdown", g.Key), medium ? "medium" : "low", "drawdown",
                $"{g.Key} is {P(-dd)} below its 52-week high and still falling",
                $"{g.Key} trades {P(-dd)} under its 52-week high" + (belowCost is { } bc ? $" and {(bc < 0 ? P(-bc) + " below" : P(bc) + " above")} your cost" : "") +
                $", under its 200-day average with the 50-day below it — a downtrend, not a dip.",
                $"The market is telling you something; re-check the thesis now rather than after the next leg down. If you wouldn't buy {g.Key} today at this size, cut it in half{(taxable ? " (in a taxable account that also banks the loss — see the tax-loss card)" : "")}. Hold the full position only with a specific catalyst and a date to judge it by.",
                g.Select(p => new ConcernRef(g.Key, p.Account.Id)).ToList(), g.Select(p => p.Account.Name).Distinct().ToList(), "medium", Math.Round(-dd, 1),
                [O("a", $"Cut {g.Key} in half", "Re-buy only if the trend turns"), O("b", $"Exit {g.Key}", "Thesis broken"), O("c", "Hold — thesis intact", "Set a review date")], "a",
                (double)Math.Min(100m, -dd + w * 2));
        }
    }

    /// <summary>Every holding as a tax-harvest position (all accounts: tax-advantaged buys matter for wash sales).</summary>
    public static List<HarvestPosition> HarvestPositions(IReadOnlyList<ConcernAccount> accounts) =>
        accounts.SelectMany(a => a.Holdings.Where(h => h.Shares > 0).Select(h => new HarvestPosition
        {
            Symbol = Sym(h), Name = h.Name, AccountId = a.Id, Account = a.Name, TaxType = a.TaxType, Kind = h.Kind, Class = h.Class, Sector = h.Sector,
            Shares = h.Shares, Price = h.Price ?? (h.Value is { } v && h.Shares > 0 ? v / h.Shares : 0), Cost = h.Cost, Acquired = h.Acquired, Lots = h.Lots,
        })).ToList();

    // Tax-loss harvesting in taxable (or untagged) accounts: the year-end view's candidates (TaxHarvest), the ones worth raising.
    private static IEnumerable<Concern> TaxLosses(Ctx c)
    {
        var rates = c.Input.Rates ?? TaxRates.Assumed;
        var all = TaxHarvest.Candidates(HarvestPositions(c.Accounts), c.Today, rates, harvestable: p => p.TaxType is "taxable" or null)
            .Where(TaxHarvest.WorthRaising).ToList();
        foreach (var a in c.Accounts.Where(a => a.TaxType is "taxable" or null))
        {
            var cands = all.Where(x => x.AccountId == a.Id).ToList();
            if (cands.Count == 0) continue;
            var loss = cands.Sum(x => x.Loss);
            var saved = cands.Sum(x => x.TaxSaved);
            var december = c.Today.Month == 12;
            var known = a.TaxType == "taxable";
            var washed = cands.Where(x => x.WashFlags.Count > 0).Select(x => x.Symbol).ToList();
            yield return new Concern(Id("tlh", a.Id), Sev(false, loss >= 3_000m || december), "tax",
                $"Harvest {M(loss)} of losses in {a.Name}" + (known ? "" : " (if taxable)") + (december ? " before Dec 31" : ""),
                $"{List(cands.Take(5).Select(x => $"{x.Symbol} {M(x.Loss)} below cost ({P(-x.Loss / (x.Value + x.Loss) * 100m)}{(x.Term is "short" or "long" ? $", {x.Term}-term" : "")})"))}." +
                $" Worth about {M(saved)} in tax at {(rates.FromPlan ? "your plan's rates" : "assumed rates (set up Retirement for yours)")}." +
                " Realized losses offset gains, then up to $3,000 a year of ordinary income, and carry forward." +
                (washed.Count > 0 ? $" Wash-sale check on {List(washed)}: see the year-end view." : "") +
                (known ? "" : $" {a.Name}'s tax type isn't set in Retirement: this only applies if it's a taxable account."),
                $"Sell {List(cands.Take(3).Select(x => x.Symbol))} and buy {List(cands.Take(3).Select(x => $"{x.Replacement} for {x.Symbol}"))} the same day so you stay invested. Wash-sale rule: don't buy the same (or a substantially identical) security back in any account — IRAs included — for 31 days, and turn off dividend reinvestment on it.",
                cands.Select(x => new ConcernRef(x.Symbol, a.Id)).ToList(), [a.Name], known ? "high" : "low", Math.Round(loss),
                [O("a", $"Harvest all {cands.Count}", $"~{M(loss)} of losses"), O("b", $"Harvest only {cands[0].Symbol}", "The biggest one"), O("c", "Not now", "")], "a",
                (double)Math.Min(100m, loss / 200m + (december ? 20 : 0)));
        }
    }

    public static string SectorEtfFor(string sector) => SectorEtf(sector);

    private static string SectorEtf(string sector) => sector switch
    {
        "Technology" => "XLK", "Energy" => "XLE", "Financial Services" => "XLF", "Healthcare" => "XLV", "Industrials" => "XLI",
        "Consumer Cyclical" => "XLY", "Consumer Defensive" => "XLP", "Utilities" => "XLU", "Basic Materials" => "XLB", "Real Estate" => "XLRE",
        "Communication Services" => "XLC", _ => "VTI",
    };

    // Large unrealized gains concentrated in one stock in a taxable account.
    private static IEnumerable<Concern> EmbeddedGains(Ctx c)
    {
        foreach (var p in c.Positions.Where(p => p.Account.TaxType is "taxable" or null && p.H.Class == ConcentrationClass.Single && p.H.Cost is > 0))
        {
            var gain = p.Value - p.H.Cost!.Value;
            var pct = gain / p.H.Cost!.Value * 100m;
            if (pct < 100m || (p.WTotal < 5m && p.WAccount < 10m)) continue;
            var sym = Sym(p.H);
            yield return new Concern(Id("gain", p.Account.Id, sym), p.WTotal >= 10m ? "medium" : "low", "tax",
                $"{sym}: {M(gain)} embedded gain in {p.Account.Name}" + (p.Account.TaxType is null ? " (if taxable)" : ""),
                $"{sym} is up {P(pct)} on cost. Selling it all at once could cost 15-24% of the gain in federal tax (plus state), which is why big winners quietly become oversized.",
                $"Don't let the tax tail wag the dog, but be smart about it: trim in two tax years (this December and January), give appreciated {sym} shares instead of cash for any charity (a donor-advised fund works), and never sell lots held under a year. If you're older and it's estate money, holding for the step-up is a legitimate choice.",
                [new ConcernRef(sym, p.Account.Id)], [p.Account.Name], p.Account.TaxType is null ? "low" : "medium", Math.Round(pct),
                [O("a", "Trim over two tax years", "Dec + Jan"), O("b", "Give shares to charity / DAF", ""), O("c", "Hold for now", "")], "a", (double)Math.Min(60m, pct / 5m));
        }
    }

    // Income: dependence on a few payers / one theme; regular dividend cuts.
    private static IEnumerable<Concern> Income(Ctx c)
    {
        var payers = c.Positions.Where(p => p.H.Kind == HoldingKinds.Stock && p.H.Dividends.Count > 0).GroupBy(p => Sym(p.H))
            .Select(g => (Symbol: g.Key, H: g.First().H, Annual: (PortfolioAnalytics.AnnualDividend(g.First().H.Dividends, c.Today) ?? 0m) * g.Sum(p => p.H.Shares), Refs: g.Select(p => new ConcernRef(g.Key, p.Account.Id)).ToList()))
            .Where(x => x.Annual > 0).OrderByDescending(x => x.Annual).ToList();
        var income = payers.Sum(x => x.Annual);
        if (payers.Count >= 3 && income >= 1_000m)
        {
            var top3 = payers.Take(3).Sum(x => x.Annual) / income * 100m;
            var top1 = payers[0].Annual / income * 100m;
            var mlp = payers.Where(x => SectorMap.Known(x.Symbol)?.Theme == "Midstream / MLPs").Sum(x => x.Annual) / income * 100m;
            if (top1 >= 35m || top3 >= 70m || mlp >= 40m)
            {
                var themeNote = mlp >= 40m ? $" Midstream / MLPs pay {P(mlp)} of it: one commodity or regulatory shock hits your income and the share prices together." : "";
                yield return new Concern("income-concentration", mlp >= 40m || top1 >= 50m ? "medium" : "low", "income",
                    mlp >= 40m ? $"Your dividends depend on midstream / MLPs ({P(mlp)})" : $"Income rests on a few payers: top 3 pay {P(top3)}",
                    $"Of about {M(income)} a year in dividends, {List(payers.Take(3).Select(x => $"{x.Symbol} pays {P(x.Annual / income * 100m)}"))}.{themeNote}",
                    "Fine if it's deliberate, but I'd cap any one payer at ~20% of your income: add breadth with SCHD or VYM, and let CD / Treasury interest carry more of it. Don't chase the highest yields to replace it — that's how you end up back here.",
                    payers.Take(3).SelectMany(x => x.Refs).ToList(), [], "medium", Math.Round(Math.Max(top3, mlp), 1),
                    [O("a", "Cap any payer at ~20% of income", "Add SCHD / VYM"), O("b", "Keep it", "I own them for the yield")], "a", (double)Math.Max(top3, mlp) / 2);
            }
        }
        foreach (var x in payers.Concat(c.Positions.Where(p => p.H.Kind == HoldingKinds.Stock && p.H.Dividends.Count > 0).GroupBy(p => Sym(p.H))
                     .Select(g => (Symbol: g.Key, H: g.First().H, Annual: 0m, Refs: g.Select(p => new ConcernRef(g.Key, p.Account.Id)).ToList()))).DistinctBy(x => x.Symbol))
        {
            // Only companies with a steady payout: funds' distributions and variable payers (miners, asset managers)
            // swing every quarter, which isn't a cut.
            if (x.H.Class != ConcentrationClass.Single) continue;
            var reg = PortfolioAnalytics.Regular(x.H.Dividends);
            if (reg.Count < 4) continue;
            var last = reg[^1];
            var prev = reg[^2];
            if (last.ExDate < c.Today.AddDays(-400) || prev.Amount <= 0 || last.Amount >= prev.Amount * 0.9m) continue;
            var before = reg.Take(reg.Count - 1).TakeLast(3).Select(d => d.Amount).ToList();
            if (before.Max() > before.Min() * 1.1m) continue; // not a steady pattern before the drop
            // Same cadence (a quarterly payer that moved to monthly isn't a cut).
            if (reg.Count >= 3 && Math.Abs((last.ExDate.DayNumber - prev.ExDate.DayNumber) - (prev.ExDate.DayNumber - reg[^3].ExDate.DayNumber)) > 45) continue;
            var cut = (1m - last.Amount / prev.Amount) * 100m;
            yield return new Concern(Id("divcut", x.Symbol), "medium", "income", $"{x.Symbol} cut its dividend {P(cut)}",
                $"The regular payout went from {prev.Amount.ToString("$0.00##", Us)} to {last.Amount.ToString("$0.00##", Us)} a share (ex-date {D(last.ExDate)}); special dividends aren't counted.",
                $"A cut usually means the payout wasn't covered. Re-check the thesis before the next earnings; if you own {x.Symbol} for income, I'd replace it with a steadier payer (or SCHD) rather than wait for the next cut.",
                x.Refs, [], "high", Math.Round(cut, 1),
                [O("a", $"Replace {x.Symbol} with a steadier payer", ""), O("b", "Review after next earnings", ""), O("c", "Hold", "")], "b", (double)cut);
        }
    }

    // Upcoming earnings / ex-dates on big positions.
    private static IEnumerable<Concern> Events(Ctx c)
    {
        foreach (var g in c.Positions.Where(p => p.H.Kind == HoldingKinds.Stock).GroupBy(p => Sym(p.H)))
        {
            var h = g.First().H;
            var w = g.Sum(p => p.WTotal);
            var wAcct = g.Max(p => p.WAccount);
            if (w <= 5m && wAcct <= 10m) continue;
            if (h.NextEarnings is { } e && e >= c.Today && e.DayNumber - c.Today.DayNumber <= 7)
            {
                var big = wAcct > 10m ? $"{P(wAcct)} of {g.MaxBy(p => p.WAccount)!.Account.Name}" : $"{P(w)} of everything";
                yield return new Concern(Id("earnings", g.Key, e.ToString("yyyyMMdd", Us)), "low", "event", $"{g.Key} reports earnings {e.ToString("ddd MMM d", Us)} — {big}",
                    $"{g.Key} is {big}: a 10% gap on the print moves that account about {P(Math.Max(wAcct, w) / 10m)}.",
                    h.Class == ConcentrationClass.Single && wAcct > 10m
                        ? $"It's already above the ~7% I'd hold. If you were going to trim, do it before the print rather than after a gap; otherwise hold through and judge the guidance, not the headline."
                        : "Nothing to do unless you want less risk into the print; judge the guidance, not the first-hour move.",
                    g.Select(p => new ConcernRef(g.Key, p.Account.Id)).ToList(), [], "high", Math.Round(Math.Max(wAcct, w), 1),
                    [O("a", "Hold through earnings", ""), O("b", "Trim before the print", "")], h.Class == ConcentrationClass.Single && wAcct > 10m ? "b" : "a", 10);
            }
            if (h.NextExDate is { } x && x >= c.Today && x.DayNumber - c.Today.DayNumber <= 7)
                yield return new Concern(Id("exdiv", g.Key, x.ToString("yyyyMMdd", Us)), "info", "event", $"{g.Key} goes ex-dividend {x.ToString("ddd MMM d", Us)}",
                    $"Own it before {D(x)} to get the next payment.",
                    "No action needed: the dividend is priced in. If you planned to trim, doing it after the ex-date keeps this payment.",
                    g.Select(p => new ConcernRef(g.Key, p.Account.Id)).ToList(), [], "high", 0,
                    [O("a", "Noted", "")], "a", 1);
        }
    }

    // Data issues: matured CDs still listed, stale manual prices, missing cost basis, unpriced holdings.
    private static IEnumerable<Concern> DataIssues(ConcernInput input, List<ConcernAccount> accounts)
    {
        var today = input.Today;
        var all = accounts.SelectMany(a => a.Holdings.Select(h => (a, h))).ToList();
        var matured = all.Where(x => x.h.Kind == HoldingKinds.Fixed && x.h.Maturity is { } m && m < today).ToList();
        if (matured.Count > 0)
            yield return new Concern("data-matured", "medium", "data", $"{matured.Count} matured CD{(matured.Count == 1 ? "" : "s")} still listed",
                $"{List(matured.Select(x => $"{x.h.Name ?? x.h.Symbol} (matured {D(x.h.Maturity!.Value)}, {x.a.Name})"))}. The money is probably sitting in the sweep, so your cash and income numbers are off.",
                "Remove the matured CDs and add where the money went (cash or a new CD); then decide where it should go (see the cash cards).",
                matured.Select(x => new ConcernRef(StockMath.NormalizeSymbol(x.h.Symbol), x.a.Id)).ToList(), matured.Select(x => x.a.Name).Distinct().ToList(), "high", matured.Count,
                [O("a", "Update the holdings", ""), O("b", "Later", "")], "a", 50);
        var stale = all.Where(x => (x.h.Kind == HoldingKinds.Other && (x.h.AsOf is null || x.h.AsOf < today.AddDays(-30)))
                                   || (x.h.Kind == HoldingKinds.Fixed && x.h.AsOf is { } fa && fa < today.AddDays(-120) && !(x.h.Maturity < today))).ToList();
        if (stale.Count > 0)
            yield return new Concern("data-stale", "low", "data", $"{stale.Count} hand-priced holding{(stale.Count == 1 ? "" : "s")} out of date",
                $"{List(stale.Take(6).Select(x => $"{x.h.Name ?? x.h.Symbol} ({(x.h.AsOf is { } d ? "as of " + D(d) : "no date")})"))}. Weights, allocation and these findings use those old prices.",
                "Re-import the account (CSV or screenshot) or update the prices by hand; monthly is enough.",
                stale.Select(x => new ConcernRef(StockMath.NormalizeSymbol(x.h.Symbol), x.a.Id)).ToList(), stale.Select(x => x.a.Name).Distinct().ToList(), "high", stale.Count,
                [O("a", "Update the prices", ""), O("b", "Later", "")], "a", 10);
        var noCost = all.Where(x => x.h.Kind is HoldingKinds.Stock or HoldingKinds.Other && x.h.Cost is null && x.h.Shares > 0).ToList();
        if (noCost.Count > 0)
            yield return new Concern("data-cost", "low", "data", $"{noCost.Count} holding{(noCost.Count == 1 ? " has" : "s have")} no cost basis",
                $"{List(noCost.Take(6).Select(x => StockMath.NormalizeSymbol(x.h.Symbol)))}{(noCost.Count > 6 ? " and more" : "")}: gains, tax-loss and embedded-gain checks can't see them.",
                "Add the average cost (your broker's positions export has it) so the tax findings are complete.",
                noCost.Select(x => new ConcernRef(StockMath.NormalizeSymbol(x.h.Symbol), x.a.Id)).ToList(), noCost.Select(x => x.a.Name).Distinct().ToList(), "high", noCost.Count,
                [O("a", "Add cost basis", ""), O("b", "Later", "")], "a", 5);
        // Cash with no rate and a name that isn't clearly a sweep (a savings account, say): the cash findings can't judge it.
        var noRate = all.Where(x => x.h.Kind == HoldingKinds.Cash && (x.h.Value ?? x.h.Shares) >= 1_000m && CashRate(x.h).Source == CashRateSource.Unknown).ToList();
        if (noRate.Count > 0)
            yield return new Concern("data-cash-rate", "low", "data", $"Set the interest rate on {noRate.Count} cash holding{(noRate.Count == 1 ? "" : "s")}",
                $"{List(noRate.Take(6).Select(x => $"{x.h.Name ?? x.h.Symbol} ({x.a.Name})"))}{(noRate.Count > 6 ? " and more" : "")}: no rate is set and the name doesn't say it's a sweep, so the cash findings and income leave {(noRate.Count == 1 ? "it" : "them")} out rather than guess.",
                "Open each one and set its interest rate (the APY on your statement). A savings account paying near money-market rates is fine; one paying a fraction of a percent is worth moving.",
                noRate.Select(x => new ConcernRef(StockMath.NormalizeSymbol(x.h.Symbol), x.a.Id)).ToList(), noRate.Select(x => x.a.Name).Distinct().ToList(), "high", noRate.Count,
                [O("a", "Set the rates", ""), O("b", "Later", "")], "a", 5);
        var unpriced = all.Where(x => x.h.Kind == HoldingKinds.Stock && x.h.Value is null && x.h.Shares > 0).ToList();
        if (unpriced.Count > 0)
            yield return new Concern("data-unpriced", "low", "data", $"{unpriced.Count} holding{(unpriced.Count == 1 ? "" : "s")} without a price",
                $"{List(unpriced.Take(6).Select(x => StockMath.NormalizeSymbol(x.h.Symbol)))} didn't quote, so they're left out of every percentage here.",
                "Check the symbols (a typo or a mutual fund Tradier doesn't quote); switch funds to Other with a manual price.",
                unpriced.Select(x => new ConcernRef(StockMath.NormalizeSymbol(x.h.Symbol), x.a.Id)).ToList(), unpriced.Select(x => x.a.Name).Distinct().ToList(), "high", unpriced.Count,
                [O("a", "Fix the symbols", ""), O("b", "Later", "")], "a", 5);
    }

    // ---- Dismiss / send ----

    /// <summary>A number moved enough to raise a finding again: at least 3 units and a quarter of the old value.</summary>
    public static bool MateriallyChanged(decimal before, decimal now) => Math.Abs(now - before) >= Math.Max(3m, Math.Abs(before) * 0.25m);

    /// <summary>Hidden: dismissed within <see cref="DismissDays"/> days and its number hasn't changed materially since.</summary>
    public static bool IsDismissed(Concern c, ConcernMark? mark, DateTime now) =>
        mark?.DismissedAt is { } at && now - at < TimeSpan.FromDays(DismissDays) && !MateriallyChanged(mark.DismissedMagnitude ?? c.Magnitude, c.Magnitude);

    /// <summary>Already in Workstream: sent before and its number hasn't changed materially since (a send is never repeated otherwise).</summary>
    public static bool AlreadySent(Concern c, ConcernMark? mark) =>
        mark?.SentAt is not null && !MateriallyChanged(mark.SentMagnitude ?? c.Magnitude, c.Magnitude);

    /// <summary>Workstream urgency for a severity.</summary>
    public static string Urgency(string severity) => severity switch { "high" => "high", "medium" => "medium", _ => "low" };

    /// <summary>The chat message an Ask button starts with.</summary>
    public static string AskText(string title, string detail, string recommendation) =>
        $"About my portfolio: \"{title}\". {detail} Your recommendation: {recommendation} Walk me through it: is this the right move for me, what are the trade-offs, and exactly how would I do it?";
}
