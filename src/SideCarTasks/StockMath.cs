namespace SideCarTasks;

/// <summary>One position as the math sees it: shares and the average cost per share (null = not known).</summary>
public sealed record HoldingInput(string Symbol, decimal Shares, decimal? CostPerShare = null);

/// <summary>The two prices the math needs from a quote: the last trade and the previous close.</summary>
public readonly record struct PriceInput(decimal? Last, decimal? PrevClose);

/// <summary>A holding's numbers. Anything that can't be worked out (no quote, no cost basis) is null.</summary>
public sealed record HoldingFigures(
    string Symbol, decimal Shares, decimal? CostPerShare, decimal? Price, decimal? PrevClose,
    decimal? Value, decimal? DayChange, decimal? DayChangePercent,
    decimal? Cost, decimal? Gain, decimal? GainPercent, decimal? Weight);

/// <summary>A portfolio's (or all portfolios') numbers. Value and day change cover the priced holdings; gain covers
/// holdings with both a price and a cost basis (<see cref="CostCovered"/> says how many).</summary>
public sealed record PortfolioFigures(
    IReadOnlyList<HoldingFigures> Holdings, decimal Value, decimal DayChange, decimal? DayChangePercent,
    decimal? Cost, decimal? Gain, decimal? GainPercent, int Priced, int Unpriced, int CostCovered);

/// <summary>A holding that is more than the threshold share of its portfolio (or of everything).</summary>
public sealed record Concentration(string Symbol, decimal Weight);

/// <summary>
/// The Stocks tile's pure math (kept here so it's unit tested): market value, day change from the previous close,
/// gain against cost basis, weights, totals across portfolios, biggest movers, concentration, merging duplicate
/// symbols, and a portfolio's value over time from daily closes (the card's sparkline).
/// </summary>
public static class StockMath
{
    /// <summary>A holding above this percent of its portfolio (or of the total) is flagged as concentrated.</summary>
    public const decimal ConcentrationPercent = 20m;

    /// <summary>Percent change from <paramref name="from"/> to <paramref name="to"/>; null when from is 0.</summary>
    public static decimal? PercentChange(decimal from, decimal to) => from == 0 ? null : (to - from) / Math.Abs(from) * 100m;

    public static HoldingFigures Holding(HoldingInput h, PriceInput p, decimal? portfolioValue = null)
    {
        decimal? value = p.Last is { } last ? last * h.Shares : null;
        decimal? dayChange = p.Last is { } l && p.PrevClose is { } pc && pc > 0 ? (l - pc) * h.Shares : null;
        decimal? dayPct = p.Last is { } l2 && p.PrevClose is { } pc2 && pc2 > 0 ? PercentChange(pc2, l2) : null;
        decimal? cost = h.CostPerShare is { } cps ? cps * h.Shares : null;
        decimal? gain = value is { } v && cost is { } c ? v - c : null;
        decimal? gainPct = value is { } v2 && cost is { } c2 && c2 != 0 ? PercentChange(c2, v2) : null;
        decimal? weight = value is { } v3 && portfolioValue is { } pv && pv > 0 ? v3 / pv * 100m : null;
        return new HoldingFigures(h.Symbol, h.Shares, h.CostPerShare, p.Last, p.PrevClose, value, dayChange, dayPct, cost, gain, gainPct, weight);
    }

    /// <summary>Every holding's figures plus the portfolio totals; <paramref name="price"/> returns null for a symbol with no quote.</summary>
    public static PortfolioFigures Portfolio(IEnumerable<HoldingInput> holdings, Func<string, PriceInput?> price)
    {
        var list = holdings.ToList();
        var prices = list.Select(h => price(h.Symbol) ?? default).ToList();
        var total = 0m;
        for (var i = 0; i < list.Count; i++) if (prices[i].Last is { } last) total += last * list[i].Shares;

        var figures = list.Select((h, i) => Holding(h, prices[i], total)).ToList();
        var priced = figures.Where(f => f.Value is not null).ToList();
        var dayChange = priced.Sum(f => f.DayChange ?? 0m);
        // Day % against yesterday's value of the holdings that have a previous close.
        var prevValue = priced.Where(f => f.DayChange is not null).Sum(f => f.Value!.Value - f.DayChange!.Value);
        decimal? dayPct = prevValue > 0 ? dayChange / prevValue * 100m : null;

        var withCost = priced.Where(f => f.Cost is not null).ToList();
        decimal? cost = withCost.Count > 0 ? withCost.Sum(f => f.Cost!.Value) : null;
        decimal? gain = withCost.Count > 0 ? withCost.Sum(f => f.Gain!.Value) : null;
        decimal? gainPct = cost is { } c && c != 0 && gain is { } g ? g / Math.Abs(c) * 100m : null;

        return new PortfolioFigures(figures, total, dayChange, dayPct, cost, gain, gainPct, priced.Count, list.Count - priced.Count, withCost.Count);
    }

