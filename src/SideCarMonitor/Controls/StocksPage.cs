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

    private enum View { Overview, Portfolio, Holding, AddPortfolio, RenamePortfolio, HoldingForm, Review, Screenshots }

    private StocksService? _svc;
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
    }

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
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(_title);
        titles.Children.Add(_subtitle);
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        Grid.SetColumn(_actions, 2);
        header.Children.Add(_actions);
        root.Children.Add(header);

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

    /// <summary>Opens the page on the overview.</summary>
    public void Show()
    {
        _view = View.Overview;
        _note = "";
        Render(top: true);
        if (_svc is { } s && s.HasToken) _ = Task.Run(() => s.RefreshAsync());
    }

    /// <summary>New data arrived (UI thread): redraw the read-only views, never a form someone is typing into.</summary>
    public void Refresh()
    {
        if (_view is View.Overview or View.Portfolio or View.Holding) Render(top: false);
    }

    private void Go(View view, bool top = true)
    {
        _view = view;
        _armed = null;
        Render(top);
    }

    private void Back()
    {
        _note = "";
        switch (_view)
        {
            case View.Overview: HomeRequested?.Invoke(); break;
            case View.Holding or View.RenamePortfolio: Go(View.Portfolio); break;
            case View.HoldingForm: Go(_editing is not null && _symbol is not null ? View.Holding : _pid is not null && _svc?.Find(_pid) is not null ? View.Portfolio : View.Overview); break;
            case View.Review: Go(_reviewTarget is not null && _svc?.Find(_reviewTarget) is not null ? View.Portfolio : View.Overview); break;
            case View.Screenshots:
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

        if (!snap.HasToken || snap.Problem is not null) _body.Children.Add(ProblemPanel(snap));
        _body.Children.Add(Insights(snap));

        var grid = new Grid { ColumnSpacing = Res<double>("Gap"), RowSpacing = Res<double>("Gap") };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var cards = snap.Portfolios.Select(PortfolioCard).Append(AddPortfolioCard()).ToList();
        for (var i = 0; i < cards.Count; i++)
        {
            if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(cards[i], i / 2);
            Grid.SetColumn(cards[i], i % 2);
            grid.Children.Add(cards[i]);
        }
        _body.Children.Add(grid);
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

    private UIElement Insights(StocksService.StocksSnapshot s)
    {
        var t = s.Total;
        var stack = new StackPanel { Spacing = 8 };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        var value = new StackPanel();
        value.Children.Add(Caption("Total value", "MutedText"));
        value.Children.Add(new TextBlock { Text = t.Priced > 0 ? Money(t.Value) : "--", FontSize = Font("FontBig"), FontWeight = FontWeights.SemiBold });
        top.Children.Add(value);
        top.Children.Add(Figure("Today", t.Priced > 0 ? Change(t.DayChange, t.DayChangePercent) : "--", t.DayChange));
        top.Children.Add(Figure("Total gain", t.Gain is { } g ? Change(g, t.GainPercent) : "--", t.Gain));
        stack.Children.Add(top);
        if (t.Gain is not null && t.CostCovered < t.Priced) stack.Children.Add(Caption($"Gain covers {t.CostCovered} of {t.Priced} holdings (the rest have no cost basis).", "MutedText"));
        if (t.Unpriced > 0) stack.Children.Add(Caption($"{t.Unpriced} holding{(t.Unpriced == 1 ? "" : "s")} without a price yet.", "MutedText"));

        if (s.Gainers.Count > 0 || s.Losers.Count > 0)
        {
            var movers = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var h in s.Gainers.Concat(s.Losers)) movers.Children.Add(MoverChip(h, s));
            stack.Children.Add(Caption("Biggest movers today", "MutedText"));
            stack.Children.Add(HScroll(movers));
        }
        foreach (var w in s.Concentration)
            stack.Children.Add(Text($"⚠ {w.Symbol} is {w.Weight:0}% of {(w.Portfolio is null ? "everything" : w.Portfolio)}", "FontCaption", "TileAmber"));
        if (s.Portfolios.Count == 0)
            stack.Children.Add(Caption("No portfolios yet. Tap + Add portfolio, then enter holdings, import a CSV from your broker, or read a screenshot.", "MutedText"));
        return Panel(stack);
    }

    private Button MoverChip(HoldingFigures h, StocksService.StocksSnapshot s)
    {
        var b = Btn("", $"{Arrow(h.DayChangePercent)} {h.Symbol} {Pct(h.DayChangePercent)}", "PanelBorder", () =>
        {
            var p = s.Portfolios.FirstOrDefault(v => v.Portfolio.Holdings.Any(x => x.Symbol == h.Symbol));
            if (p is null) return;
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
        stack.Children.Add(new TextBlock { Text = f.Priced > 0 ? Money(f.Value) : v.Portfolio.Holdings.Count == 0 ? "Empty" : "--", FontSize = Font("FontTileValue") });
        stack.Children.Add(Text(f.Priced > 0 ? "Today " + Change(f.DayChange, f.DayChangePercent) : " ", "FontBody", Brush(f.DayChange)));
        if (f.Gain is { } g) stack.Children.Add(Text("Gain " + Change(g, f.GainPercent), "FontCaption", Brush(g)));
        if (v.Series.Count >= 2)
        {
            var values = v.Series.Select(p => p.Value).ToList();
            stack.Children.Add(LineChart(values, Font("FontBody") * 2.2, ChangeBrush(values[^1] - values[0])));
            stack.Children.Add(Caption($"Month: {Change(values[^1] - values[0], StockMath.PercentChange(values[0], values[^1]))}", "MutedText"));
        }
        var movers = StockMath.Movers(f.Holdings, 2, true).Concat(StockMath.Movers(f.Holdings, 2, false)).ToList();
        if (movers.Count > 0)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
            foreach (var m in movers) line.Children.Add(Text($"{Arrow(m.DayChangePercent)} {m.Symbol} {Pct(m.DayChangePercent)}", "FontCaption", Brush(m.DayChangePercent)));
            stack.Children.Add(line);
        }
        stack.Children.Add(Caption($"{v.Portfolio.Holdings.Count} holding{(v.Portfolio.Holdings.Count == 1 ? "" : "s")}", "MutedText"));
        var b = CardButton(stack, () => { _pid = v.Portfolio.Id; _sort = "value"; Go(View.Portfolio); });
        AutomationProperties.SetName(b, v.Portfolio.Name);
        return b;
    }

    private FrameworkElement AddPortfolioCard()
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(new FontIcon { Glyph = "", FontSize = Font("FontIcon") });
        content.Children.Add(new TextBlock { Text = "Add portfolio", FontSize = Font("FontTitle"), VerticalAlignment = VerticalAlignment.Center });
        var b = CardButton(content, () => { _reviewNewName = ""; Go(View.AddPortfolio); });
        b.MinHeight = Res<double>("TouchTarget") * 2.5;
        AutomationProperties.SetName(b, "Add portfolio");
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

        var summary = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        summary.Children.Add(Figure("Value", f.Priced > 0 ? Money(f.Value) : "--", null));
        summary.Children.Add(Figure("Today", f.Priced > 0 ? Change(f.DayChange, f.DayChangePercent) : "--", f.DayChange));
        summary.Children.Add(Figure("Total gain", f.Gain is { } g ? Change(g, f.GainPercent) : "--", f.Gain));
        _body.Children.Add(Panel(summary));
        foreach (var c in StockMath.Concentrated(f))
            _body.Children.Add(Text($"⚠ {c.Symbol} is {c.Weight:0}% of this portfolio", "FontCaption", "TileAmber"));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Btn("", "Add holding", "TileCobalt", () => { _editing = null; _symbol = null; Go(View.HoldingForm); }));
        buttons.Children.Add(Btn("", "Import CSV", "TileSteel", () => _ = ImportCsvAsync(v.Portfolio.Id)));
        buttons.Children.Add(Btn("", "From screenshot", "TileSteel", () => _ = ImportScreenshotAsync(v.Portfolio.Id, paste: false)));
        buttons.Children.Add(Btn("", "Paste screenshot", "TileSteel", () => _ = ImportScreenshotAsync(v.Portfolio.Id, paste: true)));
        buttons.Children.Add(Btn("", "Rename", "PanelBorder", () => { _reviewNewName = v.Portfolio.Name; Go(View.RenamePortfolio); }));
        buttons.Children.Add(Confirm($"delete|{v.Portfolio.Id}", "", "Delete portfolio", "PanelBorder", () =>
        {
            _svc.DeletePortfolio(v.Portfolio.Id);
            _note = $"Deleted {v.Portfolio.Name}.";
            Go(View.Overview);
        }));
        _body.Children.Add(HScroll(buttons));

        if (v.Portfolio.Holdings.Count == 0)
        {
            _body.Children.Add(Caption("No holdings yet: Add holding, Import CSV (Fidelity, Schwab, Vanguard or any CSV with Symbol and Quantity columns), or read a screenshot of your positions.", "MutedText"));
            return;
        }

        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        chips.Children.Add(Caption("Sort", "MutedText"));
        foreach (var (key, label) in new[] { ("value", "Value"), ("day", "Day %"), ("gain", "Gain"), ("weight", "Weight"), ("symbol", "Symbol") })
            chips.Children.Add(Btn("", label, _sort == key ? "TileCobalt" : "PanelBorder", () => { _sort = key; Render(top: false); }));
        _body.Children.Add(HScroll(chips));

        _body.Children.Add(TableRow(null, ["Holding", "Price", "Day", "Value", "Gain", "Weight"], header: true));
        IEnumerable<HoldingFigures> rows = f.Holdings;
        rows = _sort switch
        {
            "day" => rows.OrderByDescending(h => h.DayChangePercent ?? decimal.MinValue),
            "gain" => rows.OrderByDescending(h => h.Gain ?? decimal.MinValue),
            "weight" => rows.OrderByDescending(h => h.Weight ?? -1),
            "symbol" => rows.OrderBy(h => h.Symbol, StringComparer.Ordinal),
            _ => rows.OrderByDescending(h => h.Value ?? -1),
        };
        foreach (var h in rows)
        {
            var q = snap.Quotes.GetValueOrDefault(h.Symbol);
            var cells = new[]
            {
                h.Symbol, h.Price is { } p ? Money(p) : "--", h.DayChangePercent is { } d ? $"{Arrow(d)} {Pct(d)}" : "--",
                h.Value is { } val ? Money(val) : "--", h.Gain is { } gn ? $"{Money(gn, signed: true)}" : "--", h.Weight is { } w ? $"{w:0.0}%" : "--",
            };
            var row = TableRow(q?.Description ?? (q is null && snap.HasToken && snap.AsOf is not null ? "No quote for this symbol" : ""), cells, header: false, dayChange: h.DayChangePercent, gain: h.Gain);
            var b = CardButton(row, () => { _symbol = h.Symbol; _range = "1M"; Go(View.Holding); });
            b.Padding = Res<Thickness>("RowPadding");
            AutomationProperties.SetName(b, $"{h.Symbol} {cells[3]}");
            _body.Children.Add(b);
        }
    }

    private static Grid TableRow(string? name, string[] cells, bool header, decimal? dayChange = null, decimal? gain = null)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        foreach (var w in new[] { 2.0, 1.1, 1.1, 1.3, 1.3, 0.8 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        for (var i = 0; i < cells.Length; i++)
        {
            var brush = header ? Res<Brush>("MutedText") : i == 2 ? ChangeBrush(dayChange) : i == 4 ? ChangeBrush(gain) : new SolidColorBrush(Microsoft.UI.Colors.White);
            FrameworkElement cell = new TextBlock
            {
                Text = cells[i], FontSize = Font(header ? "FontCaption" : "FontBody"), Foreground = brush,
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
        var q = snap.Quotes.GetValueOrDefault(h.Symbol);
        _title.Text = q is null ? h.Symbol : $"{h.Symbol} · {q.Description}";
        _subtitle.Text = $"{v.Portfolio.Name} · {StatusLine(snap)}";

        var priceRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        var price = new StackPanel();
        price.Children.Add(Caption("Price", "MutedText"));
        price.Children.Add(new TextBlock { Text = q?.Last is { } last ? Money(last) : "--", FontSize = Font("FontBig"), FontWeight = FontWeights.SemiBold });
        priceRow.Children.Add(price);
        priceRow.Children.Add(Figure("Change", q?.Change is { } ch ? $"{Arrow(ch)} {Money(ch, signed: true)} ({Pct(q.ChangePercent)})" : "--", q?.Change));
        _body.Children.Add(Panel(priceRow));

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
        if (_svc.HasToken) _ = LoadChartAsync(h.Symbol, _range, chartHost, q?.PrevClose);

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

        // Your position.
        var pos = new Grid { ColumnSpacing = 24, RowSpacing = 6 };
        for (var c = 0; c < 3; c++) pos.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var mine = new List<(string, string, decimal?)>
        {
            ("Shares", Shares(h.Shares), null), ("Value", h.Value is { } val ? Money(val) : "--", null), ("Weight", h.Weight is { } w ? $"{w:0.0}%" : "--", null),
            ("Avg cost", h.CostPerShare is { } cps ? Money(cps) : "Not set", null), ("Gain", h.Gain is { } g ? Change(g, h.GainPercent) : "--", h.Gain),
            ("Today", h.DayChange is { } dc ? Change(dc, h.DayChangePercent) : "--", h.DayChange),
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
        buttons.Children.Add(Btn("", "Edit", "TileCobalt", () => { _editing = stored.Copy(); Go(View.HoldingForm); }));
        buttons.Children.Add(Confirm($"remove|{v.Portfolio.Id}|{h.Symbol}", "", "Remove", "PanelBorder", () =>
        {
            _svc.RemoveHolding(v.Portfolio.Id, h.Symbol);
            _note = $"Removed {h.Symbol}.";
            Go(View.Portfolio);
        }));
        posPanel.Children.Add(buttons);
        _body.Children.Add(Panel(posPanel));
    }

    private async Task LoadChartAsync(string symbol, string range, Grid host, decimal? prevClose)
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
        var chart = new Grid { ColumnSpacing = 8, RowSpacing = 4 };
        chart.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        chart.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chart.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        chart.Children.Add(LineChart(values, Font("FontBody") * 6, ChangeBrush(change)));
        var scale = new Grid();
        scale.Children.Add(new TextBlock { Text = Money(values.Max()), FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), VerticalAlignment = VerticalAlignment.Top });
        scale.Children.Add(new TextBlock { Text = Money(values.Min()), FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), VerticalAlignment = VerticalAlignment.Bottom });
        Grid.SetColumn(scale, 1);
        chart.Children.Add(scale);
        var fmt = range == "1D" ? "h:mm tt" : range == "5Y" ? "MMM yyyy" : "MMM d";
        var axis = new Grid();
        axis.Children.Add(new TextBlock { Text = points[0].Time.ToString(fmt, Us), FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText") });
        axis.Children.Add(new TextBlock { Text = points[^1].Time.ToString(fmt, Us), FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), HorizontalAlignment = HorizontalAlignment.Right });
        Grid.SetRow(axis, 1);
        chart.Children.Add(axis);
        var label = range == "1D" ? (points[0].Time.Date == DateTime.Today ? "Today" : points[0].Time.ToString("ddd MMM d", Us)) : range;
        var wrap = new StackPanel { Spacing = 6 };
        wrap.Children.Add(Text($"{label}: {Change(change, StockMath.PercentChange(baseline, values[^1]))}", "FontCaption", Brush(change)));
        wrap.Children.Add(chart);
        host.Children.Add(wrap);
    }

    // ---- Holding form (add / edit) ----------------------------------------------------------------

    private void RenderHoldingForm()
    {
        var p = _pid is null ? null : _svc!.Find(_pid);
        if (p is null) { Go(View.Overview); return; }
        var editing = _editing;
        _title.Text = editing is null ? $"Add holding · {p.Name}" : $"Edit {editing.Symbol} · {p.Name}";
        _subtitle.Text = editing is null ? "Search by symbol or company name" : "";

        var symbol = Box("Symbol, e.g. AAPL", editing?.Symbol ?? "");
        symbol.CharacterCasing = CharacterCasing.Upper;
        var results = new StackPanel { Spacing = 6 };
        var picked = new TextBlock { FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), TextWrapping = TextWrapping.Wrap };
        var shares = Box("Shares (fractions are fine)", editing is null ? "" : Shares(editing.Shares), number: true);
        var cost = Box("Average cost per share (optional)", editing?.CostPerShare is { } c ? c.ToString("0.######", CultureInfo.InvariantCulture) : "", number: true);
        var total = Box("…or total cost (optional)", "", number: true);
        var acquired = new CalendarDatePicker
        {
            PlaceholderText = "Acquired (optional)", FontSize = Font("FontBody"), MinHeight = Res<double>("TouchTarget"),
            Date = editing?.Acquired is { } a ? new DateTimeOffset(a.ToDateTime(TimeOnly.MinValue)) : null,
        };
        var note = Box("Note (optional)", editing?.Note ?? "");

        // Search as you type (symbols and company names), half a second after the last key.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        var searchId = 0;
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            var q = symbol.Text.Trim();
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
                    symbol.Text = s.Symbol;
                    picked.Text = $"{s.Description} ({s.Type})";
                    results.Children.Clear();
                    timer.Stop();
                    shares.Focus(FocusState.Programmatic);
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
        var form = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        void Put(FrameworkElement e, int row, int col)
        {
            while (form.RowDefinitions.Count <= row) form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(e, row);
            Grid.SetColumn(e, col);
            form.Children.Add(e);
        }
        Put(Label("Shares"), 0, 0); Put(shares, 1, 0);
        Put(Label("Acquired"), 0, 1); Put(acquired, 1, 1);
        Put(Label("Average cost per share"), 2, 0); Put(cost, 3, 0);
        Put(Label("Or total cost"), 2, 1); Put(total, 3, 1);
        _body.Children.Add(form);
        _body.Children.Add(Label("Note"));
        _body.Children.Add(note);

        var status = Caption("", "AlertBrush");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(Btn("", "Save", "TileCobalt", async () =>
        {
            if (_busy) return;
            var sym = StockMath.NormalizeSymbol(symbol.Text);
            var n = HoldingsCsv.Number(shares.Text);
            var per = HoldingsCsv.Number(cost.Text);
            var tot = HoldingsCsv.Number(total.Text);
            if (sym.Length == 0) { status.Text = "Enter a symbol."; return; }
            if (n is not > 0) { status.Text = "Enter how many shares (more than 0)."; return; }
            if (per is < 0 || tot is < 0) { status.Text = "Cost can't be negative."; return; }
            var cps = per ?? (tot is { } t ? Math.Round(t / n.Value, 6) : null);

            var unchecked_ = false;
            if (editing is null || !sym.Equals(editing.Symbol, StringComparison.OrdinalIgnoreCase))
            {
                _busy = true;
                status.Text = $"Checking {sym}…";
                IReadOnlyDictionary<string, Tradier.Quote>? found;
                try { found = await Task.Run(() => _svc!.CheckSymbolsAsync([sym])); }
                catch (Tradier.TradierException ex) { _busy = false; status.Text = $"Couldn't check {sym}: {ex.Message}"; return; }
                _busy = false;
                if (found is null) unchecked_ = true;
                else if (!found.ContainsKey(sym)) { status.Text = $"{sym} doesn't have a quote on Tradier. Check the symbol (mutual funds may not be covered)."; return; }
            }
            var holding = new StocksService.Holding
            {
                Symbol = sym, Shares = n.Value, CostPerShare = cps, Note = string.IsNullOrWhiteSpace(note.Text) ? null : note.Text.Trim(),
                Acquired = acquired.Date is { } d ? DateOnly.FromDateTime(d.Date) : null,
            };
            if (editing is null) _svc!.AddHoldings(p.Id, [holding]);
            else _svc!.UpdateHolding(p.Id, editing.Symbol, holding);
            _note = (editing is null ? $"Added {sym}." : $"Saved {sym}.") + (unchecked_ ? " (Not checked against Tradier: no token yet.)" : "");
            _symbol = sym;
            _editing = null;
            Go(editing is null ? View.Portfolio : View.Holding);
        }));
        if (editing is null)
            row.Children.Add(Btn("", "Save and add another", "TileSteel", async () =>
            {
                // Same checks as Save, then a fresh form.
                var sym = StockMath.NormalizeSymbol(symbol.Text);
                var n = HoldingsCsv.Number(shares.Text);
                if (sym.Length == 0 || n is not > 0) { status.Text = "Enter a symbol and shares."; return; }
                var per = HoldingsCsv.Number(cost.Text);
                var tot = HoldingsCsv.Number(total.Text);
                if (per is < 0 || tot is < 0) { status.Text = "Cost can't be negative."; return; }
                status.Text = $"Checking {sym}…";
                IReadOnlyDictionary<string, Tradier.Quote>? found;
                try { found = await Task.Run(() => _svc!.CheckSymbolsAsync([sym])); }
                catch (Tradier.TradierException ex) { status.Text = $"Couldn't check {sym}: {ex.Message}"; return; }
                if (found is not null && !found.ContainsKey(sym)) { status.Text = $"{sym} doesn't have a quote on Tradier."; return; }
                _svc!.AddHoldings(p.Id, [new StocksService.Holding
                {
                    Symbol = sym, Shares = n.Value, CostPerShare = per ?? (tot is { } t ? Math.Round(t / n.Value, 6) : null),
                    Note = string.IsNullOrWhiteSpace(note.Text) ? null : note.Text.Trim(), Acquired = acquired.Date is { } d ? DateOnly.FromDateTime(d.Date) : null,
                }]);
                _note = $"Added {sym}. Next one:";
                Go(View.HoldingForm);
            }));
        row.Children.Add(Btn("", "Cancel", "PanelBorder", Back));
        _body.Children.Add(row);
        _body.Children.Add(status);
        FocusLater(editing is null ? symbol : shares);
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
        var result = HoldingsCsv.Parse(text);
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

    private static ReviewRow NewReviewRow(ImportedHolding r) => new()
    {
        Include = !r.IsCash && r.Shares is > 0,
        Symbol = r.Symbol,
        Shares = r.Shares is { } s ? Shares(s) : "",
        Cost = r.AverageCost is { } c ? c.ToString("0.######", CultureInfo.InvariantCulture) : "",
        Description = r.Description,
        IsCash = r.IsCash,
        Account = r.Account,
    };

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
        _note = string.Join(" ", warnings);
        Go(View.Review);
        _ = CheckReviewAsync();
    }

    private async Task CheckReviewAsync()
    {
        if (_svc is null) return;
        var symbols = _review.Select(r => StockMath.NormalizeSymbol(r.Symbol)).Where(s => s.Length > 0 && !s.Contains(' ')).Distinct().ToList();
        if (symbols.Count == 0) return;
        try { _reviewQuotes = await Task.Run(() => _svc.CheckSymbolsAsync(symbols)); }
        catch (Tradier.TradierException ex) { _reviewQuotes = null; _note = $"Couldn't check the symbols: {ex.Message}"; }
        _reviewChecked = true;
        // Untick symbols that don't quote (new rows only, once; you can tick them back).
        if (_reviewQuotes is { } q)
            foreach (var r in _review)
            {
                if (r.Fresh && r.Include && !q.ContainsKey(StockMath.NormalizeSymbol(r.Symbol))) r.Include = false;
                r.Fresh = false;
            }
        if (_view == View.Review) Render(top: false);
    }

    private string? Flag(ReviewRow r)
    {
        var sym = StockMath.NormalizeSymbol(r.Symbol);
        var shares = HoldingsCsv.Number(r.Shares);
        if (r.IsCash) return "Cash / money market";
        if (sym.Length == 0) return "No symbol";
        if (r.Twice) return StockImportReview.TwiceFlag;
        if (shares is not > 0) return "No shares";
        if (!_reviewChecked) return "Checking…";
        if (_reviewQuotes is null) return _svc?.HasToken == true ? "Not checked" : "Not checked (no token)";
        if (!_reviewQuotes.ContainsKey(sym)) return "Unknown symbol";
        if (HoldingsCsv.Number(r.Cost) is null) return "No cost basis";
        return null;
    }

    private void RenderReview()
    {
        _title.Text = "Review import";
        _subtitle.Text = $"{_review.Count} row{(_review.Count == 1 ? "" : "s")} from {_reviewSource} · nothing is saved until you tap Save";

        // Where it goes.
        var target = new StackPanel { Spacing = 8 };
        target.Children.Add(Label("Save into"));
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        chips.Children.Add(Btn("", "New portfolio", _reviewTarget is null ? "TileCobalt" : "PanelBorder", () => { _reviewTarget = null; Render(top: false); }));
        foreach (var p in _svc!.Portfolios)
            chips.Children.Add(Btn("", p.Name, _reviewTarget == p.Id ? "TileCobalt" : "PanelBorder", () => { _reviewTarget = p.Id; Render(top: false); }));
        target.Children.Add(HScroll(chips));
        if (_reviewTarget is null)
        {
            var name = Box("New portfolio name", _reviewNewName);
            name.TextChanged += (_, _) => _reviewNewName = name.Text;
            target.Children.Add(name);
        }
        _body.Children.Add(Panel(target));

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        tools.Children.Add(Btn("", "Tick all", "PanelBorder", () => { foreach (var r in _review) r.Include = Flag(r) is null or "No cost basis" or "Not checked" or "Not checked (no token)"; Render(top: false); }));
        tools.Children.Add(Btn("", "Untick all", "PanelBorder", () => { foreach (var r in _review) r.Include = false; Render(top: false); }));
        tools.Children.Add(Btn("", "Check symbols again", "PanelBorder", () => { _reviewChecked = false; Render(top: false); _ = CheckReviewAsync(); }));
        tools.Children.Add(Btn("", "Add a row", "PanelBorder", () => { _review.Add(new ReviewRow { Include = true }); Render(top: false); }));
        tools.Children.Add(Btn("", "Add more screenshots", "PanelBorder", () =>
        {
            if (_vision() is null) { _note = "Reading screenshots needs the assistant set up (assistant.foundryProject in settings)."; Render(top: true); return; }
            _shots.Clear();
            _shotsAdding = true;
            _note = "";
            Go(View.Screenshots);
        }));
        _body.Children.Add(HScroll(tools));

        var head = new Grid { ColumnSpacing = 10 };
        foreach (var w in new[] { 0.5, 1.2, 1.2, 1.4, 2.4 }) head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        var titles = new[] { "", "Symbol", "Shares", "Cost / share", "Notes" };
        for (var i = 0; i < titles.Length; i++)
        {
            var t = Caption(titles[i], "MutedText");
            Grid.SetColumn(t, i);
            head.Children.Add(t);
        }
        _body.Children.Add(head);

        var manyPictures = _review.Select(r => r.Picture).Where(p => p > 0).Distinct().Count() > 1;
        foreach (var r in _review)
        {
            var grid = new Grid { ColumnSpacing = 10 };
            foreach (var w in new[] { 0.5, 1.2, 1.2, 1.4, 2.4 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            var check = new CheckBox { IsChecked = r.Include, MinHeight = Res<double>("TouchTarget"), MinWidth = Res<double>("TouchTarget"), VerticalAlignment = VerticalAlignment.Center };
            check.RenderTransform = new ScaleTransform { ScaleX = 1.6, ScaleY = 1.6 };
            check.RenderTransformOrigin = new Windows.Foundation.Point(0.3, 0.5);
            AutomationProperties.SetName(check, $"Include {r.Symbol}");
            check.Checked += (_, _) => { r.Include = true; UpdateSaveText(); };
            check.Unchecked += (_, _) => { r.Include = false; UpdateSaveText(); };
            grid.Children.Add(check);
            var sym = Box("Symbol", r.Symbol);
            sym.CharacterCasing = CharacterCasing.Upper;
            sym.TextChanged += (_, _) => r.Symbol = sym.Text;
            sym.LostFocus += (_, _) => { if (_reviewQuotes is not null && !_reviewQuotes.ContainsKey(StockMath.NormalizeSymbol(r.Symbol))) { _reviewChecked = false; _ = CheckReviewAsync(); } };
            Grid.SetColumn(sym, 1);
            grid.Children.Add(sym);
            var sh = Box("Shares", r.Shares, number: true);
            sh.TextChanged += (_, _) => r.Shares = sh.Text;
            Grid.SetColumn(sh, 2);
            grid.Children.Add(sh);
            var cost = Box("Cost", r.Cost, number: true);
            cost.TextChanged += (_, _) => r.Cost = cost.Text;
            Grid.SetColumn(cost, 3);
            grid.Children.Add(cost);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var flag = Flag(r);
            if (flag is not null) info.Children.Add(Text("⚠ " + flag, "FontCaption", flag is "No cost basis" or "Checking…" ? "MutedText" : "TileAmber"));
            var desc = _reviewQuotes?.GetValueOrDefault(StockMath.NormalizeSymbol(r.Symbol))?.Description ?? r.Description;
            var pictureNote = r.Picture > 0 && manyPictures ? $"Picture {r.Picture}" : null;
            var extra = string.Join(" · ", new[] { desc, r.Account, pictureNote }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (extra.Length > 0) info.Children.Add(new TextBlock { Text = extra, FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(info, 4);
            grid.Children.Add(info);
            _body.Children.Add(new Border { Child = grid, Background = Res<Brush>("PanelBackground"), Padding = Res<Thickness>("RowPadding"), CornerRadius = Res<CornerRadius>("SmallCorner") });
        }
        if (_review.Count == 0) _body.Children.Add(Caption("Nothing to import.", "MutedText"));
        if (_review.Any(r => r.Account is not null) && _review.Select(r => r.Account).Distinct().Count() > 1)
            _body.Children.Add(Caption("This file has several accounts: the same symbol in two accounts is merged into one holding (shares added, cost averaged).", "MutedText"));

        _saveButton = Btn("", "", "TileEmerald", SaveReview);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(_saveButton);
        row.Children.Add(Btn("", "Cancel", "PanelBorder", Back));
        _body.Children.Add(row);
        UpdateSaveText();
    }

    private Button? _saveButton;

    private void UpdateSaveText()
    {
        if (_saveButton?.Content is StackPanel sp && sp.Children.OfType<TextBlock>().FirstOrDefault() is { } t)
        {
            var n = _review.Count(r => r.Include);
            t.Text = n == 0 ? "Tick holdings to save" : $"Save {n} holding{(n == 1 ? "" : "s")}";
            _saveButton.IsEnabled = n > 0;
        }
    }

    private void SaveReview()
    {
        var holdings = new List<StocksService.Holding>();
        var skipped = 0;
        foreach (var r in _review.Where(r => r.Include))
        {
            var sym = StockMath.NormalizeSymbol(r.Symbol);
            var n = HoldingsCsv.Number(r.Shares);
            if (sym.Length == 0 || sym.Contains(' ') || n is not > 0) { skipped++; continue; }
            var cost = HoldingsCsv.Number(r.Cost);
            holdings.Add(new StocksService.Holding { Symbol = sym, Shares = n.Value, CostPerShare = cost is >= 0 ? cost : null, Note = r.Account is { } a ? $"Imported from {a}" : null });
        }
        if (holdings.Count == 0) { _note = "Nothing to save: tick rows with a symbol and shares."; Render(top: true); return; }
        var id = _reviewTarget is { } t && _svc!.Find(t) is not null ? t : _svc!.AddPortfolio(string.IsNullOrWhiteSpace(_reviewNewName) ? "Imported" : _reviewNewName).Id;
        _svc.AddHoldings(id, holdings);
        _pid = id;
        _note = $"Saved {holdings.Count} holding{(holdings.Count == 1 ? "" : "s")}" + (skipped > 0 ? $"; skipped {skipped} without a symbol or shares." : ".");
        _review = [];
        Go(View.Portfolio);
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
        var s = abs >= 1000 ? abs.ToString("$#,0", Us) : abs >= 1 ? abs.ToString("$#,0.00", Us) : abs.ToString("$0.00##", Us);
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

    /// <summary>The home tile's short value: $12,345 / $123.4K / $1.23M.</summary>
    public static string TileMoney(decimal v)
    {
        var a = Math.Abs(v);
        var s = a >= 1_000_000 ? $"${a / 1_000_000:0.00}M" : a >= 100_000 ? $"${a / 1000:0.0}K" : a.ToString("$#,0", Us);
        return v < 0 ? "-" + s : s;
    }

    public static string TileChange(decimal amount, decimal? pct) =>
        $"{Arrow(amount)} {TileMoney(Math.Abs(amount))}" + (pct is { } p ? $" · {Math.Abs(p).ToString("0.0", Us)}%" : "");
}
