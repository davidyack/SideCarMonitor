using System.Globalization;

namespace SideCarTasks;

/// <summary>Tax rates (fractions, federal + state) used for realized gains; <see cref="FromPlan"/> when they come from
/// the retirement plan's marginal rate, else typical assumed rates (labelled).</summary>
public sealed record TaxRates(double ShortTerm, double LongTerm, bool FromPlan, string Note)
{
    /// <summary>Assumed rates when there's no plan: 24% federal ordinary / 15% long-term, plus Colorado's 4.4%.</summary>
    public static TaxRates Assumed { get; } = new(0.284, 0.194, false, "assumed 24% + 4.4% CO short-term, 15% + 4.4% CO long-term");

    /// <summary>From the plan's true marginal rate on ordinary income (federal + state) and its federal bracket: the
    /// long-term rate is 0 / 15 / 20% by bracket (+3.8% NIIT from the 32% bracket up) plus the state's flat rate.</summary>
    public static TaxRates FromMarginal(double marginal, double bracket, double stateRate = 0.044)
    {
        var b = bracket > 1 ? bracket / 100 : bracket;
        var ltFed = b <= 0.12 ? 0.0 : b >= 0.37 ? 0.20 : 0.15;
        var niit = b >= 0.32 ? 0.038 : 0.0;
        var st = marginal > 1 ? marginal / 100 : marginal;
        return new TaxRates(Math.Round(st, 4), Math.Round(ltFed + niit + stateRate, 4), true,
            $"your plan: {st * 100:0.#}% on ordinary income, {(ltFed + niit + stateRate) * 100:0.#}% long-term (federal {ltFed * 100:0}%{(niit > 0 ? " + 3.8% NIIT" : "")} + state)");
    }
}

/// <summary>Everything the scenario engine needs for one holding. Account / overall values are only used for weights.</summary>
public sealed record ScenarioInput
{
    public string Symbol { get; init; } = "";
    public decimal Price { get; init; }
    public decimal Shares { get; init; }
    /// <summary>Total cost basis of the position (null = unknown).</summary>
    public decimal? CostBasis { get; init; }
    public DateOnly? Acquired { get; init; }
    /// <summary>taxable, pretax, roth, hsa, cash or null (unknown: tax shown "if taxable").</summary>
    public string? TaxType { get; init; }
    /// <summary>True for an individual stock (concentration flags); false for a fund.</summary>
    public bool Single { get; init; } = true;
    public decimal AccountValue { get; init; }
    public decimal OverallValue { get; init; }
    /// <summary>About a year of daily closes, oldest first.</summary>
    public IReadOnlyList<(DateOnly Date, decimal Close)> Daily { get; init; } = [];
    /// <summary>Up to 5 years of weekly closes (for longer volatility and the drawdown analogs).</summary>
    public IReadOnlyList<(DateOnly Date, decimal Close)> Weekly { get; init; } = [];
    public decimal? Week52High { get; init; }
    /// <summary>Annual regular dividend per share.</summary>
    public decimal AnnualDividend { get; init; }
    /// <summary>What cash earns now (percent).</summary>
    public decimal CashYield { get; init; } = 3.5m;
    public TaxRates Rates { get; init; } = TaxRates.Assumed;
    /// <summary>The portfolio risk model (for each action's effect on portfolio volatility and risk share), when fitted.</summary>
    public RiskBudget.Model? Risk { get; init; }
    public DateOnly Today { get; init; }
    public int Paths { get; init; } = 4000;
    public int Seed { get; init; } = 17;
    /// <summary>Custom size as a multiple of today's shares (0 = exit, 1 = hold, 2 = double), null for none.</summary>
    public double? Custom { get; init; }
}

/// <summary>The one-year price distribution for the stock (shared by every action: a position is linear in shares).</summary>
public sealed record ScenarioDistribution(double AnnualVol, double ExpectedReturn, double OwnReturn, decimal P5, decimal P10, decimal P50, decimal P90,
    double ProbLoss, double ExpectedMaxDrawdown, double TrendMedian, int Observations, string Basis);

