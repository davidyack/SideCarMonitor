namespace SideCarTasks.Retirement;

/// <summary>Small deterministic RNG (xoshiro256**, seeded by SplitMix64), so a seed gives the same paths on every
/// machine and .NET version.</summary>
public struct Rng
{
    private ulong _s0, _s1, _s2, _s3;
    private double _spare;
    private bool _hasSpare;

    public Rng(ulong seed)
    {
        ulong Next(ref ulong x) { x += 0x9E3779B97F4A7C15UL; var z = x; z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL; z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL; return z ^ (z >> 31); }
        var sm = seed;
        _s0 = Next(ref sm); _s1 = Next(ref sm); _s2 = Next(ref sm); _s3 = Next(ref sm);
        _spare = 0; _hasSpare = false;
    }

    private static ulong Rotl(ulong x, int k) => (x << k) | (x >> (64 - k));

    public ulong NextULong()
    {
        var result = Rotl(_s1 * 5, 7) * 9;
        var t = _s1 << 17;
        _s2 ^= _s0; _s3 ^= _s1; _s1 ^= _s2; _s0 ^= _s3; _s2 ^= t; _s3 = Rotl(_s3, 45);
        return result;
    }

    /// <summary>Uniform in (0, 1).</summary>
    public double NextDouble() => ((NextULong() >> 11) + 0.5) * (1.0 / 9007199254740992.0);

    public int Next(int maxExclusive) => (int)(NextDouble() * maxExclusive);

    public double Normal()
    {
        if (_hasSpare) { _hasSpare = false; return _spare; }
        var u = NextDouble(); var v = NextDouble();
        var r = Math.Sqrt(-2 * Math.Log(u));
        _spare = r * Math.Sin(2 * Math.PI * v); _hasSpare = true;
        return r * Math.Cos(2 * Math.PI * v);
    }
}

/// <summary>
/// Return generators and the Monte Carlo runner. Parametric: correlated lognormal annual returns per asset class
/// (Cholesky of the correlation matrix), optionally with fat tails (Student-t shocks scaled to unit variance), and
/// AR(1) stochastic inflation; Student-t shocks are capped at ±5 standard deviations so one draw can't produce a
/// return no market has ever had. Historical: a stationary block bootstrap (Politis-Romano 1994) of the 1928-2025 years:
/// blocks of consecutive real years with a random length averaging <see cref="MeanBlockYears"/> years, a new block at a
/// random year when a block ends or history runs out (never wrapping 2025 into 1928, which would invent a sequence),
/// each year keeping its own stocks, bonds, bills and CPI together. Stocks = S&P 500, bonds = the average of the 10-year
/// Treasury and Baa corporate returns, cash = T-bills, inflation = CPI. Every path has its own seed (base seed + path
/// index), so results don't depend on thread scheduling. <see cref="Rolling"/> is the separate deterministic view of
/// every actual historical start year.
/// </summary>
public static class MonteCarlo
{
    public const ulong DefaultSeed = 20261206;
    /// <summary>Mean block length of the stationary bootstrap (years): long enough to keep multi-year bear markets and
    /// inflation regimes, short enough to mix eras.</summary>
    public const double MeanBlockYears = 7;
    /// <summary>Cap on a fat-tailed shock, in standard deviations.</summary>
    public const double MaxShock = 5;

    /// <summary>The deterministic base case: each class at its median (geometric) return, inflation at its mean.</summary>
    public static ReturnPath Expected(Household h)
    {
        var p = new ReturnPath(h.Years);
        for (var t = 0; t < h.Years; t++)
        {
            for (var k = 0; k < 4; k++) p.R[t * 4 + k] = Math.Exp(MuLog(h.Mean[k], h.Vol[k])) - 1;
            p.Inflation[t] = h.InflMean;
        }
        return p;
    }

    private static double SigLog(double m, double v) => Math.Sqrt(Math.Log(1 + v * v / ((1 + m) * (1 + m))));
    private static double MuLog(double m, double v) { var s = SigLog(m, v); return Math.Log(1 + m) - s * s / 2; }

