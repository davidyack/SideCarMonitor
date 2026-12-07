using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// Big market moves (<see cref="MarketAlertRules"/>): checked on every quote refresh and each insights tick while the
/// session is on. Each new alert is raised as <see cref="MarketAlertRaised"/> (the window adds it to Activity, Source
/// "stocks", worth a look; the phone and desk notify from <c>/api/status</c>). Percentages only: the alert text never
/// carries a total, and no $ figure that could be divided back into one.
/// </summary>
public sealed partial class StocksInsights
{
    /// <summary>A new big-move alert (any thread).</summary>
    public event Action<MarketAlert>? MarketAlertRaised;

    private int _checkingMoves;

    /// <summary>Today's alerts so far (oldest first).</summary>
    public IReadOnlyList<MarketAlert> MarketAlertsToday()
    {
        var day = NowEastern().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        lock (_lock) return _state.MarketAlertsToday.Where(a => a.Id.StartsWith($"mkt-{day}-", StringComparison.Ordinal)).ToList();
    }

    /// <summary>Daily volatility in % from a year of closes (null without enough history).</summary>
    private static double? DailySigmaPct(IReadOnlyList<DailyBar> bars, int window) =>
        MonitorSignals.Volatility(bars.Select(b => b.Close).ToList(), window) is { } sd ? sd * 100 : null;

    /// <summary>The facts the rules need, from the snapshot, the market strip and the cached daily bars.</summary>
    private MarketMoveInput MarketMoveFacts(InsightsView v)
    {
        var snap = _stocks.Snapshot();
        var et = NowEastern();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var spyBars = _stocks.DailyBars("SPY").Where(b => b.Date < today).ToList();
        var vix = v.Market.Items.FirstOrDefault(i => i.Symbol == "VIX");
        var held = new List<HeldMove>();
        var total = snap.Total.Value;
        if (total > 0)
            foreach (var h in StockMath.Merge(snap.Portfolios.SelectMany(p => p.Portfolio.Holdings.Select(x => x.Input()))).Where(h => !HoldingKinds.IsManual(h.Kind)))
            {
                var sym = StockMath.NormalizeSymbol(h.Symbol);
                if (!snap.Quotes.TryGetValue(sym, out var q) || q.Last is not { } last || last <= 0 || q.PrevClose is not { } pc || pc <= 0) continue;
                var bars = _stocks.DailyBars(sym).Where(b => b.Date < today).ToList();
                double? gap = q.Open is { } open && open > 0 && MonitorSignals.Atr(bars) is { } atr ? (double)(open - pc) / atr : null;
                held.Add(new HeldMove(sym, (double)((last - pc) / pc * 100m), DailySigmaPct(bars, 60), gap, (double)(h.Shares * last / total * 100m)));
            }
        return new MarketMoveInput(et, IsTradingDay(DateOnly.FromDateTime(et)), snap.Clock?.State,
            (double?)v.Market.PortfolioPct, v.Exposure.Volatility is > 0 and var vol ? vol / Math.Sqrt(252) : null,
            (double?)v.Market.SpyPct, DailySigmaPct(spyBars, 250),
            (double?)vix?.ChangePct, (double?)vix?.Last, held);
    }

    /// <summary>Checks for big moves (one check at a time; quiet outside the session window).</summary>
    public void CheckMarketMoves()
    {
        if (ReadOnly || !_stocks.HasToken) return;
        if (!MarketAlertRules.InWindow(NowEastern(), IsTradingDay(DateOnly.FromDateTime(NowEastern())))) return;
        if (Interlocked.Exchange(ref _checkingMoves, 1) == 1) return;
        try
        {
            if (_stocks.Snapshot().Total.Priced == 0) return;
            var input = MarketMoveFacts(Build());
            List<MarketAlert> fresh;
            lock (_lock)
            {
                fresh = MarketAlertRules.Evaluate(input, _state.MarketAlerts);
                if (fresh.Count == 0) return;
                _state.MarketAlertsToday.RemoveAll(a => !a.Id.StartsWith($"mkt-{_state.MarketAlerts.Day}-", StringComparison.Ordinal));
                _state.MarketAlertsToday.AddRange(fresh);
            }
            Save();
            foreach (var a in fresh) MarketAlertRaised?.Invoke(a);
            Changed?.Invoke();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            SystemEvents.Report("Market move check failed", ex.GetType().Name, dedupe: TimeSpan.FromHours(6));
        }
        finally { Interlocked.Exchange(ref _checkingMoves, 0); }
    }

    /// <summary>The monitor's sweep time as "4:45 PM" (settings "16:45").</summary>
    private string SweepTimeText() =>
        TimeOnly.TryParse(_settings.MonitorSweepTime, System.Globalization.CultureInfo.InvariantCulture, out var t)
            ? t.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture) : "4:45 PM";

    /// <summary>A big day for the story's "Moves to consider": an alert today, or the portfolio or S&amp;P at ≥ 1.5σ.</summary>
    private bool IsBigDay(InsightsView v)
    {
        var input = MarketMoveFacts(v);
        return MarketAlertRules.BigDay(MarketAlertsToday().Count, input.PortfolioPct, input.PortfolioSigmaPct, input.SpyPct, input.SpySigmaPct);
    }
}
