namespace SideCarTasks;

/// <summary>One priced holding for the risk model. <see cref="Closes"/> are its daily closes (oldest first); cash and
/// CDs have none and count as zero volatility. <see cref="Value"/> is only used for weights (never shown).</summary>
public sealed record RiskAsset(string Symbol, string Kind, string Group, decimal Value, IReadOnlyList<(DateOnly Date, decimal Close)> Closes,
    string? Cluster = null, string? ProxyFor = null);

/// <summary>The model's input: every holding (merged across accounts) and SPY's closes for betas.</summary>
public sealed record RiskInput(IReadOnlyList<RiskAsset> Assets, IReadOnlyList<(DateOnly Date, decimal Close)> Spy, DateOnly Today, int LookbackDays = 365);

/// <summary>One position's risk (all fractions in percent): weight, annual volatility, beta to SPY, equity-equivalent
/// exposure (weight × beta), marginal contribution (d σp / d w, in vol points per 100% of weight), its share of the
/// portfolio's variance (w·(Σw) / σp²), downside deviation and 1-year max drawdown.</summary>
public sealed record PositionRisk(string Symbol, string Group, string? Cluster, double Weight, double Vol, double? Beta, double EquityEquivalent,
    double Marginal, double RiskShare, double DownsideDev, double MaxDrawdown, bool ZeroVol, string? ProxyFor);

public sealed record GroupRisk(string Name, double Weight, double RiskShare);

/// <summary>Portfolio risk in percent: volatility, beta, equity-equivalent % (Σ weight × beta), 1-year 95% VaR / CVaR
/// (parametric, zero mean), diversification ratio (Σ wσ / σp), effective number of bets (1 / Σ share²), by group and
/// cluster, and holdings left out (no usable history).</summary>
public sealed record RiskResult(double Vol, double Beta, double EquityEquivalentPct, double Var95, double Cvar95, double DiversificationRatio,
    double EffectiveBets, IReadOnlyList<PositionRisk> Positions, IReadOnlyList<GroupRisk> Groups, IReadOnlyList<GroupRisk> Clusters,
    IReadOnlyList<string> Excluded, int Observations, double Shrinkage);

/// <summary>The risk target band (annual volatility %) and where it came from.</summary>
public sealed record RiskTarget(double Low, double High, string Source, string Label);

/// <summary>
/// Risk, position by position (pure, unit tested): a covariance matrix of daily log returns over the lookback (1 year
/// by default), shrunk toward constant correlation with the Ledoit-Wolf (2004) optimal intensity so it stays stable with
/// many holdings and ~250 days; per-position volatility, beta, equity-equivalent exposure, marginal and percentage
/// contribution to risk, downside deviation, max drawdown; portfolio volatility, beta, equity-equivalent %, VaR/CVaR,
/// diversification ratio and effective number of bets; grouped by asset class and cluster. Cash and CDs have zero
/// volatility. Everything is a percentage: no dollar amount leaves this class.
/// </summary>
public static class RiskBudget
{
    public const int MinObservations = 60;
    private const double Z95 = 1.6448536269514722;
    /// <summary>φ(z95) / 0.05: CVaR multiplier for a normal distribution.</summary>
    private const double Cvar95Factor = 2.0627128075074;

    /// <summary>The fitted model: kept so what-ifs (a different weight for one holding) reuse the same covariance.</summary>
    public sealed class Model
    {
        public required string[] Symbols { get; init; }
        public required double[] Weights { get; init; }
        /// <summary>Annualized covariance (shrunk).</summary>
        public required double[,] Cov { get; init; }
        public required double?[] Betas { get; init; }
        public required double[] Downside { get; init; }
        public required double[] Drawdown { get; init; }
        public required RiskAsset[] Assets { get; init; }
        public required List<string> Excluded { get; init; }
        public int Observations { get; init; }
        public double Shrinkage { get; init; }

        public int IndexOf(string symbol) => Array.FindIndex(Symbols, s => s.Equals(symbol, StringComparison.OrdinalIgnoreCase));

