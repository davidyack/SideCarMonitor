namespace SideCarTasks;

/// <summary>One holding's share of a portfolio's move: dollars and percentage points of the whole (weight × return).</summary>
public sealed record Contribution(string Symbol, decimal Dollars, decimal Points, decimal? ReturnPercent, decimal? Weight);

/// <summary>Who moved the portfolio over a period: its move in percent and the biggest contributors / detractors.</summary>
public sealed record Attribution(decimal? PortfolioPercent, IReadOnlyList<Contribution> Contributors, IReadOnlyList<Contribution> Detractors);

/// <summary>Holdings whose returns move together (every pair at or above the correlation threshold).</summary>
public sealed record Cluster(string Label, IReadOnlyList<string> Symbols, decimal Weight, double Correlation);

/// <summary>A cash dividend / distribution: ex date, pay date (when known), amount per share, payments a year (when known),
/// and whether the source marks it as a special (one-time) payment.</summary>
public sealed record DividendRecord(DateOnly ExDate, DateOnly? PayDate, decimal Amount, int? Frequency = null, bool Special = false);

/// <summary>An expected payment: a dividend (declared or projected from the pattern), a CD / bond coupon (estimated,
/// Kind "coupon") or a CD / bond maturing (Kind "maturity", principal).</summary>
public sealed record IncomeItem(string Symbol, string Kind, DateOnly Date, DateOnly? ExDate, decimal PerShare, decimal Amount, bool Estimated);

/// <summary>Expected income: dividends and CD / bond coupons in the next 30 / 90 days (by pay date), the trailing 12 months, the forward
/// annual rate (dividends at the current rate plus CD / bond coupons plus interest on cash with a stated rate), yields in
/// percent of the portfolio, and the CD / bond principal coming back within 90 days (not income, listed apart).
/// <see cref="CashInterestAnnual"/> is the cash part of the forward rate.</summary>
public sealed record IncomeSummary(
    decimal Next30, decimal Next90, decimal Trailing12, decimal ForwardAnnual, decimal? TrailingYieldPercent, decimal? ForwardYieldPercent,
    decimal MaturingNext90, IReadOnlyList<IncomeItem> Upcoming, decimal CashInterestAnnual = 0);

/// <summary>A cash holding for the income math: the amount and its stated interest rate (APY, percent; null = unknown,
/// which counts nothing: a sweep's assumed rate is never income).</summary>
public sealed record CashHolding(string Symbol, decimal Amount, decimal? Rate);

/// <summary>A stock / ETF for the income math: shares and its dividend history.</summary>
public sealed record DividendHolding(string Symbol, decimal Shares, IReadOnlyList<DividendRecord> History);

/// <summary>A CD / bond for the income math: face value, coupon %, maturity.</summary>
public sealed record FixedHolding(string Symbol, decimal Face, decimal? Rate, DateOnly? Maturity, string? CouponFrequency = null, DateOnly? Issued = null);

/// <summary>A portfolio's (or the benchmark's) returns over the standard periods, in percent.</summary>
public sealed record PeriodReturns(decimal? Today, decimal? MonthToDate, decimal? YearToDate, decimal? OneYear);

/// <summary>
/// The Stocks Insights math (pure, unit tested): attribution of a day's or period's move to holdings, returns since a
/// date, beta / volatility / drawdown from a value series, correlated clusters and expected income. Value series are
/// today's holdings priced at past closes (<see cref="StockMath.ValueSeries"/>), so periods show how the current
/// portfolio did, not deposits, withdrawals or trades.
/// </summary>
public static class PortfolioAnalytics
{
    public const int TradingDays = 252;

    // ---- Attribution ----

