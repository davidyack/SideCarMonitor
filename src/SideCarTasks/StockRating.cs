using System.Globalization;

namespace SideCarTasks;

/// <summary>
/// A company's latest annual numbers from its SEC filings (XBRL "frames": each company's fiscal year that best fits the
/// calendar year). <see cref="FiscalYear"/> is that calendar year. Any figure may be missing (a bank has no gross profit;
/// a foreign filer has none of them).
/// </summary>
public sealed record Financials
{
    public int FiscalYear { get; init; }
    public decimal? Revenue { get; init; }
    public decimal? RevenuePrior { get; init; }
    public decimal? Revenue3y { get; init; }
    public decimal? Eps { get; init; }
    public decimal? EpsPrior { get; init; }
    public decimal? Eps3y { get; init; }
    public decimal? NetIncome { get; init; }
    public decimal? GrossProfit { get; init; }
    public decimal? OperatingIncome { get; init; }
    public decimal? OperatingCashFlow { get; init; }
    public decimal? Capex { get; init; }
    /// <summary>Weighted average diluted shares for the year.</summary>
    public decimal? Shares { get; init; }
    public decimal? Equity { get; init; }
    public decimal? Assets { get; init; }
}

/// <summary>Price facts for momentum and risk: about a year of daily closes (oldest first) for the stock and the S&amp;P (SPY).</summary>
public sealed record PriceFacts(IReadOnlyList<(DateOnly Date, decimal Close)> Closes, IReadOnlyList<(DateOnly Date, decimal Close)> Spy);

/// <summary>Dividend facts: trailing-12-month yield (percent), whether the regular payout was cut in the last two years,
/// and the regular payout's growth over a year (percent).</summary>
public sealed record DividendFacts(double? YieldPct, bool Cut, double? GrowthPct);

/// <summary>Everything a rating looks at. <see cref="Kind"/> is "stock" or "fund" (ETFs and mutual funds).</summary>
public sealed record RatingInput
{
    public string Symbol { get; init; } = "";
    public string Kind { get; init; } = "stock";
    public string? Sector { get; init; }
    public decimal? Price { get; init; }
    public Financials? Financials { get; init; }
    /// <summary>Tradier's P/E when the filings have no EPS (foreign filers); used only then.</summary>
    public double? FallbackPe { get; init; }
    public PriceFacts? Prices { get; init; }
    public DividendFacts? Dividend { get; init; }
}

/// <summary>Peer distributions: for each metric key, the values of the sector's peers and of all peers.</summary>
public sealed record RatingPeers(IReadOnlyDictionary<string, double[]> Sector, IReadOnlyDictionary<string, double[]> All, int SectorCount, string? SectorName);

/// <summary>
/// The SideCar Rating (pure, unit tested in <c>StockRatingTests</c>): factor grades A+ to F and an overall Strong Buy /
/// Buy / Hold / Sell / Strong Sell, the way quant ratings work.
/// Valuation, growth and profitability come from the company's SEC filings, graded by where each figure falls among
/// about 20 large companies in the same sector (a 30× P/E is cheap for software, dear for a utility). Momentum (3 / 6 /
/// 12-month return vs the S&amp;P and the trend) and risk (volatility, drop from the 52-week high, beta, the year's worst
/// drawdown) come from the price history and use fixed bands. Funds get momentum and risk only.
/// Overall = weighted factor scores (stocks: valuation 20%, growth 20%, profitability 20%, momentum 25%, risk 15%;
/// funds: momentum 55%, risk 45%), re-weighted over the factors that have data. A stock needs momentum and two other
/// factors, a fund both of its factors, else it's "Not rated". Dividends are graded for payers but don't move the rating.
/// Limits: reported annual numbers only (no analyst estimates or revisions), up to ~15 months old.
/// </summary>
public static class StockRating
{
    public const string StrongBuy = "Strong Buy", Buy = "Buy", Hold = "Hold", Sell = "Sell", StrongSell = "Strong Sell", NotRated = "Not rated";
    public static readonly string[] Ratings = [StrongSell, Sell, Hold, Buy, StrongBuy];

    private static readonly CultureInfo Us = CultureInfo.InvariantCulture;

