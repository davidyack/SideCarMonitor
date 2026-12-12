using SideCarMonitor.Models;
using SideCarMonitor.Services;

namespace SideCarMonitor;

/// <summary>
/// Position monitoring (Services/PositionMonitor.cs): holdings with Monitor on are watched with wake-ups relative to
/// each stock's own behaviour, SEC filings and key dates; results go to Workstream. Also the agent's stock and filing
/// tools (Services/StockTools.cs), which work whether or not the monitor runs.
/// </summary>
public sealed partial class MainWindow
{
    private PositionFileStore? _positionFiles;
    private SecEdgar? _sec;
    private StockTools? _stockTools;
    private PositionMonitor? _positionMonitor;
    private StocksInsights? _stocksInsights;
    private StocksDrilldowns? _drilldowns;

    private void StartPositionMonitor()
    {
        if (_stocks is not { } stocks) return;
        _positionFiles = new PositionFileStore(_settings.Stocks.MonitorSensitivity)
        {
            // Agent-written text in position files is masked for the account totals before anything shows or serves it.
            Sensitive = () => PositionMonitor.SensitiveAmounts(stocks),
        };
        _sec = new SecEdgar();
        _stockTools = new StockTools(stocks, _sec, _positionFiles);
        _positionFiles.Changed += _ => DispatcherQueue.TryEnqueue(() =>
        {
            if (StocksView.Visibility == Microsoft.UI.Xaml.Visibility.Visible) StocksView.Refresh();
        });
        if (_agent is not null)
        {
            _positionMonitor = new PositionMonitor(stocks, _agent, _positionFiles, _sec, _settings.Stocks)
            {
                WorkStream = () => _workStream,
                AddActivity = (what, detail) => DispatcherQueue.TryEnqueue(() =>
                    AddFeedEvent(MotionEvent.House("sidecar", "Position monitor", what, "", DateTime.Now, detail, alert: true))),
            };
            if (_scheduled is { } s)
            {
                s.IsMonitored = stocks.IsMonitored;
                s.MonitorFollowUpDue = _positionMonitor.FollowUpDue;
            }
            // Vets the follow-ups monitor turns book (at least an hour ahead, capped per turn) before the scheduler sees them.
            _agent.ToolGuard = _positionMonitor.GuardTool;
            if (_settings.Stocks.MonitorEnabled) _positionMonitor.Start();
        }
        StocksView.PositionFiles = _positionFiles;
        // Insights (the Stocks landing): market strip, attribution, exposure, income, calendar, Today's story.
        _stocksInsights = new StocksInsights(stocks, _settings.Stocks)
        {
            Agent = () => _agent, Monitor = () => _positionMonitor, Retirement = () => _retirement, WorkStream = () => _workStream,
            RetirementCardsSent = () => _retirementAdvisor?.SentCards() ?? new Dictionary<string, DateTime>(),
        };
        _stocksInsights.Changed += () => DispatcherQueue.TryEnqueue(() =>
        {
            if (StocksView.Visibility == Microsoft.UI.Xaml.Visibility.Visible) StocksView.Refresh();
        });
        // Big market moves: a quiet Activity entry (Source "stocks", worth a look; no popup or speech on the kiosk). The phone
        // and desk notify from /api/status by the alert's stable id.
        _stocksInsights.MarketAlertRaised += a => DispatcherQueue.TryEnqueue(() =>
        {
            if (_events.Any(e => e.Id == a.Id)) return;
            AddFeedEvent(MotionEvent.House("stocks", "Stocks", a.Title, "\uE9D2", DateTime.Now, a.Detail, alert: true, id: a.Id));
        });
        _stocksInsights.Start();
        StocksView.Insights = _stocksInsights;
        // Drill-downs ("See options"): Scenarios, Ladder options, Year-end tax, Risk, Missing basis.
        _drilldowns = new StocksDrilldowns(stocks, _stocksInsights, _settings.Stocks)
        {
            Agent = () => _agent, Retirement = () => _retirement, WorkStream = () => _workStream, Scheduled = () => _scheduled,
        };
        var drill = _drilldowns;
        _stocksInsights.Harvest = () => drill.Harvest();
        _drilldowns.Changed += () => DispatcherQueue.TryEnqueue(() =>
        {
            if (StocksView.Visibility == Microsoft.UI.Xaml.Visibility.Visible) StocksView.DrillChanged();
        });
        StocksView.Drilldowns = _drilldowns;
        _stockTools!.Drilldowns = () => _drilldowns;
        _stockTools!.Insights = () => _stocksInsights;
        StocksView.WorkStreamRequested = () => ShowWorkStream();
        StocksView.AskRequested = text => Assistant.OpenWithText(text);
        // The weekly stock pitch and options ideas (Workstream decisions; records only, never trades).
        _weeklyPitch = new WeeklyPitch(stocks, _stocksInsights, _settings.Stocks)
        {
            Agent = () => _agent, Retirement = () => _retirement, WorkStream = () => _workStream,
            AddActivity = (what, detail) => DispatcherQueue.TryEnqueue(() =>
                AddFeedEvent(MotionEvent.House("sidecar", "Weekly pitch", what, "", DateTime.Now, detail, alert: true))),
        };
        _optionsIdeas = new OptionsIdeas(stocks, _stocksInsights, _settings.Stocks)
        {
            Agent = () => _agent, Retirement = () => _retirement, WorkStream = () => _workStream, Pitches = () => _weeklyPitch,
            AddActivity = (what, detail) => DispatcherQueue.TryEnqueue(() =>
                AddFeedEvent(MotionEvent.House("sidecar", "Options ideas", what, "", DateTime.Now, detail, alert: true))),
        };
        void Redraw() => DispatcherQueue.TryEnqueue(() =>
        {
            if (StocksView.Visibility == Microsoft.UI.Xaml.Visibility.Visible) StocksView.Refresh();
        });
        _weeklyPitch.Changed += Redraw;
        _optionsIdeas.Changed += Redraw;
        if (_workStream is { } ws)
        {
            ws.Acted += _weeklyPitch.OnActed;
            ws.Acted += _optionsIdeas.OnActed;
        }
        if (_agent is not null)
        {
            _weeklyPitch.Start();
            _optionsIdeas.Start();
        }
        _drilldowns.Pitches = () => _weeklyPitch;
        // The SideCar Rating (held names daily, any name on demand) and Discover (find a stock; ideas you don't own).
        _ratings = new StockRatings(stocks, _sec!, _stocksInsights);
        var ratings = _ratings;
        _stocksInsights.Ratings = () => ratings.HeldMarks();
        _ratings.Changed += Redraw;
        _ratings.Downgraded += (sym, prev, now, why) => _positionMonitor?.RatingDowngraded(sym, prev, now, why);
        _ratings.Start();
        _discover = new StocksDiscover(stocks, _stocksInsights, _ratings) { Agent = () => _agent, Pitches = () => _weeklyPitch };
        var discover = _discover;
        _weeklyPitch.ExtraWatch = () => discover.WatchList();
        _discover.Changed += Redraw;
        if (_workStream is { } ws2) ws2.Acted += _discover.OnActed;
        _discover.Start();
        _drilldowns.Ratings = () => _ratings;
        _drilldowns.Discover = () => _discover;
        _drilldowns.Sec = () => _sec;
        StocksView.Discover = _discover;
        StocksView.Ratings = _ratings;
        StocksView.Pitches = _weeklyPitch;
        StocksView.OptionIdeas = _optionsIdeas;
        _stockTools!.Pitches = () => _weeklyPitch;
        _stockTools!.OptionIdeas = () => _optionsIdeas;
        // Tap-a-ticker: tickers in chat, Workstream, Activity and Stocks texts open a small info card.
        _tickers = new TickerBriefs(stocks) { Insights = () => _stocksInsights, Pitches = () => _weeklyPitch, Ratings = () => _ratings };
        _drilldowns.Tickers = () => _tickers;
        stocks.Changed += _tickers.Invalidate;
        Controls.TickerText.Briefs = _tickers;
        Controls.TickerText.OpenInStocks = (sym, pid) => { ShowStocks(); StocksView.OpenSymbol(sym, pid); };
        Controls.TickerText.OpenScenarios = (sym, pid) =>
        {
            ShowStocks();
            StocksView.OpenDrill($"/api/stocks/scenarios/{Uri.EscapeDataString(sym)}?portfolio={Uri.EscapeDataString(pid)}");
        };
        Controls.TickerText.Ask = text => Assistant.OpenWithText(text);
        if (_gateway is not null)
        {
            _gateway.Tickers = _tickers;
            _gateway.PositionFiles = _positionFiles; _gateway.Monitor = _positionMonitor; _gateway.Insights = _stocksInsights; _gateway.Drilldowns = _drilldowns;
            _gateway.Pitches = _weeklyPitch; _gateway.OptionIdeas = _optionsIdeas;
            _gateway.Discover = _discover; _gateway.Ratings = _ratings;
        }
    }

    private TickerBriefs? _tickers;
    private StockRatings? _ratings;
    private StocksDiscover? _discover;
    private WeeklyPitch? _weeklyPitch;
    private OptionsIdeas? _optionsIdeas;

    /// <summary>The agent's stocks_* / sec_* / position_file_* tools (called on the UI thread; the work runs off it).</summary>
    private Task<object?> StockToolAsync(AgentHost.ToolCall call)
    {
        if (_stockTools is not { } tools)
            return Task.FromResult<object?>(new { error = "Stocks aren't available on the kiosk (stocks.enabled is off)." });
        var userText = _agent?.TurnText(call.Turn); // read on the UI thread
        return Task.Run(() => tools.HandleAsync(call, userText));
    }
}