    /// <summary>Today's move by holding: dollars, points of the portfolio (dollars ÷ yesterday's value of everything
    /// priced), the holding's own return and its weight at yesterday's close. Holdings without a day change count in the
    /// base (cash, CDs) but never as movers.</summary>
    public static Attribution Today(IEnumerable<HoldingFigures> holdings, int count = 5)
    {
        var priced = holdings.Where(h => h.Value is not null).ToList();
        var prevTotal = priced.Sum(h => h.Value!.Value - (h.DayChange ?? 0m));
        if (prevTotal <= 0) return new Attribution(null, [], []);
        var list = priced.Where(h => h.DayChange is { } d && d != 0).Select(h =>
        {
            var prev = h.Value!.Value - h.DayChange!.Value;
            return new Contribution(h.Symbol, h.DayChange.Value, h.DayChange.Value / prevTotal * 100m, h.DayChangePercent, prev / prevTotal * 100m);
        }).ToList();
        return Split(list, priced.Sum(h => h.DayChange ?? 0m) / prevTotal * 100m, count);
    }

    /// <summary>
    /// The move since <paramref name="start"/> by holding: each one's start price is its last close before the start
    /// (the close the period starts from), or its first close when its history begins later; its end is today's value.
    /// Manual kinds (cash, CDs, other) are held flat: in the base, never movers. Holdings without history or a price
    /// are left out of both.
    /// </summary>
    public static Attribution Period(IEnumerable<HoldingFigures> holdings, IReadOnlyDictionary<string, IReadOnlyList<(DateOnly Date, decimal Close)>> closes,
        DateOnly start, int count = 5)
    {
        var rows = new List<(HoldingFigures H, decimal StartValue)>();
        foreach (var h in holdings)
        {
            if (h.Value is not { } v) continue;
            if (h.Kind != HoldingKinds.Stock) { rows.Add((h, v)); continue; }
            if (!closes.TryGetValue(h.Symbol, out var bars) || StartClose(bars, start) is not { } c) continue;
            rows.Add((h, h.Shares * c));
        }
        var baseValue = rows.Sum(r => r.StartValue);
        if (baseValue <= 0) return new Attribution(null, [], []);
        var list = rows.Where(r => r.H.Kind == HoldingKinds.Stock && r.H.Value!.Value != r.StartValue).Select(r =>
        {
            var dollars = r.H.Value!.Value - r.StartValue;
            return new Contribution(r.H.Symbol, dollars, dollars / baseValue * 100m, StockMath.PercentChange(r.StartValue, r.H.Value!.Value), r.StartValue / baseValue * 100m);
        }).ToList();
        return Split(list, rows.Sum(r => r.H.Value!.Value - r.StartValue) / baseValue * 100m, count);
    }

    private static Attribution Split(List<Contribution> list, decimal portfolioPct, int count) => new(
        portfolioPct,
        list.Where(c => c.Dollars > 0).OrderByDescending(c => c.Dollars).ThenBy(c => c.Symbol, StringComparer.Ordinal).Take(count).ToList(),
        list.Where(c => c.Dollars < 0).OrderBy(c => c.Dollars).ThenBy(c => c.Symbol, StringComparer.Ordinal).Take(count).ToList());

    /// <summary>The close a period starting on <paramref name="start"/> is measured from: the last close before it, else
    /// the first close on or after it; null without bars.</summary>
    public static decimal? StartClose(IReadOnlyList<(DateOnly Date, decimal Close)> bars, DateOnly start)
    {
        (DateOnly Date, decimal Close)? before = null, after = null;
        foreach (var b in bars)
        {
            if (b.Date < start) { if (before is null || b.Date > before.Value.Date) before = b; }
            else if (after is null || b.Date < after.Value.Date) after = b;
        }
        return (before ?? after)?.Close;
    }

    // ---- Returns, risk ----

    /// <summary>Percent change of a value series from the period start (see <see cref="StartClose"/>) to its last point.</summary>
    public static decimal? ReturnSince(IReadOnlyList<(DateOnly Date, decimal Value)> series, DateOnly start)
    {
        if (series.Count < 2) return null;
        var last = series.MaxBy(p => p.Date);
        // A series that begins well after the start can't say what happened since then.
        if (series.Min(p => p.Date) > start.AddDays(7)) return null;
        return StartClose(series, start) is { } f ? StockMath.PercentChange(f, last.Value) : null;
    }