    public sealed record Metric(string Key, string Label, double? Value, string Text, double? Score, string? PeerText);
    public sealed record Factor(string Key, string Name, double? Score, string Grade, IReadOnlyList<Metric> Metrics, string? Note);
    public sealed record Result(string Symbol, string Kind, string? Sector, string Rating, double? Score, IReadOnlyList<Factor> Factors,
        string Why, string Basis, int Peers, string? Reason);

    /// <summary>Rank of a rating: Strong Sell 0 … Strong Buy 4, Not rated -1.</summary>
    public static int Rank(string? rating) => rating is null ? -1 : Array.IndexOf(Ratings, rating);

    /// <summary>The colour tone of a rating badge: up (Buy / Strong Buy), down (Sell / Strong Sell), muted otherwise.</summary>
    public static string Tone(string? rating) => rating switch
    {
        StrongBuy or Buy => "up", Sell or StrongSell => "down", Hold => "muted", _ => "muted",
    };

    public static string RatingFor(double score) => score switch
    {
        >= 72 => StrongBuy, >= 60 => Buy, >= 45 => Hold, >= 35 => Sell, _ => StrongSell,
    };

    public static string Grade(double? score) => score switch
    {
        null => "--",
        >= 90 => "A+", >= 80 => "A", >= 73 => "A-", >= 66 => "B+", >= 58 => "B", >= 50 => "B-",
        >= 43 => "C+", >= 36 => "C", >= 30 => "C-", >= 24 => "D+", >= 17 => "D", >= 10 => "D-", _ => "F",
    };

    // ---- Fundamental metrics ----

    /// <summary>Key, label, higher is better, percent formatting.</summary>
    public sealed record MetricDef(string Key, string Label, bool HigherBetter, bool Percent, string Factor);

    public static readonly MetricDef[] FundamentalDefs =
    [
        new("pe", "P/E", false, false, "valuation"),
        new("ps", "Price / sales", false, false, "valuation"),
        new("pb", "Price / book", false, false, "valuation"),
        new("fcfYield", "Free-cash-flow yield", true, true, "valuation"),
        new("peg", "PEG (P/E ÷ 3-yr EPS growth)", false, false, "valuation"),
        new("revGrowth", "Revenue growth (1 yr)", true, true, "growth"),
        new("revCagr3", "Revenue growth (3 yr, a year)", true, true, "growth"),
        new("epsGrowth", "EPS growth (1 yr)", true, true, "growth"),
        new("epsCagr3", "EPS growth (3 yr, a year)", true, true, "growth"),
        new("grossMargin", "Gross margin", true, true, "profitability"),
        new("opMargin", "Operating margin", true, true, "profitability"),
        new("netMargin", "Net margin", true, true, "profitability"),
        new("roe", "Return on equity", true, true, "profitability"),
        new("roa", "Return on assets", true, true, "profitability"),
        new("fcfMargin", "Free-cash-flow margin", true, true, "profitability"),
    ];

    private static double? Div(decimal? a, decimal? b) => a is { } x && b is { } y && y != 0 ? (double)(x / y) : null;

    private static double? Cagr(decimal? now, decimal? then, int years) =>
        now is { } n && then is { } t && n > 0 && t > 0 ? (Math.Pow((double)(n / t), 1.0 / years) - 1) * 100 : null;