        /// <summary>Annual volatility (fraction) of weights <paramref name="w"/>.</summary>
        public double Vol(double[] w) => Math.Sqrt(Math.Max(0, Quad(w)));

        public double Quad(double[] w)
        {
            var n = w.Length;
            double s = 0;
            for (var i = 0; i < n; i++)
            {
                if (w[i] == 0) continue;
                for (var j = 0; j < n; j++) s += w[i] * Cov[i, j] * w[j];
            }
            return s;
        }

        /// <summary>Weights after the holding's value is scaled by <paramref name="factor"/>, the difference held as
        /// zero-volatility cash (the portfolio's size doesn't change).</summary>
        public double[] Scaled(string symbol, double factor)
        {
            var w = (double[])Weights.Clone();
            var i = IndexOf(symbol);
            if (i < 0) return w;
            w[i] *= factor;
            return w;
        }

        public double Beta(double[] w)
        {
            double b = 0;
            for (var i = 0; i < w.Length; i++) b += w[i] * (Betas[i] ?? 0);
            return b;
        }

        /// <summary>Share of the portfolio variance (fraction) that holding <paramref name="i"/> carries under weights <paramref name="w"/>.</summary>
        public double Share(double[] w, int i)
        {
            var q = Quad(w);
            if (q <= 0 || i < 0) return 0;
            double row = 0;
            for (var j = 0; j < w.Length; j++) row += Cov[i, j] * w[j];
            return w[i] * row / q;
        }
    }

    /// <summary>Aligned daily log returns on SPY's trading days within the lookback (forward-filled), per asset.</summary>
    private static (List<DateOnly> Dates, Dictionary<string, double[]> Returns, Dictionary<string, int> RealPoints) Align(RiskInput input)
    {
        var start = input.Today.AddDays(-input.LookbackDays);
        var dates = input.Spy.Where(b => b.Date >= start && b.Date <= input.Today).Select(b => b.Date).Distinct().Order().ToList();
        if (dates.Count < 2)
            dates = input.Assets.SelectMany(a => a.Closes).Select(b => b.Date).Where(d => d >= start && d <= input.Today).Distinct().Order().ToList();
        var returns = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
        var real = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Add(string key, IReadOnlyList<(DateOnly Date, decimal Close)> closes)
        {
            var map = new Dictionary<DateOnly, decimal>();
            foreach (var (d, c) in closes) if (c > 0) map[d] = c;
            var sorted = closes.Where(x => x.Close > 0).OrderBy(x => x.Date).ToList();
            var r = new double[Math.Max(0, dates.Count - 1)];
            var points = 0;
            decimal? prev = sorted.LastOrDefault(x => x.Date < (dates.Count > 0 ? dates[0] : DateOnly.MinValue)).Close is var p0 && p0 > 0 ? p0 : null;
            if (dates.Count > 0 && map.TryGetValue(dates[0], out var first)) prev = first;
            for (var k = 1; k < dates.Count; k++)
            {
                if (map.TryGetValue(dates[k], out var c))
                {
                    if (prev is { } pv && pv > 0) { r[k - 1] = Math.Log((double)(c / pv)); points++; }
                    prev = c;
                }
            }
            returns[key] = r;
            real[key] = points;
        }
        foreach (var a in input.Assets) if (a.Closes.Count > 0) Add(a.Symbol, a.Closes);
        Add("\u0001SPY", input.Spy);
        return (dates, returns, real);
    }