    /// <summary>Today, month-to-date, year-to-date and one-year returns of a series whose last point is today's value;
    /// today's own percent is passed in (it comes from the quotes' previous close).</summary>
    public static PeriodReturns Returns(IReadOnlyList<(DateOnly Date, decimal Value)> series, DateOnly today, decimal? todayPercent) => new(
        todayPercent,
        ReturnSince(series, new DateOnly(today.Year, today.Month, 1)),
        ReturnSince(series, new DateOnly(today.Year, 1, 1)),
        series.Count > 0 && series.Min(p => p.Date) <= today.AddYears(-1).AddDays(7) ? ReturnSince(series, today.AddYears(-1).AddDays(1)) : null);

    /// <summary>Simple daily returns keyed by the later date.</summary>
    public static Dictionary<DateOnly, double> DailyReturns(IReadOnlyList<(DateOnly Date, decimal Value)> series)
    {
        var sorted = series.OrderBy(p => p.Date).ToList();
        var r = new Dictionary<DateOnly, double>();
        for (var i = 1; i < sorted.Count; i++)
            if (sorted[i - 1].Value > 0) r[sorted[i].Date] = (double)(sorted[i].Value / sorted[i - 1].Value) - 1.0;
        return r;
    }

    /// <summary>Beta of <paramref name="series"/> against <paramref name="benchmark"/> from daily returns on dates both
    /// have; null with fewer than <paramref name="minPoints"/> common days or a flat benchmark.</summary>
    public static double? Beta(IReadOnlyList<(DateOnly Date, decimal Value)> series, IReadOnlyList<(DateOnly Date, decimal Value)> benchmark, int minPoints = 60)
    {
        var (a, b) = Aligned(series, benchmark);
        if (a.Count < minPoints) return null;
        var ma = a.Average();
        var mb = b.Average();
        double cov = 0, var = 0;
        for (var i = 0; i < a.Count; i++) { cov += (a[i] - ma) * (b[i] - mb); var += (b[i] - mb) * (b[i] - mb); }
        return var > 1e-12 ? cov / var : null;
    }

    /// <summary>Pearson correlation of two series' daily returns on common dates; null with too few days or no variation.</summary>
    public static double? Correlation(IReadOnlyList<(DateOnly Date, decimal Value)> x, IReadOnlyList<(DateOnly Date, decimal Value)> y, int minPoints = 40)
    {
        var (a, b) = Aligned(x, y);
        return Correlation(a, b, minPoints);
    }

    private static double? Correlation(List<double> a, List<double> b, int minPoints)
    {
        if (a.Count < minPoints) return null;
        var ma = a.Average();
        var mb = b.Average();
        double cov = 0, va = 0, vb = 0;
        for (var i = 0; i < a.Count; i++) { cov += (a[i] - ma) * (b[i] - mb); va += (a[i] - ma) * (a[i] - ma); vb += (b[i] - mb) * (b[i] - mb); }
        return va > 1e-12 && vb > 1e-12 ? cov / Math.Sqrt(va * vb) : null;
    }

    private static (List<double>, List<double>) Aligned(IReadOnlyList<(DateOnly Date, decimal Value)> x, IReadOnlyList<(DateOnly Date, decimal Value)> y)
    {
        // Returns between consecutive dates that both series have (so a missing day doesn't misalign them).
        var yv = y.GroupBy(p => p.Date).ToDictionary(g => g.Key, g => g.Last().Value);
        var common = x.Where(p => yv.ContainsKey(p.Date)).GroupBy(p => p.Date).Select(g => (Date: g.Key, X: g.Last().Value, Y: yv[g.Key])).OrderBy(p => p.Date).ToList();
        var a = new List<double>();
        var b = new List<double>();
        for (var i = 1; i < common.Count; i++)
        {
            if (common[i - 1].X <= 0 || common[i - 1].Y <= 0) continue;
            a.Add((double)(common[i].X / common[i - 1].X) - 1.0);
            b.Add((double)(common[i].Y / common[i - 1].Y) - 1.0);
        }
        return (a, b);
    }