    /// <summary>The fundamental metrics of a company at a price (null where the numbers don't allow one: a loss has no
    /// meaningful P/E, a negative equity no P/B or ROE). A loss-maker's P/E is reported as <c>double.PositiveInfinity</c>
    /// so it grades worst.</summary>
    public static Dictionary<string, double> Fundamentals(Financials? f, decimal? price, double? fallbackPe = null)
    {
        var m = new Dictionary<string, double>();
        if (f is null)
        {
            if (fallbackPe is > 0 and < 1000) m["pe"] = fallbackPe.Value;
            return m;
        }
        var mcap = price is > 0 && f.Shares is > 0 ? price * f.Shares : null;
        if (price is > 0 && f.Eps is { } eps) m["pe"] = eps > 0 ? (double)(price.Value / eps) : double.PositiveInfinity;
        else if (fallbackPe is > 0 and < 1000) m["pe"] = fallbackPe.Value;
        if (Div(mcap, f.Revenue) is { } ps && f.Revenue > 0) m["ps"] = ps;
        if (f.Equity is > 0 && Div(mcap, f.Equity) is { } pb) m["pb"] = pb;
        var fcf = f.OperatingCashFlow is { } ocf ? ocf - (f.Capex ?? 0) : (decimal?)null;
        if (Div(fcf, mcap) is { } fy) m["fcfYield"] = fy * 100;
        if (f.RevenuePrior is > 0 && Div(f.Revenue - f.RevenuePrior, f.RevenuePrior) is { } rg) m["revGrowth"] = rg * 100;
        if (Cagr(f.Revenue, f.Revenue3y, 3) is { } rc) m["revCagr3"] = rc;
        if (f.EpsPrior is > 0 && Div(f.Eps - f.EpsPrior, f.EpsPrior) is { } eg) m["epsGrowth"] = eg * 100;
        var epsCagr = Cagr(f.Eps, f.Eps3y, 3);
        if (epsCagr is { } ec) m["epsCagr3"] = ec;
        if (m.TryGetValue("pe", out var pe) && !double.IsInfinity(pe) && epsCagr is > 1) m["peg"] = pe / epsCagr.Value;
        if (f.Revenue is > 0)
        {
            if (Div(f.GrossProfit, f.Revenue) is { } gm) m["grossMargin"] = gm * 100;
            if (Div(f.OperatingIncome, f.Revenue) is { } om) m["opMargin"] = om * 100;
            if (Div(f.NetIncome, f.Revenue) is { } nm) m["netMargin"] = nm * 100;
            if (Div(fcf, f.Revenue) is { } fm) m["fcfMargin"] = fm * 100;
        }
        if (f.Equity is > 0 && Div(f.NetIncome, f.Equity) is { } roe) m["roe"] = roe * 100;
        if (f.Assets is > 0 && Div(f.NetIncome, f.Assets) is { } roa) m["roa"] = roa * 100;
        return m;
    }

    /// <summary>
    /// Where a value falls among peers, 0-100 (higher = better): the share of peers it beats (ties count half), for a
    /// lower-is-better metric the share it's below. Kept within 3-97 (no peer set is that complete). Null with fewer than
    /// 5 peer values.
    /// </summary>
    public static double? Percentile(double value, IReadOnlyList<double>? peers, bool higherBetter)
    {
        if (peers is null || peers.Count < 5 || double.IsNaN(value)) return null;
        double below = 0, equal = 0;
        foreach (var p in peers)
        {
            if (p < value) below++;
            else if (p == value) equal++;
        }
        var share = (below + equal / 2) / peers.Count;
        var score = (higherBetter ? share : 1 - share) * 100;
        return Math.Clamp(score, 3, 97);
    }

    /// <summary>Linear interpolation along (x, score) points sorted by x; flat beyond the ends.</summary>
    public static double Band(double x, params (double X, double Score)[] points)
    {
        if (x <= points[0].X) return points[0].Score;
        for (var i = 1; i < points.Length; i++)
            if (x <= points[i].X)
            {
                var (x0, s0) = points[i - 1];
                var (x1, s1) = points[i];
                return s0 + (s1 - s0) * (x - x0) / (x1 - x0);
            }
        return points[^1].Score;
    }