    /// <summary>Fits the model. Assets with history shorter than <see cref="MinObservations"/> returns are left out
    /// (listed in Excluded), except cash and CDs which are kept at zero volatility.</summary>
    public static Model Fit(RiskInput input)
    {
        var (dates, returns, real) = Align(input);
        var t = Math.Max(0, dates.Count - 1);
        var excluded = new List<string>();
        var keep = new List<RiskAsset>();
        foreach (var a in input.Assets.Where(a => a.Value > 0))
        {
            var zero = IsZeroVol(a);
            if (zero) { keep.Add(a); continue; }
            if (t >= MinObservations && real.GetValueOrDefault(a.Symbol) >= MinObservations) keep.Add(a);
            else excluded.Add(a.Symbol);
        }
        var total = keep.Sum(a => a.Value);
        var n = keep.Count;
        var w = keep.Select(a => total > 0 ? (double)(a.Value / total) : 0).ToArray();
        var risky = Enumerable.Range(0, n).Where(i => !IsZeroVol(keep[i])).ToList();
        var cov = new double[n, n];
        double delta = 0;
        if (risky.Count > 0 && t >= 2)
        {
            var m = risky.Count;
            var x = new double[t, m];
            for (var j = 0; j < m; j++)
            {
                var r = returns[keep[risky[j]].Symbol];
                var mean = r.Average();
                for (var k = 0; k < t; k++) x[k, j] = r[k] - mean;
            }
            var (shrunk, d) = LedoitWolfConstantCorrelation(x);
            delta = d;
            for (var a = 0; a < m; a++)
                for (var b = 0; b < m; b++) cov[risky[a], risky[b]] = shrunk[a, b] * 252.0;
        }
        var spy = returns.GetValueOrDefault("\u0001SPY") ?? [];
        var spyVar = Variance(spy);
        var betas = new double?[n];
        var downside = new double[n];
        var dd = new double[n];
        for (var i = 0; i < n; i++)
        {
            if (IsZeroVol(keep[i])) { betas[i] = 0; continue; }
            var r = returns[keep[i].Symbol];
            betas[i] = spyVar > 0 && spy.Length == r.Length ? Covariance(r, spy) / spyVar : null;
            downside[i] = Math.Sqrt(r.Select(v => v < 0 ? v * v : 0).DefaultIfEmpty(0).Average() * 252.0);
            dd[i] = MaxDrawdown(keep[i].Closes.Where(c => c.Date >= input.Today.AddDays(-365)).Select(c => c.Close).ToList());
        }
        return new Model
        {
            Symbols = keep.Select(a => a.Symbol).ToArray(), Weights = w, Cov = cov, Betas = betas, Downside = downside, Drawdown = dd,
            Assets = keep.ToArray(), Excluded = excluded, Observations = t, Shrinkage = delta,
        };
    }

    public static bool IsZeroVol(RiskAsset a) => a.Kind is HoldingKinds.Cash or HoldingKinds.Fixed || (a.Closes.Count == 0 && a.Kind != HoldingKinds.Stock && a.Kind != HoldingKinds.Other);

    /// <summary>Computes everything the panel shows.</summary>
    public static RiskResult Compute(RiskInput input) => Summarize(Fit(input));

    public static RiskResult Summarize(Model m)
    {
        var w = m.Weights;
        var n = w.Length;
        var q = m.Quad(w);
        var vol = Math.Sqrt(Math.Max(0, q));
        var positions = new List<PositionRisk>();
        double sumWs = 0, enbDen = 0;
        for (var i = 0; i < n; i++)
        {
            double row = 0;
            for (var j = 0; j < n; j++) row += m.Cov[i, j] * w[j];
            var share = q > 0 ? w[i] * row / q : 0;
            var sig = Math.Sqrt(Math.Max(0, m.Cov[i, i]));
            sumWs += w[i] * sig;
            enbDen += share * share;
            var a = m.Assets[i];
            positions.Add(new PositionRisk(a.Symbol, a.Group, a.Cluster, Math.Round(w[i] * 100, 2), Math.Round(sig * 100, 1),
                m.Betas[i] is { } b ? Math.Round(b, 2) : null, Math.Round(w[i] * (m.Betas[i] ?? 0) * 100, 2),
                vol > 0 ? Math.Round(row / vol * 100, 2) : 0, Math.Round(share * 100, 2), Math.Round(m.Downside[i] * 100, 1),
                Math.Round(m.Drawdown[i] * 100, 1), IsZeroVol(a), a.ProxyFor));
        }
        var beta = m.Beta(w);
        List<GroupRisk> By(Func<PositionRisk, string?> key) => positions.Where(p => key(p) is not null).GroupBy(p => key(p)!)
            .Select(g => new GroupRisk(g.Key, Math.Round(g.Sum(p => p.Weight), 1), Math.Round(g.Sum(p => p.RiskShare), 1)))
            .OrderByDescending(g => g.RiskShare).ThenByDescending(g => g.Weight).ToList();
        return new RiskResult(Math.Round(vol * 100, 2), Math.Round(beta, 2), Math.Round(beta * 100, 1), Math.Round(Z95 * vol * 100, 1),
            Math.Round(Cvar95Factor * vol * 100, 1), vol > 0 ? Math.Round(sumWs / vol, 2) : 1, enbDen > 0 ? Math.Round(1 / enbDen, 1) : 0,
            positions.OrderByDescending(p => p.RiskShare).ThenByDescending(p => p.Weight).ToList(), By(p => p.Group), By(p => p.Cluster),
            m.Excluded, m.Observations, Math.Round(m.Shrinkage, 3));
    }