    /// <summary>Annualized volatility in percent (sample standard deviation of daily returns × √252); null with fewer than 20 returns.</summary>
    public static double? AnnualVolatility(IReadOnlyList<(DateOnly Date, decimal Value)> series)
    {
        var r = DailyReturns(series).Values.ToList();
        if (r.Count < 20) return null;
        var m = r.Average();
        var v = r.Sum(x => (x - m) * (x - m)) / (r.Count - 1);
        return Math.Sqrt(v) * Math.Sqrt(TradingDays) * 100.0;
    }

    /// <summary>How far the last point is below the highest point of the last <paramref name="days"/> calendar days, in
    /// percent (0 or negative), and the date of that high; null for an empty series.</summary>
    public static (decimal Percent, DateOnly HighDate)? Drawdown(IReadOnlyList<(DateOnly Date, decimal Value)> series, int days = 365)
    {
        if (series.Count == 0) return null;
        var last = series.MaxBy(p => p.Date);
        var window = series.Where(p => p.Date >= last.Date.AddDays(-days)).ToList();
        var high = window.OrderByDescending(p => p.Value).ThenByDescending(p => p.Date).First();
        if (high.Value <= 0) return null;
        return (Math.Min(0m, (last.Value - high.Value) / high.Value * 100m), high.Date);
    }

    /// <summary>The share of the portfolio in its biggest <paramref name="n"/> holdings, in percent.</summary>
    public static decimal? TopWeight(IEnumerable<HoldingFigures> holdings, int n = 5)
    {
        var w = holdings.Where(h => h.Weight is not null).Select(h => h.Weight!.Value).OrderByDescending(x => x).Take(n).ToList();
        return w.Count == 0 ? null : w.Sum();
    }

    /// <summary>Weights summed by group (e.g. sector), biggest first; holdings without a weight are skipped.</summary>
    public static IReadOnlyList<(string Name, decimal Weight)> Breakdown(IEnumerable<HoldingFigures> holdings, Func<HoldingFigures, string> group) =>
        holdings.Where(h => h.Weight is > 0).GroupBy(group).Select(g => (g.Key, g.Sum(h => h.Weight!.Value)))
            .OrderByDescending(x => x.Item2).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();

    // ---- Clusters ----

    /// <summary>
    /// Groups of holdings that move together: complete linkage on daily-return correlation (every pair in a group at
    /// or above <paramref name="threshold"/>), merging the closest groups first. Only holdings of at least
    /// <paramref name="minHoldingWeight"/>% with enough common history take part; groups of 2+ worth at least
    /// <paramref name="minClusterWeight"/>% are returned, biggest first, labelled by <paramref name="label"/>.
    /// </summary>
    public static IReadOnlyList<Cluster> Clusters(
        IReadOnlyList<(string Symbol, decimal Weight)> holdings,
        IReadOnlyDictionary<string, IReadOnlyList<(DateOnly Date, decimal Value)>> series,
        Func<IReadOnlyList<string>, string> label, double threshold = 0.7, decimal minHoldingWeight = 0.5m, decimal minClusterWeight = 5m)
    {
        var members = holdings.Where(h => h.Weight >= minHoldingWeight && series.TryGetValue(h.Symbol, out var s) && s.Count > 40)
            .GroupBy(h => h.Symbol).Select(g => (Symbol: g.Key, Weight: g.Sum(x => x.Weight))).ToList();
        var n = members.Count;
        var corr = new double?[n, n];
        for (var i = 0; i < n; i++)
            for (var j = i + 1; j < n; j++)
                corr[i, j] = corr[j, i] = Correlation(series[members[i].Symbol], series[members[j].Symbol]);
        var groups = Enumerable.Range(0, n).Select(i => new List<int> { i }).ToList();
        double? Link(List<int> a, List<int> b)
        {
            double min = double.MaxValue;
            foreach (var i in a) foreach (var j in b) { if (corr[i, j] is not { } c) return null; min = Math.Min(min, c); }
            return min;
        }
        while (true)
        {
            (int A, int B, double C)? best = null;
            for (var a = 0; a < groups.Count; a++)
                for (var b = a + 1; b < groups.Count; b++)
                    if (Link(groups[a], groups[b]) is { } c && c >= threshold && (best is null || c > best.Value.C)) best = (a, b, c);
            if (best is not { } m) break;
            groups[m.A].AddRange(groups[m.B]);
            groups.RemoveAt(m.B);
        }
        var result = new List<Cluster>();
        foreach (var g in groups.Where(g => g.Count >= 2))
        {
            var weight = g.Sum(i => members[i].Weight);
            if (weight < minClusterWeight) continue;
            var pairs = new List<double>();
            for (var x = 0; x < g.Count; x++) for (var y = x + 1; y < g.Count; y++) pairs.Add(corr[g[x], g[y]]!.Value);
            var symbols = g.OrderByDescending(i => members[i].Weight).Select(i => members[i].Symbol).ToList();
            result.Add(new Cluster(label(symbols), symbols, weight, Math.Round(pairs.Average(), 2)));
        }
        return result.OrderByDescending(c => c.Weight).ToList();
    }