    /// <summary>Lower-triangular Cholesky factor of a correlation matrix.</summary>
    public static double[,] Cholesky(double[][] c)
    {
        var n = c.Length;
        var l = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j <= i; j++)
            {
                var sum = c[i][j];
                for (var k = 0; k < j; k++) sum -= l[i, k] * l[j, k];
                l[i, j] = i == j ? Math.Sqrt(Math.Max(sum, 1e-12)) : sum / l[j, j];
            }
        return l;
    }

    public static void Parametric(Household h, ref Rng rng, ReturnPath p, double[,] chol)
    {
        Span<double> z = stackalloc double[4];
        Span<double> e = stackalloc double[4];
        var df = h.FatTailDf;
        var tScale = df > 2 ? Math.Sqrt((df - 2.0) / df) : 1;
        var infl = h.InflMean;
        var innov = h.InflVol * Math.Sqrt(Math.Max(0, 1 - h.InflPersist * h.InflPersist));
        for (var t = 0; t < p.Years; t++)
        {
            double chi = 1;
            if (h.FatTails && df > 2)
            {
                double c = 0;
                for (var k = 0; k < df; k++) { var n = rng.Normal(); c += n * n; }
                chi = Math.Sqrt(c / df);
            }
            for (var k = 0; k < 4; k++) z[k] = Math.Clamp(rng.Normal() / (h.FatTails && df > 2 ? chi / tScale : 1), -MaxShock, MaxShock);
            for (var i = 0; i < 4; i++) { double s = 0; for (var j = 0; j <= i; j++) s += chol[i, j] * z[j]; e[i] = s; }
            for (var k = 0; k < 4; k++)
            {
                var sl = SigLog(h.Mean[k], h.Vol[k]);
                p.R[t * 4 + k] = Math.Exp(MuLog(h.Mean[k], h.Vol[k]) + sl * e[k]) - 1;
            }
            infl = h.InflMean + h.InflPersist * (infl - h.InflMean) + innov * rng.Normal();
            p.Inflation[t] = Math.Clamp(infl, -0.03, 0.15);
        }
    }

    /// <summary>One historical bootstrap path. With <paramref name="startYear"/>: that year's actual sequence (no new
    /// blocks), continuing at random years only if history runs out.</summary>
    public static void Historical(Household h, ref Rng rng, ReturnPath p, int? startYear = null)
    {
        var hist = Tables.History;
        var n = hist.Count;
        var fixedStart = startYear is { } y ? Math.Max(0, IndexOf(hist, y)) : -1;
        var s = fixedStart >= 0 ? fixedStart : rng.Next(n);
        var pNew = 1 / MeanBlockYears;
        for (var t = 0; t < p.Years; t++)
        {
            if (t > 0)
            {
                // A new block when this one ends (probability 1/L each year) or when history runs out.
                if (s + 1 >= n || (fixedStart < 0 && rng.NextDouble() < pNew)) s = rng.Next(n);
                else s++;
            }
            Set(p, t, hist[s], h.ReturnAdjust);
        }
    }

    private static int IndexOf(IReadOnlyList<HistoryYear> hist, int year)
    {
        for (var i = 0; i < hist.Count; i++) if (hist[i].Year == year) return i;
        return -1;
    }

    private static void Set(ReturnPath p, int t, HistoryYear x, double adj)
    {
        p.R[t * 4] = x.Stocks + adj;
        p.R[t * 4 + 1] = x.Stocks + adj;
        p.R[t * 4 + 2] = (x.Bonds + x.Baa) / 2 + adj;
        p.R[t * 4 + 3] = x.Bills;
        p.Inflation[t] = x.Cpi;
    }

    /// <summary>Historical sequence starting in <paramref name="historyYear"/> from the primary's retirement year on;
    /// years before retirement, and years after 2025 (history doesn't wrap), use the expected returns.</summary>
    public static ReturnPath HistoricalFromRetirement(Household h, int historyYear) =>
        HistoricalFrom(h, historyYear, Math.Max(0, h.PrimaryRetireYear - h.StartYear));

    /// <summary>The actual history from <paramref name="historyYear"/> laid onto plan years from <paramref name="fromT"/>;
    /// other years use the base-case returns.</summary>
    public static ReturnPath HistoricalFrom(Household h, int historyYear, int fromT)
    {
        var p = Expected(h);
        var hist = Tables.History;
        var idx = IndexOf(hist, historyYear);
        if (idx < 0) return p;
        for (var t = fromT; t < h.Years && idx + t - fromT < hist.Count; t++)
            Set(p, t, hist[idx + t - fromT], h.ReturnAdjust);
        return p;
    }

    /// <summary>Rolling historical periods: the plan run deterministically once for every start year whose retirement
    /// years get at least <paramref name="minHistoryYears"/> of actual history (from the primary's retirement; later
    /// years use the base case). Returns (start year, result) for each.</summary>
    public static List<(int Start, PathResult Result)> Rolling(Household h, int minHistoryYears = 30)
    {
        var hist = Tables.History;
        var fromT = Math.Max(0, h.PrimaryRetireYear - h.StartYear);
        var span = Math.Max(1, Math.Min(minHistoryYears, h.Years - fromT));
        var list = new List<(int, PathResult)>();
        for (var i = 0; i + span <= hist.Count; i++)
            list.Add((hist[i].Year, Projection.Run(h, HistoricalFrom(h, hist[i].Year, fromT))));
        return list;
    }

    public sealed class Summary
    {
        public int Paths;
        public double Success;
        public double[] P10 = [], P25 = [], P50 = [], P75 = [], P90 = [];
        public Dictionary<int, double> RuinAges = [];     // primary age at depletion → share of paths
        public double MedianEndReal;
        public double P10EndReal;
        public double MedianLegacyReal;
        public double MinSpendingP10;                     // guardrails: 10th percentile of the lowest spending multiplier
        public double MedianAvgSpendingReal;
    }

    /// <summary>Runs <paramref name="paths"/> lives. <paramref name="historical"/> picks the bootstrap.</summary>
    public static Summary Run(Household h, int paths, bool historical, ulong seed = DefaultSeed, bool bands = true)
    {
        var chol = Cholesky(h.Corr);
        var results = new PathResult[paths];
        Parallel.For(0, paths, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, () => new ReturnPath(h.Years), (i, _, path) =>
        {
            var rng = new Rng(seed + (ulong)i * 0x9E3779B97F4A7C15UL);
            if (historical) Historical(h, ref rng, path); else Parametric(h, ref rng, path, chol);
            results[i] = Projection.Run(h, path, record: false, keepWealth: bands);
            return path;
        }, _ => { });
        return Summarize(h, results, bands);
    }

    private static Summary Summarize(Household h, PathResult[] results, bool bands)
    {
        var n = results.Length;
        var s = new Summary { Paths = n, Success = results.Count(r => r.Success) / (double)n };
        if (bands)
        {
            var years = h.Years;
            s.P10 = new double[years]; s.P25 = new double[years]; s.P50 = new double[years]; s.P75 = new double[years]; s.P90 = new double[years];
            var col = new double[n];
            for (var t = 0; t < years; t++)
            {
                for (var i = 0; i < n; i++) col[i] = results[i].WealthReal is { } w && t < w.Length ? w[t] : 0;
                Array.Sort(col);
                s.P10[t] = Pct(col, 0.10); s.P25[t] = Pct(col, 0.25); s.P50[t] = Pct(col, 0.50); s.P75[t] = Pct(col, 0.75); s.P90[t] = Pct(col, 0.90);
            }
        }
        foreach (var g in results.Where(r => !r.Success).GroupBy(r => r.RuinAge))
            s.RuinAges[g.Key] = g.Count() / (double)n;
        var ends = results.Select(r => r.EndLiquidReal).OrderBy(x => x).ToArray();
        s.MedianEndReal = Pct(ends, 0.5);
        s.P10EndReal = Pct(ends, 0.1);
        s.MedianLegacyReal = Pct(results.Select(r => r.LegacyAfterTaxReal).OrderBy(x => x).ToArray(), 0.5);
        s.MinSpendingP10 = Pct(results.Select(r => r.MinSpendingMultiplier).OrderBy(x => x).ToArray(), 0.1);
        s.MedianAvgSpendingReal = Pct(results.Select(r => r.AvgSpendingReal).OrderBy(x => x).ToArray(), 0.5);
        return s;
    }

    public static double Pct(double[] sorted, double q)
    {
        if (sorted.Length == 0) return 0;
        var pos = q * (sorted.Length - 1);
        var lo = (int)Math.Floor(pos);
        var hi = Math.Min(sorted.Length - 1, lo + 1);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }

    /// <summary>Success rate only (no bands), for searches.</summary>
    public static double SuccessRate(Household h, int paths, bool historical, ulong seed = DefaultSeed) => Run(h, paths, historical, seed, bands: false).Success;
}