    /// <summary>
    /// Ledoit &amp; Wolf (2004) "Honey, I shrunk the sample covariance matrix": the sample covariance of demeaned returns
    /// <paramref name="x"/> (T × N) shrunk toward the constant-correlation target with the optimal intensity δ in [0, 1].
    /// </summary>
    public static (double[,] Cov, double Delta) LedoitWolfConstantCorrelation(double[,] x)
    {
        var t = x.GetLength(0);
        var n = x.GetLength(1);
        var s = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = i; j < n; j++)
            {
                double acc = 0;
                for (var k = 0; k < t; k++) acc += x[k, i] * x[k, j];
                s[i, j] = s[j, i] = acc / t;
            }
        if (n == 1 || t < 2) return (s, 0);
        var sd = new double[n];
        for (var i = 0; i < n; i++) sd[i] = Math.Sqrt(Math.Max(0, s[i, i]));
        double rsum = 0;
        var pairs = 0;
        for (var i = 0; i < n; i++)
            for (var j = i + 1; j < n; j++)
            {
                if (sd[i] > 0 && sd[j] > 0) { rsum += s[i, j] / (sd[i] * sd[j]); pairs++; }
            }
        var rbar = pairs > 0 ? rsum / pairs : 0;
        var f = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++) f[i, j] = i == j ? s[i, i] : rbar * sd[i] * sd[j];
        // pi: sum of asymptotic variances of the sample covariances; rho: of the target's covariance with them.
        double pi = 0, rho = 0, gamma = 0;
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
            {
                double p = 0;
                for (var k = 0; k < t; k++) { var y = x[k, i] * x[k, j] - s[i, j]; p += y * y; }
                pi += p / t;
                gamma += (f[i, j] - s[i, j]) * (f[i, j] - s[i, j]);
            }
        for (var i = 0; i < n; i++)
        {
            double pii = 0;
            for (var k = 0; k < t; k++) { var y = x[k, i] * x[k, i] - s[i, i]; pii += y * y; }
            rho += pii / t;
        }
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
            {
                if (i == j || sd[i] <= 0 || sd[j] <= 0) continue;
                double thii = 0, thjj = 0;
                for (var k = 0; k < t; k++)
                {
                    var cij = x[k, i] * x[k, j] - s[i, j];
                    thii += (x[k, i] * x[k, i] - s[i, i]) * cij;
                    thjj += (x[k, j] * x[k, j] - s[j, j]) * cij;
                }
                thii /= t;
                thjj /= t;
                rho += rbar / 2 * (sd[j] / sd[i] * thii + sd[i] / sd[j] * thjj);
            }
        var delta = gamma > 0 ? Math.Clamp((pi - rho) / gamma / t, 0, 1) : 1;
        var c = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++) c[i, j] = delta * f[i, j] + (1 - delta) * s[i, j];
        return (c, delta);
    }

    private static double Variance(double[] r)
    {
        if (r.Length < 2) return 0;
        var m = r.Average();
        return r.Sum(v => (v - m) * (v - m)) / r.Length;
    }

    private static double Covariance(double[] a, double[] b)
    {
        var n = Math.Min(a.Length, b.Length);
        if (n < 2) return 0;
        double ma = 0, mb = 0;
        for (var i = 0; i < n; i++) { ma += a[i]; mb += b[i]; }
        ma /= n; mb /= n;
        double s = 0;
        for (var i = 0; i < n; i++) s += (a[i] - ma) * (b[i] - mb);
        return s / n;
    }

    /// <summary>Largest peak-to-trough fall (fraction, ≥ 0) of a price series.</summary>
    public static double MaxDrawdown(IReadOnlyList<decimal> closes)
    {
        double peak = 0, worst = 0;
        foreach (var c in closes)
        {
            var v = (double)c;
            if (v > peak) peak = v;
            if (peak > 0) worst = Math.Max(worst, (peak - v) / peak);
        }
        return worst;
    }

    // ---- Targets ----

    public static readonly (string Id, string Label, double Low, double High)[] Tolerances =
    [
        ("conservative", "Conservative", 6, 8), ("moderate", "Moderate", 9, 11), ("growth", "Growth", 12, 15),
    ];

    /// <summary>The user's tolerance setting as a band (moderate when unknown).</summary>
    public static RiskTarget FromTolerance(string? tolerance)
    {
        var t = Tolerances.FirstOrDefault(x => x.Id.Equals(tolerance?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (t.Id is null) t = Tolerances[1];
        return new RiskTarget(t.Low, t.High, "tolerance", $"{t.Label} ({t.Low:0}–{t.High:0}% volatility)");
    }

    /// <summary>
    /// The band the retirement plan can carry: the volatility of its glide-path mix this year (stocks ~16%, bonds/cash
    /// ~4% a year, typical long-run figures), ±1.5 points, shifted up a point when the plan's success is ≥ 90% (room to
    /// take more) and down a point under 75% (less room for a bad sequence).
    /// </summary>
    public static RiskTarget FromPlan(double stockPct, double success)
    {
        var s = Math.Clamp(stockPct, 0, 100) / 100.0;
        var mid = s * 16 + (1 - s) * 4;
        var shift = success >= 0.9 ? 1 : success < 0.75 ? -1 : 0;
        var lo = Math.Max(2, Math.Round(mid - 1.5 + shift, 1));
        var hi = Math.Round(mid + 1.5 + shift, 1);
        return new RiskTarget(lo, hi, "plan", $"your plan: ~{stockPct:0}% stocks this year, {success * 100:0}% success → {lo:0.#}–{hi:0.#}% volatility");
    }

    /// <summary>Positions whose share of risk is far above their share of the money: risk share ≥ 2× weight and ≥ 8%
    /// of the portfolio's risk (zero-vol holdings never).</summary>
    public static IReadOnlyList<PositionRisk> RiskHogs(RiskResult r) =>
        r.Positions.Where(p => !p.ZeroVol && p.RiskShare >= 8 && p.RiskShare >= 2 * Math.Max(0.1, p.Weight)).ToList();

    /// <summary>One-line comparison of nominal stock % with the beta-adjusted (equity-equivalent) exposure.</summary>
    public static string EquityLens(decimal nominalStockPct, double equityEquivalentPct)
    {
        var gap = equityEquivalentPct - (double)nominalStockPct;
        var n = $"{nominalStockPct:0}% in stocks";
        if (Math.Abs(gap) < 4) return $"{n}, and beta-adjusted equity exposure is about the same ({equityEquivalentPct:0}%).";
        return gap < 0
            ? $"{n}, but beta-adjusted equity exposure is only {equityEquivalentPct:0}%: your stocks are low-beta (dividend, utility or defensive names move less than the market)."
            : $"{n}, but beta-adjusted equity exposure is {equityEquivalentPct:0}%: high-beta names make it behave like more stock than the label says.";
    }
}