    // ---- Income ----

    /// <summary>
    /// Payments a year (12, 4, 2 or 1) from the median gap between consecutive ex dates of the last ~2 years (~30 days →
    /// monthly, ~91 → quarterly, ~182 → semiannual, ~365 → annual). One payment in the last ~13 months alone counts as
    /// annual; null when nothing was paid in the last ~13 months. Pass regular payments (see <see cref="Regular"/>).
    /// </summary>
    public static int? InferFrequency(IReadOnlyList<DividendRecord> history, DateOnly today)
    {
        var dates = history.Select(d => d.ExDate).Where(d => d > today.AddDays(-760) && d <= today.AddDays(120)).Distinct().Order().ToList();
        if (!dates.Any(d => d > today.AddDays(-395))) return null;
        if (dates.Count < 2) return 1;
        var gaps = new List<int>();
        for (var i = 1; i < dates.Count; i++) gaps.Add(dates[i].DayNumber - dates[i - 1].DayNumber);
        gaps.Sort();
        var median = gaps.Count % 2 == 1 ? gaps[gaps.Count / 2] : (gaps[gaps.Count / 2 - 1] + gaps[gaps.Count / 2]) / 2.0;
        return median switch { < 50 => 12, < 135 => 4, < 270 => 2, _ => 1 };
    }

    /// <summary>
    /// The regular payments of a dividend history (positive amounts, one per ex date, oldest first): payments the source
    /// marks special are dropped, and with 3+ payments so is any amount more than 2.5× the median of the others (an
    /// unmarked special). Specials don't set the frequency, the forward rate or the projections.
    /// </summary>
    public static List<DividendRecord> Regular(IEnumerable<DividendRecord> history)
    {
        var list = history.Where(d => d.Amount > 0 && !d.Special).GroupBy(d => d.ExDate).Select(g => g.First()).OrderBy(d => d.ExDate).ToList();
        if (list.Count < 3) return list;
        return list.Where((d, i) =>
        {
            var others = list.Where((_, j) => j != i).Select(x => x.Amount).Order().ToList();
            var median = others.Count % 2 == 1 ? others[others.Count / 2] : (others[others.Count / 2 - 1] + others[others.Count / 2]) / 2m;
            return d.Amount <= median * 2.5m;
        }).ToList();
    }

