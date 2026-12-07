using System.Globalization;

namespace SideCarTasks;

/// <summary>A held stock's move today for <see cref="MarketAlertRules"/>: today's % change, its own daily volatility in %
/// (~60 days of daily returns, the position monitor's measure), today's opening gap in ATR(14), and its weight in % of
/// everything across portfolios.</summary>
public sealed record HeldMove(string Symbol, double ChangePct, double? SigmaPct, double? GapAtr, double WeightPct);

/// <summary>What the kiosk knows at a quote refresh. <paramref name="PortfolioSigmaPct"/> is the portfolio's own daily
/// volatility in % (its 1-year daily returns); <paramref name="SpySigmaPct"/> SPY's.</summary>
public sealed record MarketMoveInput(
    DateTime NowEastern, bool TradingDay, string? MarketState,
    double? PortfolioPct, double? PortfolioSigmaPct,
    double? SpyPct, double? SpySigmaPct,
    double? VixPct, double? VixLevel,
    IReadOnlyList<HeldMove> Held);

/// <summary>
/// One big-move alert: <see cref="Kind"/> is portfolio, spy, vix, halt or stock; <see cref="Key"/> the de-dupe key
/// (the kind, or "stock:NVDA"); <see cref="Level"/> what escalation is measured in (σ for the portfolio and stocks, %
/// for SPY, the VIX level, the S&amp;P drop for a halt); <see cref="Id"/> stable for the day ("mkt-2026-12-07-portfolio-1").
/// Text is percentages only: never a total, never a $ figure next to a % that could reveal one.
/// </summary>
public sealed record MarketAlert(string Id, string Kind, string Key, double Level, string Title, string Detail);

/// <summary>What's been alerted today (kept by the kiosk across restarts).</summary>
public sealed class MarketAlertMemory
{
    public string Day { get; set; } = "";
    public int Count { get; set; }
    /// <summary>Key → the level last alerted (signed, so a reversal is a new alert).</summary>
    public Dictionary<string, double> Levels { get; set; } = [];
    /// <summary>Key → how many times it has alerted today (for the stable id).</summary>
    public Dictionary<string, int> Times { get; set; } = [];
}

/// <summary>
/// Big market moves worth a phone notification (unit tested). Relative where it can be: the portfolio's day move
/// against its own volatility, a held stock's against its own; fixed where the market has conventions (S&amp;P ±2%, VIX
/// +20% or above 30, the 7% circuit breaker). Rules:
/// <list type="bullet">
/// <item>Portfolio: |today| ≥ 2σ of its own 1-year daily volatility and ≥ 1.5% (no volatility yet: ≥ 2.5%).</item>
/// <item>S&amp;P 500 (SPY): |today| ≥ 2%. When the portfolio alerts in the same pass, SPY rides along in its text.</item>
/// <item>VIX: up ≥ 20% on the day, or above 30.</item>
/// <item>A held stock ≥ 2% of everything: today ≥ 2.5σ of its own daily volatility, or an opening gap ≥ 2 ATR.</item>
/// <item>Halt: SPY down ≥ 7% (the level-1 market-wide circuit breaker; 13% and 20% escalate).</item>
/// </list>
/// Only on trading days from 9:35 to 16:30 Eastern. Each key alerts once a day, again only when it gets markedly worse
/// (another 1σ, 1 point of SPY, 5 VIX points, the next breaker level) or reverses; at most <see cref="MaxPerDay"/> a
/// day (a halt always goes out).
/// </summary>
public static class MarketAlertRules
{
    public const int MaxPerDay = 4;
    public const double PortfolioSigma = 2.0, PortfolioMinPct = 1.5, PortfolioFallbackPct = 2.5;
    public const double SpyPct = 2.0, VixJumpPct = 20.0, VixHigh = 30.0;
    public const double StockSigma = 2.5, StockGapAtr = 2.0, StockMinWeight = 2.0;
    public const double HaltPct = 7.0;
    /// <summary>A big day for the story's "Moves to consider": the portfolio or the S&amp;P moved this many σ (or an alert fired).</summary>
    public const double BigDaySigma = 1.5;
    public static readonly TimeOnly From = new(9, 35), Until = new(16, 30);

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Whether alerts may go out now (a trading day, 9:35-16:30 Eastern).</summary>
    public static bool InWindow(DateTime nowEastern, bool tradingDay)
    {
        var t = TimeOnly.FromDateTime(nowEastern);
        return tradingDay && t >= From && t <= Until;
    }