    private static double Median(IReadOnlyList<double> v)
    {
        var s = v.Where(x => !double.IsInfinity(x)).OrderBy(x => x).ToList();
        if (s.Count == 0) return double.NaN;
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    public static string FormatMetric(string key, double v)
    {
        if (double.IsPositiveInfinity(v)) return key == "pe" ? "loss" : "--";
        var def = FundamentalDefs.FirstOrDefault(d => d.Key == key);
        if (def?.Percent == true) return v.ToString(Math.Abs(v) >= 10 ? "0" : "0.0", Us) + "%";
        return v.ToString(Math.Abs(v) >= 100 ? "0" : "0.0", Us);
    }

    // ---- Momentum and risk (price history) ----

    private static decimal? CloseOnOrBefore(IReadOnlyList<(DateOnly Date, decimal Close)> c, DateOnly d)
    {
        for (var i = c.Count - 1; i >= 0; i--) if (c[i].Date <= d) return c[i].Close;
        return null;
    }

    private static double? Return(IReadOnlyList<(DateOnly Date, decimal Close)> c, DateOnly from)
    {
        if (c.Count < 2 || c[0].Date > from.AddDays(7)) return null;
        var start = CloseOnOrBefore(c, from) ?? c[0].Close;
        return start > 0 ? (double)(c[^1].Close / start - 1) * 100 : null;
    }

    /// <summary>Momentum and risk figures from closes: rel3m / rel6m / rel12m (points vs the S&amp;P), trend (0-100:
    /// above a rising 200-day = 100), vol (annualized %), fromHigh (% below the 52-week high, ≤ 0), beta, maxDd (the
    /// year's worst peak-to-trough, ≤ 0).</summary>
    public static Dictionary<string, double> PriceMetrics(PriceFacts? p)
    {
        var m = new Dictionary<string, double>();
        if (p is null || p.Closes.Count < 40) return m;
        var c = p.Closes;
        var last = c[^1].Date;
        foreach (var (key, months) in new[] { ("rel3m", 3), ("rel6m", 6), ("rel12m", 12) })
        {
            var from = last.AddMonths(-months);
            if (Return(c, from) is { } r)
                m[key] = Return(p.Spy, from) is { } s ? r - s : r;
        }
        var closes = c.Select(x => (double)x.Close).ToList();
        double Sma(int n) => closes.Skip(Math.Max(0, closes.Count - n)).Average();
        var px = closes[^1];
        if (closes.Count >= 200)
        {
            var s50 = Sma(50);
            var s200 = Sma(200);
            var s200Before = closes.Skip(closes.Count - 220).Take(200).Average();
            m["trend"] = px > s200 && s50 > s200 && s200 >= s200Before ? 100 : px > s200 ? 70 : px > s50 ? 40 : 15;
        }
        else if (closes.Count >= 50) m["trend"] = px > Sma(50) ? 60 : 30;
        var rets = new List<double>();
        for (var i = 1; i < closes.Count; i++) if (closes[i - 1] > 0 && closes[i] > 0) rets.Add(Math.Log(closes[i] / closes[i - 1]));
        if (rets.Count >= 30)
        {
            var mean = rets.Average();
            m["vol"] = Math.Sqrt(rets.Sum(r => (r - mean) * (r - mean)) / (rets.Count - 1)) * Math.Sqrt(252) * 100;
        }
        var high = closes.Max();
        if (high > 0) m["fromHigh"] = (px / high - 1) * 100;
        double peak = closes[0], worst = 0;
        foreach (var x in closes)
        {
            peak = Math.Max(peak, x);
            if (peak > 0) worst = Math.Min(worst, x / peak - 1);
        }
        m["maxDd"] = worst * 100;
        // Beta: daily returns on the dates both have.
        var spy = p.Spy.ToDictionary(x => x.Date, x => (double)x.Close);
        var pairs = new List<(double S, double M)>();
        for (var i = 1; i < c.Count; i++)
            if (spy.TryGetValue(c[i].Date, out var s1) && spy.TryGetValue(c[i - 1].Date, out var s0) && s0 > 0 && c[i - 1].Close > 0)
                pairs.Add(((double)(c[i].Close / c[i - 1].Close) - 1, s1 / s0 - 1));
        if (pairs.Count >= 60)
        {
            var ms = pairs.Average(x => x.S);
            var mm = pairs.Average(x => x.M);
            var cov = pairs.Sum(x => (x.S - ms) * (x.M - mm));
            var var = pairs.Sum(x => (x.M - mm) * (x.M - mm));
            if (var > 0) m["beta"] = cov / var;
        }
        return m;
    }

    private static double ScoreRel(double pts) => Band(pts, (-40, 5), (-20, 20), (-10, 35), (0, 52), (10, 68), (25, 82), (50, 95));
    private static double ScoreVol(double v) => Band(v, (15, 92), (22, 82), (30, 68), (40, 50), (55, 30), (80, 10));
    private static double ScoreFromHigh(double d) => Band(d, (-60, 5), (-40, 18), (-25, 38), (-15, 55), (-8, 72), (-3, 85), (0, 92));
    private static double ScoreBeta(double b) => Band(b, (0.3, 85), (0.8, 82), (1.0, 72), (1.3, 52), (1.7, 32), (2.3, 12));
    private static double ScoreMaxDd(double d) => Band(d, (-60, 5), (-45, 15), (-30, 35), (-20, 55), (-12, 75), (-6, 90));

    private static string Pct(double v, string fmt = "+0;-0")
    {
        // A small negative that rounds to zero would print "-+0" (.NET signs the positive section): show it as 0.
        var digits = fmt.Contains('.') ? fmt.Split(';')[0].Split('.')[1].Length : 0;
        var r = Math.Round(v, digits);
        return (r == 0 ? 0d : r).ToString(fmt, Us) + "%";
    }

    // ---- The rating ----

    public static Result Rate(RatingInput input, RatingPeers? peers)
    {
        var fund = input.Kind == "fund";
        var factors = new List<Factor>();
        var fm = fund ? new Dictionary<string, double>() : Fundamentals(input.Financials, input.Price, input.FallbackPe);

        if (!fund)
            foreach (var (key, name) in new[] { ("valuation", "Valuation"), ("growth", "Growth"), ("profitability", "Profitability") })
            {
                var metrics = new List<Metric>();
                foreach (var d in FundamentalDefs.Where(d => d.Factor == key))
                {
                    if (!fm.TryGetValue(d.Key, out var v)) continue;
                    var sectorPeers = peers?.Sector.GetValueOrDefault(d.Key);
                    var usePeers = sectorPeers is { Length: >= 5 } ? sectorPeers : peers?.All.GetValueOrDefault(d.Key);
                    double? score = double.IsPositiveInfinity(v) ? 3 : Percentile(v, usePeers, d.HigherBetter);
                    var med = usePeers is { Length: > 0 } ? Median(usePeers) : double.NaN;
                    var peerText = double.IsNaN(med) ? null : (ReferenceEquals(usePeers, sectorPeers) ? "sector " : "all peers ") + FormatMetric(d.Key, med);
                    metrics.Add(new Metric(d.Key, d.Label, double.IsPositiveInfinity(v) ? null : v, FormatMetric(d.Key, v), score, peerText));
                }
                var scored = metrics.Where(x => x.Score is not null).ToList();
                double? fs = scored.Count > 0 ? scored.Average(x => x.Score!.Value) : null;
                factors.Add(new Factor(key, name, fs, Grade(fs), metrics, scored.Count == 0 ? "No data in the filings" : null));
            }

        var pm = PriceMetrics(input.Prices);
        {
            var metrics = new List<Metric>();
            if (pm.TryGetValue("rel3m", out var r3)) metrics.Add(new("rel3m", "3 months vs S&P", r3, Pct(r3) + " pts", ScoreRel(r3), null));
            if (pm.TryGetValue("rel6m", out var r6)) metrics.Add(new("rel6m", "6 months vs S&P", r6, Pct(r6) + " pts", ScoreRel(r6), null));
            if (pm.TryGetValue("rel12m", out var r12)) metrics.Add(new("rel12m", "12 months vs S&P", r12, Pct(r12) + " pts", ScoreRel(r12), null));
            if (pm.TryGetValue("trend", out var tr))
                metrics.Add(new("trend", "Trend", tr, tr >= 100 ? "Above a rising 200-day" : tr >= 70 ? "Above its 200-day" : tr >= 40 ? "Above its 50-day only" : "Below its averages", tr, null));
            double? s = metrics.Count > 0 ? metrics.Average(x => x.Score!.Value) : null;
            factors.Add(new Factor("momentum", "Momentum", s, Grade(s), metrics, s is null ? "Not enough price history" : null));
        }
        {
            var metrics = new List<Metric>();
            if (pm.TryGetValue("vol", out var vol)) metrics.Add(new("vol", "Volatility (a year)", vol, Pct(vol, "0"), ScoreVol(vol), null));
            if (pm.TryGetValue("fromHigh", out var fh)) metrics.Add(new("fromHigh", "From 52-week high", fh, Pct(fh, "0;-0"), ScoreFromHigh(fh), null));
            if (pm.TryGetValue("beta", out var beta)) metrics.Add(new("beta", "Beta to the S&P", beta, beta.ToString("0.00", Us), ScoreBeta(beta), null));
            if (pm.TryGetValue("maxDd", out var dd)) metrics.Add(new("maxDd", "Worst drop this year", dd, Pct(dd, "0;-0"), ScoreMaxDd(dd), null));
            double? s = metrics.Count > 0 ? metrics.Average(x => x.Score!.Value) : null;
            factors.Add(new Factor("risk", "Risk", s, Grade(s), metrics, s is null ? "Not enough price history" : null));
        }
        if (input.Dividend is { YieldPct: > 0 } dv)
        {
            var metrics = new List<Metric>();
            var yPeers = peers?.Sector.GetValueOrDefault("divYield") is { Length: >= 5 } sp ? sp : peers?.All.GetValueOrDefault("divYield");
            var ys = Percentile(dv.YieldPct!.Value, yPeers, true) ?? Band(dv.YieldPct.Value, (0.5, 20), (1.5, 45), (3, 70), (5, 85), (8, 70));
            metrics.Add(new("divYield", "Yield (12 months)", dv.YieldPct, dv.YieldPct.Value.ToString("0.0", Us) + "%", ys, null));
            metrics.Add(new("divSteady", "Payout", dv.Cut ? 0 : 1, dv.Cut ? "Cut in the last 2 years" : "No cut in 2 years", dv.Cut ? 10 : 85, null));
            if (dv.GrowthPct is { } g) metrics.Add(new("divGrowth", "Payout growth (1 yr)", g, Pct(g), Band(g, (-10, 10), (0, 45), (5, 70), (10, 88)), null));
            var s = metrics.Average(x => x.Score!.Value);
            factors.Add(new Factor("dividend", "Dividend", s, Grade(s), metrics, "Shown for payers; doesn't move the rating"));
        }

        var weights = fund
            ? new Dictionary<string, double> { ["momentum"] = 0.55, ["risk"] = 0.45 }
            : new Dictionary<string, double> { ["valuation"] = 0.2, ["growth"] = 0.2, ["profitability"] = 0.2, ["momentum"] = 0.25, ["risk"] = 0.15 };
        var have = factors.Where(f => weights.ContainsKey(f.Key) && f.Score is not null).ToList();
        string? reason = null;
        if (have.All(f => f.Key != "momentum")) reason = "Not enough price history";
        else if (fund ? have.Count < 2 : have.Count < 3) reason = fund ? "Not enough price history" : "Too little data in the filings (foreign filers and new listings)";
        double? overall = null;
        var rating = NotRated;
        if (reason is null)
        {
            var w = have.Sum(f => weights[f.Key]);
            overall = have.Sum(f => f.Score!.Value * weights[f.Key]) / w;
            rating = RatingFor(overall.Value);
        }

        var basis = fund
            ? "Fund rating: momentum and risk from a year of prices"
            : input.Financials is { FiscalYear: > 0 } fin
                ? $"{fin.FiscalYear} annual filings vs {(peers?.SectorCount ?? 0)} {(peers?.SectorName ?? "sector")} peers · a year of prices"
                : "Prices only (no SEC filings data for this company)";
        return new Result(StockMath.NormalizeSymbol(input.Symbol), input.Kind, input.Sector, rating, overall is { } o ? Math.Round(o, 1) : null,
            factors, Why(factors, weights.Keys), basis, peers?.SectorCount ?? 0, reason);
    }

    /// <summary>"Strong: Profitability A (net margin 36%). Weak: Valuation D (P/E 38 vs sector 24)."</summary>
    public static string Why(IReadOnlyList<Factor> factors, IEnumerable<string> rated)
    {
        var keys = rated.ToHashSet();
        var list = factors.Where(f => keys.Contains(f.Key) && f.Score is not null).OrderByDescending(f => f.Score).ToList();
        if (list.Count == 0) return "";
        string Detail(Factor f, bool best)
        {
            var m = (best ? f.Metrics.Where(x => x.Score is not null).OrderByDescending(x => x.Score) : f.Metrics.Where(x => x.Score is not null).OrderBy(x => x.Score)).FirstOrDefault();
            if (m is null) return "";
            var label = m.Label.Split(" (")[0];
            return $" ({char.ToLowerInvariant(label[0])}{label[1..]} {m.Text}{(m.PeerText is { } pt ? " vs " + pt : "")})";
        }
        var strong = list.Where(f => f.Score >= 58).Take(2).ToList();
        var weak = list.Where(f => f.Score < 43).OrderBy(f => f.Score).Take(2).ToList();
        var parts = new List<string>();
        if (strong.Count > 0) parts.Add("Strong: " + string.Join(", ", strong.Select(f => $"{f.Name} {f.Grade}{Detail(f, true)}")) + ".");
        if (weak.Count > 0) parts.Add("Weak: " + string.Join(", ", weak.Select(f => $"{f.Name} {f.Grade}{Detail(f, false)}")) + ".");
        if (parts.Count == 0) parts.Add("Middle of the pack on every factor: " + string.Join(", ", list.Select(f => $"{f.Name} {f.Grade}")) + ".");
        return string.Join(" ", parts);
    }

    /// <summary>
    /// The analyst's research action as a Buy / Hold / Sell beside the quant rating. For a name you don't hold the research
    /// is buy-side (exit = pass → Sell, trim = only a small starter → Hold, hold / add = buy → Buy); for one you hold it's
    /// about the position (add more → Buy, keep → Hold, trim / exit → Sell). Null without an action.
    /// </summary>
    public static string? AnalystRating(string? action, bool held) => action switch
    {
        null or "" => null,
        "exit" => Sell,
        "trim" => held ? Sell : Hold,
        "hold" => held ? Hold : Buy,
        "add50" or "double" => Buy,
        _ => null,
    };

    // ---- Changes ----

    /// <summary>"Buy → Sell" style change text, or null when the rating didn't change or either is Not rated.</summary>
    public static string? ChangeText(string? previous, string? now) =>
        Rank(previous) >= 0 && Rank(now) >= 0 && previous != now ? $"{previous} → {now}" : null;

    /// <summary>True when a held name's rating change deserves attention: it fell to Sell or Strong Sell, or dropped two levels.</summary>
    public static bool IsDowngradeWorthRaising(string? previous, string? now)
    {
        var p = Rank(previous);
        var n = Rank(now);
        if (p < 0 || n < 0 || n >= p) return false;
        return n <= Rank(Sell) || p - n >= 2;
    }

    // ---- Fit ----

    /// <summary>How a name fits you: held (and its weight of everything), the sector's tilt vs the S&amp;P in points (your
    /// sector weight − the S&amp;P's; negative = a gap), its share of the portfolio's risk divided by its weight, and a tax
    /// location note when it sits in the wrong kind of account.</summary>
    public sealed record FitInput(bool Held, double? WeightPct, string? Sector, double? SectorTiltPts, double? RiskShareRatio, string? TaxNote, bool Fund);
    public sealed record FitResult(string Label, IReadOnlyList<string> Reasons);

    public static FitResult Fit(FitInput f)
    {
        var poor = new List<string>();
        var good = new List<string>();
        var sector = f.Sector ?? "its sector";
        if (f.Held && !f.Fund && f.WeightPct is > 10) poor.Add($"Already {f.WeightPct.Value.ToString("0.#", Us)}% of everything you hold");
        if (f.SectorTiltPts is >= 10) poor.Add($"You're already {f.SectorTiltPts.Value.ToString("0", Us)} pts overweight {sector}");
        if (f.Held && f.RiskShareRatio is >= 2) poor.Add($"Carries {f.RiskShareRatio.Value.ToString("0.#", Us)}× its weight in risk");
        if (f.TaxNote is { Length: > 0 } tn) poor.Add(tn);
        if (f.SectorTiltPts is <= -3) good.Add($"Fills a {Math.Abs(f.SectorTiltPts.Value).ToString("0", Us)}-pt gap in {sector}");
        if (f.Held && f.WeightPct is > 0 and <= 5 && f.SectorTiltPts is null or < 5) good.Add("Sized sensibly");
        if (poor.Count > 0) return new FitResult("Poor", poor);
        if (good.Count > 0) return new FitResult("Good", good);
        return new FitResult("OK", [f.SectorTiltPts is { } t ? $"{sector} is about at the S&P's weight in what you hold ({t.ToString("+0;-0", Us)} pts)" : "No gap or overlap to speak of"]);
    }
}