    /// <summary>
    /// Expected income. Declared dividends are paid on their pay date (ex date + 14 days when unknown) to today's
    /// shares (a declared special too); after the last regular one the pattern is projected forward (same amount, every
    /// 12 ÷ frequency months, same ex-to-pay gap), marked estimated. The trailing 12 months use ex dates (specials
    /// included: they were paid). Forward annual = the latest regular amount × frequency × shares, plus each CD / bond's
    /// coupon (face × rate). CD / bond interest follows each holding's coupon frequency (<see cref="CouponFrequency"/>:
    /// monthly / quarterly / semiannual / annual counted back from maturity, or all at maturity; default by term) and
    /// counts in the next 30 / 90 days. Yields are in percent of
    /// <paramref name="portfolioValue"/>. A CD / bond maturing within 90 days is listed with its face value (principal).
    /// Cash with a stated rate (<paramref name="cash"/>) adds amount × rate to the forward rate and a month's interest
    /// per 30 days to the next 30 / 90 days (not itemized); cash without a rate adds nothing.
    /// </summary>
    public static IncomeSummary Income(IEnumerable<DividendHolding> stocks, IEnumerable<FixedHolding> fixedIncome, decimal portfolioValue, DateOnly today,
        IEnumerable<CashHolding>? cash = null)
    {
        var items = new List<IncomeItem>();
        decimal trailing = 0, forward = 0;
        foreach (var s in stocks)
        {
            if (s.Shares <= 0 || s.History.Count == 0) continue;
            var all = s.History.Where(d => d.Amount > 0).GroupBy(d => d.ExDate).Select(g => g.First()).OrderBy(d => d.ExDate).ToList();
            if (all.Count == 0) continue;
            trailing += all.Where(d => d.ExDate > today.AddDays(-365) && d.ExDate <= today).Sum(d => d.Amount) * s.Shares;
            var hist = Regular(all);
            var gaps = all.Where(d => d.PayDate is not null).Select(d => d.PayDate!.Value.DayNumber - d.ExDate.DayNumber).Where(g => g is >= 0 and <= 90).ToList();
            var gap = gaps.Count > 0 ? gaps[^1] : 14;
            foreach (var d in all)
            {
                var pay = d.PayDate ?? d.ExDate.AddDays(gap);
                if (pay >= today && pay <= today.AddDays(90))
                    items.Add(new IncomeItem(s.Symbol, "dividend", pay, d.ExDate, d.Amount, d.Amount * s.Shares, d.PayDate is null));
            }
            if (hist.Count == 0) continue;
            var freq = hist[^1].Frequency is { } f and > 0 ? f : InferFrequency(hist, today);
            var last = hist[^1];
            if (freq is not { } fq || last.ExDate <= today.AddDays(-400)) continue;
            forward += last.Amount * fq * s.Shares;
            var months = 12 / fq;
            for (var k = 1; k <= fq * 2; k++)
            {
                var ex = last.ExDate.AddMonths(months * k);
                var pay = ex.AddDays(gap);
                if (pay > today.AddDays(90)) break;
                if (pay < today) continue;
                items.Add(new IncomeItem(s.Symbol, "dividend", pay, ex, last.Amount, last.Amount * s.Shares, true));
            }
        }
        decimal maturing = 0;
        foreach (var b in fixedIncome)
        {
            if (b.Face <= 0) continue;
            var matured = b.Maturity is { } m && m < today;
            if (b.Rate is { } r && r > 0 && !matured)
            {
                forward += b.Face * r / 100m;
                if (b.Maturity is { } cm)
                    foreach (var (pay, per, amount) in SideCarTasks.CouponFrequency.Payments(b.Face, r, cm,
                                 SideCarTasks.CouponFrequency.Effective(b.CouponFrequency, cm, b.Issued, today), today, today.AddDays(90), b.Issued))
                        items.Add(new IncomeItem(b.Symbol, "coupon", pay, null, per, amount, true));
            }
            if (b.Maturity is { } mat && mat >= today && mat <= today.AddDays(90))
            {
                items.Add(new IncomeItem(b.Symbol, "maturity", mat, null, 0m, b.Face, false));
                maturing += b.Face;
            }
        }
        var cashInterest = (cash ?? []).Where(c => c.Amount > 0 && c.Rate is > 0).Sum(c => c.Amount * c.Rate!.Value / 100m);
        forward += cashInterest;
        var income = items.Where(i => i.Kind is "dividend" or "coupon").ToList();
        return new IncomeSummary(
            income.Where(i => i.Date <= today.AddDays(30)).Sum(i => i.Amount) + cashInterest / 12m,
            income.Sum(i => i.Amount) + cashInterest / 4m,
            trailing, forward,
            portfolioValue > 0 ? trailing / portfolioValue * 100m : null,
            portfolioValue > 0 ? forward / portfolioValue * 100m : null,
            maturing,
            items.OrderBy(i => i.Date).ThenBy(i => i.Symbol, StringComparer.Ordinal).ToList(), cashInterest);
    }