/// <summary>One action's outcome. Money is per position: cash raised (+) or needed (−), realized gain and its estimated
/// tax, income change, 1-year P10/P50/P90 of the position plus the cash moved (at the cash yield), $ at risk (95% VaR),
/// expected max drawdown in $, and the portfolio's volatility / this holding's share of risk afterwards.</summary>
public sealed record ScenarioAction(string Id, string Label, double Multiplier, decimal NewShares, decimal SharesDelta, decimal CashDelta, decimal NewValue,
    double WeightAccount, double WeightOverall, string? Concentration, decimal? RealizedGain, string Term, decimal? Tax, string TaxNote,
    decimal IncomeChange, decimal CashIncome, decimal P10, decimal P50, decimal P90, decimal PositionP10, decimal PositionP50, decimal PositionP90,
    double ProbLoss, decimal Var95, decimal ExpectedMaxDrawdown, double? PortfolioVol, double? RiskShare, double? PortfolioBeta);

/// <summary>After past drawdowns of at least <see cref="Threshold"/>% from the 52-week high: what the stock did next.</summary>
public sealed record AnalogHorizon(string Label, int Count, double? Median, double? Worst, double? Best, double? PctPositive);
public sealed record AnalogResult(double Threshold, double CurrentDrawdown, int Episodes, IReadOnlyList<AnalogHorizon> Horizons, string Basis, string Note);

public sealed record ScenarioView(string Action, string Headline, string Text, string Confidence, decimal? AddBelow, decimal? ConfirmAbove);

public sealed record PositionScenarioResult(string Symbol, decimal Price, ScenarioDistribution Distribution, IReadOnlyList<ScenarioAction> Actions, AnalogResult? Analogs,
    ScenarioView Recommendation, double DrawdownPct, bool Downtrend, decimal? Sma50, decimal? Sma200, double? GainPct, IReadOnlyList<string> Notes);

