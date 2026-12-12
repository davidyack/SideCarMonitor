using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using SideCarMonitor.Services;
using SideCarTasks;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SideCarMonitor.Controls;

/// <summary>
/// The Stocks tile's page (built in code, touch first). Overview: an Insights panel (total value, today's change, total
/// gain, market status and next change, top gainers/losers across portfolios, concentration warnings, "as of") and one
/// card per portfolio (value, day change, gain, a month sparkline, top movers) plus "+ Add portfolio". A portfolio:
/// holdings table with sort chips, Add holding / Import CSV / From screenshot, Rename, Delete (tap again). A holding:
/// price, change, ranges, volume, a 1D / 1M / 1Y / 5Y line chart, your position, Edit / Remove. Imports (CSV and
/// screenshot) always land on a review list (ticks, editable symbol/shares/cost, flags) before anything is saved.
/// Market data is read-only Tradier via <see cref="StocksService"/>.
/// </summary>
public sealed partial class StocksPage : UserControl
{
    private static T Res<T>(string key) => (T)Application.Current.Resources[key];
    private static double Font(string key) => Res<double>(key);
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    private enum View { Overview, Portfolio, Holding, AddPortfolio, RenamePortfolio, HoldingForm, Review, Screenshots, AddToPortfolio, Drill, AccountSettings }

    // Privacy: the account totals (the total across portfolios and each portfolio's value, and the portfolio value
    // sparkline) show as Masked until the eye is tapped; today's change, gains / losses and per-holding values always show.
    // Revealed totals hide again after RevealSeconds
    // without a touch on the page (each touch or scroll restarts the count, so it doesn't vanish mid-read), when the page
    // is left, and so also when the kiosk goes idle. Never saved.
    private const string Masked = "$•••••";
    private const int RevealSeconds = 300;
    private bool _revealed;
    private readonly DispatcherTimer _revealTimer = new() { Interval = TimeSpan.FromSeconds(RevealSeconds) };
    private readonly Button _eye;
    private readonly Button _plus;

    // Holding form kind and its field values (kept while switching kinds).
    private string _formKind = HoldingKinds.Stock;
    private readonly Dictionary<string, string> _form = new();
    private bool _reviewReplace = true;    // re-import into an existing portfolio updates holdings instead of adding

    private StocksService? _svc;
    /// <summary>Position files for monitored holdings (set by the kiosk once stocks start).</summary>
    public PositionFileStore? PositionFiles { get; set; }
    /// <summary>The Insights tab's panels and story (null when stocks is off).</summary>
    public StocksInsights? Insights { get; set; }
    /// <summary>The weekly stock pitch and options ideas (Insights panels "Pitches" and "Options ideas").</summary>
    public WeeklyPitch? Pitches { get; set; }
    public OptionsIdeas? OptionIdeas { get; set; }
    /// <summary>Opens the Workstream page (monitor highlights).</summary>
    public Action? WorkStreamRequested { get; set; }
    private Func<Vision?> _vision = () => null;
    private Func<nint> _hwnd = () => 0;

    private View _view = View.Overview;
    private string? _pid;
    private string? _symbol;
    private string _sort = "value";
    private string _range = "1M";
    private string _note = "";
    private string? _armed;
    private DispatcherTimer? _armTimer;
    private bool _busy;
    private int _chartRequest;

    // Holding form (add or edit)
    private StocksService.Holding? _editing;
    // Review (CSV / screenshot import)
    private List<ReviewRow> _review = [];
    private string _reviewSource = "";
    private string? _reviewTarget;         // portfolio id, or null = a new portfolio named _reviewNewName
    private string _reviewNewName = "";
    private IReadOnlyDictionary<string, Tradier.Quote>? _reviewQuotes;
    private bool _reviewChecked;
    // Screenshots waiting to be read (a long holdings list takes several), and where they go.
    private readonly List<(byte[] Jpeg, string Name)> _shots = [];
    private string? _shotsTarget;
    private bool _shotsAdding;              // adding to the review on screen instead of starting one

    private sealed class ReviewRow
    {
        public bool Include;
        public string Symbol = "";
        public string Shares = "";
        public string Cost = "";
        public string? Description;
        public bool IsCash;
        public string? Account;
        public int Picture;                 // the screenshot it came from (0 = CSV or added by hand)
        public bool Twice;                  // the same symbol with different shares in another screenshot
        public bool Fresh = true;           // not yet through a symbol check (only those get unticked when they don't quote)
        public string Kind = HoldingKinds.Stock;
        public bool KindByHand;             // you picked the kind: the symbol check doesn't change it
        public string Price = "";           // other: per share; fixed: % of par
        public decimal? Value;
        public decimal? TotalCost;
        public DateOnly? Maturity;
        public decimal? Rate;
        public bool NoQuote;                // a stock that didn't quote, turned into Other with the file's price
        public decimal? FilePrice;          // the file's price per share (used when a stock turns out not to quote)
        public DateOnly? Acquired;          // earliest lot / acquired date when the file has one
        public List<TaxLot>? Lots;          // tax lots from a cost-basis export
    }

    // "Update cost basis only": the review only sets cost basis (and acquired / lots) on holdings already in the
    // portfolio; shares never change, nothing is added or removed.
    private bool _basisMode;

    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _subtitle = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _body = new() { Spacing = 10 };
    private readonly ScrollViewer _scroll;

    public event Action? HomeRequested;