    /// <summary>The current annual dividend per share: the latest regular amount × payments a year (from the record or
    /// the pattern); null when nothing regular was paid in the last ~13 months.</summary>
    public static decimal? AnnualDividend(IReadOnlyList<DividendRecord> history, DateOnly today)
    {
        var hist = Regular(history);
        if (hist.Count == 0 || hist[^1].ExDate <= today.AddDays(-400)) return null;
        var freq = hist[^1].Frequency is { } f and > 0 ? f : InferFrequency(hist, today);
        return freq is { } fr ? hist[^1].Amount * fr : null;
    }

    /// <summary>The next ex-dividend date on or after today: a declared one (special or not), else projected from the
    /// regular pattern (Estimated); null without a recent pattern.</summary>
    public static (DateOnly Date, decimal Amount, bool Estimated)? NextExDividend(IReadOnlyList<DividendRecord> history, DateOnly today)
    {
        if (history.Where(d => d.Amount > 0 && d.ExDate >= today).OrderBy(d => d.ExDate).FirstOrDefault() is { } declared) return (declared.ExDate, declared.Amount, false);
        var hist = Regular(history);
        if (hist.Count == 0 || hist[^1].ExDate <= today.AddDays(-400)) return null;
        var freq = hist[^1].Frequency is { } f and > 0 ? f : InferFrequency(hist, today);
        if (freq is not { } fr) return null;
        var ex = hist[^1].ExDate;
        for (var k = 0; k < 30 && ex < today; k++) ex = ex.AddMonths(12 / fr);
        return (ex, hist[^1].Amount, true);
    }

    /// <summary>One rung of a CD / bond ladder: the month ("2027-03") or year ("2029") its holdings mature in.</summary>
    public sealed record LadderRung(string Bucket, DateOnly Start, decimal Face, decimal? AverageRate, IReadOnlyList<FixedHolding> Holdings);

    /// <summary>CDs / bonds grouped by maturity: by month when they all mature within 24 months, else by year. Matured
    /// ones come first as "Matured"; holdings without a maturity are left out. AverageRate is face-weighted.</summary>
    public static IReadOnlyList<LadderRung> Ladder(IEnumerable<FixedHolding> holdings, DateOnly today)
    {
        var list = holdings.Where(h => h.Maturity is not null && h.Face > 0).ToList();
        if (list.Count == 0) return [];
        var byMonth = list.All(h => h.Maturity!.Value <= today.AddMonths(24));
        LadderRung Rung(string bucket, DateOnly start, List<FixedHolding> g)
        {
            var rated = g.Where(h => h.Rate is not null).ToList();
            decimal? avg = rated.Count > 0 && rated.Sum(h => h.Face) > 0 ? rated.Sum(h => h.Rate!.Value * h.Face) / rated.Sum(h => h.Face) : null;
            return new LadderRung(bucket, start, g.Sum(h => h.Face), avg is { } a ? Math.Round(a, 3) : null, g.OrderBy(h => h.Maturity).ToList());
        }
        var rungs = new List<LadderRung>();
        var matured = list.Where(h => h.Maturity!.Value < today).ToList();
        if (matured.Count > 0) rungs.Add(Rung("Matured", matured.Min(h => h.Maturity!.Value), matured));
        foreach (var g in list.Where(h => h.Maturity!.Value >= today)
                     .GroupBy(h => byMonth ? new DateOnly(h.Maturity!.Value.Year, h.Maturity.Value.Month, 1) : new DateOnly(h.Maturity!.Value.Year, 1, 1))
                     .OrderBy(g => g.Key))
            rungs.Add(Rung(byMonth ? g.Key.ToString("yyyy-MM") : g.Key.Year.ToString(), g.Key, g.ToList()));
        return rungs;
    }