/// <summary>
/// Position scenarios (pure, unit tested): for one holding, what Exit / Trim half / Hold / Add 50% / Double (and a
/// custom size) would do: new shares and weights with a concentration flag, cash raised or needed, realized gain and
/// estimated tax (taxable accounts; "if taxable" when the tax type is unknown; none inside IRAs / Roth / HSA), income
/// change, and a one-year outcome distribution from the stock's own volatility and drift: half the paths lognormal,
/// half a stationary block bootstrap of its own daily returns (fat tails and volatility clustering kept, re-centred
/// on the expected return), with the drift shrunk halfway toward a 7% equity prior because one year's trend is mostly
/// noise. Also P10/P50/P90, chance of loss, expected max drawdown, 95% VaR, each action's effect on portfolio risk
/// (when a <see cref="RiskBudget.Model"/> is given) and historical analogs after similar drawdowns. A rule-based view
/// picks an action. Deterministic for a seed.
/// </summary>
public static class PositionScenarios
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    public const double EquityPrior = 0.07;
    public const int Days = 252;

    public static readonly (string Id, string Label, double Multiplier)[] StandardActions =
    [
        ("exit", "Exit", 0), ("trim", "Trim ½", 0.5), ("hold", "Hold", 1), ("add50", "Add 50%", 1.5), ("double", "Double", 2),
    ];

    public static string LabelFor(string id) => StandardActions.FirstOrDefault(a => a.Id == id).Label ?? (id == "custom" ? "Custom" : id);

    public static List<double> LogReturns(IReadOnlyList<(DateOnly Date, decimal Close)> closes)
    {
        var c = closes.Where(x => x.Close > 0).OrderBy(x => x.Date).Select(x => (double)x.Close).ToList();
        var r = new List<double>(Math.Max(0, c.Count - 1));
        for (var i = 1; i < c.Count; i++) r.Add(Math.Log(c[i] / c[i - 1]));
        return r;
    }

    private static double Std(IReadOnlyList<double> r)
    {
        if (r.Count < 2) return 0;
        var m = r.Average();
        return Math.Sqrt(r.Sum(v => (v - m) * (v - m)) / (r.Count - 1));
    }

    /// <summary>Annual volatility and expected (arithmetic) return estimates: volatility blends 1-year daily and 5-year
    /// weekly when both exist; the return is the stock's own (5-year when available) shrunk halfway to the prior and
    /// clamped to −30%..+40%.</summary>
    public static (double Vol, double Expected, double Own, int Obs) Estimate(ScenarioInput input)
    {
        var d = LogReturns(input.Daily);
        var w = LogReturns(input.Weekly);
        var vd = d.Count >= 20 ? Std(d) * Math.Sqrt(252) : (double?)null;
        var vw = w.Count >= 26 ? Std(w) * Math.Sqrt(52) : (double?)null;
        var vol = vd is { } a && vw is { } b ? (a + b) / 2 : vd ?? vw ?? 0.30;
        double own;
        if (w.Count >= 52) own = Math.Exp(w.Average() * 52) - 1 + 0;
        else if (d.Count >= 20) own = Math.Exp(d.Average() * 252) - 1;
        else own = EquityPrior;
        // Arithmetic ≈ geometric + σ²/2.
        var ownArith = own + vol * vol / 2;
        var expected = Math.Clamp(0.5 * ownArith + 0.5 * EquityPrior, -0.30, 0.40);
        return (Math.Clamp(vol, 0.02, 2.5), expected, own, d.Count);
    }

    /// <summary>Simulates one-year price paths (ratios to today) and returns sorted final ratios, mean max drawdown and
    /// the raw-bootstrap median (the past year's trend repeated).</summary>
    public static (double[] Finals, double MeanMaxDd, double TrendMedian) Simulate(ScenarioInput input, double vol, double expected)
    {
        var rng = new Random(input.Seed);
        var paths = Math.Max(200, input.Paths);
        var mu = Math.Log(1 + expected) - vol * vol / 2;
        var muD = mu / Days;
        var sigD = vol / Math.Sqrt(Days);
        var hist = LogReturns(input.Daily);
        var histMean = hist.Count > 0 ? hist.Average() : 0;
        var demeaned = hist.Select(r => r - histMean).ToArray();
        var useBoot = demeaned.Length >= 60;
        var histSd = Std(demeaned);
        var finals = new double[paths];
        double ddSum = 0;
        for (var p = 0; p < paths; p++)
        {
            var boot = useBoot && p % 2 == 1;
            double logP = 0, peak = 0, worst = 0;
            var idx = rng.Next(Math.Max(1, demeaned.Length));
            for (var t = 0; t < Days; t++)
            {
                double step;
                if (boot)
                {
                    // Stationary bootstrap: continue the block with probability 0.8 (mean block 5 days).
                    if (rng.NextDouble() < 0.2) idx = rng.Next(demeaned.Length); else idx = (idx + 1) % demeaned.Length;
                    // Re-centred on the expected drift; scaled so its volatility matches the blended estimate.
                    step = muD + (histSd > 0 ? demeaned[idx] * (sigD / histSd) : 0);
                }
                else step = muD + sigD * Normal(rng);
                logP += step;
                if (logP > peak) peak = logP;
                var dd = 1 - Math.Exp(logP - peak);
                if (dd > worst) worst = dd;
            }
            finals[p] = Math.Exp(logP);
            ddSum += worst;
        }
        Array.Sort(finals);
        // The trend view: the raw daily returns (with their own drift), resampled.
        double trend = 1;
        if (hist.Count >= 60)
        {
            var tr = new double[400];
            for (var p = 0; p < tr.Length; p++)
            {
                double s = 0;
                for (var t = 0; t < Days; t++) s += hist[rng.Next(hist.Count)];
                tr[p] = Math.Exp(s);
            }
            Array.Sort(tr);
            trend = tr[tr.Length / 2];
        }
        return (finals, ddSum / paths, trend);
    }


    private static double Normal(Random r)
    {
        var u1 = 1.0 - r.NextDouble();
        var u2 = r.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    public static double Quantile(double[] sorted, double q)
    {
        if (sorted.Length == 0) return 1;
        var pos = q * (sorted.Length - 1);
        var lo = (int)Math.Floor(pos);
        var hi = Math.Min(sorted.Length - 1, lo + 1);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }

    /// <summary>Long-term when held more than a year; "unknown" without an acquired date.</summary>
    public static string Term(DateOnly? acquired, DateOnly today) =>
        acquired is not { } a ? "unknown" : today > a.AddYears(1) ? "long" : "short";

    public static PositionScenarioResult Run(ScenarioInput input)
    {
        var notes = new List<string>();
        var (vol, expected, own, obs) = Estimate(input);
        if (obs < 120) notes.Add($"Only {obs} days of price history: the distribution leans on assumptions.");
        var (finals, meanDd, trend) = Simulate(input, vol, expected);
        var price = input.Price;
        decimal Px(double ratio) => Math.Round(price * (decimal)ratio, 2);
        var probLoss = finals.Count(f => f < 1) / (double)finals.Length;
        var dist = new ScenarioDistribution(Math.Round(vol * 100, 1), Math.Round(expected * 100, 1), Math.Round(own * 100, 1),
            Px(Quantile(finals, 0.05)), Px(Quantile(finals, 0.10)), Px(Quantile(finals, 0.5)), Px(Quantile(finals, 0.9)),
            Math.Round(probLoss * 100, 0), Math.Round(meanDd * 100, 1), Math.Round((trend - 1) * 100, 1), obs,
            $"1-year paths from its own history: volatility {vol * 100:0}% a year; expected return {expected * 100:0.#}% (its own {own * 100:0.#}% a year shrunk halfway toward a 7% equity prior); half lognormal, half a block bootstrap of its daily returns");

        var r5 = Quantile(finals, 0.05);
        var r10 = Quantile(finals, 0.10);
        var r50 = Quantile(finals, 0.5);
        var r90 = Quantile(finals, 0.9);
        var avgCost = input.CostBasis is { } cb && input.Shares > 0 ? cb / input.Shares : (decimal?)null;
        var term = Term(input.Acquired, input.Today);
        var y = input.CashYield / 100m;
        var actions = new List<ScenarioAction>();
        var list = StandardActions.ToList();
        if (input.Custom is { } cm && list.All(a => Math.Abs(a.Multiplier - cm) > 1e-9))
            list.Add(("custom", $"Custom {(cm == 0 ? "exit" : cm.ToString("0.##", Us) + "×")}", Math.Clamp(cm, 0, 4)));
        foreach (var (id, label, mult) in list)
        {
            var newShares = Math.Round(input.Shares * (decimal)mult, 4);
            var delta = newShares - input.Shares;
            var cash = -delta * price;
            var newValue = newShares * price;
            var wa = input.AccountValue > 0 ? (double)(newValue / input.AccountValue * 100m) : 0;
            var wo = input.OverallValue > 0 ? (double)(newValue / input.OverallValue * 100m) : 0;
            string? conc = null;
            if (input.Single && mult > 0)
                conc = wa >= 20 || wo >= 10 ? "Very concentrated" : wa > 10 || wo > 5 ? "Concentrated" : null;
            decimal? gain = null, tax = null;
            var taxNote = "";
            if (delta < 0)
            {
                if (avgCost is { } ac)
                {
                    gain = Math.Round(-delta * (price - ac), 2);
                    var rate = (decimal)(term == "short" ? input.Rates.ShortTerm : input.Rates.LongTerm);
                    switch (input.TaxType)
                    {
                        case "pretax" or "roth" or "hsa":
                            tax = 0; taxNote = $"No tax inside a {(input.TaxType == "pretax" ? "pre-tax IRA/401(k)" : input.TaxType == "roth" ? "Roth" : "HSA")}"; break;
                        default:
                            tax = Math.Round(gain.Value * rate, 0);
                            taxNote = (gain < 0 ? $"Loss saves about {Money(-tax.Value)}" : $"About {Money(tax.Value)}") +
                                      $" at {rate * 100:0.#}% ({(term == "unknown" ? "term unknown, long-term rate used" : term + "-term")})" +
                                      (input.TaxType is null ? " · if taxable" : "") + (input.Rates.FromPlan ? "" : " · assumed rates");
                            break;
                    }
                }
                else taxNote = "Cost basis unknown: add it to see the tax";
            }
            var income = Math.Round(delta * input.AnnualDividend, 0);
            var cashIncome = Math.Round(cash * y, 0);
            var pos10 = newValue * (decimal)r10;
            var pos50 = newValue * (decimal)r50;
            var pos90 = newValue * (decimal)r90;
            var cashEnd = cash * (1 + y);
            double? pv = null, rs = null, pb = null;
            if (input.Risk is { } m && m.IndexOf(input.Symbol) >= 0)
            {
                var w = m.Scaled(input.Symbol, mult);
                pv = Math.Round(m.Vol(w) * 100, 2);
                rs = Math.Round(m.Share(w, m.IndexOf(input.Symbol)) * 100, 1);
                pb = Math.Round(m.Beta(w), 2);
            }
            actions.Add(new ScenarioAction(id, label, mult, newShares, delta, Math.Round(cash, 0), Math.Round(newValue, 0), Math.Round(wa, 1), Math.Round(wo, 1), conc,
                gain, delta < 0 ? term : "", tax, taxNote, income, cashIncome,
                Math.Round(pos10 + cashEnd, 0), Math.Round(pos50 + cashEnd, 0), Math.Round(pos90 + cashEnd, 0),
                Math.Round(pos10, 0), Math.Round(pos50, 0), Math.Round(pos90, 0),
                mult > 0 ? Math.Round(probLoss * 100, 0) : 0, Math.Round(Math.Max(0, newValue * (1 - (decimal)r5)), 0), Math.Round(newValue * (decimal)meanDd, 0), pv, rs, pb));
        }

        // Trend and drawdown.
        var closes = input.Daily.Where(c => c.Close > 0).OrderBy(c => c.Date).ToList();
        var sma50 = PortfolioConcerns.Sma(closes, 50);
        var sma200 = PortfolioConcerns.Sma(closes, 200) ?? PortfolioConcerns.Sma(closes, Math.Min(closes.Count, 150));
        var high = Math.Max(input.Week52High ?? 0, closes.Where(x => x.Date >= input.Today.AddDays(-365)).Select(x => x.Close).DefaultIfEmpty(0).Max());
        var dd = high > 0 && price > 0 ? (double)((price - high) / high * 100m) : 0;
        var downtrend = sma50 is { } s50 && sma200 is { } s200 && price < s200 && s50 < s200;
        double? gainPct = input.CostBasis is > 0 ? (double)((input.Shares * price - input.CostBasis.Value) / input.CostBasis.Value * 100m) : null;
        var analogs = Analogs(input.Weekly.Count >= 60 ? input.Weekly : input.Daily, input.Weekly.Count >= 60, dd);
        var view = Recommend(input, actions, dist, dd, downtrend, sma50, analogs, obs);
        if (!input.Rates.FromPlan) notes.Add("Tax uses assumed rates (" + input.Rates.Note + "); set up Retirement for yours.");
        if (input.TaxType is null) notes.Add("This account's tax type isn't set in Retirement: taxes are shown as if it were taxable.");
        return new PositionScenarioResult(input.Symbol, price, dist, actions, analogs, view, Math.Round(dd, 1), downtrend, sma50 is { } a50 ? Math.Round(a50, 2) : null,
            sma200 is { } a200 ? Math.Round(a200, 2) : null, gainPct is { } g ? Math.Round(g, 1) : null, notes);
    }

    /// <summary>
    /// Historical analogs: every time the stock first fell at least the threshold below its trailing 52-week high (a
    /// new episode only after it recovered to within half the threshold), what it returned over the next 3, 6 and 12
    /// months. The threshold is the current drawdown rounded down to 5 points (at least 10); with no real drawdown
    /// now, 20%. Weekly bars over 5 years when available, else daily.
    /// </summary>
    public static AnalogResult? Analogs(IReadOnlyList<(DateOnly Date, decimal Close)> bars, bool weekly, double currentDrawdown)
    {
        var c = bars.Where(b => b.Close > 0).OrderBy(b => b.Date).Select(b => (double)b.Close).ToList();
        var window = weekly ? 52 : 252;
        int[] horizons = weekly ? [13, 26, 52] : [63, 126, 252];
        if (c.Count < Math.Min(window, 40) + horizons[0]) return null;
        var threshold = -currentDrawdown >= 10 ? Math.Floor(-currentDrawdown / 5) * 5 : 20;
        var starts = new List<int>();
        var inEpisode = false;
        for (var i = 1; i < c.Count; i++)
        {
            var from = Math.Max(0, i - window + 1);
            double hi = 0;
            for (var k = from; k <= i; k++) hi = Math.Max(hi, c[k]);
            var dd = hi > 0 ? (c[i] / hi - 1) * 100 : 0;
            if (!inEpisode && dd <= -threshold) { starts.Add(i); inEpisode = true; }
            else if (inEpisode && dd > -threshold / 2) inEpisode = false;
        }
        var labels = new[] { "3 months", "6 months", "12 months" };
        var hs = new List<AnalogHorizon>();
        for (var h = 0; h < horizons.Length; h++)
        {
            var fwd = starts.Where(s => s + horizons[h] < c.Count).Select(s => (c[s + horizons[h]] / c[s] - 1) * 100).OrderBy(v => v).ToList();
            hs.Add(fwd.Count == 0 ? new AnalogHorizon(labels[h], 0, null, null, null, null)
                : new AnalogHorizon(labels[h], fwd.Count, Math.Round(Median(fwd), 1), Math.Round(fwd[0], 1), Math.Round(fwd[^1], 1), Math.Round(fwd.Count(v => v > 0) * 100.0 / fwd.Count, 0)));
        }
        var n = starts.Count;
        var span = weekly ? "5 years of weekly closes" : "the daily history on hand";
        var note = n == 0 ? $"No earlier ≥{threshold:0}% drawdowns in {span}: no analogs."
            : n < 5 ? $"Only {n} episode{(n == 1 ? "" : "s")} in {span}: an anecdote, not a statistic."
            : $"{n} episodes in {span}; still a small sample, and the past need not repeat.";
        return new AnalogResult(threshold, Math.Round(currentDrawdown, 1), n, hs, span, note);
    }

    private static double Median(List<double> sorted) =>
        sorted.Count == 0 ? 0 : sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;

    public static string Money(decimal v) => (v < 0 ? "-" : "") + "$" + Math.Abs(Math.Round(v)).ToString("#,0", Us);

    /// <summary>The rule-based view: trim when the position is too big or in a real downtrend, otherwise hold; adding
    /// only on confirmation (back above the 50-day); and an explicit word on doubling.</summary>
    public static ScenarioView Recommend(ScenarioInput input, IReadOnlyList<ScenarioAction> actions, ScenarioDistribution dist, double dd, bool downtrend,
        decimal? sma50, AnalogResult? analogs, int obs)
    {
        var hold = actions.First(a => a.Id == "hold");
        var dbl = actions.First(a => a.Id == "double");
        var sym = input.Symbol;
        string action, headline, text;
        decimal? confirmAbove = sma50 is { } s && input.Price < s ? Math.Round(s, 2) : null;
        if (input.Single && (hold.WeightAccount >= 20 || hold.WeightOverall >= 10))
        {
            action = "trim";
            headline = $"I'd cut {sym} in half";
            text = $"At {hold.WeightAccount:0.#}% of the account it's a bet, not a position: a bad year (P10) would cost about {Money(Math.Max(0, hold.NewValue - hold.PositionP10))} of it.";
        }
        else if (downtrend && dd <= -25)
        {
            action = "trim";
            headline = $"I'd cut {sym} in half and not average down";
            text = $"It's {-dd:0}% under its 52-week high and below a falling 200-day average: a downtrend, not a dip. Halving it keeps you in for a recovery while cutting the 95% $ at risk from {Money(hold.Var95)} to {Money(actions.First(a => a.Id == "trim").Var95)}.";
        }
        else if (dd <= -20)
        {
            action = "hold";
            headline = $"I'd hold {sym}{(confirmAbove is { } ca ? $" and add only above ${ca:0.00}" : "")}";
            text = $"It's {-dd:0}% off its high but {(downtrend ? "still trending down" : "no longer in a clear downtrend")}; wait for it to reclaim its 50-day average before adding.";
        }
        else
        {
            action = "hold";
            headline = $"I'd hold {sym}";
            text = $"Nothing in the numbers argues for a change: chance of a loss over a year about {dist.ProbLoss:0}%, typical worst drawdown ~{dist.ExpectedMaxDrawdown:0}%.";
        }
        if (analogs is { Episodes: > 0 } an && an.Horizons.FirstOrDefault(h => h.Label == "12 months") is { Count: > 0, Median: { } med } y)
            text += $" After past ≥{an.Threshold:0}% drawdowns it returned a median {med:+0;-0}% over 12 months (n={y.Count}{(y.Count < 5 ? ", too few to lean on" : "")}).";
        text += dbl.Concentration is not null
            ? $" I wouldn't double: it would be {dbl.WeightAccount:0.#}% of the account ({dbl.Concentration.ToLowerInvariant()}) and the 95% $ at risk would go from {Money(hold.Var95)} to {Money(dbl.Var95)}."
            : $" Doubling would raise the 95% $ at risk from {Money(hold.Var95)} to {Money(dbl.Var95)}{(dbl.RiskShare is { } rs ? $" and its share of portfolio risk to {rs:0.#}%" : "")}: only with a specific catalyst.";
        var confidence = obs < 120 ? "low" : "medium";
        return new ScenarioView(action, headline, text, confidence, confirmAbove, confirmAbove);
    }
}