    public StocksPage()
    {
        _title.FontSize = Font("FontTitle");
        _subtitle.FontSize = Font("FontCaption");
        _subtitle.Foreground = Res<Brush>("MutedText");
        var root = new Grid { Background = Res<Brush>("KioskBackground"), Padding = Res<Thickness>("PagePadding"), RowSpacing = Res<double>("Gap") };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { ColumnSpacing = Res<double>("Gap") };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Btn("", "Back", "PanelBorder", Back));
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Res<double>("Gap") };
        titleLine.Children.Add(_title);
        // Compact "+" right of the "Stocks" title (overview only): add a portfolio.
        _plus = Btn("", "", "TileCobalt", () => { _reviewNewName = ""; Go(View.AddPortfolio); });
        _plus.MinWidth = Res<double>("TouchTarget");
        AutomationProperties.SetName(_plus, "Add portfolio");
        ToolTipService.SetToolTip(_plus, "Add portfolio");
        _plus.VerticalAlignment = VerticalAlignment.Center;
        titleLine.Children.Add(_plus);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(titleLine);
        titles.Children.Add(_subtitle);
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        Grid.SetColumn(_actions, 2);
        header.Children.Add(_actions);
        _eye = Btn("", "", "PanelBorder", ToggleReveal);
        _eye.MinWidth = Res<double>("TouchTarget");
        Grid.SetColumn(_eye, 3);
        header.Children.Add(_eye);
        root.Children.Add(header);
        UpdateEye();

        _revealTimer.Tick += (_, _) => Conceal();
        // Any touch, click or scroll on the page restarts the reveal count.
        root.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => KeepRevealed()), handledEventsToo: true);
        root.AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, _) => KeepRevealed()), handledEventsToo: true);
        // Leaving the page (another page or Home) hides the amounts again.
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => { if (Visibility != Visibility.Visible) Conceal(); });

        _scroll = new ScrollViewer { Content = _body, Padding = new Thickness(0, 0, Res<double>("FabSize") + Res<double>("Gap") * 3, 0) };
        Grid.SetRow(_scroll, 1);
        root.Children.Add(_scroll);
        Content = root;
    }

    /// <param name="vision">The kiosk's picture reader (null when the assistant isn't set up).</param>
    /// <param name="hwnd">The kiosk window, for the file picker.</param>
    public void Initialize(StocksService? svc, Func<Vision?> vision, Func<nint> hwnd)
    {
        _svc = svc;
        _vision = vision;
        _hwnd = hwnd;
    }

    private void ToggleReveal()
    {
        _revealed = !_revealed;
        _revealTimer.Stop();
        if (_revealed) _revealTimer.Start();
        UpdateEye();
        Render(top: false);
    }

    private void KeepRevealed()
    {
        if (!_revealed) return;
        _revealTimer.Stop();
        _revealTimer.Start();
    }

    /// <summary>Hides the dollar amounts again (timer, leaving the page, idle).</summary>
    public void Conceal()
    {
        _revealTimer.Stop();
        if (!_revealed) return;
        _revealed = false;
        UpdateEye();
        // Redraw everything but a form someone is typing into (its amounts are their own input).
        if (_view is not (View.HoldingForm or View.AddPortfolio or View.RenamePortfolio)) Render(top: false);
    }

    private void UpdateEye()
    {
        if (_eye.Content is StackPanel sp && sp.Children.OfType<FontIcon>().FirstOrDefault() is { } icon) icon.Glyph = _revealed ? "" : "";
        var label = _revealed ? "Hide account totals" : "Show account totals for 5 minutes";
        AutomationProperties.SetName(_eye, label);
        ToolTipService.SetToolTip(_eye, label);
        _eye.Background = Res<Brush>(_revealed ? "TileAmber" : "PanelBorder");
    }

    /// <summary>An account total (all portfolios, or one portfolio's value): masked until revealed.</summary>
    private string Total(decimal v) => _revealed ? Money(v) : Masked;

    /// <summary>A per-holding dollar amount (value, cost, cash, CD value): always shown.</summary>
    private static string Acct(decimal v, bool signed = false) => Money(v, signed);

    private static string Acct(decimal? v) => v is { } x ? Acct(x) : "--";

    /// <summary>A change or gain / loss: arrow, dollars and percent (always shown).</summary>
    private static string AcctChange(decimal amount, decimal? pct) => $"{Arrow(pct ?? amount)} {Acct(amount, signed: true)}" + (pct is { } p ? $" ({Pct(p)})" : "");

    /// <summary>Opens the page on the overview.</summary>
    public void Show()
    {
        Conceal();
        _view = View.Overview;
        _note = "";
        Render(top: true);
        if (_svc is { } s && s.HasToken) _ = Task.Run(() => s.RefreshAsync());
    }

    /// <summary>New data arrived (UI thread): redraw the read-only views, never a form someone is typing into.</summary>
    public void Refresh()
    {
        if (_view is not (View.Overview or View.Portfolio or View.Holding)) return;
        // A holding page rebuilt every quote refresh would throw away the chart someone is reading (and reload it):
        // while the chart is being touched, and for a while after, the redraw waits.
        if (_view == View.Holding && ChartInUse()) { DeferRefresh(); return; }
        // Discover: only its lists redraw, so the search box keeps what's typed.
        if (RefreshDiscoverLists()) return;
        Render(top: false);
    }

    private bool _chartTouching;
    private DateTime _chartTouchedAt;
    private bool _refreshPending;
    private DispatcherTimer? _pendingTimer;

    private bool ChartInUse() => _chartTouching || DateTime.Now - _chartTouchedAt < TimeSpan.FromSeconds(20);

    private void ChartTouched(bool down)
    {
        _chartTouching = down;
        _chartTouchedAt = DateTime.Now;
    }

    private void DeferRefresh()
    {
        _refreshPending = true;
        if (_pendingTimer is null)
        {
            _pendingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _pendingTimer.Tick += (_, _) =>
            {
                if (_view == View.Holding && ChartInUse()) return;
                _pendingTimer.Stop();
                if (!_refreshPending) return;
                _refreshPending = false;
                Refresh();
            };
        }
        _pendingTimer.Start();
    }

    private void Go(View view, bool top = true)
    {
        _view = view;
        _armed = null;
        _chartTouching = false;
        _chartTouchedAt = default;
        _refreshPending = false;
        Render(top);
    }

    private void Back()
    {
        _note = "";
        switch (_view)
        {
            case View.Overview: HomeRequested?.Invoke(); break;
            case View.Drill: DrillBack(); break;
            case View.Portfolio: _tab = Tab.Accounts; Go(View.Overview); break;
            case View.Holding or View.RenamePortfolio or View.AddToPortfolio: Go(View.Portfolio); break;
            case View.AccountSettings: Go(_pid is not null && _svc?.Find(_pid) is not null ? View.Portfolio : View.Overview); break;
            case View.HoldingForm: Go(_editing is not null && _symbol is not null ? View.Holding : _pid is not null && _svc?.Find(_pid) is not null ? View.Portfolio : View.Overview); break;
            case View.Review: _basisMode = false; Go(_reviewTarget is not null && _svc?.Find(_reviewTarget) is not null ? View.Portfolio : View.Overview); break;
            case View.Screenshots:
                if (!_shotsAdding) _basisMode = false;
                _shots.Clear();
                Go(_shotsAdding ? View.Review : _shotsTarget is not null && _svc?.Find(_shotsTarget) is not null ? View.Portfolio : View.Overview);
                break;
            default: Go(View.Overview); break;
        }
    }

    private void Render(bool top)
    {
        var offset = _scroll.VerticalOffset;
        _body.Children.Clear();
        _actions.Children.Clear();
        _subtitle.Text = "";
        _plus.Visibility = _view == View.Overview && _tab == Tab.Accounts && _svc is not null ? Visibility.Visible : Visibility.Collapsed;
        if (_svc is null)
        {
            _title.Text = "Stocks";
            _body.Children.Add(Caption("Stocks is turned off (stocks.enabled in settings).", "MutedText"));
            return;
        }
        if (_note.Length > 0) _body.Children.Add(Caption(_note, "AccentText"));
        switch (_view)
        {
            case View.Overview: RenderOverview(); break;
            case View.Portfolio: RenderPortfolio(); break;
            case View.Holding: RenderHolding(); break;
            case View.AddPortfolio: RenderAddPortfolio(); break;
            case View.RenamePortfolio: RenderRename(); break;
            case View.HoldingForm: RenderHoldingForm(); break;
            case View.Review: RenderReview(); break;
            case View.Screenshots: RenderScreenshots(); break;
            case View.AddToPortfolio: RenderAddToPortfolio(); break;
            case View.Drill: RenderDrill(); break;
            case View.AccountSettings: RenderAccountSettings(); break;
        }
        _scroll.ChangeView(null, top ? 0 : offset, null, disableAnimation: true);
    }

    // ---- Overview -------------------------------------------------------------------------------

    private void RenderOverview()
    {
        var snap = _svc!.Snapshot();
        _title.Text = "Stocks";
        _subtitle.Text = StatusLine(snap);
        _actions.Children.Add(Btn("", "Refresh", "PanelBorder", () => _ = RefreshNowAsync()));

        _body.Children.Add(TabBar());
        if (!snap.HasToken || snap.Problem is not null) _body.Children.Add(ProblemPanel(snap));
        switch (_tab)
        {
            case Tab.Insights: RenderInsightsTab(snap); break;
            case Tab.Discover: RenderDiscoverTab(); break;
            case Tab.Accounts: RenderAccountsTab(snap); break;
            case Tab.Retirement: RenderRetirementTab(); break;
        }
    }

    private async Task RefreshNowAsync()
    {
        if (_svc is null) return;
        _note = "Updating…";
        Render(top: false);
        await Task.Run(() => _svc.RefreshAsync(force: true));
        _note = "";
        Render(top: false);
    }

    private static string StatusLine(StocksService.StocksSnapshot s)
    {
        var parts = new List<string> { MarketStatus(s.Clock) };
        if (s.AsOf is { } at) parts.Add("as of " + (at.Date == DateTime.Today ? at.ToString("h:mm tt", Us) : at.ToString("ddd MMM d h:mm tt", Us)));
        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }

    private static string MarketStatus(Tradier.MarketClock? c)
    {
        if (c is null) return "";
        var state = c.State switch { "open" => "Market open", "premarket" => "Pre-market", "postmarket" => "After hours", _ => "Market closed" };
        var next = c.NextState switch { "open" => "opens", "premarket" => "pre-market", "postmarket" => "closes", "closed" => "after hours end", _ => c.NextState };
        if (c.NextChange.Length == 0) return state;
        var when = TimeOnly.TryParse(c.NextChange, Us, out var t) ? t.ToString("h:mm tt", Us) : c.NextChange;
        return $"{state} · {next} {when} ET";
    }

    private UIElement ProblemPanel(StocksService.StocksSnapshot s)
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Text(s.HasToken ? $"Can't update: {s.Problem}" : (s.Problem ?? "Add your Tradier token…"), "FontBody", s.HasToken ? "AlertBrush" : "AccentText", bold: true));
        if (!s.HasToken)
            panel.Children.Add(Caption("Put your Tradier API token on the first line of %APPDATA%\\SideCarMonitor\\tradier-token.txt " +
                                       "(optional second line: live or sandbox). SideCar only reads market data with it. " +
                                       "You can still add portfolios now; prices show once the token is in.", "MutedText"));
        if (s.AsOf is not null) panel.Children.Add(Caption("Showing the last saved prices.", "MutedText"));
        panel.Children.Add(Btn("", "Check again", "TileCobalt", () =>
        {
            _svc?.Client.Reload();
            _ = RefreshNowAsync();
        }));
        return Panel(panel);
    }

    private UIElement SummaryPanel(StocksService.StocksSnapshot s)
    {
        var t = s.Total;
        var stack = new StackPanel { Spacing = 8 };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        var value = new StackPanel();
        value.Children.Add(Caption("Total market value", "MutedText"));
        value.Children.Add(new TextBlock { Text = t.Priced > 0 ? Total(t.Value) : "--", FontSize = Font("FontBig"), FontWeight = FontWeights.SemiBold });
        top.Children.Add(value);
        top.Children.Add(Figure("Day change", t.Priced > 0 ? AcctChange(t.DayChange, t.DayChangePercent) : "--", t.DayChange));
        top.Children.Add(Figure("Unrealized gain/loss", t.Gain is { } g ? AcctChange(g, t.GainPercent) : "--", t.Gain));
        stack.Children.Add(top);
        if (!_revealed && t.Priced > 0) stack.Children.Add(Caption("Account totals are hidden: tap the eye at the top to show them for 5 minutes.", "MutedText"));
        if (t.Gain is not null && t.CostCovered < t.Priced) stack.Children.Add(Caption($"Gain covers {t.CostCovered} of {t.Priced} holdings (the rest have no cost basis).", "MutedText"));
        if (t.Unpriced > 0) stack.Children.Add(Caption($"{t.Unpriced} holding{(t.Unpriced == 1 ? "" : "s")} without a price yet.", "MutedText"));
        if (s.Allocation.CashPercent is { } cp && s.Allocation.FixedPercent is { } fp && (cp > 0 || fp > 0))
            stack.Children.Add(Caption($"Cash {cp:0.#}% · Fixed income {fp:0.#}%", "MutedText"));
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (Insights?.Build().Maturities is { } ms) stack.Children.Add(MaturitiesLine(ms));
        else
            foreach (var m in s.Maturities)
            {
                var matured = m.Days < 0;
                var line = $"{(matured ? "⚠" : "⏳")} {m.Name ?? m.Symbol}: {HoldingKinds.MaturityNote(m.Date, today)} ({m.Date.ToString("MMM d, yyyy", Us)})" + (m.Value is { } mv ? $" · {Acct(mv)}" : "");
                stack.Children.Add(Text(line, "FontCaption", matured ? "TileAmber" : "MutedText"));
            }

        if (s.Gainers.Count > 0 || s.Losers.Count > 0)
        {
            var movers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var h in s.Gainers.Concat(s.Losers)) movers.Children.Add(MoverChip(h, s));
            stack.Children.Add(Caption("Biggest movers today", "MutedText"));
            stack.Children.Add(HScroll(movers));
        }
        // Single-stock concentration only (never cash, CDs or bond funds); a very large diversified fund gets a quiet note.
        foreach (var w in s.Concentration)
            stack.Children.Add(Text($"⚠ {w.Symbol} is {w.Weight:0}% of {(w.Portfolio is null ? "everything" : w.Portfolio)} (single-stock concentration)", "FontCaption", "TileAmber"));
        foreach (var w in s.LargeFunds ?? [])
            stack.Children.Add(Caption($"Large fund position: {w.Symbol} is {w.Weight:0}% of {(w.Portfolio is null ? "everything" : w.Portfolio)}", "MutedText"));
        if (s.Portfolios.Count == 0)
            stack.Children.Add(Caption("No portfolios yet. Tap + next to Stocks, then enter holdings, import a CSV from your broker, or read a screenshot.", "MutedText"));
        return Panel(stack);
    }

    private Button MoverChip(HoldingFigures h, StocksService.StocksSnapshot s)
    {
        var b = Btn("", $"{Arrow(h.DayChangePercent)} {h.Symbol} {Pct(h.DayChangePercent)}", "PanelBorder", () =>
        {
            var p = s.Portfolios.FirstOrDefault(v => v.Portfolio.Holdings.Any(x => x.Symbol == h.Symbol));
            if (p is null) return;
            _tab = Tab.Accounts;
            _pid = p.Portfolio.Id;
            _symbol = h.Symbol;
            Go(View.Holding);
        });
        b.Foreground = ChangeBrush(h.DayChangePercent);
        return b;
    }

    private FrameworkElement PortfolioCard(StocksService.PortfolioView v)
    {
        var f = v.Figures;
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(new TextBlock { Text = v.Portfolio.Name, FontSize = Font("FontTitle"), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        stack.Children.Add(new TextBlock { Text = f.Priced > 0 ? Total(f.Value) : v.Portfolio.Holdings.Count == 0 ? "Empty" : "--", FontSize = Font("FontTileValue") });
        stack.Children.Add(Text(f.Priced > 0 ? "Day " + AcctChange(f.DayChange, f.DayChangePercent) : " ", "FontBody", Brush(f.DayChange)));
        if (f.Gain is { } g) stack.Children.Add(Text("Unrealized " + AcctChange(g, f.GainPercent), "FontCaption", Brush(g)));
        if (v.Series.Count >= 2)
        {
            // The portfolio's value line is an account total: drawn (no axis or labels) only while revealed.
            var values = v.Series.Select(p => p.Value).ToList();
            if (_revealed) stack.Children.Add(LineChart(values, Font("FontBody") * 2.2, ChangeBrush(values[^1] - values[0])));
            stack.Children.Add(Caption($"Month: {AcctChange(values[^1] - values[0], StockMath.PercentChange(values[0], values[^1]))}", "MutedText"));
        }
        var movers = StockMath.Movers(f.Holdings, 2, true).Concat(StockMath.Movers(f.Holdings, 2, false)).ToList();
        if (movers.Count > 0)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
            foreach (var m in movers) line.Children.Add(Text($"{Arrow(m.DayChangePercent)} {m.Symbol} {Pct(m.DayChangePercent)}", "FontCaption", Brush(m.DayChangePercent)));
            stack.Children.Add(line);
        }
        stack.Children.Add(Caption($"{v.Portfolio.Holdings.Count} holding{(v.Portfolio.Holdings.Count == 1 ? "" : "s")}", "MutedText"));
        var b = CardButton(stack, () => { _tab = Tab.Accounts; _pid = v.Portfolio.Id; _sort = "value"; Go(View.Portfolio); });
        AutomationProperties.SetName(b, v.Portfolio.Name);
        return b;
    }

    // ---- Portfolio --------------------------------------------------------------------------------

    private StocksService.PortfolioView? CurrentPortfolio(StocksService.StocksSnapshot snap) => snap.Portfolios.FirstOrDefault(p => p.Portfolio.Id == _pid);

    private void RenderPortfolio()
    {
        var snap = _svc!.Snapshot();
        if (CurrentPortfolio(snap) is not { } v) { Go(View.Overview); return; }
        var f = v.Figures;
        _title.Text = v.Portfolio.Name;
        _subtitle.Text = StatusLine(snap);
        var acct = Insights?.ForPortfolio(v.Portfolio.Id);
        _body.Children.Add(AccountStrip(v, acct));

        var summary = new Grid { ColumnSpacing = 24 };
        var heads = new List<StackPanel>
        {
            Figure("Market value", f.Priced > 0 ? Total(f.Value) : "--", null),
            Figure("Day change", f.Priced > 0 ? AcctChange(f.DayChange, f.DayChangePercent) : "--", f.DayChange),
            Figure("Unrealized gain/loss", f.Gain is { } g ? AcctChange(g, f.GainPercent) : "--", f.Gain),
            Figure("Yield", acct?.Income.YieldPct is { } yp ? yp.ToString("0.00", Us) + "%" : "--", null),
            Figure("Cash", v.Allocation.CashPercent is { } cpp ? cpp.ToString("0.0", Us) + "%" : "--", null),
        };
        for (var i = 0; i < heads.Count; i++)
        {
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(i < 3 ? 1.6 : 1, GridUnitType.Star) });
            Grid.SetColumn(heads[i], i);
            summary.Children.Add(heads[i]);
        }
        var summaryPanel = new StackPanel { Spacing = 6 };
        summaryPanel.Children.Add(summary);
        if (f.Gain is not null && f.CostCovered < f.Priced) summaryPanel.Children.Add(Caption($"Unrealized gain/loss covers {f.CostCovered} of {f.Priced} holdings (the rest have no cost basis).", "MutedText"));
        if (!_revealed && f.Priced > 0) summaryPanel.Children.Add(Caption("Market value is hidden: tap the eye to show account totals for 5 minutes.", "MutedText"));
        _body.Children.Add(Panel(summaryPanel));
        foreach (var c in StockMath.Concentrated(f, classify: StocksService.Classifier(v.Portfolio.Holdings, snap.Quotes)))
            _body.Children.Add(c.Fund
                ? Caption($"Large fund position: {c.Symbol} is {c.Weight:0}% of this portfolio", "MutedText")
                : Text($"⚠ {c.Symbol} is {c.Weight:0}% of this portfolio (single-stock concentration)", "FontCaption", "TileAmber"));

        // Every portfolio action lives under "…" in the header; Delete still needs a second tap (shown here).
        _actions.Children.Add(PortfolioMenu(v.Portfolio));
        var deleteKey = $"delete|{v.Portfolio.Id}";
        if (_armed == deleteKey)
        {
            var confirm = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            confirm.Children.Add(Confirm(deleteKey, "", "Delete portfolio", "AlertBrush", () =>
            {
                _svc.DeletePortfolio(v.Portfolio.Id);
                _note = $"Deleted {v.Portfolio.Name}.";
                Go(View.Overview);
            }));
            confirm.Children.Add(Btn("", "Keep it", "PanelBorder", () => { _armed = null; Render(top: false); }));
            _body.Children.Add(confirm);
        }

        if (v.Portfolio.Holdings.Count == 0)
        {
            _body.Children.Add(Caption("No holdings yet.", "MutedText"));
            _body.Children.Add(Btn("", "Add holdings", "TileCobalt", () => Go(View.AddToPortfolio)));
            return;
        }

        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        chips.Children.Add(Caption("Sort", "MutedText"));
        foreach (var (key, label) in new[] { ("value", "Market value"), ("day", "Day %"), ("gain", "Unrealized $"), ("gainpct", "Unrealized %"), ("weight", "Weight"), ("yield", "Yield"), ("rating", "Rating"), ("symbol", "Symbol") })
            chips.Children.Add(Btn("", label, _sort == key ? "TileCobalt" : "PanelBorder", () => { _sort = key; Render(top: false); }));
        _body.Children.Add(HScroll(chips));

        var yields = acct?.Income.Holdings.ToDictionary(x => x.Symbol, x => x.YieldPct, StringComparer.OrdinalIgnoreCase) ?? [];
        _body.Children.Add(TableRow(null, ["Holding", "Shares", "Price", "Day %", "Market value", "Weight", "Cost basis", "Unrealized G/L", "Yield"], header: true));
        IEnumerable<HoldingFigures> rows = f.Holdings;
        rows = _sort switch
        {
            "day" => rows.OrderByDescending(h => h.DayChangePercent ?? decimal.MinValue),
            "gain" => rows.OrderByDescending(h => h.Gain ?? decimal.MinValue),
            "gainpct" => rows.OrderByDescending(h => h.GainPercent ?? decimal.MinValue),
            "yield" => rows.OrderByDescending(h => yields.GetValueOrDefault(h.Symbol) ?? -1),
            "weight" => rows.OrderByDescending(h => h.Weight ?? -1),
            "symbol" => rows.OrderBy(h => h.Symbol, StringComparer.Ordinal),
            "rating" => rows.OrderByDescending(h => Ratings?.Summary(h.Symbol)?.Score ?? -1),
            _ => rows.OrderByDescending(h => h.Value ?? -1),
        };
        foreach (var h in rows)
        {
            var q = snap.Quotes.GetValueOrDefault(h.Symbol);
            var stored = v.Portfolio.Holdings.FirstOrDefault(x => x.Symbol == h.Symbol);
            var manual = stored?.IsManual == true;
            if (manual) q = null;
            var kind = stored?.KindOrStock ?? HoldingKinds.Stock;
            var cells = new[]
            {
                (manual ? KindTitle(stored!) : h.Symbol) + (stored?.Monitored == true ? " ◉" : ""),
                kind == HoldingKinds.Cash ? "--" : kind == HoldingKinds.Fixed ? Money(h.Shares) : Shares(h.Shares),
                UnitPriceText(stored, h.Price), manual ? "–" : h.DayChangePercent is { } d ? $"{Arrow(d)} {Pct(d)}" : "--",
                h.Value is { } val ? Acct(val) : "--", h.Weight is { } w ? $"{w:0.0}%" : "--", h.Cost is { } cb ? Acct(cb) : "--",
                h.Gain is { } gn ? $"{Arrow(gn)} {Acct(gn, signed: true)}" + (h.GainPercent is { } gp ? $"\n{Pct(gp)}" : "") : "--",
                yields.GetValueOrDefault(h.Symbol) is { } yv ? $"{yv:0.00}%" : kind == HoldingKinds.Cash && stored?.Rate is { } cy ? $"{cy:0.00}%" : "--",
            };
            var badge = kind == HoldingKinds.Stock ? (q?.Type is "etf" ? "ETF" : "Stock") : HoldingKinds.Label(kind);
            var name = badge + " · " + (manual ? ManualLine(stored!) : q?.Description ?? (q is null && snap.HasToken && snap.AsOf is not null ? "No quote for this symbol" : ""));
            if (!manual && Ratings?.Summary(h.Symbol) is { } rt && SideCarTasks.StockRating.Rank(rt.Rating) >= 0)
                name += $" · Rated {rt.Rating}" + (rt.Previous is { } was && rt.ChangedOn is { } on && on >= DateOnly.FromDateTime(DateTime.Today.AddDays(-7)) ? $" (was {was})" : "");
            var row = TableRow(name, cells, header: false, dayChange: manual ? null : h.DayChangePercent, gain: h.Gain);
            var b = CardButton(row, () => { _symbol = h.Symbol; _range = "1M"; Go(View.Holding); });
            b.Padding = Res<Thickness>("RowPadding");
            AutomationProperties.SetName(b, $"{h.Symbol} {cells[4]}");
            _body.Children.Add(b);
        }
        _body.Children.Add(Caption("◉ = monitored. Prices: Tradier" + (snap.AsOf is { } at ? $", as of {at.ToString(at.Date == DateTime.Today ? "h:mm tt" : "ddd MMM d h:mm tt", Us)}" : "") +
                                   "; cash, CDs and other holdings use their manual price. Unrealized G/L = market value − cost basis.", "MutedText"));
        if (acct is null) return;
        _body.Children.Add(AllocationPanel(acct));
        var cols = new Grid { ColumnSpacing = Res<double>("Gap") };
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel { Spacing = Res<double>("Gap") };
        var right = new StackPanel { Spacing = Res<double>("Gap") };
        left.Children.Add(IncomeByHoldingPanel(acct, v));
        right.Children.Add(AccountPerformancePanel(acct));
        if (acct.Ladder.Count > 0) right.Children.Add(LadderPanel(acct));
        Grid.SetColumn(right, 1);
        cols.Children.Add(left);
        cols.Children.Add(right);
        _body.Children.Add(cols);
    }

    private static Grid TableRow(string? name, string[] cells, bool header, decimal? dayChange = null, decimal? gain = null)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        foreach (var w in new[] { 2.3, 1.0, 1.1, 1.0, 1.4, 0.8, 1.4, 1.5, 0.8 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        for (var i = 0; i < cells.Length; i++)
        {
            var brush = header ? Res<Brush>("MutedText") : i == 3 ? ChangeBrush(dayChange) : i == 7 ? ChangeBrush(gain) : new SolidColorBrush(Microsoft.UI.Colors.White);
            FrameworkElement cell = new TextBlock
            {
                Text = cells[i], FontSize = Font(header || i > 0 ? "FontCaption" : "FontBody"), Foreground = brush, TextAlignment = i == 0 ? TextAlignment.Left : TextAlignment.Right,
                FontWeight = i == 0 && !header ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            };
            if (i == 0 && !string.IsNullOrEmpty(name))
            {
                var s = new StackPanel();
                s.Children.Add(cell);
                s.Children.Add(new TextBlock { Text = name, FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), TextTrimming = TextTrimming.CharacterEllipsis });
                cell = s;
            }
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }
        if (header) grid.Margin = new Thickness(Res<Thickness>("RowPadding").Left + 8, 0, Res<Thickness>("RowPadding").Right + 8, 0);
        return grid;
    }

    /// <summary>The portfolio's "…" button: Add holding, Import CSV, From screenshots, Paste screenshot, Rename, Delete.</summary>
    private Button PortfolioMenu(StocksService.Portfolio p)
    {
        var more = Btn("", "", "PanelBorder", () => { });
        more.MinWidth = Res<double>("TouchTarget");
        AutomationProperties.SetName(more, "Portfolio actions");
        ToolTipService.SetToolTip(more, "Portfolio actions");
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        void Item(string glyph, string text, Action click)
        {
            var item = new MenuFlyoutItem
            {
                Text = text, Icon = new FontIcon { Glyph = glyph }, FontSize = Font("FontBody"), MinHeight = Res<double>("TouchTarget"),
                Padding = Res<Thickness>("PanelPadding"),
            };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        Item("", "Add holding", () => Go(View.AddToPortfolio));
        Item("", "Import CSV", () => _ = ImportCsvAsync(p.Id));
        Item("", "From screenshots", () => _ = ImportScreenshotAsync(p.Id, paste: false));
        Item("", "Paste screenshot", () => _ = ImportScreenshotAsync(p.Id, paste: true));
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("\uE713", "Account settings", () => OpenAccountSettings(p.Id));
        Item("", "Rename", () => { _reviewNewName = p.Name; Go(View.RenamePortfolio); });
        Item("", "Delete portfolio…", () =>
        {
            // Arms the confirm button on the page: a second tap there deletes.
            _armed = $"delete|{p.Id}";
            _armTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _armTimer.Stop();
            _armTimer.Interval = TimeSpan.FromSeconds(8);
            _armTimer.Tick -= Disarm;
            _armTimer.Tick += Disarm;
            _armTimer.Start();
            Render(top: true);
        });
        more.Flyout = menu;
        return more;
    }

    /// <summary>Add inside a portfolio: enter a holding (any kind), import a CSV, or read screenshots, all from here.</summary>
    private void RenderAddToPortfolio()
    {
        var p = _pid is null ? null : _svc!.Find(_pid);
        if (p is null) { Go(View.Overview); return; }
        _title.Text = $"Add to {p.Name}";
        _subtitle.Text = "Stocks, ETFs, cash, CDs and bonds, or anything else with a price";
        var row = new StackPanel { Spacing = 8 };
        row.Children.Add(Wide(Btn("", "Enter a holding", "TileCobalt", () => { _editing = null; _symbol = null; _form.Clear(); _formKind = HoldingKinds.Stock; Go(View.HoldingForm); })));
        row.Children.Add(Wide(Btn("", "Import a CSV from your broker", "TileSteel", () => { _basisMode = false; _ = ImportCsvAsync(p.Id); })));
        row.Children.Add(Wide(Btn("", "Read screenshots of your holdings", "TileSteel", () => { _basisMode = false; _ = ImportScreenshotAsync(p.Id, paste: false); })));
        row.Children.Add(Wide(Btn("", "Paste a screenshot from the clipboard", "TileSteel", () => { _basisMode = false; _ = ImportScreenshotAsync(p.Id, paste: true); })));
        row.Children.Add(Label("Update cost basis only (never changes shares)"));
        row.Children.Add(Wide(Btn("", "From a cost-basis or gain/loss export (CSV)", "TileSteel", () => { _basisMode = true; _ = ImportCsvAsync(p.Id); })));
        row.Children.Add(Wide(Btn("", "From screenshots of a cost-basis page", "TileSteel", () => { _basisMode = true; _ = ImportScreenshotAsync(p.Id, paste: false); })));
        row.Children.Add(Wide(Btn("", "Cancel", "PanelBorder", () => Go(View.Portfolio))));
        _body.Children.Add(row);
    }

    /// <summary>A manual holding's first line: its name (or symbol) and kind.</summary>
    private static string KindTitle(StocksService.Holding h) => h.KindOrStock switch
    {
        HoldingKinds.Cash => h.Name is { Length: > 0 } n && n != "--" ? n : h.Symbol == "CASH" ? "Cash" : h.Symbol,
        _ => h.Symbol.StartsWith("FI-", StringComparison.Ordinal) || h.Symbol.StartsWith("OT-", StringComparison.Ordinal) ? h.Name ?? h.Symbol : h.Symbol,
    };

    /// <summary>The price column: a quote, a manual price per share, a CD's % of par, or nothing for cash.</summary>
    private static string UnitPriceText(StocksService.Holding? h, decimal? quoted) => h?.KindOrStock switch
    {
        HoldingKinds.Cash => "--",
        HoldingKinds.Fixed => h.Price is { } pp ? $"{pp.ToString("0.00#", Us)}%" : "--",
        HoldingKinds.Other => h.Price is { } op ? Money(op) : "--",
        _ => quoted is { } q ? Money(q) : "--",
    };

    /// <summary>A manual holding's second line: kind badge, "manual price · as of …", maturity and rate.</summary>
    private static string ManualLine(StocksService.Holding h)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var parts = new List<string> { HoldingKinds.Label(h.Kind) };
        if (h.KindOrStock == HoldingKinds.Fixed)
        {
            if (h.Rate is { } r) parts.Add($"{r.ToString("0.###", Us)}%");
            if (HoldingKinds.MaturityNote(h.Maturity, today) is { } mn) parts.Add(mn);
        }
        if (h.KindOrStock == HoldingKinds.Cash) parts.Add(CashRates.ApyLabel(h.Rate) ?? "rate not set");
        if (h.KindOrStock == HoldingKinds.Other && h.Name is { Length: > 0 } n && !h.Symbol.StartsWith("OT-", StringComparison.Ordinal)) parts.Add(n);
        parts.Add("manual price" + (h.AsOf is { } a ? " · as of " + a.ToString("MMM d", Us) : ""));
        return string.Join(" · ", parts);
    }

    private void RenderRename()
    {
        var p = _pid is null ? null : _svc!.Find(_pid);
        if (p is null) { Go(View.Overview); return; }
        _title.Text = "Rename portfolio";
        var box = Box("Name", _reviewNewName);
        box.TextChanged += (_, _) => _reviewNewName = box.Text;
        _body.Children.Add(Label("Name"));
        _body.Children.Add(box);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(Btn("", "Save", "TileCobalt", () =>
        {
            if (string.IsNullOrWhiteSpace(_reviewNewName)) { _note = "Give it a name."; Render(top: true); return; }
            _svc!.RenamePortfolio(p.Id, _reviewNewName);
            _note = "";
            Go(View.Portfolio);
        }));
        row.Children.Add(Btn("", "Cancel", "PanelBorder", () => Go(View.Portfolio)));
        _body.Children.Add(row);
        FocusLater(box);
    }

    // ---- Add portfolio ----------------------------------------------------------------------------

    private void RenderAddPortfolio()
    {
        _title.Text = "Add portfolio";
        _subtitle.Text = "Name it, then add holdings";
        var box = Box("e.g. Brokerage, Roth IRA, 401(k)", _reviewNewName);
        box.TextChanged += (_, _) => _reviewNewName = box.Text;
        _body.Children.Add(Label("Name"));
        _body.Children.Add(box);
        string Name() => string.IsNullOrWhiteSpace(_reviewNewName) ? "Portfolio" : _reviewNewName.Trim();

        _body.Children.Add(Label("Then"));
        var row = new StackPanel { Spacing = 8 };
        row.Children.Add(Wide(Btn("", "Enter holdings by hand", "TileCobalt", () =>
        {
            var p = _svc!.AddPortfolio(Name());
            _pid = p.Id;
            _editing = null;
            _symbol = null;
            _form.Clear();
            _formKind = HoldingKinds.Stock;
            Go(View.HoldingForm);
        })));
        row.Children.Add(Wide(Btn("", "Import a CSV from your broker", "TileSteel", () => _ = ImportCsvAsync(null))));
        row.Children.Add(Wide(Btn("", "Read a screenshot of your holdings", "TileSteel", () => _ = ImportScreenshotAsync(null, paste: false))));
        row.Children.Add(Wide(Btn("", "Paste a screenshot from the clipboard", "TileSteel", () => _ = ImportScreenshotAsync(null, paste: true))));
        row.Children.Add(Wide(Btn("", "Create it empty", "PanelBorder", () =>
        {
            var p = _svc!.AddPortfolio(Name());
            _pid = p.Id;
            Go(View.Portfolio);
        })));
        _body.Children.Add(row);
        FocusLater(box);
    }

    // ---- Holding detail ---------------------------------------------------------------------------

    private void RenderHolding()
    {
        var snap = _svc!.Snapshot();
        var v = CurrentPortfolio(snap);
        var h = v?.Figures.Holdings.FirstOrDefault(x => x.Symbol == _symbol);
        var stored = v?.Portfolio.Holdings.FirstOrDefault(x => x.Symbol == _symbol);
        if (v is null || h is null || stored is null) { Go(v is null ? View.Overview : View.Portfolio); return; }
        if (stored.IsManual) { RenderManualHolding(v, h, stored); return; }
        var q = snap.Quotes.GetValueOrDefault(h.Symbol);
        _title.Text = q is null ? h.Symbol : $"{h.Symbol} · {q.Description}";
        _subtitle.Text = $"{v.Portfolio.Name} · {StatusLine(snap)}";

        var priceRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        var price = new StackPanel();
        price.Children.Add(Caption("Last price", "MutedText"));
        price.Children.Add(new TextBlock { Text = q?.Last is { } last ? Money(last) : "--", FontSize = Font("FontBig"), FontWeight = FontWeights.SemiBold });
        priceRow.Children.Add(price);
        priceRow.Children.Add(Figure("Day change", q?.Change is { } ch ? $"{Arrow(ch)} {Money(ch, signed: true)} ({Pct(q.ChangePercent)})" : "--", q?.Change));
        if (q?.TradeTime is { } tt) priceRow.Children.Add(Figure("Last trade", tt.ToLocalTime().ToString(tt.ToLocalTime().Date == DateTime.Today ? "h:mm tt" : "ddd MMM d h:mm tt", Us), null));
        _body.Children.Add(Panel(priceRow));
        if (Drilldowns is not null)
        {
            var scen = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            scen.Children.Add(Btn("", "Scenarios: exit, trim, hold, add, double", "TileCobalt", () => OpenDrill($"/api/stocks/scenarios/{Uri.EscapeDataString(h.Symbol)}?portfolio={Uri.EscapeDataString(v.Portfolio.Id)}")));
            var rated = Ratings?.Summary(h.Symbol);
            scen.Children.Add(Btn("\uE721", rated is { } rr && SideCarTasks.StockRating.Rank(rr.Rating) >= 0 ? $"SideCar Rating: {rr.Rating}" : "SideCar Rating",
                rated is null ? "PanelBorder" : RatingBrush(rated.Rating), () => OpenDrill(DiscoverPath(h.Symbol))));
            if (Insights?.RiskShareOf(h.Symbol) is { } rs && snap.Total.Holdings.FirstOrDefault(x => x.Symbol == h.Symbol)?.Weight is { } twAll)
                scen.Children.Add(Caption($"{twAll:0.#}% of the money · {rs:0.#}% of the portfolio's risk", rs >= 2 * (double)twAll && rs >= 8 ? "TileAmber" : "MutedText"));
            _body.Children.Add(scen);
        }

        // Chart with range chips.
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var r in new[] { "1D", "1M", "1Y", "5Y" })
            chips.Children.Add(Btn("", r, _range == r ? "TileCobalt" : "PanelBorder", () => { _range = r; Render(top: false); }));
        var chartHost = new Grid { MinHeight = Font("FontBody") * 7 };
        chartHost.Children.Add(Caption(_svc.HasToken ? "Loading chart…" : "Charts need the Tradier token.", "MutedText"));
        var chartPanel = new StackPanel { Spacing = 8 };
        chartPanel.Children.Add(chips);
        chartPanel.Children.Add(chartHost);
        _body.Children.Add(Panel(chartPanel));
        if (_svc.HasToken) _ = LoadChartAsync(h.Symbol, _range, chartHost, q?.PrevClose, h.CostPerShare);

        // Market stats.
        if (q is not null)
        {
            var stats = new Grid { ColumnSpacing = 24, RowSpacing = 6 };
            for (var c = 0; c < 3; c++) stats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var items = new (string, string)[]
            {
                ("Day range", Range(q.Low, q.High)), ("52-week range", Range(q.Week52Low, q.Week52High)), ("Volume", Big(q.Volume)),
                ("Open", q.Open is { } o ? Money(o) : "--"), ("Previous close", q.PrevClose is { } pc ? Money(pc) : "--"), ("Avg volume", Big(q.AverageVolume)),
            };
            for (var i = 0; i < items.Length; i++)
            {
                if (i % 3 == 0) stats.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var cell = Figure(items[i].Item1, items[i].Item2, null);
                Grid.SetRow(cell, i / 3);
                Grid.SetColumn(cell, i % 3);
                stats.Children.Add(cell);
            }
            _body.Children.Add(Panel(stats));
        }
        if (Insights is not null)
        {
            var statsHost = new StackPanel { Spacing = 8 };
            statsHost.Children.Add(PanelTitle("Key stats"));
            statsHost.Children.Add(Caption("Loading fundamentals…", "MutedText"));
            _body.Children.Add(Panel(statsHost));
            _ = LoadStatsAsync(h.Symbol, statsHost, q);
        }

        // Your position.
        var pos = new Grid { ColumnSpacing = 24, RowSpacing = 6 };
        for (var c = 0; c < 3; c++) pos.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mine = new List<(string, string, decimal?)>
        {
            ("Shares", Shares(h.Shares), null), ("Market value", h.Value is { } val ? Acct(val) : "--", null),
            ("Weight", (h.Weight is { } w ? $"{w:0.0}% of account" : "--") + (snap.Total.Holdings.FirstOrDefault(x => x.Symbol == h.Symbol)?.Weight is { } tw && snap.Portfolios.Count > 1 ? $" · {tw:0.0}% overall" : ""), null),
            ("Average cost", h.CostPerShare is { } cps ? Money(cps) : "Not set", null), ("Cost basis", h.Cost is { } cb ? Acct(cb) : "--", null),
            ("Unrealized gain/loss", h.Gain is { } g ? AcctChange(g, h.GainPercent) : "--", h.Gain),
            ("Day change", h.DayChange is { } dc ? AcctChange(dc, h.DayChangePercent) : "--", h.DayChange),
        };
        if (stored.Acquired is { } acq) mine.Add(("Acquired", acq.ToString("MMM d, yyyy", Us), null));
        for (var i = 0; i < mine.Count; i++)
        {
            if (i % 3 == 0) pos.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var cell = Figure(mine[i].Item1, mine[i].Item2, mine[i].Item3);
            Grid.SetRow(cell, i / 3);
            Grid.SetColumn(cell, i % 3);
            pos.Children.Add(cell);
        }
        var posPanel = new StackPanel { Spacing = 8 };
        posPanel.Children.Add(Text("Your position", "FontBody", "MutedText", bold: true));
        posPanel.Children.Add(pos);
        if (!string.IsNullOrWhiteSpace(stored.Note)) posPanel.Children.Add(Caption(stored.Note, "MutedText"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Btn("", "Edit", "TileCobalt", () => EditHolding(stored)));
        buttons.Children.Add(Confirm($"remove|{v.Portfolio.Id}|{h.Symbol}", "", "Remove", "PanelBorder", () =>
        {
            _svc.RemoveHolding(v.Portfolio.Id, h.Symbol);
            _note = $"Removed {h.Symbol}.";
            Go(View.Portfolio);
        }));
        posPanel.Children.Add(buttons);
        _body.Children.Add(Panel(posPanel));
        _body.Children.Add(MonitorPanel(v.Portfolio, stored));
    }

    // ---- Position monitoring: the Monitor switch and the position file ----------------------------

    /// <summary>The Monitor switch for a stock or CD / bond, and (when on) the position file with "Add a note".</summary>
    private UIElement MonitorPanel(StocksService.Portfolio p, StocksService.Holding stored)
    {
        var panel = new StackPanel { Spacing = 8 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        head.Children.Add(Text("Monitor", "FontBody", "MutedText", bold: true));
        var on = stored.Monitored;
        head.Children.Add(Btn(on ? "" : "", on ? "On: watching this position" : "Off", on ? "TileEmerald" : "PanelBorder", () =>
        {
            var why = _svc!.SetMonitor(p.Id, stored.Symbol, !on);
            _note = why ?? (!on ? $"Monitoring {stored.Symbol}: SideCar will write its position file and tell you in Workstream when something matters." : $"Stopped monitoring {stored.Symbol}.");
            Render(top: false);
        }));
        panel.Children.Add(head);
        if (!on)
        {
            panel.Children.Add(Caption(stored.KindOrStock == HoldingKinds.Fixed
                ? "Turn on for maturity reminders and a place in the weekly portfolio note."
                : "Turn on and SideCar watches it like a portfolio manager: unusual moves for this stock, filings, earnings and key dates, with advice in Workstream only when it matters.", "MutedText"));
            return Panel(panel);
        }
        var file = PositionFiles?.Get(stored.Symbol);
        if (file is null || file.IsEmpty)
            panel.Children.Add(Caption(stored.KindOrStock == HoldingKinds.Fixed ? "Watching the maturity date." : "The position file is being written (the monitor's next turn).", "MutedText"));
        if (file is not null)
        {
            void Section(string title, string text)
            {
                if (text.Length == 0) return;
                panel.Children.Add(Label(title));
                panel.Children.Add(new TextBlock { Text = text, FontSize = Font("FontCaption"), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) });
            }
            if (file.UserNotes.Count > 0)
            {
                panel.Children.Add(Label("Your notes (the monitor follows these)"));
                foreach (var n in file.UserNotes.AsEnumerable().Reverse().Take(6))
                    panel.Children.Add(Text($"{n.At.ToString("MMM d", Us)}: {n.Text}", "FontCaption", "TileAmber"));
            }
            Section("Thesis", file.Thesis);
            Section("What matters", file.WhatMatters);
            Section("What would change the view", file.WhatWouldChange);
            Section("Key dates", string.Join("\n", file.KeyDates.Select(d => d.Date.Length > 0 ? $"{d.Date}: {d.What}" : d.What)));
            Section("Levels", file.Levels);
            Section("Sensitivity", $"{file.Sensitivity:0.##}" + (file.SensitivityWhy.Length > 0 ? $" · {file.SensitivityWhy}" : ""));
            Section("Next check", file.NextCheck);
            if (file.LastReviewed is { } lr) panel.Children.Add(Caption($"Last reviewed {lr.ToString("ddd MMM d, h:mm tt", Us)}" + (file.Reviewed.Length > 0 ? $": {file.Reviewed}" : ""), "MutedText"));
            if (file.Log.Count > 0)
            {
                panel.Children.Add(Label("Recent looks"));
                foreach (var l in file.Log.AsEnumerable().Reverse().Take(5))
                    panel.Children.Add(Caption($"{l.At.ToString("MMM d h:mm tt", Us)} · {l.Reason}{(l.Published is "none" or "" ? "" : " · sent " + l.Published)}: {l.Summary}", "MutedText"));
            }
        }
        // The user's correction: kept, shown first and always respected by the monitor.
        var box = Box("Add a note for the monitor, e.g. I hold it for the dividend", "");
        box.AcceptsReturn = false;
        box.TextWrapping = TextWrapping.Wrap;
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(box);
        var save = Btn("", "Save note", "TileCobalt", () =>
        {
            if (box.Text.Trim().Length == 0 || PositionFiles is null) return;
            PositionFiles.Edit(stored.Symbol, f => SideCarTasks.PositionFiles.AddUserNote(f, box.Text, "kiosk", DateTime.Now));
            _note = "Note saved: the monitor will follow it.";
            Render(top: false);
        });
        Grid.SetColumn(save, 1);
        row.Children.Add(save);
        panel.Children.Add(row);
        return Panel(panel);
    }

    private async Task LoadChartAsync(string symbol, string range, Grid host, decimal? prevClose, decimal? cost = null)
    {
        var request = ++_chartRequest;
        IReadOnlyList<(DateTime Time, decimal Price)> points;
        string? error = null;
        try { points = await Task.Run(() => _svc!.ChartAsync(symbol, range)); }
        catch (Exception ex) when (ex is Tradier.TradierException or HttpRequestException) { points = []; error = ex.Message; }
        if (request != _chartRequest || _view != View.Holding) return;
        host.Children.Clear();
        if (points.Count < 2) { host.Children.Add(Caption(error ?? "No chart data for this range.", "MutedText")); return; }

        var values = points.Select(p => p.Price).ToList();
        var baseline = range == "1D" && prevClose is { } pc ? pc : values[0];
        var change = values[^1] - baseline;
        var fmt = range == "1D" ? "h:mm tt" : range == "5Y" ? "MMM yyyy" : "MMM d, yyyy";
        var chart = InteractiveChart(points, Font("FontBody") * 6.5, ChangeBrush(change), range == "1D" ? prevClose : null, cost, fmt, ChartTouched);
        var label = range == "1D" ? (points[0].Time.Date == DateTime.Today ? "Today" : points[0].Time.ToString("ddd MMM d", Us)) : range;
        var wrap = new StackPanel { Spacing = 6 };
        wrap.Children.Add(Text($"{label}: {Change(change, StockMath.PercentChange(baseline, values[^1]))}", "FontCaption", Brush(change)));
        wrap.Children.Add(chart);
        host.Children.Add(wrap);
    }

    // ---- Manual holding detail (cash, CD / bond, other) -------------------------------------------

    private void RenderManualHolding(StocksService.PortfolioView v, HoldingFigures h, StocksService.Holding stored)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var kind = stored.KindOrStock;
        _title.Text = KindTitle(stored);
        _subtitle.Text = $"{v.Portfolio.Name} · {HoldingKinds.Label(kind)} · manual price" + (stored.AsOf is { } a ? " · as of " + a.ToString("MMM d, yyyy", Us) : "");

        if (kind == HoldingKinds.Fixed && HoldingKinds.IsMatured(stored.Maturity, today))
            _body.Children.Add(Text($"⚠ {HoldingKinds.MaturedFlag}", "FontBody", "TileAmber", bold: true));

        var items = new List<(string, string, decimal?)>();
        switch (kind)
        {
            case HoldingKinds.Cash:
                items.Add(("Amount", Acct(h.Value), null));
                // Its interest rate: stated (with when it was set), else what the cash findings assume or "not set".
                var cashRate = CashRates.Classify(stored.Symbol, stored.Name, stored.Rate);
                items.Add(("Interest", CashRates.ApyLabel(stored.Rate) is { } apy
                    ? apy + (stored.RateAsOf is { } ra ? " · as of " + ra.ToString("MMM d", Us) : "")
                    : cashRate.Source switch { CashRateSource.MarketFund => "Money-market fund", CashRateSource.AssumedSweep => "Not set (sweep: ~0.5% assumed)", _ => "Not set" }, null));
                if (stored.Rate is > 0 and var yr) items.Add(("Interest a year", Acct(stored.Shares * yr / 100m), null));
                break;
            case HoldingKinds.Fixed:
                items.Add(("Face value", Acct(stored.Shares), null));
                items.Add(("Price", stored.Price is { } pp ? $"{pp.ToString("0.00#", Us)}% of par" : "Not set", null));
                items.Add(("Market value", Acct(h.Value), null));
                items.Add(("Rate", stored.Rate is { } r ? $"{r.ToString("0.###", Us)}%" : "--", null));
                if (stored.Rate is { } cr && !HoldingKinds.IsMatured(stored.Maturity, today)) items.Add(("Annual coupon", Acct(stored.Shares * cr / 100m), null));
                items.Add(("Maturity", stored.Maturity is { } m ? m.ToString("MMM d, yyyy", Us) : "--", null));
                if (HoldingKinds.MaturityNote(stored.Maturity, today) is { } note && note != HoldingKinds.MaturedFlag) items.Add(("", note, null));
                // Cost is stored per $1 of face: shown like the price, as % of par (0.995 → 99.50%).
                items.Add(("Average cost", stored.CostPerShare is { } fc ? $"{(fc * 100m).ToString("0.00", Us)}% of par" : "Not set", null));
                items.Add(("Cost basis", h.Cost is { } c ? Acct(c) : "Not set", null));
                items.Add(("Unrealized gain/loss", h.Gain is { } g ? AcctChange(g, h.GainPercent) : "--", h.Gain));
                break;
            default:
                items.Add(("Shares", Shares(stored.Shares), null));
                items.Add(("Price", stored.Price is { } op ? Money(op) : "Not set", null));
                items.Add(("Market value", Acct(h.Value), null));
                items.Add(("Average cost", stored.CostPerShare is { } cps ? Money(cps) : "Not set", null));
                items.Add(("Unrealized gain/loss", h.Gain is { } g2 ? AcctChange(g2, h.GainPercent) : "--", h.Gain));
                break;
        }
        items.Add(("Weight", h.Weight is { } w ? $"{w:0.0}% of account" : "--", null));
        var grid = new Grid { ColumnSpacing = 24, RowSpacing = 6 };
        for (var c = 0; c < 3; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < items.Count; i++)
        {
            if (i % 3 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var cell = Figure(items[i].Item1, items[i].Item2, items[i].Item3);
            Grid.SetRow(cell, i / 3);
            Grid.SetColumn(cell, i % 3);
            grid.Children.Add(cell);
        }
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(grid);
        if (stored.Name is { Length: > 0 } n && n != _title.Text) panel.Children.Add(Caption(n, "MutedText"));
        if (!stored.Symbol.StartsWith("FI-", StringComparison.Ordinal) && !stored.Symbol.StartsWith("OT-", StringComparison.Ordinal) && stored.Symbol != _title.Text && kind != HoldingKinds.Cash)
            panel.Children.Add(Caption(stored.Symbol, "MutedText"));
        panel.Children.Add(Caption("No day change: the price is what you or the import set. Update it when your statement changes.", "MutedText"));
        if (!string.IsNullOrWhiteSpace(stored.Note)) panel.Children.Add(Caption(stored.Note, "MutedText"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Btn("", kind == HoldingKinds.Cash ? "Edit amount / rate" : "Edit price / value", "TileCobalt", () => EditHolding(stored)));
        buttons.Children.Add(Confirm($"remove|{v.Portfolio.Id}|{h.Symbol}", "", "Remove", "PanelBorder", () =>
        {
            _svc!.RemoveHolding(v.Portfolio.Id, h.Symbol);
            _note = $"Removed {KindTitle(stored)}.";
            Go(View.Portfolio);
        }));
        panel.Children.Add(buttons);
        _body.Children.Add(Panel(panel));
        if (kind == HoldingKinds.Fixed) _body.Children.Add(MonitorPanel(v.Portfolio, stored));
    }

    // ---- Holding form (add / edit) ----------------------------------------------------------------

    private static string Num(decimal? d) => d is { } x ? x.ToString("0.######", CultureInfo.InvariantCulture) : "";

    /// <summary>Opens the form on a holding, its fields filled in.</summary>
    private void EditHolding(StocksService.Holding h)
    {
        _editing = h.Copy();
        _formKind = h.KindOrStock;
        _form.Clear();
        _form["symbol"] = h.Symbol.StartsWith("FI-", StringComparison.Ordinal) || h.Symbol.StartsWith("OT-", StringComparison.Ordinal) || h.Symbol.StartsWith("CASH", StringComparison.Ordinal) ? "" : h.Symbol;
        _form["name"] = h.Name ?? "";
        _form["shares"] = h.KindOrStock == HoldingKinds.Stock || h.KindOrStock == HoldingKinds.Other ? Shares(h.Shares) : "";
        _form["amount"] = h.KindOrStock == HoldingKinds.Cash ? Num(h.Shares) : "";
        _form["face"] = h.KindOrStock == HoldingKinds.Fixed ? Num(h.Shares) : "";
        _form["cost"] = h.KindOrStock == HoldingKinds.Fixed ? "" : Num(h.CostPerShare);
        _form["total"] = h.KindOrStock == HoldingKinds.Fixed && h.CostPerShare is { } c ? Num(Math.Round(c * h.Shares, 2)) : "";
        _form["price"] = Num(h.Price);
        _form["rate"] = Num(h.Rate);
        _form["maturity"] = h.Maturity?.ToString("yyyy-MM-dd") ?? "";
        _form["pays"] = h.CouponFrequency ?? "";
        _form["acquired"] = h.Acquired?.ToString("yyyy-MM-dd") ?? "";
        _form["note"] = h.Note ?? "";
        Go(View.HoldingForm);
    }

    private string FormText(string key) => _form.TryGetValue(key, out var v) ? v : "";

    private TextBox Field(string key, string placeholder, bool number = false)
    {
        var box = Box(placeholder, FormText(key), number);
        box.TextChanged += (_, _) => _form[key] = box.Text;
        return box;
    }

    private CalendarDatePicker DateField(string key, string placeholder)
    {
        var picker = new CalendarDatePicker
        {
            PlaceholderText = placeholder, FontSize = Font("FontBody"), MinHeight = Res<double>("TouchTarget"), HorizontalAlignment = HorizontalAlignment.Stretch,
            Date = DateOnly.TryParse(FormText(key), CultureInfo.InvariantCulture, out var d) ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue)) : null,
        };
        picker.DateChanged += (_, e) => _form[key] = e.NewDate is { } nd ? DateOnly.FromDateTime(nd.Date).ToString("yyyy-MM-dd") : "";
        return picker;
    }

    private DateOnly? FormDate(string key) => DateOnly.TryParse(FormText(key), CultureInfo.InvariantCulture, out var d) ? d : null;

    private void RenderHoldingForm()
    {
        var p = _pid is null ? null : _svc!.Find(_pid);
        if (p is null) { Go(View.Overview); return; }
        var editing = _editing;
        var kind = _formKind;
        _title.Text = editing is null ? $"Add holding · {p.Name}" : $"Edit {KindTitle(editing)} · {p.Name}";
        _subtitle.Text = kind switch
        {
            HoldingKinds.Cash => "Cash, core cash, sweep or a money market fund: just the amount",
            HoldingKinds.Fixed => "A CD, bond, note or T-bill: face value and price as a % of par (or its value)",
            HoldingKinds.Other => "Anything that doesn't quote (a mutual fund, say): shares and a price per share",
            _ => editing is null ? "Search by symbol or company name" : "",
        };

        // What it is.
        _body.Children.Add(Label("What is it?"));
        var kinds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var (k, label) in new[] { (HoldingKinds.Stock, "Stock / ETF"), (HoldingKinds.Cash, "Cash"), (HoldingKinds.Fixed, "CD / Bond"), (HoldingKinds.Other, "Other") })
            kinds.Children.Add(Btn("", label, kind == k ? "TileCobalt" : "PanelBorder", () => { _formKind = k; Render(top: false); }));
        _body.Children.Add(HScroll(kinds));

        var form = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var nextRow = 0;
        void Pair(string l1, FrameworkElement e1, string? l2 = null, FrameworkElement? e2 = null)
        {
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            void Put(FrameworkElement e, int row, int col) { Grid.SetRow(e, row); Grid.SetColumn(e, col); form.Children.Add(e); }
            Put(Label(l1), nextRow, 0); Put(e1, nextRow + 1, 0);
            if (l2 is not null && e2 is not null) { Put(Label(l2), nextRow, 1); Put(e2, nextRow + 1, 1); }
            nextRow += 2;
        }

        TextBox? symbol = null;
        Control first;
        if (kind == HoldingKinds.Stock)
        {
            symbol = Field("symbol", "Symbol, e.g. AAPL");
            symbol.CharacterCasing = CharacterCasing.Upper;
            var results = new StackPanel { Spacing = 6 };
            var picked = new TextBlock { FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), TextWrapping = TextWrapping.Wrap };
            // Search as you type (symbols and company names), half a second after the last key.
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            var searchId = 0;
            var sym = symbol;
            timer.Tick += async (_, _) =>
            {
                timer.Stop();
                var q = sym.Text.Trim();
                var id = ++searchId;
                if (q.Length < 1 || _svc?.HasToken != true) { results.Children.Clear(); return; }
                IReadOnlyList<Tradier.Security> found;
                try { found = await Task.Run(() => _svc.Client.FindAsync(q, 6)); }
                catch (Tradier.TradierException) { return; }
                if (id != searchId) return;
                results.Children.Clear();
                foreach (var s in found)
                {
                    var b = Btn("", $"{s.Symbol} · {s.Description}", "PanelBorder", () =>
                    {
                        searchId++;
                        sym.Text = s.Symbol;
                        picked.Text = $"{s.Description} ({s.Type})";
                        results.Children.Clear();
                        timer.Stop();
                    });
                    b.HorizontalAlignment = HorizontalAlignment.Stretch;
                    b.HorizontalContentAlignment = HorizontalAlignment.Left;
                    results.Children.Add(b);
                }
            };
            if (editing is null) symbol.TextChanged += (_, _) => { picked.Text = ""; timer.Stop(); timer.Start(); };
            _body.Children.Add(Label("Symbol"));
            _body.Children.Add(symbol);
            _body.Children.Add(picked);
            _body.Children.Add(results);
            Pair("Shares", Field("shares", "Shares (fractions are fine)", number: true), "Acquired", DateField("acquired", "Acquired (optional)"));
            Pair("Average cost per share", Field("cost", "Optional", number: true), "Or total cost", Field("total", "Optional", number: true));
            first = editing is null ? symbol : (Control)form.Children.OfType<TextBox>().First();
        }
        else if (kind == HoldingKinds.Cash)
        {
            var name = Field("name", "e.g. Cash, Sweep, SPAXX (optional)");
            var amount = Field("amount", "Amount, e.g. 2,500", number: true);
            Pair("Name", name, "Amount", amount);
            Pair("Interest rate (APY %, optional)", Field("rate", "e.g. 4.10 (from your statement)", number: true));
            first = editing is null ? name : amount;
        }
        else if (kind == HoldingKinds.Fixed)
        {
            var name = Field("name", "e.g. Bank of X CD 4.5% 03/15/2027");
            Pair("Name / description", name, "CUSIP (optional)", Field("symbol", "e.g. 06051GKL2"));
            Pair("Face value", Field("face", "e.g. 10,000", number: true), "Price (% of par)", Field("price", "e.g. 99.85", number: true));
            Pair("Or current value", Field("value", "Optional", number: true), "Total cost", Field("total", "Optional", number: true));
            Pair("Rate (%)", Field("rate", "e.g. 4.5", number: true), "Maturity", DateField("maturity", "Maturity date"));
            var pays = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var (fid, flabel) in new[] { ("", "Auto (by term)") }.Concat(SideCarTasks.CouponFrequency.All.Select(f => (f, SideCarTasks.CouponFrequency.Label(f)))))
                pays.Children.Add(Btn("", flabel, FormText("pays") == fid ? "TileCobalt" : "PanelBorder", () => { _form["pays"] = fid; Render(top: false); }));
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var paysLabel = Label("Pays interest (auto: semiannual over a year, at maturity for a year or less)");
            Grid.SetRow(paysLabel, nextRow); Grid.SetColumnSpan(paysLabel, 2); form.Children.Add(paysLabel);
            var paysRow = HScroll(pays);
            Grid.SetRow(paysRow, nextRow + 1); Grid.SetColumnSpan(paysRow, 2); form.Children.Add(paysRow);
            nextRow += 2;
            first = name;
        }
        else
        {
            var name = Field("name", "e.g. Vanguard Total Stock Market Admiral");
            Pair("Symbol (optional)", Field("symbol", "e.g. VTSAX"), "Name", name);
            Pair("Shares", Field("shares", "Shares", number: true), "Price per share", Field("price", "e.g. 120.50", number: true));
            Pair("Or current value", Field("value", "Optional", number: true), "Acquired", DateField("acquired", "Acquired (optional)"));
            Pair("Average cost per share", Field("cost", "Optional", number: true), "Or total cost", Field("total", "Optional", number: true));
            first = name;
        }
        _body.Children.Add(form);
        _body.Children.Add(Label("Note"));
        _body.Children.Add(Field("note", "Note (optional)"));

        var status = Caption("", "AlertBrush");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(Btn("", "Save", "TileCobalt", () => SaveHoldingAsync(p, status, another: false)));
        if (editing is null) row.Children.Add(Btn("", "Save and add another", "TileSteel", () => SaveHoldingAsync(p, status, another: true)));
        row.Children.Add(Btn("", "Cancel", "PanelBorder", Back));
        _body.Children.Add(row);
        _body.Children.Add(status);
        FocusLater(first);
    }

    /// <summary>Checks the form for its kind and saves the holding (a stock must quote when the kiosk can check).</summary>
    private async Task SaveHoldingAsync(StocksService.Portfolio p, TextBlock status, bool another)
    {
        if (_busy) return;
        var editing = _editing;
        var kind = _formKind;
        var name = FormText("name").Trim();
        var symbolText = StockMath.NormalizeSymbol(FormText("symbol"));
        var note = FormText("note").Trim();
        var cost = HoldingsCsv.Number(FormText("cost"));
        var total = HoldingsCsv.Number(FormText("total"));
        var price = HoldingsCsv.Number(FormText("price"));
        var value = HoldingsCsv.Number(FormText("value"));
        if (cost is < 0 || total is < 0 || price is < 0 || value is < 0) { status.Text = "Amounts can't be negative."; return; }
        var today = DateOnly.FromDateTime(DateTime.Today);
        // Editing the same kind keeps the key (a CD keyed by its description stays the same holding when renamed).
        var keepKey = editing is not null && editing.KindOrStock == kind && HoldingKinds.IsManual(kind) && symbolText.Length == 0 ? editing.Symbol : null;
        var holding = new StocksService.Holding
        {
            Note = note.Length == 0 ? null : note, Acquired = FormDate("acquired"),
            Kind = HoldingKinds.IsManual(kind) ? kind : null, Name = name.Length == 0 ? null : name,
        };
        var unchecked_ = false;
        switch (kind)
        {
            case HoldingKinds.Cash:
                var amount = HoldingsCsv.Number(FormText("amount"));
                if (amount is not > 0) { status.Text = "Enter the amount (more than 0)."; return; }
                holding.Symbol = keepKey ?? HoldingKinds.KeyFor(kind, symbolText, name);
                holding.Shares = amount.Value;
                holding.Name ??= "Cash";
                holding.AsOf = today;
                holding.Acquired = null;
                var cashApy = HoldingsCsv.Number(FormText("rate"));
                if (cashApy is < 0 or > 25) { status.Text = "The interest rate is an APY in percent, e.g. 4.10."; return; }
                holding.Rate = cashApy;
                // When it was set: kept while the rate is unchanged, today when it changes.
                holding.RateAsOf = cashApy is null ? null : editing?.KindOrStock == HoldingKinds.Cash && editing.Rate == cashApy ? editing.RateAsOf ?? today : today;
                break;
            case HoldingKinds.Fixed:
                var face = HoldingsCsv.Number(FormText("face"));
                if (face is not > 0) { status.Text = "Enter the face value (more than 0)."; return; }
                if (name.Length == 0 && symbolText.Length == 0) { status.Text = "Give it a name or a CUSIP."; return; }
                holding.Symbol = keepKey ?? HoldingKinds.KeyFor(kind, symbolText, name);
                holding.Shares = face.Value;
                holding.Price = price ?? HoldingKinds.PriceFromValue(kind, value, face);
                if (holding.Price is null) { status.Text = "Enter the price as a % of par (e.g. 99.85) or the current value."; return; }
                holding.AsOf = today;
                holding.Rate = HoldingsCsv.Number(FormText("rate"));
                holding.Maturity = FormDate("maturity");
                var terms = HoldingKinds.ParseTerms(name);
                holding.Rate ??= terms.Rate;
                holding.Maturity ??= terms.Maturity;
                holding.CouponFrequency = SideCarTasks.CouponFrequency.Normalize(FormText("pays"));
                holding.CostPerShare = StockImportReview.FixedUnitCost(total, null, face);
                holding.Acquired = null;
                break;
            case HoldingKinds.Other:
                var n = HoldingsCsv.Number(FormText("shares"));
                if (n is not > 0) { status.Text = "Enter how many shares (more than 0)."; return; }
                if (name.Length == 0 && symbolText.Length == 0) { status.Text = "Give it a symbol or a name."; return; }
                holding.Symbol = keepKey ?? HoldingKinds.KeyFor(kind, symbolText, name);
                holding.Shares = n.Value;
                holding.Price = price ?? HoldingKinds.PriceFromValue(kind, value, n);
                if (holding.Price is null) { status.Text = "Enter the price per share or the current value."; return; }
                holding.AsOf = today;
                holding.CostPerShare = cost ?? (total is { } t ? Math.Round(t / n.Value, 6) : null);
                break;
            default:
                var sym = symbolText;
                var shares = HoldingsCsv.Number(FormText("shares"));
                if (sym.Length == 0) { status.Text = "Enter a symbol."; return; }
                if (shares is not > 0) { status.Text = "Enter how many shares (more than 0)."; return; }
                if (editing is null || !sym.Equals(editing.Symbol, StringComparison.OrdinalIgnoreCase) || editing.IsManual)
                {
                    _busy = true;
                    status.Text = $"Checking {sym}…";
                    IReadOnlyDictionary<string, Tradier.Quote>? found;
                    try { found = await Task.Run(() => _svc!.CheckSymbolsAsync([sym])); }
                    catch (Tradier.TradierException ex) { _busy = false; status.Text = $"Couldn't check {sym}: {ex.Message}"; return; }
                    _busy = false;
                    if (found is null) unchecked_ = true;
                    else if (!found.ContainsKey(sym)) { status.Text = $"{sym} doesn't have a quote on Tradier (mutual funds aren't covered). Pick Other to give it a price per share."; return; }
                }
                holding.Symbol = sym;
                holding.Shares = shares.Value;
                holding.CostPerShare = cost ?? (total is { } t2 ? Math.Round(t2 / shares.Value, 6) : null);
                holding.Name = null;
                break;
        }
        if (editing is null) _svc!.AddHoldings(p.Id, [holding]);
        else _svc!.UpdateHolding(p.Id, editing.Symbol, holding);
        var label = KindTitle(holding);
        _note = (editing is null ? $"Added {label}." : $"Saved {label}.") + (unchecked_ ? " (Not checked against Tradier: no token yet.)" : "");
        _symbol = holding.Symbol;
        _editing = null;
        if (another)
        {
            _note = $"Added {label}. Next one:";
            _form.Clear();
            Go(View.HoldingForm);
            return;
        }
        _form.Clear();
        Go(editing is null ? View.Portfolio : View.Holding);
    }

    // ---- Imports and review -----------------------------------------------------------------------

    private async Task<Windows.Storage.StorageFile?> PickAsync(params string[] types)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            ViewMode = Windows.Storage.Pickers.PickerViewMode.List,
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads,
        };
        foreach (var t in types) picker.FileTypeFilter.Add(t);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd());
        try { return await picker.PickSingleFileAsync(); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            _note = "Couldn't open the file picker.";
            Render(top: true);
            return null;
        }
    }

    private async Task<IReadOnlyList<Windows.Storage.StorageFile>> PickManyAsync(params string[] types)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            ViewMode = Windows.Storage.Pickers.PickerViewMode.Thumbnail,
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
        };
        foreach (var t in types) picker.FileTypeFilter.Add(t);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd());
        try { return await picker.PickMultipleFilesAsync(); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            _note = "Couldn't open the file picker.";
            Render(top: true);
            return [];
        }
    }

    /// <param name="target">The portfolio to add to, or null for a new one named from the Add portfolio box.</param>
    private async Task ImportCsvAsync(string? target)
    {
        var file = await PickAsync(".csv", ".txt");
        if (file is null) return;
        string text;
        try { text = await Windows.Storage.FileIO.ReadTextAsync(file); }
        catch (Exception)
        {
            try { text = await File.ReadAllTextAsync(file.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _note = $"Couldn't read {file.Name}."; Render(top: true); return; }
        }
        var result = _basisMode ? HoldingsCsv.ParseBasis(text) : HoldingsCsv.Parse(text);
        StartReview(target, result.Rows, $"{file.Name} ({result.Format})", result.Warnings);
    }

    private const int MaxShots = 10;

    /// <summary>From screenshot / Paste screenshot: the picture(s) go on the list of screenshots to read (a long list takes several).</summary>
    private async Task ImportScreenshotAsync(string? target, bool paste)
    {
        if (_vision() is null) { _note = "Reading screenshots needs the assistant set up (assistant.foundryProject in settings)."; Render(top: true); return; }
        _shots.Clear();
        _shotsTarget = target;
        _shotsAdding = false;
        if (await AddShotsAsync(paste)) Go(View.Screenshots);
    }

    /// <summary>Adds picked (several at once) or pasted pictures to the list. False when nothing was added.</summary>
    private async Task<bool> AddShotsAsync(bool paste)
    {
        var added = 0;
        try
        {
            if (paste)
            {
                var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();
                if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap))
                {
                    var reference = await content.GetBitmapAsync();
                    using var stream = await reference.OpenReadAsync();
                    if (_shots.Count < MaxShots) { _shots.Add((await ToJpegAsync(stream), "pasted screenshot")); added++; }
                }
                else if (content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
                {
                    foreach (var f in (await content.GetStorageItemsAsync()).OfType<Windows.Storage.StorageFile>())
                    {
                        if (_shots.Count >= MaxShots) break;
                        using var stream = await f.OpenReadAsync();
                        _shots.Add((await ToJpegAsync(stream), f.Name));
                        added++;
                    }
                }
                if (added == 0 && _shots.Count < MaxShots)
                {
                    _note = "There's no picture on the clipboard. Copy a screenshot first (Win+Shift+S), or use From screenshot.";
                    Render(top: true);
                    return false;
                }
            }
            else
            {
                foreach (var file in await PickManyAsync(".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"))
                {
                    if (_shots.Count >= MaxShots) break;
                    using var stream = await file.OpenReadAsync();
                    _shots.Add((await ToJpegAsync(stream), file.Name));
                    added++;
                }
            }
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            _note = "Couldn't open that picture.";
            Render(top: true);
            return added > 0;
        }
        _note = _shots.Count >= MaxShots ? $"That's the most at once ({MaxShots}); read these, then Add more screenshots on the review." : "";
        return added > 0;
    }

    private void RenderScreenshots()
    {
        _title.Text = _shotsAdding ? "Add screenshots" : "Screenshots to read";
        _subtitle.Text = _shotsAdding
            ? $"Adding to the review of {_review.Count} row{(_review.Count == 1 ? "" : "s")} · repeats are dropped"
            : "One per screen of your holdings list · overlaps are fine, repeats are dropped";

        if (_shots.Count > 0)
        {
            var thumbs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Res<double>("Gap") };
            var height = Res<double>("TouchTarget") * 3;
            for (var i = 0; i < _shots.Count; i++)
            {
                var index = i;
                var image = new Image { Height = height, MaxWidth = height * 1.6, Stretch = Stretch.Uniform };
                _ = LoadThumbAsync(image, _shots[i].Jpeg, (int)height);
                var cell = new Grid();
                cell.Children.Add(new Border { Child = image, Background = Res<Brush>("PanelBackground"), CornerRadius = Res<CornerRadius>("SmallCorner"), Padding = new Thickness(4) });
                var remove = Btn("", "", "AlertBrush", () => { if (!_busy && index < _shots.Count) { _shots.RemoveAt(index); Render(top: false); } });
                AutomationProperties.SetName(remove, $"Remove picture {index + 1}");
                remove.HorizontalAlignment = HorizontalAlignment.Right;
                remove.VerticalAlignment = VerticalAlignment.Top;
                remove.IsEnabled = !_busy;
                cell.Children.Add(remove);
                var label = new StackPanel { Spacing = 4, MaxWidth = height * 1.6 + 8 };
                label.Children.Add(cell);
                label.Children.Add(new TextBlock
                {
                    Text = $"{index + 1}. {_shots[i].Name}", FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                thumbs.Children.Add(label);
            }
            _body.Children.Add(HScroll(thumbs));
        }
        else _body.Children.Add(Caption("No pictures yet: add a screenshot of each part of your holdings list.", "MutedText"));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var full = _shots.Count >= MaxShots;
        var add = Btn("", _shots.Count == 0 ? "Add screenshot" : "Add another screenshot", "TileSteel", async () => { if (await AddShotsAsync(false)) Render(top: false); });
        var paste = Btn("", _shots.Count == 0 ? "Paste screenshot" : "Paste another", "TileSteel", async () => { if (await AddShotsAsync(true)) Render(top: false); });
        add.IsEnabled = paste.IsEnabled = !_busy && !full;
        row.Children.Add(add);
        row.Children.Add(paste);
        _body.Children.Add(HScroll(row));

        var go = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var read = Btn("", _shots.Count == 1 ? "Read 1 picture" : $"Read {_shots.Count} pictures", "TileEmerald", ReadShotsAsync);
        read.IsEnabled = _shots.Count > 0 && !_busy;
        go.Children.Add(read);
        var cancel = Btn("", _shotsAdding ? "Back to review" : "Cancel", "PanelBorder", Back);
        cancel.IsEnabled = !_busy;
        go.Children.Add(cancel);
        _body.Children.Add(go);
    }

    private static async Task LoadThumbAsync(Image image, byte[] jpeg, int height)
    {
        try
        {
            using var ms = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(ms.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(jpeg);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }
            ms.Seek(0);
            var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelHeight = Math.Max(64, height) };
            await bmp.SetSourceAsync(ms);
            image.Source = bmp;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentException) { }
    }

    /// <summary>Reads the queued pictures one at a time (the kiosk's Vision is sequential) and merges them into the review.</summary>
    private async Task ReadShotsAsync()
    {
        if (_busy || _shots.Count == 0) return;
        if (_vision() is not { } vision) { _note = "Reading screenshots needs the assistant set up (assistant.foundryProject in settings)."; Render(top: true); return; }
        var rows = _shotsAdding ? _review : [];
        var picture = (_shotsAdding ? _review.Select(r => r.Picture).DefaultIfEmpty(0).Max() : 0) + 1;
        var warnings = new List<string>();
        var duplicates = 0;
        var shots = _shots.ToList();
        _busy = true;
        for (var i = 0; i < shots.Count; i++, picture++)
        {
            _note = shots.Count == 1 ? "Reading the screenshot…" : $"Reading picture {i + 1} of {shots.Count}…";
            Render(top: true);
            var jpeg = shots[i].Jpeg;
            string reply;
            try { reply = await Task.Run(() => vision.PromptAsync(jpeg, "image/jpeg", StocksService.ScreenshotPrompt)); }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException or Azure.Identity.AuthenticationFailedException)
            {
                warnings.Add(shots.Count == 1 && !_shotsAdding ? $"Couldn't read the screenshot: {ex.Message}" : $"Picture {picture} ({shots[i].Name}) couldn't be read: {ex.Message}");
                continue;
            }
            var read = HoldingsCsv.ParseScreenshotReply(reply);
            if (read.Count == 0)
            {
                warnings.Add(shots.Count == 1 && !_shotsAdding ? "No holdings could be read from the picture. Try a sharper or tighter screenshot."
                    : $"Picture {picture} ({shots[i].Name}): no holdings could be read. Try a sharper or tighter screenshot.");
                continue;
            }
            duplicates += MergeShot(rows, read, picture);
        }
        _busy = false;
        if (duplicates > 0) warnings.Add($"{duplicates} repeated row{(duplicates == 1 ? " was" : "s were")} dropped (the screenshots overlap).");
        if (_shotsAdding)
        {
            _shots.Clear();
            _note = string.Join(" ", warnings);
            _reviewChecked = false;
            Go(View.Review);
            _ = CheckReviewAsync();
            return;
        }
        // Nothing read at all: stay on the pictures so you can swap one out and try again.
        if (rows.Count == 0) { _note = string.Join(" ", warnings); Go(View.Screenshots); return; }
        _shots.Clear();
        var source = shots.Count == 1 ? shots[0].Name : $"{shots.Count} screenshots";
        StartReview(_shotsTarget, [], source, warnings);
        _review = rows;
        Render(top: true);
        _ = CheckReviewAsync();
    }

    /// <summary>Adds one picture's rows to the review by StockImportReview's merge rules. Returns how many repeats were dropped.</summary>
    private static int MergeShot(List<ReviewRow> review, IReadOnlyList<ImportedHolding> read, int picture)
    {
        var plan = StockImportReview.PlanPicture(
            review.Select(r => new ImportRowKey(r.Symbol, HoldingsCsv.Number(r.Shares), HoldingsCsv.Number(r.Cost), r.Account, r.Description)).ToList(),
            read.Select(r => new ImportRowKey(r.Symbol, r.Shares, r.AverageCost, r.Account, r.Description)).ToList());
        foreach (var j in plan.TwiceExisting) if (!review[j].IsCash) review[j].Twice = true;
        foreach (var i in plan.Add)
        {
            var row = NewReviewRow(read[i]);
            row.Picture = picture;
            if (plan.TwiceIncoming.Contains(i) && !row.IsCash) { row.Twice = true; row.Include = false; }
            review.Add(row);
        }
        return plan.Duplicates;
    }

    /// <summary>A review row from an imported one, through StockImportReview's rules (not yet symbol-checked: a stock
    /// stays a stock until the check says it doesn't quote).</summary>
    private static ReviewRow NewReviewRow(ImportedHolding r)
    {
        var x = StockImportReview.ReviewOne(r, null, hasToken: true, DateOnly.FromDateTime(DateTime.Today));
        return new ReviewRow
        {
            Include = x.Kind == HoldingKinds.Stock ? x.Shares is > 0 && x.Symbol.Length > 0 && !x.Symbol.Contains(' ') : x.Include,
            Symbol = x.Symbol,
            Shares = x.Shares is { } s ? Shares(s) : "",
            Cost = x.CostPerShare is { } c ? c.ToString("0.######", CultureInfo.InvariantCulture) : "",
            Description = x.Description,
            IsCash = x.Kind == HoldingKinds.Cash,
            Account = x.Account,
            Kind = x.Kind,
            Price = x.Kind is HoldingKinds.Fixed or HoldingKinds.Other ? Num(x.Price) : "",
            // A stock's file price is kept for when it turns out not to quote.
            Value = x.Value,
            TotalCost = x.TotalCost,
            Maturity = x.Maturity,
            Rate = x.Rate,
            FilePrice = r.Price ?? HoldingKinds.PriceFromValue(HoldingKinds.Other, r.Value, r.Shares),
            Acquired = x.Acquired,
            Lots = x.Lots?.ToList(),
        };
    }

    /// <summary>The review's "Cost basis" note for a row against the holding already in the target portfolio:
    /// "new" (none before), "changed" (different), or null (same, unknown or not held).</summary>
    private string? BasisNote(ReviewRow r)
    {
        if (_reviewTarget is not { } t || _svc?.Find(t) is not { } p || r.Kind == HoldingKinds.Cash) return null;
        var cost = HoldingsCsv.Number(r.Cost) ?? (r.TotalCost is { } tc && HoldingsCsv.Number(r.Shares) is { } n && n > 0 ? tc / n : null);
        if (cost is not > 0) return null;
        var held = p.Holdings.FirstOrDefault(h => h.Symbol.Equals(StockMath.NormalizeSymbol(r.Symbol), StringComparison.OrdinalIgnoreCase));
        if (held is null) return _basisMode ? "not held: skipped" : null;
        if (held.CostPerShare is not { } old) return $"new ({cost.Value.ToString("0.00##", Us)}/sh)";
        return Math.Abs(old - cost.Value) > 0.005m ? $"changed ({old.ToString("0.00##", Us)} → {cost.Value.ToString("0.00##", Us)})" : null;
    }

    /// <summary>Re-encodes any picture as a JPEG no bigger than 2400 px on the long side (what Vision reads best).</summary>
    private static async Task<byte[]> ToJpegAsync(IRandomAccessStream input)
    {
        var decoder = await BitmapDecoder.CreateAsync(input);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output);
        encoder.SetSoftwareBitmap(bitmap);
        var longSide = Math.Max(decoder.PixelWidth, decoder.PixelHeight);
        if (longSide > 2400)
        {
            var scale = 2400.0 / longSide;
            encoder.BitmapTransform.ScaledWidth = (uint)Math.Round(decoder.PixelWidth * scale);
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Round(decoder.PixelHeight * scale);
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        await encoder.FlushAsync();
        output.Seek(0);
        using var ms = new MemoryStream();
        await output.AsStreamForRead().CopyToAsync(ms);
        return ms.ToArray();
    }

    private void StartReview(string? target, IReadOnlyList<ImportedHolding> rows, string source, IReadOnlyList<string> warnings)
    {
        _reviewTarget = target;
        if (target is null && string.IsNullOrWhiteSpace(_reviewNewName)) _reviewNewName = "Imported";
        _reviewSource = source;
        _reviewQuotes = null;
        _reviewChecked = false;
        _review = rows.Select(NewReviewRow).ToList();
        _reviewRemove.Clear();
        _note = string.Join(" ", warnings);
        Go(View.Review);
        _ = CheckReviewAsync();
    }

    private async Task CheckReviewAsync()
    {
        if (_svc is null) return;
        // Only stocks are checked against Tradier; cash, CDs and other have their own prices.
        var symbols = _review.Where(r => r.Kind == HoldingKinds.Stock).Select(r => StockMath.NormalizeSymbol(r.Symbol))
            .Where(s => s.Length > 0 && !s.Contains(' ')).Distinct().ToList();
        if (symbols.Count == 0) { _reviewChecked = true; if (_view == View.Review) Render(top: false); return; }
        try { _reviewQuotes = await Task.Run(() => _svc.CheckSymbolsAsync(symbols)); }
        catch (Tradier.TradierException ex) { _reviewQuotes = null; _note = $"Couldn't check the symbols: {ex.Message}"; }
        _reviewChecked = true;
        // A new stock row that doesn't quote isn't dropped: with a price from the file it becomes Other (manual price);
        // without one it's unticked (you can tick it back). Rows whose kind you picked keep it.
        if (_reviewQuotes is { } q)
            foreach (var r in _review)
            {
                if (r.Fresh && r.Kind == HoldingKinds.Stock && !r.KindByHand && !q.ContainsKey(StockMath.NormalizeSymbol(r.Symbol)))
                {
                    if (r.FilePrice is { } fp && HoldingsCsv.Number(r.Shares) is > 0) { r.Kind = HoldingKinds.Other; r.Price = Num(fp); r.NoQuote = true; }
                    else r.Include = false;
                }
                r.Fresh = false;
            }
        if (_view == View.Review) Render(top: false);
    }

    private string? Flag(ReviewRow r)
    {
        var sym = StockMath.NormalizeSymbol(r.Symbol);
        var shares = HoldingsCsv.Number(r.Shares);
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (r.Twice && r.Kind != HoldingKinds.Cash) return StockImportReview.TwiceFlag;
        if (r.Kind != HoldingKinds.Stock)
        {
            var manualFlag = StockImportReview.FlagFor(r.Kind, r.Kind == HoldingKinds.Other || r.Kind == HoldingKinds.Fixed ? (sym.Length > 0 ? sym : r.Description ?? "") : sym,
                shares, HoldingsCsv.Number(r.Price), HoldingsCsv.Number(r.Cost), r.Maturity, true, null, true, today);
            return r.NoQuote && manualFlag is null or "No cost basis" ? StockImportReview.NoQuoteFlag : manualFlag;
        }
        if (sym.Length == 0) return "No symbol";
        if (shares is not > 0) return "No shares";
        if (!_reviewChecked) return "Checking…";
        if (_reviewQuotes is null) return _svc?.HasToken == true ? "Not checked" : "Not checked (no token)";
        if (!_reviewQuotes.ContainsKey(sym)) return "Unknown symbol";
        if (HoldingsCsv.Number(r.Cost) is null) return "No cost basis";
        return null;
    }

    private void RenderReview()
    {
        _title.Text = _basisMode ? "Update cost basis" : "Review import";
        _subtitle.Text = $"{_review.Count} row{(_review.Count == 1 ? "" : "s")} from {_reviewSource} · " + (_basisMode ? "only cost basis changes: shares never do" : "nothing is saved until you tap Save");
        if (_basisMode && _reviewTarget is null) _reviewTarget = _pid ?? _svc!.Portfolios.FirstOrDefault()?.Id;

        // Where it goes.
        var target = new StackPanel { Spacing = 8 };
        target.Children.Add(Label("Save into"));
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        chips.Children.Add(Btn("", "New portfolio", _reviewTarget is null ? "TileCobalt" : "PanelBorder", () => { _reviewTarget = null; Render(top: false); }) is var np && !_basisMode ? np : new Button { Visibility = Visibility.Collapsed });
        foreach (var p in _svc!.Portfolios)
            chips.Children.Add(Btn("", p.Name, _reviewTarget == p.Id ? "TileCobalt" : "PanelBorder", () => { _reviewTarget = p.Id; Render(top: false); }));
        target.Children.Add(HScroll(chips));
        if (_reviewTarget is null)
        {
            var name = Box("New portfolio name", _reviewNewName);
            name.TextChanged += (_, _) => _reviewNewName = name.Text;
            target.Children.Add(name);
        }
        else if (_basisMode)
            target.Children.Add(Caption("Sets cost basis (and the acquired date and lots when the file has them) on holdings already in this portfolio. Shares, holdings and everything else stay as they are.", "MutedText"));
        else
        {
            // Re-importing the same account: update what's already there instead of adding to it.
            var replace = new ToggleSwitch
            {
                IsOn = _reviewReplace, FontSize = Font("FontBody"), MinHeight = Res<double>("TouchTarget"),
                OnContent = "Holdings already in it are updated to these amounts", OffContent = "Add these to the holdings already in it",
            };
            replace.Toggled += (_, _) => { _reviewReplace = replace.IsOn; RenderMissing(); };
            target.Children.Add(replace);
        }
        _body.Children.Add(Panel(target));
        _missingHost = new StackPanel { Spacing = 6 };
        _body.Children.Add(_missingHost);
        RenderMissing();

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        tools.Children.Add(Btn("", "Tick all", "PanelBorder", () => { foreach (var r in _review) r.Include = StockImportReview.IsSoftFlag(Flag(r)); Render(top: false); }));
        tools.Children.Add(Btn("", "Untick all", "PanelBorder", () => { foreach (var r in _review) r.Include = false; Render(top: false); }));
        tools.Children.Add(Btn("", "Check symbols again", "PanelBorder", () => { _reviewChecked = false; foreach (var r in _review) r.Fresh = true; Render(top: false); _ = CheckReviewAsync(); }));
        tools.Children.Add(Btn("", "Add a row", "PanelBorder", () => { _review.Add(new ReviewRow { Include = true, Fresh = false }); Render(top: false); }));
        tools.Children.Add(Btn("", "Add more screenshots", "PanelBorder", () =>
        {
            if (_vision() is null) { _note = "Reading screenshots needs the assistant set up (assistant.foundryProject in settings)."; Render(top: true); return; }
            _shots.Clear();
            _shotsAdding = true;
            _note = "";
            Go(View.Screenshots);
        }));
        _body.Children.Add(HScroll(tools));

        var widths = new[] { 0.5, 1.0, 1.3, 1.1, 1.1, 1.1, 2.2 };
        var head = new Grid { ColumnSpacing = 10 };
        foreach (var w in widths) head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        var titles = new[] { "", "Kind", "Symbol / name", "Shares / amount", "Cost / share", "Price", "Notes" };
        for (var i = 0; i < titles.Length; i++)
        {
            var t = Caption(titles[i], "MutedText");
            Grid.SetColumn(t, i);
            head.Children.Add(t);
        }
        _body.Children.Add(head);

        var manyPictures = _review.Select(r => r.Picture).Where(p => p > 0).Distinct().Count() > 1;
        var today = DateOnly.FromDateTime(DateTime.Today);
        foreach (var r in _review)
        {
            var grid = new Grid { ColumnSpacing = 10 };
            foreach (var w in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            var check = new CheckBox { IsChecked = r.Include, MinHeight = Res<double>("TouchTarget"), MinWidth = Res<double>("TouchTarget"), VerticalAlignment = VerticalAlignment.Center };
            check.RenderTransform = new ScaleTransform { ScaleX = 1.6, ScaleY = 1.6 };
            check.RenderTransformOrigin = new Windows.Foundation.Point(0.3, 0.5);
            AutomationProperties.SetName(check, $"Include {r.Symbol}");
            check.Checked += (_, _) => { r.Include = true; UpdateSaveText(); RenderMissing(); };
            check.Unchecked += (_, _) => { r.Include = false; UpdateSaveText(); RenderMissing(); };
            grid.Children.Add(check);

            // Kind: tap to change (Stock → Cash → CD/Bond → Other).
            var kindButton = Btn("", HoldingKinds.Label(r.Kind), r.Kind == HoldingKinds.Stock ? "PanelBorder" : "TileSteel", () =>
            {
                var i = HoldingKinds.All.ToList().IndexOf(r.Kind);
                r.Kind = HoldingKinds.All[(i + 1) % HoldingKinds.All.Count];
                r.KindByHand = true;
                r.NoQuote = false;
                r.IsCash = r.Kind == HoldingKinds.Cash;
                if (r.Kind is HoldingKinds.Other && r.Price.Length == 0 && r.FilePrice is { } fp) r.Price = Num(fp);
                if (r.Kind is HoldingKinds.Fixed && r.Price.Length == 0 && r.Value is { } val) r.Price = Num(HoldingKinds.PriceFromValue(HoldingKinds.Fixed, val, HoldingsCsv.Number(r.Shares)));
                if (r.Kind == HoldingKinds.Cash && HoldingsCsv.Number(r.Shares) is null && r.Value is { } amt) r.Shares = Shares(amt);
                Render(top: false);
            });
            kindButton.HorizontalAlignment = HorizontalAlignment.Stretch;
            AutomationProperties.SetName(kindButton, $"Kind: {HoldingKinds.Label(r.Kind)}. Tap to change");
            Grid.SetColumn(kindButton, 1);
            grid.Children.Add(kindButton);

            var sym = Box(r.Kind == HoldingKinds.Stock ? "Symbol" : "Symbol / CUSIP", r.Symbol);
            sym.CharacterCasing = CharacterCasing.Upper;
            sym.TextChanged += (_, _) => r.Symbol = sym.Text;
            sym.LostFocus += (_, _) =>
            {
                if (r.Kind == HoldingKinds.Stock && _reviewQuotes is not null && !_reviewQuotes.ContainsKey(StockMath.NormalizeSymbol(r.Symbol))) { _reviewChecked = false; _ = CheckReviewAsync(); }
            };
            Grid.SetColumn(sym, 2);
            grid.Children.Add(sym);
            var sh = Box(r.Kind switch { HoldingKinds.Cash => "Amount", HoldingKinds.Fixed => "Face value", _ => "Shares" }, r.Shares, number: true);
            sh.TextChanged += (_, _) => r.Shares = sh.Text;
            Grid.SetColumn(sh, 3);
            grid.Children.Add(sh);
            if (r.Kind != HoldingKinds.Cash)
            {
                var cost = Box(r.Kind == HoldingKinds.Fixed ? "Per $1 face" : "Cost", r.Cost, number: true);
                cost.TextChanged += (_, _) => r.Cost = cost.Text;
                Grid.SetColumn(cost, 4);
                grid.Children.Add(cost);
            }
            if (r.Kind is HoldingKinds.Fixed or HoldingKinds.Other)
            {
                var price = Box(r.Kind == HoldingKinds.Fixed ? "% of par" : "Price", r.Price, number: true);
                price.TextChanged += (_, _) => r.Price = price.Text;
                Grid.SetColumn(price, 5);
                grid.Children.Add(price);
            }
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var flag = Flag(r);
            if (flag is not null && !_basisMode) info.Children.Add(Text("⚠ " + flag, "FontCaption", flag is "No cost basis" or "Checking…" ? "MutedText" : "TileAmber"));
            if (BasisNote(r) is { } bn) info.Children.Add(Text("Cost basis: " + bn + (r.Lots is { Count: > 1 } lots ? $" · {lots.Count} lots" : "") + (r.Acquired is { } acq ? $" · since {acq.ToString("MMM yyyy", Us)}" : ""), "FontCaption", "AccentText"));
            var desc = (r.Kind == HoldingKinds.Stock ? _reviewQuotes?.GetValueOrDefault(StockMath.NormalizeSymbol(r.Symbol))?.Description : null) ?? r.Description;
            var pictureNote = r.Picture > 0 && manyPictures ? $"Picture {r.Picture}" : null;
            var terms = r.Kind == HoldingKinds.Fixed
                ? string.Join(" · ", new[] { r.Rate is { } rt ? $"{rt.ToString("0.###", Us)}%" : null, HoldingKinds.MaturityNote(r.Maturity, today) }.Where(s => s is not null))
                : r.Kind == HoldingKinds.Cash ? CashRates.ApyLabel(r.Rate) : null;
            var amountNote = r.Kind is HoldingKinds.Cash or HoldingKinds.Fixed && r.Value is { } v ? "Value " + Acct(v) : null;
            var extra = string.Join(" · ", new[] { desc, terms, amountNote, r.Account, pictureNote }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (extra.Length > 0) info.Children.Add(new TextBlock { Text = extra, FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), TextWrapping = TextWrapping.Wrap, MaxLines = 2 });
            Grid.SetColumn(info, 6);
            grid.Children.Add(info);
            _body.Children.Add(new Border { Child = grid, Background = Res<Brush>("PanelBackground"), Padding = Res<Thickness>("RowPadding"), CornerRadius = Res<CornerRadius>("SmallCorner") });
        }
        if (_review.Count == 0) _body.Children.Add(Caption("Nothing to import.", "MutedText"));
        if (_review.Any(r => r.Account is not null) && _review.Select(r => r.Account).Distinct().Count() > 1)
            _body.Children.Add(Caption("This file has several accounts: the same symbol in two accounts is merged into one holding (shares added, cost averaged).", "MutedText"));
        _body.Children.Add(Caption("Cash is saved as its amount; CDs and bonds as face value × price (% of par); Other and anything that doesn't quote at the price shown, \"as of\" today. Tap a kind to change it.", "MutedText"));

        _saveButton = Btn("", "", "TileEmerald", SaveReview);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(_saveButton);
        row.Children.Add(Btn("", "Cancel", "PanelBorder", Back));
        _body.Children.Add(row);
        UpdateSaveText();
    }

    private Button? _saveButton;
    private StackPanel? _missingHost;
    // Holdings the import leaves out that you ticked to remove (replace mode): unticked by default, per review.
    private readonly HashSet<string> _reviewRemove = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The holdings a replace-mode import into an existing portfolio leaves out (none otherwise).</summary>
    private IReadOnlyList<StocksService.Holding> MissingFromReview() =>
        _reviewTarget is { } t && _reviewReplace && _svc?.Find(t) is not null ? _svc.NotInImport(t, ReviewHoldings(out _)) : [];

    /// <summary>"Not in this import: X, Y — remove?" with a tick per holding, unticked by default (a re-import of the
    /// same account otherwise keeps positions you've sold since).</summary>
    private void RenderMissing()
    {
        if (_missingHost is null) return;
        _missingHost.Children.Clear();
        var missing = MissingFromReview();
        _reviewRemove.IntersectWith(missing.Select(h => h.Symbol));
        if (missing.Count == 0) return;
        var p = new StackPanel { Spacing = 6 };
        p.Children.Add(Text($"Not in this import: {string.Join(", ", missing.Select(KindTitle))} — remove?", "FontBody", "TileAmber", bold: true));
        p.Children.Add(Caption("They're in the portfolio but not in this file or these screenshots (sold since, or just not shown). Tick the ones to remove when you save; unticked ones are kept as they are.", "MutedText"));
        var snap = _svc!.Snapshot();
        var figures = snap.Portfolios.FirstOrDefault(v => v.Portfolio.Id == _reviewTarget)?.Figures.Holdings ?? [];
        foreach (var h in missing)
        {
            var value = figures.FirstOrDefault(f => f.Symbol == h.Symbol)?.Value;
            var label = $"{KindTitle(h)} · {HoldingKinds.Label(h.Kind)}" + (h.KindOrStock == HoldingKinds.Stock ? $" · {Shares(h.Shares)} shares" : "") + (value is { } v ? $" · {Acct(v)}" : "");
            var box = new CheckBox { IsChecked = _reviewRemove.Contains(h.Symbol), MinHeight = Res<double>("TouchTarget"), Content = new TextBlock { Text = "Remove " + label, FontSize = Font("FontBody"), TextWrapping = TextWrapping.Wrap } };
            AutomationProperties.SetName(box, $"Remove {KindTitle(h)}");
            var symbol = h.Symbol;
            box.Checked += (_, _) => _reviewRemove.Add(symbol);
            box.Unchecked += (_, _) => _reviewRemove.Remove(symbol);
            p.Children.Add(box);
        }
        _missingHost.Children.Add(Panel(p));
    }

    private void UpdateSaveText()
    {
        if (_saveButton?.Content is StackPanel sp && sp.Children.OfType<TextBlock>().FirstOrDefault() is { } t)
        {
            var n = _review.Count(r => r.Include);
            t.Text = n == 0 ? "Tick holdings to save" : _basisMode ? $"Update cost basis on {n} holding{(n == 1 ? "" : "s")}" : $"Save {n} holding{(n == 1 ? "" : "s")}";
            _saveButton.IsEnabled = n > 0;
        }
    }

    private void SaveReview()
    {
        if (_basisMode)
        {
            if (_reviewTarget is not { } bt || _svc!.Find(bt) is null) { _note = "Pick the portfolio to update."; Render(top: true); return; }
            var rows = _review.Where(r => r.Include && r.Kind != HoldingKinds.Cash).Select(r => new StocksService.BasisRow(r.Symbol, r.Kind, r.Description, HoldingsCsv.Number(r.Shares), r.Maturity,
                r.TotalCost, HoldingsCsv.Number(r.Cost), r.Acquired, r.Lots)).ToList();
            var outcome = _svc.UpdateBasis(bt, rows);
            _pid = bt;
            _note = $"Updated cost basis on {outcome.Updated} holding{(outcome.Updated == 1 ? "" : "s")}" + (outcome.Unchanged > 0 ? $", {outcome.Unchanged} already right" : "") +
                    (outcome.NotHeld.Count > 0 ? $"; not in this portfolio: {string.Join(", ", outcome.NotHeld.Take(8))}" : "") + ". Shares weren't changed.";
            _review = [];
            _basisMode = false;
            Go(View.Portfolio);
            return;
        }
        var holdings = ReviewHoldings(out var skipped);
        if (holdings.Count == 0) { _note = "Nothing to save: tick rows with a symbol (or name) and an amount."; Render(top: true); return; }
        var existing = _reviewTarget is { } t && _svc!.Find(t) is not null;
        var replace = existing && _reviewReplace;
        // Only holdings still left out by what's being saved now (the ticks may have changed since the list was drawn).
        var remove = replace ? MissingFromReview().Select(h => h.Symbol).Where(_reviewRemove.Contains).ToList() : [];
        var id = existing ? _reviewTarget! : _svc!.AddPortfolio(string.IsNullOrWhiteSpace(_reviewNewName) ? "Imported" : _reviewNewName).Id;
        _svc.ImportHoldings(id, holdings, replace, remove);
        _pid = id;
        _note = $"Saved {holdings.Count} holding{(holdings.Count == 1 ? "" : "s")}" + (remove.Count > 0 ? $", removed {remove.Count} not in the import" : "") +
                (skipped > 0 ? $"; skipped {skipped} without a symbol, an amount or a price." : ".");
        _review = [];
        _reviewRemove.Clear();
        Go(View.Portfolio);
    }

    /// <summary>The ticked review rows as holdings to save; <paramref name="skipped"/> counts ticked rows that can't be saved.</summary>
    private List<StocksService.Holding> ReviewHoldings(out int skipped)
    {
        var holdings = new List<StocksService.Holding>();
        skipped = 0;
        var today = DateOnly.FromDateTime(DateTime.Today);
        foreach (var r in _review.Where(r => r.Include))
        {
            var sym = StockMath.NormalizeSymbol(r.Symbol);
            var n = HoldingsCsv.Number(r.Shares);
            var cost = HoldingsCsv.Number(r.Cost);
            var price = HoldingsCsv.Number(r.Price);
            var note = r.Account is { } a ? $"Imported from {a}" : null;
            if (n is not > 0) { skipped++; continue; }
            if (r.Kind == HoldingKinds.Stock)
            {
                if (sym.Length == 0 || sym.Contains(' ')) { skipped++; continue; }
                holdings.Add(new StocksService.Holding { Symbol = sym, Shares = n.Value, CostPerShare = cost is >= 0 ? cost : null, Note = note, Acquired = r.Acquired, Lots = r.Lots });
                continue;
            }
            var key = HoldingKinds.KeyFor(r.Kind, sym.Contains(' ') ? "" : sym, r.Description);
            if (!StockImportReview.IsValidSymbol(key)) { skipped++; continue; }
            if (r.Kind is HoldingKinds.Fixed or HoldingKinds.Other && price is null) { skipped++; continue; }
            holdings.Add(new StocksService.Holding
            {
                Symbol = key, Shares = n.Value, Kind = r.Kind, Name = r.Description is { Length: > 0 } d && d != "--" ? d : r.Kind == HoldingKinds.Cash ? "Cash" : null,
                Price = r.Kind == HoldingKinds.Cash ? null : price, AsOf = today,
                CostPerShare = r.Kind == HoldingKinds.Cash ? null : cost is >= 0 ? cost : null,
                Maturity = r.Kind == HoldingKinds.Fixed ? r.Maturity : null, Rate = r.Kind is HoldingKinds.Fixed or HoldingKinds.Cash ? r.Rate : null,
                RateAsOf = r.Kind == HoldingKinds.Cash && r.Rate is not null ? today : null, Note = note,
            });
        }
        return holdings;
    }

    // ---- Building blocks ----------------------------------------------------------------------------

    /// <summary>A line through the values, stretched to the width, <paramref name="height"/> tall.</summary>
    private static FrameworkElement LineChart(IReadOnlyList<decimal> values, double height, Brush stroke)
    {
        var min = values.Min();
        var max = values.Max();
        var span = max - min;
        if (span == 0) span = Math.Max(1m, Math.Abs(max) * 0.01m);
        var line = new Polyline { Stroke = stroke, StrokeThickness = Math.Max(2, Font("FontCaption") / 9), Stretch = Stretch.Fill, StrokeLineJoin = PenLineJoin.Round };
        for (var i = 0; i < values.Count; i++) line.Points.Add(new Windows.Foundation.Point(i, (double)((max - values[i]) / span * 100m)));
        // Keep the vertical scale when the line is flat: invisible points at the top and bottom of the range.
        var box = new Grid { Height = height, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (max == min) { line.Stretch = Stretch.None; line.Points.Clear(); box.Children.Add(new Rectangle { Height = line.StrokeThickness, Fill = stroke, VerticalAlignment = VerticalAlignment.Center }); return box; }
        box.Children.Add(line);
        return box;
    }

    private static Button CardButton(UIElement content, Action onClick)
    {
        var b = new Button
        {
            Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
            MinHeight = Res<double>("TouchTarget"), Padding = Res<Thickness>("TilePadding"), CornerRadius = Res<CornerRadius>("SmallCorner"),
            Background = Res<Brush>("PanelBackground"), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Border Panel(UIElement child) => new()
    {
        Child = child, Background = Res<Brush>("PanelBackground"), Padding = Res<Thickness>("TilePadding"), CornerRadius = Res<CornerRadius>("SmallCorner"),
    };

    private static ScrollViewer HScroll(UIElement content) => new()
    {
        Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled,
    };

    private static StackPanel Figure(string label, string value, decimal? sign)
    {
        var s = new StackPanel();
        s.Children.Add(Caption(label, "MutedText"));
        s.Children.Add(new TextBlock { Text = value, FontSize = Font("FontTitle"), Foreground = sign is null ? new SolidColorBrush(Microsoft.UI.Colors.White) : ChangeBrush(sign), TextWrapping = TextWrapping.Wrap });
        return s;
    }

    private static TextBox Box(string placeholder, string text, bool number = false)
    {
        var box = new TextBox
        {
            PlaceholderText = placeholder, Text = text, FontSize = Font("FontBody"), MinHeight = Res<double>("TouchTarget"),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
        };
        if (number)
        {
            var scope = new InputScope();
            scope.Names.Add(new InputScopeName(InputScopeNameValue.Number));
            box.InputScope = scope;
        }
        return box;
    }

    private static void FocusLater(Control c) => c.Loaded += (_, _) => c.Focus(FocusState.Programmatic);

    private static TextBlock Label(string text) => Text(text, "FontCaption", "MutedText", bold: true);

    private static TextBlock Caption(string text, string brush) => new()
    {
        Text = text, FontSize = Font("FontCaption"), Foreground = Res<Brush>(brush), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock Text(string text, string font, string brush, bool bold = false) => new()
    {
        Text = text, FontSize = Font(font), Foreground = Res<Brush>(brush), TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center,
    };

    private static Button Wide(Button b)
    {
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.HorizontalContentAlignment = HorizontalAlignment.Left;
        return b;
    }

    private static Button Btn(string glyph, string text, string brush, Action onClick)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (glyph.Length > 0) content.Children.Add(new FontIcon { Glyph = glyph, FontSize = Font("FontIcon") });
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var b = new Button
        {
            Content = content, FontSize = Font("FontBody"), MinHeight = Res<double>("TouchTarget"), Padding = Res<Thickness>("PanelPadding"),
            CornerRadius = Res<CornerRadius>("SmallCorner"), Background = Res<Brush>(brush), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        AutomationProperties.SetName(b, text.Length > 0 ? text : glyph);
        b.Click += (_, _) => onClick();
        return b;
    }

    private static Button Btn(string glyph, string text, string brush, Func<Task> onClick) => Btn(glyph, text, brush, () => { _ = onClick(); });

    /// <summary>A button that needs a second tap within 4 seconds ("Tap again: …").</summary>
    private Button Confirm(string key, string glyph, string label, string brush, Action onConfirmed)
    {
        var armed = _armed == key;
        return Btn(glyph, armed ? $"Tap again: {label}" : label, armed ? "AlertBrush" : brush, () =>
        {
            if (_armed != key)
            {
                _armed = key;
                _armTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                _armTimer.Stop();
                _armTimer.Tick -= Disarm;
                _armTimer.Tick += Disarm;
                _armTimer.Start();
                Render(top: false);
                return;
            }
            _armed = null;
            onConfirmed();
        });
    }

    private void Disarm(object? sender, object e)
    {
        _armTimer?.Stop();
        if (_armed is null) return;
        _armed = null;
        Render(top: false);
    }

    // ---- Formatting -----------------------------------------------------------------------------------

    private static string Money(decimal v, bool signed = false)
    {
        var abs = Math.Abs(v);
        var s = abs >= 1 || abs == 0 ? abs.ToString("$#,0.00", Us) : abs.ToString("$0.00##", Us);
        return v < 0 ? "-" + s : signed && v > 0 ? "+" + s : s;
    }

    private static string Pct(decimal? p) => p is { } v ? (v > 0 ? "+" : "") + v.ToString("0.00", Us) + "%" : "--";

    private static string Change(decimal amount, decimal? pct) => $"{Arrow(amount)} {Money(amount, signed: true)}" + (pct is { } p ? $" ({Pct(p)})" : "");

    /// <summary>▲ / ▼ so up and down don't rely on colour alone.</summary>
    private static string Arrow(decimal? v) => v > 0 ? "▲" : v < 0 ? "▼" : "–";

    private static string Brush(decimal? v) => v > 0 ? "OkBrush" : v < 0 ? "AlertBrush" : "MutedText";

    private static Brush ChangeBrush(decimal? v) => Res<Brush>(Brush(v));

    private static string Shares(decimal s) => s.ToString("#,0.######", Us);

    private static string Range(decimal? lo, decimal? hi) => lo is { } l && hi is { } h ? $"{Money(l)} – {Money(h)}" : "--";

    private static string Big(long? n) => n switch
    {
        null => "--",
        >= 1_000_000_000 => $"{n / 1e9:0.00}B",
        >= 1_000_000 => $"{n / 1e6:0.0}M",
        >= 10_000 => $"{n / 1e3:0}K",
        _ => n.Value.ToString("#,0", Us),
    };

    /// <summary>The home tile's value: today's change in percent with ▲/▼ (never dollars, for privacy).</summary>
    public static string TilePercent(decimal? pct) => pct is { } p ? $"{Arrow(p)} {Math.Abs(p).ToString("0.00", Us)}%" : "–";

    /// <summary>The home tile's second line: the biggest mover's % (when there is one) and the market state.</summary>
    public static string TileDetail(StocksService.StocksSnapshot s)
    {
        var top = s.Gainers.Concat(s.Losers).OrderByDescending(h => Math.Abs(h.DayChangePercent ?? 0)).FirstOrDefault();
        var market = s.Clock?.State switch { "open" => "Open", "premarket" => "Pre-market", "postmarket" => "After hours", null => "", _ => "Closed" };
        var mover = top?.DayChangePercent is { } d ? $"{top.Symbol} {Arrow(d)}{Math.Abs(d).ToString("0.0", Us)}%" : null;
        return string.Join(" · ", new[] { mover, market }.Where(x => !string.IsNullOrEmpty(x)));
    }
}