    /// <summary>The new alerts for this refresh (most important first); records them in <paramref name="memory"/>.</summary>
    public static List<MarketAlert> Evaluate(MarketMoveInput input, MarketAlertMemory memory)
    {
        var day = input.NowEastern.ToString("yyyy-MM-dd", Inv);
        if (memory.Day != day) { memory.Day = day; memory.Count = 0; memory.Levels.Clear(); memory.Times.Clear(); }
        var result = new List<MarketAlert>();
        if (!InWindow(input.NowEastern, input.TradingDay)) return result;

        var spyLine = input.SpyPct is { } sp ? $"S&P {Pct(sp)}" : null;
        var biggest = input.Held.Where(h => h.WeightPct >= 0.5).OrderByDescending(h => Math.Abs(h.ChangePct)).FirstOrDefault();

        // Candidates in priority order: (key, kind, level, step that counts as markedly worse, title, detail).
        var candidates = new List<(string Key, string Kind, double Level, double Step, string Title, string Detail, bool Always)>();

        if (input.SpyPct is { } spy && spy <= -HaltPct)
        {
            var tier = spy <= -20 ? 3 : spy <= -13 ? 2 : 1;
            candidates.Add(("halt", "halt", -tier, 1, $"Market-wide halt likely: S&P {Pct(spy)}",
                $"Level {tier} circuit breaker ({(tier == 1 ? "7" : tier == 2 ? "13" : "20")}% drop){(tier < 3 ? ": trading pauses 15 minutes" : ": trading stops for the day")}" +
                (input.PortfolioPct is { } pp ? $" · your portfolio {Pct(pp)}" : ""), true));
        }

        var spyFires = input.SpyPct is { } s2 && Math.Abs(s2) >= SpyPct;
        if (input.PortfolioPct is { } p)
        {
            var sigma = input.PortfolioSigmaPct is > 0.05 ? input.PortfolioSigmaPct.Value : (double?)null;
            var fires = sigma is { } sg ? Math.Abs(p) >= Math.Max(PortfolioSigma * sg, PortfolioMinPct) : Math.Abs(p) >= PortfolioFallbackPct;
            if (fires)
            {
                var level = sigma is { } sg2 ? p / sg2 : p;
                var parts = new List<string>();
                if (spyLine is not null) parts.Add(spyLine);
                if (sigma is not null) parts.Add($"{Math.Abs(level).ToString("0.0", Inv)}× its usual daily move");
                if (biggest is not null) parts.Add($"biggest: {biggest.Symbol} {Pct(biggest.ChangePct)}");
                candidates.Add(("portfolio", "portfolio", level, 1, $"Portfolio {Pct(p)} today", string.Join(" · ", parts), false));
            }
        }
        if (spyFires && input.SpyPct is { } s3 && !(s3 <= -HaltPct))
        {
            var parts = new List<string>();
            if (input.PortfolioPct is { } pp) parts.Add($"your portfolio {Pct(pp)}");
            if (input.VixLevel is { } vl) parts.Add($"VIX {vl.ToString("0", Inv)}" + (input.VixPct is { } vp ? $" ({Pct(vp, 0)})" : ""));
            if (biggest is not null) parts.Add($"biggest holding move: {biggest.Symbol} {Pct(biggest.ChangePct)}");
            candidates.Add(("spy", "spy", s3, 1, $"S&P 500 {Pct(s3)} today", string.Join(" · ", parts), false));
        }
        if ((input.VixPct is >= VixJumpPct) || (input.VixLevel is > VixHigh))
        {
            var lvl = input.VixLevel ?? 0;
            var title = input.VixPct is >= VixJumpPct
                ? $"VIX jumped {Pct(input.VixPct.Value, 0).TrimStart('+')}" + (input.VixLevel is { } v1 ? $" to {v1.ToString("0", Inv)}" : "")
                : $"VIX above {VixHigh:0}: {lvl.ToString("0", Inv)}";
            var parts = new List<string>();
            if (spyLine is not null) parts.Add(spyLine);
            if (input.PortfolioPct is { } pp) parts.Add($"your portfolio {Pct(pp)}");
            parts.Add("fear gauge: options are pricing bigger swings");
            // Level: the VIX level (5 more points is markedly worse); without a level, the jump in % (10 more).
            candidates.Add(("vix", "vix", input.VixLevel ?? input.VixPct ?? 0, input.VixLevel is not null ? 5 : 10, title, string.Join(" · ", parts), false));
        }
        foreach (var h in input.Held.Where(h => h.WeightPct >= StockMinWeight)
                     .Select(h => (h, z: h.SigmaPct is > 0.01 ? h.ChangePct / h.SigmaPct.Value : (double?)null))
                     .Where(x => (x.z is { } z && Math.Abs(z) >= StockSigma) || (x.h.GapAtr is { } g && Math.Abs(g) >= StockGapAtr))
                     .OrderByDescending(x => Math.Abs(x.z ?? x.h.GapAtr ?? 0)))
        {
            var (m, z) = h;
            var level = z ?? m.GapAtr ?? 0;
            var parts = new List<string>();
            if (m.GapAtr is { } g && Math.Abs(g) >= StockGapAtr) parts.Add($"gapped {(g > 0 ? "up" : "down")} {Math.Abs(g).ToString("0.0", Inv)} ATR at the open");
            parts.Add($"{m.WeightPct.ToString("0.#", Inv)}% of your holdings");
            if (spyLine is not null) parts.Add(spyLine);
            var title = $"{m.Symbol} {Pct(m.ChangePct)} today" + (z is { } zz ? $" ({Math.Abs(zz).ToString("0.0", Inv)}σ)" : "");
            candidates.Add(("stock:" + m.Symbol.ToUpperInvariant(), "stock", level, 1, title, string.Join(" · ", parts), false));
        }

        foreach (var c in candidates)
        {
            if (!c.Always && memory.Count >= MaxPerDay) continue;
            if (memory.Levels.TryGetValue(c.Key, out var prev) && !Worse(prev, c.Level, c.Step)) continue;
            // The portfolio alert already says where the S&P is: SPY doesn't send its own the same pass unless it's the bigger story.
            if (c.Key == "spy" && result.Any(r => r.Key == "portfolio") && !memory.Levels.ContainsKey("spy")) { memory.Levels["spy"] = c.Level; continue; }
            memory.Levels[c.Key] = c.Level;
            var n = memory.Times[c.Key] = memory.Times.GetValueOrDefault(c.Key) + 1;
            memory.Count++;
            result.Add(new MarketAlert($"mkt-{day}-{c.Key.Replace(':', '-').ToLowerInvariant()}-{n}", c.Kind, c.Key, Math.Round(c.Level, 2), c.Title, c.Detail));
        }
        return result;
    }

    /// <summary>Markedly worse than what was alerted: the same direction and at least <paramref name="step"/> further,
    /// or a reversal (the other side of zero past the threshold).</summary>
    public static bool Worse(double previous, double now, double step) =>
        (now != 0 && Math.Sign(now) != Math.Sign(previous)) || Math.Abs(now) >= Math.Abs(previous) + step;

    /// <summary>A big day for the story: an alert fired today, or the portfolio or the S&amp;P moved ≥ 1.5σ of its own volatility.</summary>
    public static bool BigDay(int alertsToday, double? portfolioPct, double? portfolioSigmaPct, double? spyPct, double? spySigmaPct) =>
        alertsToday > 0
        || (portfolioPct is { } p && portfolioSigmaPct is > 0.05 && Math.Abs(p) / portfolioSigmaPct.Value >= BigDaySigma)
        || (spyPct is { } s && spySigmaPct is > 0.05 && Math.Abs(s) / spySigmaPct.Value >= BigDaySigma);

    /// <summary>"+2.3%" / "−1.8%" (a real minus sign).</summary>
    public static string Pct(double v, int decimals = 1)
    {
        var text = Math.Abs(v).ToString(decimals == 0 ? "0" : "0." + new string('0', decimals), Inv) + "%";
        return (v > 0 ? "+" : v < 0 ? "−" : "") + text;
    }
}
