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
/// AR(1) stochastic inflation. Historical: a block bootstrap of 1928-2025 years that keeps the sequence (a random start
/// year, then consecutive years, wrapping), stocks = S&P 500, bonds = the average of the 10-year Treasury and Baa
/// corporate returns, cash = T-bills, inflation = CPI. Every path has its own seed (base seed + path index), so results
/// don't depend on thread scheduling.
/// </summary>
public static class MonteCarlo
{
    public const ulong DefaultSeed = 20261206;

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
            for (var k = 0; k < 4; k++) z[k] = rng.Normal() / (h.FatTails && df > 2 ? chi / tScale : 1);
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

    public static void Historical(Household h, ref Rng rng, ReturnPath p, int? startYear = null)
    {
        var hist = Tables.History;
        var n = hist.Count;
        var s = startYear is { } y ? Math.Max(0, hist.ToList().FindIndex(x => x.Year == y)) : rng.Next(n);
        for (var t = 0; t < p.Years; t++)
        {
            var x = hist[(s + t) % n];
            var adj = h.ReturnAdjust;
            p.R[t * 4] = x.Stocks + adj;
            p.R[t * 4 + 1] = x.Stocks + adj;
            p.R[t * 4 + 2] = (x.Bonds + x.Baa) / 2 + adj;
            p.R[t * 4 + 3] = x.Bills;
            p.Inflation[t] = x.Cpi;
        }
    }

    /// <summary>Historical sequence starting in <paramref name="historyYear"/> from the primary's retirement year on;
    /// years before retirement use the expected returns.</summary>
    public static ReturnPath HistoricalFromRetirement(Household h, int historyYear)
    {
        var p = Expected(h);
        var hist = Tables.History;
        var idx = hist.ToList().FindIndex(x => x.Year == historyYear);
        if (idx < 0) return p;
        var start = Math.Max(0, h.PrimaryRetireYear - h.StartYear);
        for (var t = start; t < h.Years; t++)
        {
            var x = hist[(idx + t - start) % hist.Count];
            p.R[t * 4] = x.Stocks; p.R[t * 4 + 1] = x.Stocks; p.R[t * 4 + 2] = (x.Bonds + x.Baa) / 2; p.R[t * 4 + 3] = x.Bills;
            p.Inflation[t] = x.Cpi;
        }
        return p;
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