    /// <summary>Totals across portfolios: the same symbol in two portfolios counts as one position (weights are of the grand total).</summary>
    public static PortfolioFigures Total(IEnumerable<IEnumerable<HoldingInput>> portfolios, Func<string, PriceInput?> price) =>
        Portfolio(Merge(portfolios.SelectMany(p => p)), price);

    /// <summary>The <paramref name="count"/> biggest gainers (or losers) by day %, only those that actually moved that way.</summary>
    public static IReadOnlyList<HoldingFigures> Movers(IEnumerable<HoldingFigures> holdings, int count, bool gainers)
    {
        var moved = holdings.Where(h => h.DayChangePercent is { } p && (gainers ? p > 0 : p < 0));
        return (gainers ? moved.OrderByDescending(h => h.DayChangePercent) : moved.OrderBy(h => h.DayChangePercent))
            .ThenBy(h => h.Symbol, StringComparer.Ordinal).Take(count).ToList();
    }

    /// <summary>Holdings over <paramref name="thresholdPercent"/> of the portfolio, biggest first. A one-holding portfolio is not flagged.</summary>
    public static IReadOnlyList<Concentration> Concentrated(PortfolioFigures p, decimal thresholdPercent = ConcentrationPercent) =>
        p.Priced < 2 ? [] : p.Holdings.Where(h => h.Weight > thresholdPercent)
            .OrderByDescending(h => h.Weight).Select(h => new Concentration(h.Symbol, h.Weight!.Value)).ToList();

    /// <summary>Symbols upper-cased and trimmed; the same symbol twice becomes one holding: shares added, cost per share
    /// the share-weighted average (unknown if either side's cost is unknown, unless that side has no shares).</summary>
    public static IReadOnlyList<HoldingInput> Merge(IEnumerable<HoldingInput> holdings)
    {
        var order = new List<string>();
        var merged = new Dictionary<string, HoldingInput>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in holdings)
        {
            var h = raw with { Symbol = NormalizeSymbol(raw.Symbol) };
            if (h.Symbol.Length == 0) continue;
            if (!merged.TryGetValue(h.Symbol, out var prev)) { merged[h.Symbol] = h; order.Add(h.Symbol); continue; }
            merged[h.Symbol] = Combine(prev, h);
        }
        return order.Select(s => merged[s]).ToList();
    }

    /// <summary>One holding from two of the same symbol (see <see cref="Merge"/>).</summary>
    public static HoldingInput Combine(HoldingInput a, HoldingInput b)
    {
        var shares = a.Shares + b.Shares;
        decimal? cps;
        if (a.Shares == 0) cps = b.CostPerShare ?? a.CostPerShare;
        else if (b.Shares == 0) cps = a.CostPerShare ?? b.CostPerShare;
        else if (a.CostPerShare is { } ca && b.CostPerShare is { } cb && shares != 0) cps = (ca * a.Shares + cb * b.Shares) / shares;
        else cps = null;
        return new HoldingInput(a.Symbol, shares, cps is { } c ? Math.Round(c, 6) : null);
    }

    public static string NormalizeSymbol(string? symbol) => (symbol ?? "").Trim().TrimEnd('*').Trim().ToUpperInvariant();

    /// <summary>
    /// The portfolio's value on each date that any holding has a close for: shares × that day's close, carrying a
    /// symbol's last close forward over gaps and using its first close for the days before its history starts.
    /// Symbols with no history at all are left out (the card says what it covers).
    /// </summary>
    public static IReadOnlyList<(DateOnly Date, decimal Value)> ValueSeries(
        IEnumerable<HoldingInput> holdings, IReadOnlyDictionary<string, IReadOnlyList<(DateOnly Date, decimal Close)>> closes)
    {
        var withData = holdings
            .Select(h => (h.Shares, Bars: closes.TryGetValue(h.Symbol, out var b) ? b.OrderBy(x => x.Date).ToList() : []))
            .Where(x => x.Bars.Count > 0).ToList();
        if (withData.Count == 0) return [];
        var dates = withData.SelectMany(x => x.Bars.Select(b => b.Date)).Distinct().Order().ToList();
        var idx = new int[withData.Count];
        var result = new List<(DateOnly, decimal)>(dates.Count);
        foreach (var d in dates)
        {
            var sum = 0m;
            for (var i = 0; i < withData.Count; i++)
            {
                var bars = withData[i].Bars;
                while (idx[i] + 1 < bars.Count && bars[idx[i] + 1].Date <= d) idx[i]++;
                sum += withData[i].Shares * bars[idx[i]].Close; // before the first bar idx stays 0 = first close
            }
            result.Add((d, sum));
        }
        return result;
    }
}