    /// <summary>CD / bond face values maturing in one window (see <see cref="MaturityBuckets"/>).</summary>
    public sealed record MaturityBucket(string Key, string Label, decimal Face, IReadOnlyList<FixedHolding> Holdings);

    /// <summary>
    /// Upcoming CD / bond maturities collapsed into windows: already matured, the next 7 days, 8-30 days, 31-90 days and
    /// later (only the non-empty ones, in that order; holdings without a maturity left out; each window's holdings by
    /// date). The apps show one line (<see cref="MaturityLine"/>) that expands to the per-CD list. Face values are
    /// per-holding amounts, never masked.
    /// </summary>
    public static IReadOnlyList<MaturityBucket> MaturityBuckets(IEnumerable<FixedHolding> holdings, DateOnly today)
    {
        var list = holdings.Where(h => h.Maturity is not null && h.Face > 0).OrderBy(h => h.Maturity).ThenBy(h => h.Symbol, StringComparer.Ordinal).ToList();
        (string Key, string Label, Func<int, bool> In)[] windows =
        [
            ("matured", "matured", d => d < 0), ("7d", "next 7 days", d => d is >= 0 and <= 7), ("30d", "8–30 days", d => d is > 7 and <= 30),
            ("90d", "31–90 days", d => d is > 30 and <= 90), ("later", "later", d => d > 90),
        ];
        var result = new List<MaturityBucket>();
        foreach (var (key, label, inWindow) in windows)
        {
            var g = list.Where(h => inWindow(h.Maturity!.Value.DayNumber - today.DayNumber)).ToList();
            if (g.Count > 0) result.Add(new MaturityBucket(key, label, g.Sum(h => h.Face), g));
        }
        return result;
    }

    /// <summary>The collapsed line, e.g. "$25K next 7 days · $32K in 8–30 days · $40K later" ("$10K matured" first).</summary>
    public static string MaturityLine(IReadOnlyList<MaturityBucket> buckets) =>
        string.Join(" · ", buckets.Select(b => $"{ShortMoney(b.Face)} {(b.Key is "30d" or "90d" ? "in " : "")}{b.Label}"));

    /// <summary>A compact dollar amount: $950, $2.5K, $25K, $1.2M.</summary>
    public static string ShortMoney(decimal v)
    {
        var a = Math.Abs(v);
        var s = a >= 1_000_000m ? (a / 1_000_000m).ToString(a >= 10_000_000m ? "0" : "0.#", System.Globalization.CultureInfo.InvariantCulture) + "M"
            : a >= 1_000m ? (a / 1_000m).ToString(a >= 10_000m ? "0" : "0.#", System.Globalization.CultureInfo.InvariantCulture) + "K"
            : a.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        return (v < 0 ? "-$" : "$") + s;
    }

    /// <summary>How the portfolio did against a benchmark today, in percentage points: "beat", "lagged" or "matched"
    /// (within 0.05 points), and the gap.</summary>
    public static (string Verdict, decimal Points)? VersusBenchmark(decimal? portfolioPercent, decimal? benchmarkPercent)
    {
        if (portfolioPercent is not { } p || benchmarkPercent is not { } b) return null;
        var gap = Math.Round(p - b, 2);
        return (Math.Abs(gap) < 0.05m ? "matched" : gap > 0 ? "beat" : "lagged", gap);
    }
}
