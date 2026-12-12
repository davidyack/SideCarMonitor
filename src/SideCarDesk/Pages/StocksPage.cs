using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SideCarDesk.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The Stocks tile: your portfolios with market data from the kiosk (the Tradier token never leaves it). Four tabs
/// (StocksInsightsView.cs): Insights (the whole page: Today's story and a dashboard of market, attribution, performance,
/// exposure, income, calendar and monitor panels), Discover (StocksDiscoverView.cs: ideas, watchlist, recent, search), Accounts (a card per portfolio, + to add one) and Retirement (coming
/// next). Opening an account shows its detail with a one-line strip on top: the portfolio's holdings (sort; every action under "…": Add holding, Import CSV, screenshots, Rename,
/// Delete) or a holding's price, ranges, volume, 1D/1M/1Y/5Y chart and your position (Edit, Remove); cash, CDs / bonds
/// and other holdings show their manual price "as of", maturity and rate instead. The header has + (Add portfolio,
/// with its ways to fill it) and the eye: dollar amounts are masked until revealed, for 5 min after the last input. Imports are
/// parsed on the kiosk, live only (a file picker or a dropped .csv; screenshots, several for a long list, picked, pasted
/// with Ctrl+V or dropped onto a list with thumbnails, then read one by one), and open a review dialog (Add more
/// screenshots merges more in); the reviewed rows and every other change go through the outbox (Desk.Send).
/// </summary>
public sealed partial class StocksPage(Desk desk) : DeskPage(desk)
{
    private readonly StackPanel _left = new() { Spacing = 10 };
    private readonly StackPanel _right = new() { Spacing = 10 };
    private readonly TextBlock _status = Muted("", 13);
    private JsonNode? _data;
    private JsonNode? _portfolio;
    private string? _pid;
    private string? _symbol;
    private string _range = "1m";
    private string _sort = "value";
    private bool _importing;
    // A new portfolio's name while its import (CSV or screenshots) is read: the review saves into a new one with it.
    private string? _newName;

    // Privacy: the account totals (the total across portfolios, each portfolio's value and its value line) show as Masked
    // until the eye is clicked; today's change, gains / losses and per-holding values always show. Revealed totals hide
    // again 5 min after the last click, key or scroll on the page, and when the page is left. Never saved.
    private const string Masked = "$•••••";
    private bool _revealed;
    private readonly DispatcherTimer _revealTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private readonly Button _eye = new() { Padding = new Thickness(10, 6, 10, 6) };

    public override string Title => "Stocks";

    /// <summary>An account total (all portfolios, or one portfolio's value): masked until revealed.</summary>
    private string Total(double? v) => v is null ? "--" : _revealed ? Money(v) : Masked;

    /// <summary>A per-holding dollar amount (value, cost, cash, CD value): always shown.</summary>
    private static string A(double? v) => v is null ? "--" : Money(v);

    /// <summary>A change or gain / loss in dollars and percent: always shown.</summary>
    private static string AChange(double? v, double? pct) => v is { } d ? Change(d, pct) : "--";

    private void SetReveal(bool on)
    {
        _revealTimer.Stop();
        var changed = _revealed != on;
        _revealed = on;
        if (on) _revealTimer.Start();
        _eye.Content = new FontIcon { Glyph = on ? "" : "", FontSize = 16 };
        var label = on ? "Hide account totals" : "Show account totals for 5 minutes";
        AutomationProperties.SetName(_eye, label);
        ToolTipService.SetToolTip(_eye, label);
        if (changed) Draw();
    }

    private void KeepRevealed()
    {
        if (!_revealed) return;
        _revealTimer.Stop();
        _revealTimer.Start();
    }

    public override void Hidden() { _visible = false; SetReveal(false); EndBasisImportIfIdle(); }

    /// <summary>Hides the account totals again (the window was minimized or lost focus).</summary>
    public void Conceal() { if (_revealed) SetReveal(false); }

    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    // ---- Formatting (also used by the home tile) ----

    public static string Money(double? v) => v is { } d ? d.ToString("$#,##0.00", Us).Replace("$-", "-$") : "--";
    public static string Short(double? v) => v switch
    {
        null => "--",
        { } d when Math.Abs(d) >= 1_000_000 => "$" + (d / 1_000_000).ToString("0.00", Us) + "M",
        { } d when Math.Abs(d) >= 10_000 => "$" + (d / 1_000).ToString("0.0", Us) + "K",
        _ => Money(v),
    };
    public static string Pct(double? v) => v is { } d ? (d > 0 ? "+" : "") + d.ToString("0.00", Us) + "%" : "";
    public static string Change(double? v, double? pct)
    {
        if (v is not { } d) return "--";
        var arrow = d > 0 ? "▲ " : d < 0 ? "▼ " : "";
        return arrow + (d > 0 ? "+" : d < 0 ? "-" : "") + Money(Math.Abs(d)) + (pct is not null ? $" ({Pct(pct)})" : "");
    }
    private static string Num(double? v) => v is { } d ? d.ToString("#,##0.00", Us) : "--";
    private static string Shares(double? v) => v is { } d ? Math.Round(d, 6).ToString("0.######", Us) : "";
    private static string Volume(double? v) => v switch
    {
        null => "--",
        >= 1_000_000 => (v.Value / 1_000_000).ToString("0.0", Us) + "M",
        >= 1_000 => (v.Value / 1_000).ToString("0", Us) + "K",
        _ => v.Value.ToString("0", Us),
    };
    private static double? D(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
    private static string UpDown(double? v) => v is > 0 ? "OkBrush" : v is < 0 ? "AlertBrush" : "MutedText";
    private static string Enc(string s) => Uri.EscapeDataString(s);
    private static string NewPortfolioId() => "pf_" + Guid.NewGuid().ToString("N")[..12];

    private static string? AsOf(JsonNode? n, string key = "asOf")
    {
        if (When(n, key) is not { } t) return null;
        return "as of " + (t.Date == DateTime.Today ? t.ToString("h:mm tt") : t.ToString("MMM d, h:mm tt"));
    }

    private static TextBlock Colored(string text, string brush, double size = 15) =>
        new() { Text = text, Foreground = Res(brush), FontSize = size, TextWrapping = TextWrapping.Wrap };

    // ---- Layout ----

    protected override UIElement Build()
    {
        var top = new Grid { ColumnSpacing = 12, Margin = new Thickness(24, 4, 24, 8) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        // Header: a compact + (add a portfolio, with its import choices) and the eye that shows the dollar amounts.
        _plus = new Button { Content = new FontIcon { Glyph = "", FontSize = 16 }, Padding = new Thickness(10, 6, 10, 6), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        AutomationProperties.SetName(_plus, "Add portfolio");
        ToolTipService.SetToolTip(_plus, "Add portfolio");
        _plus.Click += async (_, _) => await AddPortfolioAsync();
        _eye.Click += (_, _) => SetReveal(!_revealed);
        _revealTimer.Tick += (_, _) => SetReveal(false);
        top.Children.Add(_tabHost);
        var buttons = Row(_plus, _eye);
        buttons.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(buttons, 1);
        top.Children.Add(buttons);
        _status.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_status, 2);
        top.Children.Add(_status);

        // One tab at a time fills the page: Insights, Accounts (list or one account's detail) or Retirement.
        var body = new Grid { Margin = new Thickness(24, 0, 24, 16) };
        _insightsView = new ScrollViewer { Content = _insights, Padding = new Thickness(0, 0, 12, 0) };
        _accountsView = new ScrollViewer { Content = _left, Padding = new Thickness(0, 0, 12, 0) };
        _detailView = new ScrollViewer { Content = _right, Padding = new Thickness(0, 0, 12, 0) };
        _retirementView = new ScrollViewer { Content = _retirement };
        body.Children.Add(_insightsView);
        body.Children.Add(_accountsView);
        body.Children.Add(_detailView);
        body.Children.Add(_retirementView);
        _discoverView = new ScrollViewer { Content = _discover, Padding = new Thickness(0, 0, 12, 0) };
        body.Children.Add(_discoverView);
        _drillView = new ScrollViewer { Content = _drill, Padding = new Thickness(0, 0, 12, 0), Visibility = Visibility.Collapsed };
        body.Children.Add(_drillView);
        SetReveal(false);

        var root = new Grid { AllowDrop = true, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Insert(1, new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(top);
        Grid.SetRow(_shotsPanel, 1);
        root.Children.Add(_shotsPanel);
        Grid.SetRow(body, 2);
        root.Children.Add(body);

        // Drop a .csv or a picture anywhere on the page; Ctrl+V pastes a screenshot.
        root.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems) && !e.DataView.Contains(StandardDataFormats.Bitmap)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            if (e.DragUIOverride is { } ui) ui.Caption = e.DataView.Contains(StandardDataFormats.Bitmap) || _parked is not null || _shots.Count > 0 ? "Add to the screenshots" : "Import holdings";
        };
        root.Drop += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try { await ImportFromDataAsync(e.DataView); }
            finally { deferral.Complete(); }
        };
        var paste = new KeyboardAccelerator { Key = VirtualKey.V, Modifiers = VirtualKeyModifiers.Control };
        paste.Invoked += async (_, args) =>
        {
            if (args.Element is TextBox || FocusManager.GetFocusedElement(root.XamlRoot) is TextBox) return; // normal paste in a box
            args.Handled = await PasteAsync(fromButton: false);
        };
        root.KeyboardAccelerators.Add(paste);
        // Any click, key or scroll on the page restarts the 5 minutes while the amounts show.
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => KeepRevealed()), handledEventsToo: true);
        root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => KeepRevealed()), handledEventsToo: true);
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => KeepRevealed()), handledEventsToo: true);
        return root;
    }

    public override async Task LoadAsync()
    {
        _visible = true;
        _data = await Client.GetJsonAsync("/api/stocks");
        if (_tab == StocksTab.Discover && _drillPath is null) _ = LoadDiscoverAsync();
        if (_pid is not null && !Arr(_data, "portfolios").Any(p => Str(p, "id") == _pid)) { _pid = null; _symbol = null; _portfolio = null; }
        if (_pid is not null)
        {
            try { _portfolio = await Client.GetJsonAsync($"/api/stocks/portfolios/{Enc(_pid)}"); }
            catch (InvalidOperationException) { _portfolio = null; }
        }
        Draw();
    }

    private async Task ReloadAsync()
    {
        try { await LoadAsync(); }
        catch (Exception ex) when (ex is InvalidOperationException or KioskOfflineException or System.Text.Json.JsonException) { Desk.Say($"Couldn't refresh Stocks: {ex.Message}", error: true); }
    }

    private bool KioskOffline => Client.Link == Services.Link.Offline;

    private void Draw()
    {
        var available = _data?["available"] is JsonValue av && av.TryGetValue<bool>(out var on) && on;
        var why = _data is null ? "Loading…"
            : !available ? Str(_data, "problem") ?? "Stocks is turned off on the kiosk"
            : KioskOffline ? "Kiosk out of reach · showing saved data" + (AsOf(_data) is { } a ? " " + a : "")
            : !Flag(_data, "hasToken") ? "The kiosk has no Tradier token: portfolios work, prices don't"
            : Str(_data, "problem");
        _status.Text = _progress ?? (_importing ? "Reading the import on the kiosk…" : why ?? AsOf(_data) ?? "");
        _status.Foreground = Res(why is null && !_importing ? "MutedText" : "WarnBrush");
        if (_insightsView is null) return; // not built yet
        _tabHost.Children.Clear();
        _tabHost.Children.Add(TabBar());
        var detail = _tab == StocksTab.Accounts && _pid is not null;
        if (_basisImport && !detail) EndBasisImportIfIdle(); // the portfolio was left
        _plus.Visibility = _tab == StocksTab.Accounts && !detail ? Visibility.Visible : Visibility.Collapsed;
        _insightsView.Visibility = _tab == StocksTab.Insights ? Visibility.Visible : Visibility.Collapsed;
        _accountsView!.Visibility = _tab == StocksTab.Accounts && !detail ? Visibility.Visible : Visibility.Collapsed;
        _detailView!.Visibility = detail ? Visibility.Visible : Visibility.Collapsed;
        _retirementView!.Visibility = _tab == StocksTab.Retirement ? Visibility.Visible : Visibility.Collapsed;
        _discoverView!.Visibility = _tab == StocksTab.Discover ? Visibility.Visible : Visibility.Collapsed;
        if (_drillView is not null) _drillView.Visibility = _drillPath is not null ? Visibility.Visible : Visibility.Collapsed;
        if (_drillPath is not null)
        {
            _insightsView.Visibility = _accountsView.Visibility = _detailView.Visibility = _retirementView.Visibility = _discoverView.Visibility = Visibility.Collapsed;
            _plus.Visibility = Visibility.Collapsed;
            DrawDrill();
            return;
        }
        switch (_tab)
        {
            case StocksTab.Insights: DrawInsights(available); break;
            case StocksTab.Retirement: DrawRetirement(); break;
            case StocksTab.Discover: DrawDiscover(available); break;
            default:
                if (detail) DrawRight();
                else DrawLeft(available);
                break;
        }
    }

    private readonly StackPanel _tabHost = new() { VerticalAlignment = VerticalAlignment.Center };
    private Button _plus = null!;
    private ScrollViewer? _insightsView, _accountsView, _detailView, _retirementView, _discoverView;

    private void DrawLeft(bool available)
    {
        _left.Children.Clear();
        if (_data is null) { _left.Children.Add(Muted("Loading…")); return; }
        if (!available) { _left.Children.Add(Muted(Str(_data, "problem") ?? "Stocks is turned off on the kiosk.")); return; }
        var t = _data!["totals"];
        var priced = Int(t, "priced") > 0;
        // A compact summary over the accounts: the total stays behind the eye.
        var head = new WrapPanel { Gap = 24, Margin = new Thickness(0, 0, 0, 4) };
        head.Children.Add(Stack(1, Muted("All accounts", 12), new TextBlock { Text = priced ? Total(D(t, "value")) : "--", FontSize = 24, FontWeight = FontWeights.SemiBold }));
        head.Children.Add(Stack(1, Muted("Day change", 12), Colored(priced ? Change(D(t, "dayChange"), D(t, "dayChangePct")) : "--", UpDown(D(t, "dayChange")), 17)));
        if (D(t, "gain") is { } gain) head.Children.Add(Stack(1, Muted("Unrealized gain/loss", 12), Colored(Change(gain, D(t, "gainPct")), UpDown(gain), 17)));
        if (!_revealed && priced) head.Children.Add(Muted("Account totals are hidden: click the eye to show them for 5 minutes.", 12));
        _left.Children.Add(head);
        if (_data["insights"]?["maturitySummary"] is { } ms) _left.Children.Add(MaturitiesLine(ms));
        else
            foreach (var mt in Arr(_data["insights"], "maturities").Where(m => Int(m, "days") < 0))
                _left.Children.Add(Colored($"⚠ {Str(mt, "name") ?? Str(mt, "symbol")}: {Str(mt, "note")} ({Str(mt, "date")}): update or remove it", "WarnBrush", 13));
        foreach (var c in Arr(_data["insights"], "concentration"))
            _left.Children.Add(Colored($"⚠ Single-stock concentration: {Str(c, "symbol")} is {D(c, "weight") ?? 0:0.0}% of {Str(c, "portfolio") ?? "everything"}", "WarnBrush", 13));
        foreach (var c in Arr(_data["insights"], "largeFunds"))
            _left.Children.Add(Muted($"Large fund position: {Str(c, "symbol")} is {D(c, "weight") ?? 0:0.0}% of {Str(c, "portfolio") ?? "everything"}", 12));

        var portfolios = Arr(_data, "portfolios").Where(p => p is not null).ToList();
        if (portfolios.Count == 0)
        {
            _left.Children.Add(Card(Stack(10, Heading("No accounts yet", 18),
                Muted("Click + to add one: enter holdings, import your broker's CSV or read screenshots. You can also drop a .csv or screenshots onto this page.", 14))));
            return;
        }
        var dash = new Dashboard(760, 1240);
        dash.Set(portfolios.Select(p => (UIElement)PortfolioCard(p!)));
        _left.Children.Add(dash);
        _left.Children.Add(Muted("Market values and day change from Tradier via the kiosk" + (AsOf(_data) is { } a ? ", " + a : "") + ". Click an account for its holdings, allocation, income and performance.", 12));
    }

    private static Grid MoverLine(JsonNode? mv)
    {
        var g = new Grid { ColumnSpacing = 8 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = Str(mv, "symbol") ?? "", FontWeight = FontWeights.SemiBold });
        var desc = Muted(Str(mv, "description") ?? "", 13);
        desc.TextWrapping = TextWrapping.NoWrap; desc.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(desc, 1); g.Children.Add(desc);
        var pct = Colored(Pct(D(mv, "changePct")), UpDown(D(mv, "changePct")));
        Grid.SetColumn(pct, 2); g.Children.Add(pct);
        return g;
    }

    private Button PortfolioCard(JsonNode p)
    {
        var id = Str(p, "id");
        var priced = Int(p, "priced") > 0;
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(Heading(Str(p, "name") ?? "Portfolio", 17));
        text.Children.Add(new TextBlock { Text = priced ? Total(D(p, "value")) : "--", FontSize = 22 });
        text.Children.Add(Colored("Day " + AChange(priced ? D(p, "dayChange") : null, D(p, "dayChangePct")), UpDown(D(p, "dayChange")), 14));
        if (D(p, "gain") is { } gain) text.Children.Add(Colored("Unrealized " + AChange(gain, D(p, "gainPct")), UpDown(gain), 13));
        var movers = Arr(p, "topMovers").Select(mv => $"{Str(mv, "symbol")} {Pct(D(mv, "changePct"))}").ToList();
        var n = Int(p, "holdingsCount");
        text.Children.Add(Muted($"{n} holding{(n == 1 ? "" : "s")}" + (movers.Count > 0 ? " · " + string.Join("  ", movers) : ""), 13));
        g.Children.Add(text);
        var line = Arr(p, "sparkline").Select(v => v is JsonValue jv && jv.TryGetValue<double>(out var d) ? d : (double?)null).OfType<double>().ToList();
        if (line.Count >= 2 && _revealed) // the portfolio's value line is an account total: only while revealed
        {
            var chart = LineChart(line, 60, Res(line[^1] >= line[0] ? "OkBrush" : "AlertBrush"));
            chart.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(chart, 1);
            g.Children.Add(chart);
        }
        var b = new Button
        {
            Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(16), Background = Res("PanelBackground"), CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetName(b, Str(p, "name") ?? "Portfolio");
        b.Click += async (_, _) =>
        {
            OpenPortfolio(id); _portfolio = null;
            Draw();
            await ReloadAsync();
        };
        return b;
    }

    // ---- Right pane: a portfolio, or a holding ----

    private void DrawRight()
    {
        _right.Children.Clear();
        if (_pid is null) { _right.Children.Add(Muted("Add a portfolio to start.")); return; }
        if (_portfolio is null || Str(_portfolio, "id") != _pid)
        {
            _right.Children.Add(Btn("Accounts", () => { _pid = null; _symbol = null; _portfolio = null; Draw(); }, "\uE72B"));
            _right.Children.Add(Muted(KioskOffline ? "Not saved on this PC yet; it shows once the kiosk is in reach." : "Loading the account…"));
            return;
        }
        if (_symbol is not null) { DrawHolding(); return; }

        var p = _portfolio;
        var holdings = Arr(p, "holdings").Where(h => h is not null).Select(h => h!).ToList();
        var priced = holdings.Any(h => D(h, "value") is not null);
        // Back to Accounts, the name with every portfolio action under "…", and the one-line strip.
        var title = new Grid { ColumnSpacing = 12 };
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.ColumnDefinitions.Add(new ColumnDefinition());
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        title.Children.Add(Btn("Accounts", () => { _pid = null; _symbol = null; _portfolio = null; Draw(); }, "\uE72B"));
        var name = Heading(Str(p, "name") ?? "Portfolio", 24);
        name.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(name, 1);
        title.Children.Add(name);
        var more = PortfolioMenuButton();
        Grid.SetColumn(more, 2);
        title.Children.Add(more);
        _right.Children.Add(title);
        _right.Children.Add(AccountSummary(p, priced));
        // Single-stock concentration only (the kiosk leaves out cash, CDs, bond funds and diversified funds); a very large
        // diversified fund gets a quiet note instead.
        foreach (var c in Arr(p, "concentration"))
            _right.Children.Add(Colored($"⚠ Single-stock concentration: {Str(c, "symbol")} is {D(c, "weight") ?? 0:0.0}% of this account", "WarnBrush", 14));
        foreach (var c in Arr(p, "largeFunds"))
            _right.Children.Add(Muted($"Large fund position: {Str(c, "symbol")} is {D(c, "weight") ?? 0:0.0}% of this account", 13));
        var line = Arr(p, "sparkline").Select(v => v is JsonValue jv && jv.TryGetValue<double>(out var d) ? d : (double?)null).OfType<double>().ToList();
        if (line.Count >= 2 && _revealed) _right.Children.Add(Stack(2, Muted("Market value, last month (shown while totals are revealed)", 12), LineChart(line, 80, Res(line[^1] >= line[0] ? "OkBrush" : "AlertBrush"))));

        if (holdings.Count == 0)
            _right.Children.Add(Card(Stack(8, Heading("No holdings yet", 17), Muted("Use … to add one, import a CSV or read screenshots, or drop a file here.", 14))));
        else
        {
            var tableCard = Card(Stack(8, Heading("Holdings", 17), HoldingsTable(holdings),
                Muted($"{holdings.Count} holding{(holdings.Count == 1 ? "" : "s")} · click a column to sort, a row for detail · prices from Tradier via the kiosk" + (AsOf(p) is { } a ? ", " + a : "") +
                      " · CD price is % of par, shares column shows face", 12)));
            tableCard.CornerRadius = new CornerRadius(8);
            _right.Children.Add(tableCard);
        }
        var dash = new Dashboard(900, 1500);
        dash.Set(AccountPanels(p));
        _right.Children.Add(dash);
        if (p["insights"] is null && holdings.Count > 0) _right.Children.Add(Muted("Allocation, income, performance and the CD ladder show once the kiosk is updated.", 12));
        if (Str(p, "problem") is { } problem) _right.Children.Add(Colored(problem, "WarnBrush", 13));
    }

    private static bool IsManual(JsonNode? h) => Flag(h, "manual");

    /// <summary>What a manual holding is called: its name, or its symbol / CUSIP when the key isn't made up.</summary>
    private static string HoldingTitle(JsonNode? h)
    {
        var sym = Str(h, "symbol") ?? "";
        if (!IsManual(h)) return sym;
        var name = Str(h, "name");
        if (Str(h, "kind") == "cash") return name is { Length: > 0 } n && n != "--" ? n : "Cash";
        return sym.StartsWith("FI-", StringComparison.Ordinal) || sym.StartsWith("OT-", StringComparison.Ordinal) ? name ?? sym : sym;
    }

    private static string KindLabel(string? kind) => kind switch { "cash" => "Cash", "fixed" => "CD/Bond", "other" => "Other", _ => "Stock" };

    /// <summary>"CD/Bond · 4.15% · Matures in 99 days · manual price · as of Dec 6".</summary>
    private static string ManualLine(JsonNode h)
    {
        var parts = new List<string?> { KindLabel(Str(h, "kind")) };
        if (Str(h, "kind") == "fixed")
        {
            if (D(h, "rate") is { } r) parts.Add(r.ToString("0.###", Us) + "%");
            parts.Add(Str(h, "maturityNote"));
        }
        if (Str(h, "kind") == "cash") parts.Add(D(h, "rate") is { } cr ? cr.ToString("0.00", Us) + "% APY" : "rate not set");
        parts.Add("manual price" + (Str(h, "asOf") is { } a && DateTime.TryParse(a, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? " · as of " + d.ToString("MMM d", Us) : ""));
        return string.Join(" · ", parts.Where(s => !string.IsNullOrEmpty(s)));
    }

    private Button HoldingRow(JsonNode h)
    {
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var weight = D(h, "weight") is { } w ? $"{w.ToString("0.0", Us)}%" : null;
        var manual = IsManual(h);
        var detail = manual
            ? string.Join(" · ", new[] { ManualLine(h), weight }.Where(s => !string.IsNullOrEmpty(s)))
            : string.Join(" · ", new[] { Str(h, "description"), $"{Shares(D(h, "shares"))} sh", weight }.Where(s => !string.IsNullOrEmpty(s)));
        var line = Line(HoldingTitle(h) + (Flag(h, "monitor") ? "  ◉ Monitored" : ""), detail);
        if (manual && Str(h, "maturityNote") is { } mn && mn.StartsWith("Matured", StringComparison.Ordinal) && line.Children.Count > 1 && line.Children[1] is TextBlock tb) tb.Foreground = Res("WarnBrush");
        g.Children.Add(line);
        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(new TextBlock { Text = A(D(h, "value")), HorizontalAlignment = HorizontalAlignment.Right, FontSize = 15 });
        if (!manual)
            right.Children.Add(new TextBlock { Text = Pct(D(h, "changePct")) is { Length: > 0 } pc ? pc : "--", Foreground = Res(UpDown(D(h, "changePct"))), HorizontalAlignment = HorizontalAlignment.Right, FontSize = 13 });
        if (D(h, "gainPct") is { } gp) right.Children.Add(new TextBlock { Text = "Gain " + Pct(gp), Foreground = Res(UpDown(gp)), HorizontalAlignment = HorizontalAlignment.Right, FontSize = 12 });
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        var b = new Button { Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10) };
        b.Click += (_, _) => { _symbol = Str(h, "symbol"); DrawRight(); };
        return b;
    }

    /// <summary>The portfolio's "…": Add holding (with its import choices), Import CSV, From screenshots, Paste, Rename, Delete.</summary>
    private Button PortfolioMenuButton()
    {
        var more = new Button { Content = new FontIcon { Glyph = "", FontSize = 16 }, Padding = new Thickness(10, 6, 10, 6) };
        AutomationProperties.SetName(more, "Portfolio actions");
        ToolTipService.SetToolTip(more, "Portfolio actions");
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
        void Item(string glyph, string text, Func<Task> click)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += async (_, _) => await click();
            menu.Items.Add(item);
        }
        Item("", "Add holding…", () => AddChoiceAsync(null));
        Item("", "Import CSV…", () => { EndBasisImportIfIdle(); return PickCsvAsync(); });
        Item("", "From screenshots…", () => { EndBasisImportIfIdle(); return PickImageAsync(); });
        Item("", "Paste screenshot", () => PasteAsync(fromButton: true));
        Item("", "Update cost basis only…", BasisImportAsync);
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("\uE713", "Account settings…", AccountSettingsAsync);
        Item("", "Rename…", RenameAsync);
        Item("", "Delete…", DeleteAsync);
        more.Flyout = menu;
        return more;
    }

    /// <summary>
    /// The Add screen: a new portfolio (<paramref name="newName"/> asked for here) or the selected one, then how to fill
    /// it: enter a holding, import a CSV, read screenshots, paste one, or (new only) leave it empty.
    /// </summary>
    private async Task AddChoiceAsync(string? newName)
    {
        var isNew = newName is not null;
        EndBasisImportIfIdle(); // a fresh Add screen starts without a leftover cost-basis-only import
        var name = new TextBox { Header = "Name", PlaceholderText = "e.g. Brokerage, Roth IRA, 401(k)", Text = newName ?? "", MinWidth = 420 };
        var how = new RadioButtons { Header = isNew ? "Then" : "How" };
        how.Items.Add(isNew ? "Enter holdings" : "Enter a holding (stock, cash, CD/bond or other)");
        how.Items.Add("Import a CSV from your broker");
        how.Items.Add("Read screenshots of your holdings");
        how.Items.Add("Paste a screenshot from the clipboard");
        if (isNew) how.Items.Add("Create it empty");
        else how.Items.Add("Update cost basis only (a cost-basis export or screenshots; shares never change)");
        how.SelectedIndex = 0;
        var content = isNew ? Stack(12, name, how, Muted("You can also drop a .csv or screenshots onto the page.", 12)) : Stack(12, how, Muted("You can also drop a .csv or screenshots onto the page, or paste with Ctrl+V.", 12));
        if (!await Desk.DialogAsync(isNew ? "Add portfolio" : $"Add to {Str(_portfolio, "name") ?? "the portfolio"}", content, "Continue", 560)) return;
        var pick = how.SelectedIndex;
        var label = string.IsNullOrWhiteSpace(name.Text) ? "Portfolio" : name.Text.Trim();
        if (isNew && pick is 0 or 4)
        {
            // Enter holdings / empty: the portfolio is made now (outbox), then the holding form opens on it.
            var id = NewPortfolioId();
            var r = await Desk.Send("/api/stocks/portfolios", new JsonObject { ["name"] = label, ["id"] = id }, "New portfolio", $"Created {label}");
            if (!r.Accepted) return;
            OpenPortfolio(id);
            await ReloadAsync();
            if (pick == 0) await HoldingDialogAsync(null, id);
            return;
        }
        // Imports: the review saves into a new portfolio with this name (or the selected one).
        _newName = isNew ? label : null;
        switch (pick)
        {
            case 0: await HoldingDialogAsync(null); break;
            case 1: await PickCsvAsync(); _newName = null; break;
            case 2: await PickImageAsync(); break;
            case 3: await PasteAsync(fromButton: true); break;
            case 4 when !isNew: await BasisImportAsync(); break;
        }
    }

    private void DrawHolding()
    {
        var sym = _symbol!;
        var held = Arr(_portfolio, "holdings").FirstOrDefault(h => Str(h, "symbol") == sym);
        if (held is not null && IsManual(held)) { DrawManualHolding(held); return; }
        _right.Children.Add(Btn("Back to " + (Str(_portfolio, "name") ?? "the account"), () => { _symbol = null; DrawRight(); }, "\uE72B"));
        var head = new StackPanel { Spacing = 2 };
        head.Children.Add(Heading(sym, 26));
        var desc = Muted(Str(held, "description") ?? "", 14);
        head.Children.Add(desc);
        var priceLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        var price = new TextBlock { Text = Money(D(held, "last")), FontSize = 32, FontWeight = FontWeights.SemiBold };
        priceLine.Children.Add(price);
        var change = Colored(Change(D(held, "change"), D(held, "changePct")), UpDown(D(held, "change")), 17);
        change.VerticalAlignment = VerticalAlignment.Center;
        priceLine.Children.Add(change);
        head.Children.Add(priceLine);
        head.Children.Add(Muted("Price from Tradier via the kiosk" + (AsOf(_portfolio) is { } a ? ", " + a : ""), 12));
        _right.Children.Add(head);
        var scen = new WrapPanel { Gap = 10 };
        scen.Children.Add(Btn("Scenarios: exit, trim, hold, add, double", () => OpenDrill($"/api/stocks/scenarios/{Enc(sym)}?portfolio={Enc(_pid ?? "")}"), "\uE9D2", accent: true));
        var rating = held?["rating"] as JsonObject;
        scen.Children.Add(Btn("SideCar Rating" + (Str(rating, "rating") is { Length: > 0 } rt ? ": " + rt : ""), () => OpenDrill($"/api/stocks/discover/{Enc(sym)}"), "\uE734"));
        if (D(held, "riskShare") is { } rs)
            scen.Children.Add(Colored($"{rs:0.#}% of the portfolio's risk", rs >= 8 && rs >= 2 * (D(held, "weight") ?? 0) ? "WarnBrush" : "MutedText", 13));
        _right.Children.Add(scen);

        var chartHost = new Grid { Height = 260 };
        var chartNote = Muted("Loading the chart…", 13);
        chartNote.HorizontalAlignment = HorizontalAlignment.Center; chartNote.VerticalAlignment = VerticalAlignment.Center;
        chartHost.Children.Add(chartNote);
        var chartLabels = Muted("", 12);
        var ranges = new (string Key, string Label)[] { ("1d", "1D"), ("1m", "1M"), ("1y", "1Y"), ("5y", "5Y") };
        var cost = D(held, "costPerShare");
        var chartCard = Panel("Price", Stack(8, Tabs(ranges.Select(r => r.Label), ranges.First(r => r.Key == _range).Label, label =>
        {
            _range = ranges.First(r => r.Label == label).Key;
            _ = LoadChartAsync(sym, chartHost, chartLabels, cost);
        }), chartHost, chartLabels), "Hover to read a price · dashed = previous close (1D) · dotted = your average cost");

        var stats = new StackPanel { Spacing = 4 };
        var fundamentals = new StackPanel { Spacing = 10 };
        fundamentals.Children.Add(Muted("Loading key stats…", 13));
        var statsCard = Panel("Key stats", Stack(12, fundamentals, stats));

        var cards = new List<UIElement> { chartCard };
        if (held is not null)
        {
            var pos = new StackPanel { Spacing = 4 };
            pos.Children.Add(Stat("Shares", Shares(D(held, "shares")) is { Length: > 0 } sh ? double.Parse(sh, Us).ToString("#,##0.####", Us) : "--"));
            pos.Children.Add(Stat("Average cost", D(held, "costPerShare") is { } cps ? Money(cps) : "Not known"));
            pos.Children.Add(Stat("Market value", A(D(held, "value"))));
            pos.Children.Add(Stat("Cost basis", D(held, "costBasis") is { } cb ? A(cb) : "--"));
            pos.Children.Add(Stat("Unrealized gain/loss", D(held, "gain") is { } g ? Change(g, D(held, "gainPct")) : "--", UpDown(D(held, "gain"))));
            pos.Children.Add(Stat("Day change", AChange(D(held, "dayChange"), D(held, "changePct")), UpDown(D(held, "dayChange"))));
            pos.Children.Add(Stat("Weight in account", P1(D(held, "weight"))));
            var total = D(_data?["totals"], "value");
            pos.Children.Add(Stat("Weight overall", D(held, "value") is { } hv && total is > 0 ? P1(hv / total.Value * 100) : "--"));
            if (YieldOf(sym) is { } y) pos.Children.Add(Stat("Yield on market value", P1(y)));
            if (Str(held, "acquired") is { } acq) pos.Children.Add(Stat("Acquired", Date(acq, "MMM d, yyyy")));
            if (Str(held, "note") is { Length: > 0 } note) pos.Children.Add(Stat("Note", note));
            pos.Children.Add(Actions(
                Btn("Edit", () => HoldingDialogAsync(held), "\uE70F", accent: true),
                Btn("Remove", () => RemoveAsync(sym), "\uE74D")));
            cards.Add(Panel("Your position", pos));
            cards.Add(statsCard);
            cards.Add(MonitorCard(held));
        }
        else cards.Add(statsCard);
        var dash = new Dashboard(1000, 99999);
        dash.Set(cards);
        _right.Children.Add(dash);

        _ = LoadChartAsync(sym, chartHost, chartLabels, cost);
        _ = LoadQuoteAsync(sym, desc, price, change, stats);
        _ = LoadStatsAsync(sym, fundamentals, D(held, "last"));
    }

    /// <summary>Cash, a CD / bond or other: no quote or chart, the price you or the import set ("as of"), maturity and rate.</summary>
    private void DrawManualHolding(JsonNode held)
    {
        var sym = Str(held, "symbol")!;
        var kind = Str(held, "kind");
        _right.Children.Add(Btn("Back to " + (Str(_portfolio, "name") ?? "the portfolio"), () => { _symbol = null; DrawRight(); }, ""));
        _right.Children.Add(Heading(HoldingTitle(held), 24));
        _right.Children.Add(Muted(ManualLine(held), 14));
        var matured = Str(held, "maturityNote") is { } mn && mn.StartsWith("Matured", StringComparison.Ordinal);
        if (matured) _right.Children.Add(Colored("⚠ " + Str(held, "maturityNote"), "WarnBrush", 15));
        _right.Children.Add(new TextBlock { Text = A(D(held, "value")), FontSize = 30, FontWeight = FontWeights.SemiBold });
        var pos = new StackPanel { Spacing = 4 };
        switch (kind)
        {
            case "cash":
                pos.Children.Add(Stat("Amount", A(D(held, "value"))));
                // The interest rate as set (with when), else what the cash findings assume or "Not set".
                pos.Children.Add(Stat("Interest", D(held, "rate") is { } apy
                    ? apy.ToString("0.00", Us) + "% APY" + (Str(held, "rateAsOf") is { } ra && DateTime.TryParse(ra, CultureInfo.InvariantCulture, DateTimeStyles.None, out var rad) ? " · as of " + rad.ToString("MMM d", Us) : "")
                    : Str(held, "rateNote") switch { "money-market fund" => "Money-market fund", { } rn when rn.EndsWith("assumed", StringComparison.Ordinal) => "Not set (sweep: ~0.5% assumed)", _ => "Not set" }));
                if (D(held, "rate") is > 0 and var yr && D(held, "value") is { } cv) pos.Children.Add(Stat("Interest a year", A(cv * yr / 100)));
                break;
            case "fixed":
                pos.Children.Add(Stat("Face value", A(D(held, "faceValue") ?? D(held, "shares"))));
                pos.Children.Add(Stat("Price", D(held, "price") is { } pp ? pp.ToString("0.00#", Us) + "% of par" : "Not set"));
                // Cost is stored per $1 of face: shown like the price, as % of par (0.995 → 99.50%).
                pos.Children.Add(Stat("Average cost", D(held, "costPerShare") is { } fc ? (fc * 100).ToString("0.00", Us) + "% of par" : "Not known"));
                pos.Children.Add(Stat("Rate", D(held, "rate") is { } r ? r.ToString("0.###", Us) + "%" : "--"));
                pos.Children.Add(Stat("Maturity", Str(held, "maturity") ?? "--"));
                if (Str(held, "pays") is { } pays) pos.Children.Add(Stat("Pays interest", pays + (Str(held, "couponFrequency") is null ? " (by term)" : "")));
                if (!matured && Str(held, "maturityNote") is { } note) pos.Children.Add(Stat("", note));
                if (D(held, "costBasis") is { } cb) pos.Children.Add(Stat("Cost basis", A(cb)));
                if (D(held, "gain") is { } g) pos.Children.Add(Stat("Unrealized gain/loss", AChange(g, D(held, "gainPct")), UpDown(g)));
                if (!sym.StartsWith("FI-", StringComparison.Ordinal)) pos.Children.Add(Stat("CUSIP", sym));
                break;
            default:
                pos.Children.Add(Stat("Shares", Shares(D(held, "shares"))));
                pos.Children.Add(Stat("Price", D(held, "price") is { } op ? Money(op) : "Not set"));
                pos.Children.Add(Stat("Average cost", D(held, "costPerShare") is { } cps ? Money(cps) : "Not known"));
                if (D(held, "gain") is { } g2) pos.Children.Add(Stat("Unrealized gain/loss", AChange(g2, D(held, "gainPct")), UpDown(g2)));
                break;
        }
        if (D(held, "weight") is { } w) pos.Children.Add(Stat("Weight in account", w.ToString("0.0", Us) + "%"));
        if (Str(held, "note") is { Length: > 0 } n) pos.Children.Add(Stat("Note", n));
        pos.Children.Add(Muted("No day change: the price is what you or the import set. Update it when your statement changes.", 12));
        pos.Children.Add(Actions(
            Btn(kind == "cash" ? "Edit amount" : "Edit price / value", () => HoldingDialogAsync(held), "", accent: true),
            Btn("Remove", () => RemoveAsync(sym), "")));
        _right.Children.Add(Card(pos));
        if (kind == "fixed") _right.Children.Add(MonitorCard(held));
    }

    // ---- Position monitoring: the Monitor switch and the position file ----

    /// <summary>The Monitor switch (stocks and CDs / bonds) and, when on, the position file with Add a note.</summary>
    private Border MonitorCard(JsonNode held)
    {
        var sym = Str(held, "symbol")!;
        var on = Flag(held, "monitor");
        var panel = new StackPanel { Spacing = 6 };
        var toggle = new ToggleSwitch { Header = "Monitor", IsOn = on, OnContent = "On: watching this position", OffContent = "Off", IsEnabled = Flag(held, "canMonitor") || on };
        toggle.Toggled += async (_, _) =>
        {
            if (_pid is not { } id || toggle.IsOn == on) return;
            var want = toggle.IsOn;
            var r = await Desk.Send($"/api/stocks/portfolios/{Enc(id)}/holdings/{Enc(sym)}/monitor", new JsonObject { ["monitor"] = want },
                want ? "Monitor on" : "Monitor off", want ? $"Monitoring {sym}: SideCar writes its position file and tells you in Workstream when something matters." : $"Stopped monitoring {sym}");
            if (r.Accepted) await ReloadAsync();
            else toggle.IsOn = on;
        };
        panel.Children.Add(toggle);
        if (!on)
        {
            panel.Children.Add(Muted(Str(held, "kind") == "fixed"
                ? "Turn on for maturity reminders and a place in the weekly portfolio note."
                : "Turn on and SideCar watches it like a portfolio manager: unusual moves for this stock, filings, earnings and key dates, with advice in Workstream only when it matters.", 13));
            return Card(panel);
        }
        var fileHost = new StackPanel { Spacing = 6 };
        fileHost.Children.Add(Muted("Loading the position file…", 13));
        panel.Children.Add(fileHost);
        panel.Children.Add(Actions(Btn("Add a note", () => AddPositionNoteAsync(sym), "")));
        _ = LoadPositionFileAsync(sym, fileHost);
        return Card(panel);
    }

    private async Task LoadPositionFileAsync(string sym, StackPanel host)
    {
        JsonNode? f;
        try { f = await Client.GetJsonAsync($"/api/stocks/position/{Enc(sym)}"); }
        catch (Exception ex) when (ex is InvalidOperationException or KioskOfflineException or System.Text.Json.JsonException)
        {
            host.Children.Clear();
            host.Children.Add(Muted("Couldn't load the position file: " + ex.Message, 13));
            return;
        }
        if (_symbol != sym) return;
        host.Children.Clear();
        if (f is null || !Flag(f, "exists"))
        {
            host.Children.Add(Muted("The position file is being written (the monitor's next turn).", 13));
            return;
        }
        void Section(string title, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            host.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Res("MutedText") });
            host.Children.Add(Body(text, 14));
        }
        var notes = Arr(f, "userNotes").ToList();
        if (notes.Count > 0)
        {
            host.Children.Add(new TextBlock { Text = "Your notes (the monitor follows these)", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Res("MutedText") });
            foreach (var n in notes.AsEnumerable().Reverse().Take(6))
                host.Children.Add(Colored($"{(When(n, "at") is { } at ? at.ToString("MMM d", Us) + ": " : "")}{Str(n, "text")}", "WarnBrush", 14));
        }
        Section("Thesis", Str(f, "thesis"));
        Section("What matters", Str(f, "whatMatters"));
        Section("What would change the view", Str(f, "whatWouldChange"));
        Section("Key dates", string.Join("\n", Arr(f, "keyDates").Select(d => Str(d, "date") is { Length: > 0 } dd ? $"{dd}: {Str(d, "what")}" : Str(d, "what"))));
        Section("Levels", Str(f, "levels"));
        Section("Sensitivity", $"{D(f, "sensitivity")?.ToString("0.##", Us) ?? "1"}" + (Str(f, "sensitivityWhy") is { Length: > 0 } sw ? $" · {sw}" : ""));
        Section("Next check", Str(f, "nextCheck"));
        if (When(f, "lastReviewed") is { } lr)
            host.Children.Add(Muted($"Last reviewed {lr.ToString("ddd MMM d, h:mm tt", Us)}" + (Str(f, "reviewed") is { Length: > 0 } rv ? $": {rv}" : ""), 12));
        var log = Arr(f, "log").Take(5).ToList();
        if (log.Count > 0)
        {
            host.Children.Add(new TextBlock { Text = "Recent looks", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Res("MutedText") });
            foreach (var l in log)
                host.Children.Add(Muted($"{(When(l, "at") is { } at ? at.ToString("MMM d h:mm tt", Us) : "")} · {Str(l, "reason")}" +
                    (Str(l, "published") is { } pub && pub != "none" ? $" · sent {pub}" : "") + $": {Str(l, "summary")}", 12));
        }
    }

    private async Task AddPositionNoteAsync(string sym)
    {
        var text = await Desk.AskTextAsync($"Note for the {sym} monitor", "e.g. I hold it for the dividend; don't suggest trimming below 5%", ok: "Save note");
        if (string.IsNullOrWhiteSpace(text)) return;
        if ((await Desk.Send($"/api/stocks/position/{Enc(sym)}/note", new JsonObject { ["text"] = text.Trim(), ["device"] = "desk" }, "Position note", "Note saved: the monitor will follow it.")).Accepted)
            DrawRight();
    }

    private static Grid Stat(string label, string value, string brush = "TextFillColorPrimaryBrush")
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Muted(label));
        var v = new TextBlock { Text = value, Foreground = Res(brush), FontSize = 15 };
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        return g;
    }

    private async Task LoadQuoteAsync(string sym, TextBlock desc, TextBlock price, TextBlock change, StackPanel stats)
    {
        JsonNode? q;
        try { q = (await Client.GetJsonAsync($"/api/stocks/quote/{Enc(sym)}"))?["quote"]; }
        catch (Exception ex) when (ex is InvalidOperationException or KioskOfflineException or System.Text.Json.JsonException)
        {
            if (_symbol == sym) stats.Children.Add(Muted(ex.Message, 13));
            return;
        }
        if (_symbol != sym || q is null) return;
        if (Str(q, "description") is { Length: > 0 } d) desc.Text = d;
        price.Text = Money(D(q, "last"));
        change.Text = Change(D(q, "change"), D(q, "changePct"));
        change.Foreground = Res(UpDown(D(q, "change")));
        stats.Children.Clear();
        stats.Children.Add(Stat("Day range", $"{Num(D(q, "low"))} – {Num(D(q, "high"))}"));
        stats.Children.Add(Stat("52-week range", $"{Num(D(q, "week52Low"))} – {Num(D(q, "week52High"))}"));
        stats.Children.Add(Stat("Open / prev close", $"{Num(D(q, "open"))} / {Num(D(q, "prevClose"))}"));
        stats.Children.Add(Stat("Volume (avg)", $"{Volume(D(q, "volume"))} ({Volume(D(q, "averageVolume"))})"));
        if (D(q, "bid") is not null || D(q, "ask") is not null) stats.Children.Add(Stat("Bid / ask", $"{Num(D(q, "bid"))} / {Num(D(q, "ask"))}"));
    }

    private async Task LoadChartAsync(string sym, Grid host, TextBlock labels, double? cost = null)
    {
        var range = _range;
        JsonNode? c = null;
        string? problem = null;
        try { c = await Client.GetJsonAsync($"/api/stocks/chart/{Enc(sym)}?range={range}"); }
        catch (Exception ex) when (ex is InvalidOperationException or KioskOfflineException or System.Text.Json.JsonException) { problem = ex.Message; }
        if (_symbol != sym || _range != range) return;
        var points = Arr(c, "points").Select(p => (T: Str(p, "t") ?? "", P: D(p, "p") ?? 0)).ToList();
        host.Children.Clear();
        labels.Text = "";
        if (points.Count < 2)
        {
            var note = Muted(problem ?? Str(c, "problem") ?? "No chart data for this range yet.", 13);
            note.HorizontalAlignment = HorizontalAlignment.Center; note.VerticalAlignment = VerticalAlignment.Center;
            host.Children.Add(note);
            return;
        }
        var values = points.Select(p => p.P).ToList();
        var baseline = range == "1d" ? D(c, "prevClose") : null;
        host.Children.Add(PriceChart(points, 260, baseline, cost, range));
        var first = baseline ?? values[0];
        var move = values[^1] - first;
        string When(string t) => DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? (range == "1d" ? d.ToString("h:mm tt", Us) : d.ToString("MMM d, yyyy", Us)) : t;
        labels.Text = $"{When(points[0].T)} – {When(points[^1].T)}  ·  low {Num(values.Min())}  ·  high {Num(values.Max())}  ·  change {Change(move, first != 0 ? move / first * 100 : null)}";
    }

    /// <summary>A line through the values, redrawn to the box's size; <paramref name="baseline"/> (yesterday's close) dashed.</summary>
    private static Grid LineChart(IReadOnlyList<double> values, double height, Brush stroke, double? baseline = null)
    {
        var host = new Grid { Height = height, HorizontalAlignment = HorizontalAlignment.Stretch };
        var canvas = new Canvas();
        host.Children.Add(canvas);
        host.SizeChanged += (_, e) =>
        {
            canvas.Children.Clear();
            double w = e.NewSize.Width, h = e.NewSize.Height;
            if (w <= 0 || h <= 0 || values.Count < 2) return;
            var all = baseline is { } b ? values.Append(b) : values;
            double min = all.Min(), max = all.Max();
            var span = max - min > 0 ? max - min : Math.Max(1, Math.Abs(max) * 0.01);
            double Y(double v) => (1 - (v - min) / span) * (h - 4) + 2;
            if (baseline is { } bl)
                canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Line { X1 = 0, X2 = w, Y1 = Y(bl), Y2 = Y(bl), Stroke = Res("MutedText"), StrokeThickness = 1, StrokeDashArray = [4, 4] });
            var line = new Microsoft.UI.Xaml.Shapes.Polyline { Stroke = stroke, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
            for (var i = 0; i < values.Count; i++) line.Points.Add(new Windows.Foundation.Point(w * i / (values.Count - 1), Y(values[i])));
            canvas.Children.Add(line);
        };
        return host;
    }

    // ---- Changes (outbox) ----

    private async Task AddPortfolioAsync()
    {
        var name = await Desk.AskTextAsync("New portfolio", "Name", ok: "Create");
        if (string.IsNullOrWhiteSpace(name)) return;
        var id = NewPortfolioId();
        var r = await Desk.Send("/api/stocks/portfolios", new JsonObject { ["name"] = name, ["id"] = id }, "New portfolio", $"Created {name}");
        if (r.Accepted) { OpenPortfolio(id); await ReloadAsync(); }
    }

    private async Task RenameAsync()
    {
        if (_pid is not { } id) return;
        var name = await Desk.AskTextAsync("Rename portfolio", "Name", Str(_portfolio, "name") ?? "", ok: "Rename");
        if (string.IsNullOrWhiteSpace(name)) return;
        if ((await Desk.Send($"/api/stocks/portfolios/{Enc(id)}/rename", new JsonObject { ["name"] = name }, "Rename portfolio", $"Renamed to {name}")).Accepted)
            await ReloadAsync();
    }

    private async Task DeleteAsync()
    {
        if (_pid is not { } id) return;
        var name = Str(_portfolio, "name") ?? "this portfolio";
        var n = Arr(_portfolio, "holdings").Count();
        if (!await Desk.ConfirmAsync($"Delete {name}?", $"Its {n} holding{(n == 1 ? "" : "s")} are removed from SideCar (nothing changes at your broker).", "Delete")) return;
        if ((await Desk.Send($"/api/stocks/portfolios/{Enc(id)}/delete", new JsonObject(), "Delete portfolio", $"Deleted {name}")).Accepted)
        {
            _pid = null; _symbol = null; _portfolio = null;
            await ReloadAsync();
        }
    }

    private async Task RemoveAsync(string sym)
    {
        if (_pid is not { } id) return;
        if (!await Desk.ConfirmAsync($"Remove {sym}?", "It's removed from this portfolio in SideCar (nothing changes at your broker).", "Remove")) return;
        if ((await Desk.Send($"/api/stocks/portfolios/{Enc(id)}/holdings/{Enc(sym)}/delete", new JsonObject(), "Remove holding", $"Removed {sym}")).Accepted)
        {
            _symbol = null;
            await ReloadAsync();
        }
    }

    /// <summary>
    /// Add a holding (null) or edit one, of any kind: Stock / ETF (symbol search on the kiosk as you type; one that
    /// doesn't quote is refused), Cash (name, amount), CD / Bond (name, CUSIP, face value, price % of par or value, rate,
    /// maturity, total cost) or Other (symbol or name, shares, price per share or value, cost).
    /// </summary>
    private async Task HoldingDialogAsync(JsonNode? held, string? portfolioId = null)
    {
        if ((portfolioId ?? _pid) is not { } id) return;
        var manualKey = held is not null && IsManual(held) && Str(held, "symbol") is { } hs && (hs.StartsWith("FI-") || hs.StartsWith("OT-") || hs.StartsWith("CASH"));
        var kinds = new[] { ("stock", "Stock / ETF"), ("cash", "Cash"), ("fixed", "CD / Bond"), ("other", "Other") };
        var kind = new ComboBox { Header = "What is it?", MinWidth = 200 };
        foreach (var k in kinds) kind.Items.Add(k.Item2);
        kind.SelectedIndex = Math.Max(0, Array.FindIndex(kinds, k => k.Item1 == (Str(held, "kind") ?? "stock")));
        var symbol = new AutoSuggestBox { Header = "Symbol or company", Text = manualKey ? "" : Str(held, "symbol") ?? "", MinWidth = 420 };
        var name = new TextBox { Header = "Name", Text = Str(held, "name") ?? "" };
        var shares = new TextBox { Header = "Shares", Text = Str(held, "kind") is null or "stock" or "other" ? Shares(D(held, "shares")) : "" };
        var amount = new TextBox { Header = "Amount", Text = Str(held, "kind") == "cash" ? Shares(D(held, "shares")) : "" };
        var face = new TextBox { Header = "Face value", Text = Str(held, "kind") == "fixed" ? Shares(D(held, "shares")) : "" };
        var price = new TextBox { Header = "Price", Text = D(held, "price") is { } pr ? Shares(pr) : "" };
        var value = new TextBox { Header = "Or current value", Text = "" };
        var cost = new TextBox { Header = "Cost per share (optional)", Text = Str(held, "kind") != "fixed" && D(held, "costPerShare") is { } c ? Shares(c) : "" };
        var total = new TextBox { Header = "Total cost (optional)", Text = Str(held, "kind") == "fixed" && D(held, "costBasis") is { } cb ? Shares(cb) : "" };
        var rate = new TextBox { Header = "Rate % (optional)", Text = D(held, "rate") is { } r ? Shares(r) : "" };
        var apy = new TextBox { Header = "Interest rate, APY % (optional, from your statement)", Text = Str(held, "kind") == "cash" && D(held, "rate") is { } ar ? Shares(ar) : "" };
        var maturity = new TextBox { Header = "Maturity, YYYY-MM-DD", Text = Str(held, "maturity") ?? "" };
        var pays = new ComboBox { Header = "Pays interest", MinWidth = 220 };
        var paysIds = new[] { "", "monthly", "quarterly", "semiannual", "annual", "maturity" };
        foreach (var lbl in new[] { "Auto (semiannual over a year, else at maturity)", "Monthly", "Quarterly", "Semiannual", "Annual", "At maturity" }) pays.Items.Add(lbl);
        pays.SelectedIndex = Math.Max(0, Array.IndexOf(paysIds, Str(held, "couponFrequency") ?? ""));
        var acquired = new TextBox { Header = "Acquired, YYYY-MM-DD (optional)", Text = Str(held, "acquired") ?? "" };
        var hint = Muted("", 12);
        void Show()
        {
            var k = kinds[Math.Max(0, kind.SelectedIndex)].Item1;
            Visibility V(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
            symbol.Header = k switch { "fixed" => "CUSIP (optional)", "other" => "Symbol (optional)", _ => "Symbol or company" };
            symbol.Visibility = V(k != "cash");
            name.Header = k == "fixed" ? "Name / description (e.g. Bank of X CD 4.5% 03/15/2027)" : "Name";
            name.Visibility = V(k != "stock");
            shares.Visibility = V(k is "stock" or "other");
            amount.Visibility = V(k == "cash");
            face.Visibility = V(k == "fixed");
            price.Header = k == "fixed" ? "Price (% of par, e.g. 99.85)" : "Price per share";
            price.Visibility = value.Visibility = V(k is "fixed" or "other");
            cost.Visibility = V(k is "stock" or "other");
            total.Visibility = V(k == "fixed");
            rate.Visibility = maturity.Visibility = pays.Visibility = V(k == "fixed");
            apy.Visibility = V(k == "cash");
            acquired.Visibility = V(k is "stock" or "other");
            hint.Text = k switch
            {
                "stock" => held is null ? "A new symbol is checked on the kiosk: one that doesn't quote is refused (pick Other for mutual funds)." : "Leave cost empty if you don't know it.",
                "cash" => "Cash, core cash, sweep, savings or a money market fund: the amount, as of today, and its interest rate if you know it (the cash findings use it).",
                "fixed" => "Value = face × price / 100, as of today. Past its maturity it's flagged so you can update or remove it.",
                _ => "Anything that doesn't quote: shares × your price per share, as of today.",
            };
        }
        kind.SelectionChanged += (_, _) => Show();
        Show();
        var lookupNote = Muted("", 12);
        CancellationTokenSource? typing = null;
        var found = new List<(string Symbol, string Label)>();
        symbol.TextChanged += async (s, e) =>
        {
            if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput || kind.SelectedIndex != 0) return;
            typing?.Cancel();
            var cts = typing = new CancellationTokenSource();
            var q = s.Text.Trim();
            if (q.Length == 0) { s.ItemsSource = null; return; }
            try
            {
                await Task.Delay(350, cts.Token);
                var (status, body) = await Client.SendLiveAsync(HttpMethod.Get, $"/api/stocks/lookup?q={Enc(q)}", ct: cts.Token);
                if (cts.IsCancellationRequested) return;
                found = Arr(body, "results").Select(r => (Str(r, "symbol") ?? "", $"{Str(r, "symbol")}  ·  {Str(r, "description")}  ·  {Str(r, "type")}")).Where(r => r.Item1.Length > 0).ToList();
                s.ItemsSource = found.Select(f => f.Label).ToList();
                lookupNote.Text = Str(body, "error") ?? (status == 404 ? "The kiosk doesn't support this yet (it needs an update)." : "");
            }
            catch (OperationCanceledException) { }
            catch (KioskOfflineException) { lookupNote.Text = "Kiosk out of reach: type the exact symbol."; }
        };
        symbol.SuggestionChosen += (s, e) =>
        {
            var pick = found.FirstOrDefault(f => f.Label == e.SelectedItem as string);
            if (pick.Symbol is { Length: > 0 }) s.Text = pick.Symbol;
        };
        var content = Stack(10, kind, symbol, lookupNote, name, shares, amount, face, price, value, cost, total, rate, apy, maturity, pays, acquired, hint);
        var titleText = held is null ? "Add holding" : $"Edit {HoldingTitle(held)}";
        if (!await Desk.DialogAsync(titleText, new ScrollViewer { Content = content, MaxHeight = 640 }, held is null ? "Add" : "Save", 560)) return;

        var kd = kinds[Math.Max(0, kind.SelectedIndex)].Item1;
        var sym = symbol.Text.Trim().ToUpperInvariant();
        var chosen = found.FirstOrDefault(f => f.Label == symbol.Text);
        if (chosen.Symbol is { Length: > 0 }) sym = chosen.Symbol;
        double? Opt(TextBox t) => t.Text.Trim().Length == 0 ? null : ParseNum(t.Text);
        bool Bad(TextBox t) => t.Text.Trim().Length > 0 && ParseNum(t.Text) is not >= 0;
        if (new[] { shares, amount, face, price, value, cost, total, rate, apy }.Any(t => t.Visibility == Visibility.Visible && Bad(t))) { Desk.Say("One of the numbers isn't valid.", error: true); return; }
        string? DateText(TextBox t, string what, out bool bad)
        {
            bad = false;
            if (t.Visibility != Visibility.Visible || t.Text.Trim().Length == 0) return null;
            if (DateOnly.TryParse(t.Text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            Desk.Say($"{what} must be a date like 2027-03-15.", error: true);
            bad = true;
            return null;
        }
        var acq = DateText(acquired, "Acquired", out var badAcq);
        var mat = DateText(maturity, "Maturity", out var badMat);
        if (badAcq || badMat) return;
        var body = new JsonObject { ["kind"] = kd };
        var label = sym;
        switch (kd)
        {
            case "cash":
                if (Opt(amount) is not > 0) { Desk.Say("Give the amount (more than 0).", error: true); return; }
                body["amount"] = Opt(amount);
                body["name"] = name.Text.Trim().Length > 0 ? name.Text.Trim() : "Cash";
                if (Opt(apy) is > 25) { Desk.Say("The interest rate is an APY in percent, e.g. 4.10.", error: true); return; }
                body["rate"] = Opt(apy);
                if (held is not null) body["symbol"] = Str(held, "symbol");
                label = name.Text.Trim().Length > 0 ? name.Text.Trim() : "Cash";
                break;
            case "fixed":
                if (Opt(face) is not > 0) { Desk.Say("Give the face value (more than 0).", error: true); return; }
                if (sym.Length == 0 && name.Text.Trim().Length == 0) { Desk.Say("Give it a name or a CUSIP.", error: true); return; }
                if (Opt(price) is null && Opt(value) is null && held is null) { Desk.Say("Give the price (% of par) or the current value.", error: true); return; }
                body["faceValue"] = Opt(face);
                if (Opt(price) is { } pp) body["price"] = pp;
                if (Opt(value) is { } vv) body["value"] = vv;
                body["name"] = name.Text.Trim().Length > 0 ? name.Text.Trim() : null;
                body["rate"] = Opt(rate);
                body["maturity"] = mat;
                body["couponFrequency"] = paysIds[Math.Max(0, pays.SelectedIndex)];
                if (Opt(total) is { } tc) body["totalCost"] = tc;
                body["symbol"] = sym.Length > 0 ? sym : held is not null && manualKey ? Str(held, "symbol") : null;
                label = name.Text.Trim().Length > 0 ? name.Text.Trim() : sym;
                break;
            case "other":
                if (Opt(shares) is not > 0) { Desk.Say("Shares must be more than 0.", error: true); return; }
                if (sym.Length == 0 && name.Text.Trim().Length == 0) { Desk.Say("Give it a symbol or a name.", error: true); return; }
                if (Opt(price) is null && Opt(value) is null && held is null) { Desk.Say("Give the price per share or the current value.", error: true); return; }
                body["shares"] = Opt(shares);
                if (Opt(price) is { } op) body["price"] = op;
                if (Opt(value) is { } ov) body["value"] = ov;
                body["name"] = name.Text.Trim().Length > 0 ? name.Text.Trim() : null;
                body["costPerShare"] = Opt(cost);
                body["acquired"] = acq;
                body["symbol"] = sym.Length > 0 ? sym : held is not null && manualKey ? Str(held, "symbol") : null;
                label = sym.Length > 0 ? sym : name.Text.Trim();
                break;
            default:
                if (sym.Length == 0 || sym.Contains(' ')) { Desk.Say("Give the symbol (e.g. MSFT).", error: true); return; }
                if (Opt(shares) is not > 0) { Desk.Say("Shares must be more than 0.", error: true); return; }
                body["symbol"] = sym;
                body["shares"] = Opt(shares);
                body["costPerShare"] = Opt(cost);
                body["acquired"] = acq;
                break;
        }
        var path = held is null ? $"/api/stocks/portfolios/{Enc(id)}/holdings" : $"/api/stocks/portfolios/{Enc(id)}/holdings/{Enc(Str(held, "symbol")!)}/update";
        if ((await Desk.Send(path, body, held is null ? "Add holding" : "Edit holding", held is null ? $"Added {label}" : $"Saved {label}")).Accepted)
        {
            if (held is not null && IsManual(held)) _symbol = null;
            await ReloadAsync();
        }
    }

    private static double? ParseNum(string s) =>
        double.TryParse(s.Replace("$", "").Replace(",", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;

    // ---- Imports (live only: the kiosk parses, nothing is saved until the review) ----

    private async Task PickCsvAsync()
    {
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(Desk.WindowId)
            {
                SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.Downloads,
            };
            picker.FileTypeFilter.Add(".csv");
            picker.FileTypeFilter.Add(".txt");
            var file = await picker.PickSingleFileAsync();
            if (file is null) { EndBasisImportIfIdle(); return; } // cancelled: a cost-basis-only import ends here too
            await ImportCsvAsync(await File.ReadAllBytesAsync(file.Path), Path.GetFileName(file.Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            EndBasisImportIfIdle();
            Desk.Say($"Couldn't open that file: {ex.Message}", error: true);
        }
    }

    private async Task PickImageAsync()
    {
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(Desk.WindowId)
            {
                SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
                ViewMode = Microsoft.Windows.Storage.Pickers.PickerViewMode.Thumbnail,
            };
            foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp" }) picker.FileTypeFilter.Add(ext);
            var picked = await picker.PickMultipleFilesAsync();
            // Cancelled with nothing waiting: a cost-basis-only import ends (with screenshots waiting, it stays for them).
            if (picked is null || picked.Count == 0) { EndBasisImportIfIdle(); return; }
            await AddShotsAsync(picked.Select(p => ((Func<Task<PendingImage>>)(() => ImageAttachments.FromFileAsync(p.Path)), Path.GetFileName(p.Path))).ToList());
            if (_shots.Count == 0) EndBasisImportIfIdle(); // none of them opened
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            EndBasisImportIfIdle();
            Desk.Say($"Couldn't open the picture picker: {ex.Message}", error: true);
        }
    }

    /// <summary>Ctrl+V or the button: a copied screenshot (or copied .csv / picture files). False when there's nothing to import.</summary>
    private async Task<bool> PasteAsync(bool fromButton)
    {
        DataPackageView view;
        try { view = Clipboard.GetContent(); }
        catch (Exception) { return false; }
        var has = view.Contains(StandardDataFormats.Bitmap) || view.Contains(StandardDataFormats.StorageItems);
        if (!has)
        {
            if (fromButton) Desk.Say("There's no picture on the clipboard. Copy a screenshot first (Win+Shift+S).", error: true);
            return false;
        }
        await ImportFromDataAsync(view);
        return true;
    }

    /// <summary>A dropped or pasted .csv is imported; pictures (one or several) join the screenshots waiting to be read.</summary>
    private async Task ImportFromDataAsync(DataPackageView view)
    {
        try
        {
            if (view.Contains(StandardDataFormats.StorageItems))
            {
                var files = (await view.GetStorageItemsAsync()).OfType<StorageFile>().ToList();
                if (files.FirstOrDefault(f => f.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) is { } csv)
                {
                    var buffer = await FileIO.ReadBufferAsync(csv);
                    var bytes = new byte[buffer.Length];
                    using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(buffer)) reader.ReadBytes(bytes);
                    await ImportCsvAsync(bytes, csv.Name);
                    return;
                }
                var images = files.Where(f => ImageAttachments.IsImageFile(f.Name) || f.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)).ToList();
                if (images.Count > 0)
                {
                    await AddShotsAsync(images.Select(img => ((Func<Task<PendingImage>>)(async () =>
                    {
                        if (!string.IsNullOrEmpty(img.Path) && File.Exists(img.Path)) return await ImageAttachments.FromFileAsync(img.Path);
                        using var s = await img.OpenReadAsync();
                        return await ImageAttachments.FromStreamAsync(s);
                    }), img.Name)).ToList());
                    return;
                }
            }
            if (view.Contains(StandardDataFormats.Bitmap))
            {
                var reference = await view.GetBitmapAsync();
                await AddShotsAsync([((Func<Task<PendingImage>>)(async () =>
                {
                    using var s = await reference.OpenReadAsync();
                    return await ImageAttachments.FromStreamAsync(s);
                }), "pasted screenshot")]);
                return;
            }
            Desk.Say("Drop a .csv positions file or screenshots of your holdings.", error: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Desk.Say($"Couldn't read that: {ex.Message}", error: true);
        }
    }

    private async Task ImportCsvAsync(byte[] bytes, string source)
    {
        if (bytes.Length > 2 * 1024 * 1024) { Desk.Say("That file is over 2 MB.", error: true); return; }
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        var basis = _basisImport;
        await RunImportAsync(() => Client.PostOnceAsync(basis ? "/api/stocks/import/csv?basis=1" : "/api/stocks/import/csv", new JsonObject { ["csv"] = text }, TimeSpan.FromMinutes(2)), source);
    }

    private async Task RunImportAsync(Func<Task<(int Status, JsonNode? Body)>> send, string source)
    {
        if (_importing) return;
        _importing = true;
        Draw();
        (int Status, JsonNode? Body) r;
        try { r = await send(); }
        catch (KioskOfflineException) { Desk.Say("Importing needs the kiosk, and it's out of reach. Try again when it's back.", error: true); return; }
        catch (TimeoutException) { Desk.Say("The kiosk took too long reading that. Try again.", error: true); return; }
        catch (InvalidOperationException ex) { Desk.Say(ex.Message, error: true); return; }
        catch (HttpRequestException ex) { Desk.Say($"Couldn't reach the kiosk to import: {ex.Message}", error: true); return; }
        catch (OperationCanceledException) { Desk.Say("The import was cancelled or timed out. Try again.", error: true); return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or System.Runtime.InteropServices.COMException)
        {
            Desk.Say($"Couldn't import that: {ex.Message}", error: true);
            return;
        }
        catch (Exception ex)
        {
            // Anything else must not take the desk down mid-import: say what happened and stay on the page.
            Desk.Say($"The import failed ({ex.GetType().Name}): {ex.Message}", error: true);
            return;
        }
        finally { _importing = false; Draw(); }
        if (r.Status is < 200 or > 299 || !Flag(r.Body, "ok"))
        {
            Desk.Say(Str(r.Body, "error") ?? (r.Status == 404 ? "The kiosk doesn't support importing yet (it needs an update)." : $"The kiosk returned HTTP {r.Status}"), error: true);
            return;
        }
        try { await ReviewAsync(r.Body!, source); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Desk.Say($"Couldn't show the review ({ex.GetType().Name}): {ex.Message}", error: true);
        }
    }

    // ---- Screenshots: a long holdings list takes several; they wait here (thumbnails, remove) until Read ----

    private const int MaxShots = 10;
    private readonly List<(PendingImage Image, string Name)> _shots = [];
    private readonly StackPanel _shotsPanel = new() { Spacing = 8, Margin = new Thickness(24, 0, 24, 10), Visibility = Visibility.Collapsed };
    private string? _progress;
    // A review set aside to add more screenshots to (its rows as edited, and where it was going).
    private JsonNode? _parked;
    private string _parkedSource = "";
    private int _parkedTarget;
    private string _parkedName = "Imported";

    private async Task AddShotsAsync(IReadOnlyList<(Func<Task<PendingImage>> Make, string Name)> items)
    {
        foreach (var (make, name) in items)
        {
            if (_shots.Count >= MaxShots) { Desk.Say($"That's the most at once ({MaxShots}). Read these, then add more from the review.", error: true); break; }
            try { _shots.Add((await make(), name)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Desk.Say($"Couldn't open {name}: {ex.Message}", error: true); }
        }
        DrawShots();
    }

    private void ClearShots()
    {
        ImageAttachments.Delete(_shots.Select(s => s.Image.File));
        _shots.Clear();
    }

    private void DrawShots()
    {
        _shotsPanel.Children.Clear();
        if (_shots.Count == 0 && _parked is null) { _shotsPanel.Visibility = Visibility.Collapsed; return; }
        _shotsPanel.Visibility = Visibility.Visible;
        var parkedRows = Arr(_parked, "rows").Count();
        var inner = new StackPanel { Spacing = 8 };
        inner.Children.Add(Heading(_parked is not null
            ? $"Add screenshots to the review ({parkedRows} row{(parkedRows == 1 ? "" : "s")} so far)"
            : $"Screenshots to read ({_shots.Count})" + (_basisImport ? " · update cost basis only" : ""), 16));
        inner.Children.Add(Muted("One per screen of your holdings list: pick several, drop them here or paste with Ctrl+V. Overlaps are fine, repeated rows are dropped.", 13));
        if (_shots.Count > 0)
        {
            var thumbs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            for (var i = 0; i < _shots.Count; i++)
            {
                var shot = _shots[i];
                var cell = new Grid { Width = 120, Height = 120 };
                cell.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = Res("PanelBorder"),
                    Child = new Image { Source = Thumb(shot.Image.Jpeg, 240), Stretch = Stretch.UniformToFill },
                });
                cell.Children.Add(new Border
                {
                    Background = Res("PanelBackground"), Padding = new Thickness(6, 2, 6, 2), CornerRadius = new CornerRadius(4),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4),
                    Child = new TextBlock { Text = (i + 1).ToString(Us), FontSize = 12 },
                });
                var remove = new Button
                {
                    Content = new FontIcon { Glyph = "", FontSize = 10 }, Padding = new Thickness(5), MinWidth = 0, MinHeight = 0,
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(2),
                    CornerRadius = new CornerRadius(12), IsEnabled = !_importing,
                };
                ToolTipService.SetToolTip(remove, $"Remove {shot.Name}");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, $"Remove picture {i + 1}");
                remove.Click += (_, _) =>
                {
                    if (_importing) return;
                    _shots.Remove(shot);
                    ImageAttachments.Delete([shot.Image.File]);
                    DrawShots();
                };
                cell.Children.Add(remove);
                ToolTipService.SetToolTip(cell, shot.Name);
                thumbs.Children.Add(cell);
            }
            inner.Children.Add(new ScrollViewer
            {
                Content = thumbs, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled,
            });
        }
        var read = Btn(_shots.Count == 1 ? "Read 1 picture" : $"Read {_shots.Count} pictures", ReadShotsAsync, "", accent: true);
        read.IsEnabled = _shots.Count > 0 && !_importing;
        var add = Btn(_shots.Count == 0 ? "Pick screenshots" : "Add more", PickImageAsync, "");
        var paste = Btn("Paste", () => PasteAsync(fromButton: true), "");
        add.IsEnabled = paste.IsEnabled = !_importing && _shots.Count < MaxShots;
        var items = new List<UIElement> { read, add, paste };
        if (_parked is not null)
        {
            var back = Btn("Back to review", async () => { var r = _parked; if (r is null) return; _parked = null; ClearShots(); DrawShots(); await ReviewAsync(r, _parkedSource, _parkedTarget, _parkedName); }, "");
            back.IsEnabled = !_importing;
            items.Add(back);
        }
        var cancel = Btn(_parked is not null ? "Discard import" : "Cancel", () => { _parked = null; _newName = null; _basisImport = false; ClearShots(); DrawShots(); }, "");
        cancel.IsEnabled = !_importing;
        items.Add(cancel);
        inner.Children.Add(Actions(items.ToArray()));
        _shotsPanel.Children.Add(Card(inner));
    }

    private static Microsoft.UI.Xaml.Media.Imaging.BitmapImage Thumb(byte[] jpeg, int px)
    {
        var bi = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelHeight = px };
        _ = LoadAsync();
        return bi;

        async Task LoadAsync()
        {
            try
            {
                using var s = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                using (var w = new Windows.Storage.Streams.DataWriter(s.GetOutputStreamAt(0)))
                {
                    w.WriteBytes(jpeg);
                    await w.StoreAsync();
                    w.DetachStream();
                }
                s.Seek(0);
                await bi.SetSourceAsync(s);
            }
            catch (Exception) { /* the thumbnail just stays empty */ }
        }
    }

    /// <summary>
    /// Sends the pictures one request each (so it can say "Reading picture 2 of 4"), each with the review so far: the
    /// kiosk reads the picture and merges it in (repeats from overlapping screenshots dropped, the same symbol with
    /// different shares kept and flagged), so the last answer is the whole review. A picture that fails is skipped
    /// with a warning; the rest still count.
    /// </summary>
    private async Task ReadShotsAsync()
    {
        if (_importing || _shots.Count == 0) return;
        var shots = _shots.ToList();
        var parked = _parked;
        JsonNode? review = parked;
        var existing = (parked?["rows"] as JsonArray)?.DeepClone() as JsonArray ?? [];
        var picture = existing.Select(r => Int(r, "picture")).DefaultIfEmpty(0).Max() + 1;
        var warnings = new List<string>();
        string? stop = null;
        _importing = true;
        DrawShots();
        try
        {
            for (var i = 0; i < shots.Count; i++, picture++)
            {
                var shot = shots[i];
                _progress = shots.Count == 1 ? "Reading the screenshot on the kiosk…" : $"Reading picture {i + 1} of {shots.Count} on the kiosk…";
                Draw();
                var id = await Client.UploadAttachmentAsync(shot.Image.File);
                // `attachment` too, so a kiosk without multi-picture support still reads the first one.
                var body = new JsonObject
                {
                    ["attachment"] = id, ["attachments"] = new JsonArray(id), ["existing"] = existing.DeepClone(), ["firstPicture"] = picture,
                };
                var (status, resp) = await Client.PostOnceAsync("/api/stocks/import/image", body, TimeSpan.FromMinutes(3));
                if (status is >= 200 and <= 299 && Flag(resp, "ok"))
                {
                    if (resp?["pictures"] is null && existing.Count > 0) { stop = "The kiosk needs an update to read several screenshots into one import."; break; }
                    review = resp;
                    existing = (resp?["rows"] as JsonArray)?.DeepClone() as JsonArray ?? [];
                    foreach (var w in Arr(resp, "warnings")) if (w?.GetValue<string>() is { } ws) warnings.Add(ws);
                }
                else if (status == 404 && Str(resp, "error") is null) { stop = "The kiosk doesn't support importing yet (it needs an update)."; break; }
                else warnings.Add($"Picture {picture} ({shot.Name}) couldn't be read: {Str(resp, "error") ?? $"HTTP {status}"}");
                _shots.Remove(shot);
                ImageAttachments.Delete([shot.Image.File]);
            }
        }
        catch (KioskOfflineException) { stop = "Importing needs the kiosk, and it's out of reach. The pictures are still here: try again when it's back."; }
        catch (TimeoutException) { stop = "The kiosk took too long reading a picture. The rest are still here: try again."; }
        catch (InvalidOperationException ex) { stop = ex.Message; }
        finally
        {
            _importing = false;
            _progress = null;
            Draw();
        }
        if (stop is not null) Desk.Say(stop, error: true);
        if (review is null || (review == parked && _shots.Count > 0))
        {
            DrawShots();
            if (stop is null && warnings.Count > 0) Desk.Say(string.Join(" ", warnings), error: true);
            return;
        }
        var result = review.DeepClone();
        result["warnings"] = new JsonArray(warnings.Distinct().Select(w => (JsonNode?)w).ToArray());
        var source = parked is not null ? _parkedSource : shots.Count == 1 ? shots[0].Name : $"{shots.Count} screenshots";
        int? target = parked is not null ? _parkedTarget : null;
        var name = parked is not null ? _parkedName : null;
        _parked = null;
        DrawShots();
        await ReviewAsync(result, source, target, name);
    }

    private sealed record ReviewRow(CheckBox Include, ComboBox Kind, TextBox Symbol, TextBox Shares, TextBox Cost, TextBox Price, JsonNode Original);

    private static readonly string[] ReviewKinds = ["stock", "cash", "fixed", "other"];

    /// <summary>
    /// Tick the rows to keep, fix kind / symbol / shares (amount, face value) / cost / price, pick the portfolio, then save
    /// (outbox). Cash, CDs and anything that doesn't quote are kept with the file's price ("as of" today). Saving into an
    /// existing portfolio updates holdings it already has (re-importing an account doesn't double it) unless you untick
    /// that. Add more screenshots sets the review aside (rows as edited) and opens the screenshot list; reading them
    /// merges into it and reopens this.
    /// </summary>
    // "Update cost basis only": the next review only sets cost basis / acquired / lots on holdings already in the portfolio.
    // It ends with that review, or when its picker is cancelled, its screenshots are cancelled, the Add screen is closed,
    // the portfolio is left or the page is left (unless an import is being read or screenshots are waiting for it).
    private bool _basisImport;

    private void EndBasisImportIfIdle()
    {
        if (!_importing && _shots.Count == 0 && _parked is null) _basisImport = false;
    }

    private async Task ReviewAsync(JsonNode review, string source, int? targetIndex = null, string? newName = null)
    {
        var basisMode = _basisImport;
        _basisImport = false;
        if (basisMode) { await BasisReviewAsync(review, source); return; }
        // The holdings already in the target, for the "Cost basis: new / changed" note.
        Dictionary<string, double?> heldCost = new(StringComparer.OrdinalIgnoreCase);
        if (_portfolio is not null) foreach (var h in Arr(_portfolio, "holdings")) if (Str(h, "symbol") is { } hs) heldCost[hs] = D(h, "costPerShare");
        if (_newName is not null) { targetIndex ??= 0; newName ??= _newName; _newName = null; }
        var portfolios = Arr(_data, "portfolios").Where(p => p is not null).Select(p => (Id: Str(p, "id")!, Name: Str(p, "name") ?? "Portfolio")).ToList();
        var target = new ComboBox { Header = "Save into", MinWidth = 260 };
        target.Items.Add("New portfolio");
        foreach (var p in portfolios) target.Items.Add(p.Name);
        var current = portfolios.FindIndex(p => p.Id == _pid);
        target.SelectedIndex = targetIndex is { } ti && ti >= 0 && ti <= portfolios.Count ? ti : current >= 0 ? current + 1 : 0;
        var name = new TextBox { Header = "New portfolio's name", Text = newName ?? "Imported", MinWidth = 260 };
        var replace = new CheckBox { Content = "Update holdings already in it to these amounts (don't add to them)", IsChecked = true, VerticalAlignment = VerticalAlignment.Bottom };
        void ShowTarget()
        {
            name.Visibility = target.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            replace.Visibility = target.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        ShowTarget();
        target.SelectionChanged += (_, _) => ShowTarget();

        var head = new StackPanel { Spacing = 6 };
        var rowsJson = Arr(review, "rows").Where(r => r is not null).Select(r => r!).ToList();
        var manyPictures = rowsJson.Select(r => Int(r, "picture")).Where(p => p > 0).Distinct().Count() > 1;
        head.Children.Add(Muted($"{source} · {Str(review, "format")} · {rowsJson.Count} row{(rowsJson.Count == 1 ? "" : "s")}" + (Flag(review, "checked") ? "" : " · symbols not checked"), 13));
        foreach (var w in Arr(review, "warnings")) if (w?.GetValue<string>() is { } ws) head.Children.Add(Colored(ws, "WarnBrush", 13));
        head.Children.Add(Row(target, name, replace));

        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 6 };
        foreach (var width in new[] { 40.0, 120, 130, 120, 110, 100 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var headers = new[] { "", "Kind", "Symbol", "Shares / amount", "Cost / share", "Price" };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var col = 0; col < headers.Length; col++)
        {
            var t = Muted(headers[col], 12);
            Grid.SetColumn(t, col);
            grid.Children.Add(t);
        }
        var rows = new List<ReviewRow>();
        var i = 1;
        foreach (var r in rowsJson)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var kindBox = new ComboBox { MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var k in ReviewKinds) kindBox.Items.Add(KindLabel(k));
            kindBox.SelectedIndex = Math.Max(0, Array.IndexOf(ReviewKinds, Str(r, "kind") ?? (Flag(r, "isCash") ? "cash" : "stock")));
            var row = new ReviewRow(
                new CheckBox { IsChecked = Flag(r, "include"), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center },
                kindBox,
                new TextBox { Text = Str(r, "symbol") ?? "", PlaceholderText = "Symbol" },
                new TextBox { Text = Shares(D(r, "shares")), PlaceholderText = "Shares" },
                new TextBox { Text = D(r, "costPerShare") is { } c ? Shares(c) : "", PlaceholderText = "Cost/sh" },
                new TextBox { Text = D(r, "price") is { } pr && Str(r, "kind") is "fixed" or "other" ? Shares(pr) : "", PlaceholderText = "Price" },
                r);
            void ShowKind()
            {
                var k = ReviewKinds[Math.Max(0, row.Kind.SelectedIndex)];
                row.Shares.PlaceholderText = k switch { "cash" => "Amount", "fixed" => "Face value", _ => "Shares" };
                row.Price.PlaceholderText = k == "fixed" ? "% of par" : "Price";
                row.Price.Visibility = k is "fixed" or "other" ? Visibility.Visible : Visibility.Collapsed;
                row.Cost.Visibility = k == "cash" ? Visibility.Collapsed : Visibility.Visible;
                if (k == "other" && row.Price.Text.Length == 0 && D(r, "price") is { } fp) row.Price.Text = Shares(fp);
            }
            row.Kind.SelectionChanged += (_, _) => ShowKind();
            ShowKind();
            rows.Add(row);
            var flag = Str(r, "flag");
            var pictureNote = manyPictures && Int(r, "picture") is > 0 and var pn ? $"Picture {pn}" : null;
            var terms = Str(r, "kind") == "fixed"
                ? string.Join(" · ", new[] { D(r, "rate") is { } rt ? rt.ToString("0.###", Us) + "%" : null, Str(r, "maturity") is { } m ? "matures " + m : null }.Where(s => s is not null))
                : Str(r, "kind") == "cash" && D(r, "rate") is { } crt ? crt.ToString("0.00", Us) + "% APY" : null;
            var amountNote = Str(r, "kind") is "cash" or "fixed" && D(r, "value") is { } v ? "Value " + A(v) : null;
            var basisNote = D(r, "costPerShare") is { } ic && Str(r, "symbol") is { } rsym && heldCost.TryGetValue(rsym, out var oldCost)
                ? oldCost is not { } oc ? $"Cost basis: new ({ic:0.00##})" : Math.Abs(oc - ic) > 0.005 ? $"Cost basis: changed ({oc:0.00##} → {ic:0.00##})" : null
                : null;
            var info = Muted(string.Join(" · ", new[] { Str(r, "description"), terms, amountNote, Str(r, "account"), pictureNote, flag, basisNote }.Where(s => !string.IsNullOrEmpty(s))), 12);
            if (flag is not null and not "No cost basis") info.Foreground = Res("WarnBrush");
            info.VerticalAlignment = VerticalAlignment.Center;
            UIElement[] cells = [row.Include, row.Kind, row.Symbol, row.Shares, row.Cost, row.Price, info];
            for (var col = 0; col < cells.Length; col++)
            {
                Grid.SetRow((FrameworkElement)cells[col], i);
                Grid.SetColumn((FrameworkElement)cells[col], col);
                grid.Children.Add(cells[col]);
            }
            i++;
        }
        if (rows.Count == 0) head.Children.Add(Muted("Nothing to import was found."));
        head.Children.Add(Muted("Cash is saved as its amount, CDs and bonds as face value × price (% of par), Other at the price shown, as of today.", 12));
        var isImage = Str(review, "format")?.StartsWith("Screenshot", StringComparison.Ordinal) == true;
        if (isImage) head.Children.Add(Muted("More of the list on another screen? Add more screenshots: they're read and merged into this review (repeated rows dropped).", 12));
        string KindOf(ReviewRow r) => ReviewKinds[Math.Max(0, r.Kind.SelectedIndex)];

        // The ticked rows as holdings/bulk rows (also what the kiosk matches "Not in this import" against).
        JsonArray Keep()
        {
            var keep = new JsonArray();
            foreach (var r in rows.Where(r => r.Include.IsChecked == true))
            {
                var k = KindOf(r);
                var sym = r.Symbol.Text.Trim().ToUpperInvariant();
                var n = ParseNum(r.Shares.Text);
                if (n is not > 0) continue;
                if (k == "stock" && (sym.Length == 0 || sym.Contains(' '))) continue;
                var o = new JsonObject { ["symbol"] = sym.Contains(' ') ? null : sym, ["shares"] = n, ["kind"] = k };
                if (k != "cash" && ParseNum(r.Cost.Text) is >= 0 and var c) o["costPerShare"] = c;
                if (k is "fixed" or "other")
                {
                    if (ParseNum(r.Price.Text) is not { } pr) continue;
                    o["price"] = pr;
                }
                if (k != "stock")
                {
                    o["name"] = Str(r.Original, "description") is { Length: > 0 } d && d != "--" ? d : k == "cash" ? "Cash" : null;
                    if (k == "fixed") { o["maturity"] = Str(r.Original, "maturity"); o["rate"] = D(r.Original, "rate"); }
                    // A cash row's APY when the file or picture had one (none = the kiosk keeps the rate it knows).
                    if (k == "cash" && D(r.Original, "rate") is { } cr) o["rate"] = cr;
                }
                if (Str(r.Original, "account") is { } a) o["note"] = $"Imported from {a}";
                if (Str(r.Original, "acquired") is { } acq) o["acquired"] = acq;
                if (r.Original["lots"] is JsonArray lots && lots.Count > 0) o["lots"] = lots.DeepClone();
                keep.Add(o);
            }
            return keep;
        }

        // Re-importing an account (replace): the holdings this import leaves out, asked live from the kiosk, each with a
        // "remove" tick that starts unticked. Offline or an older kiosk: the section just stays hidden.
        var removeTicked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingNow = new List<string>();
        var missingPanel = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
        var missingRequest = 0;
        async Task RefreshMissingAsync()
        {
            var request = ++missingRequest;
            await Task.Delay(400); // let a burst of ticks settle
            if (request != missingRequest) return;
            if (target.SelectedIndex <= 0 || replace.IsChecked != true) { missingNow.Clear(); missingPanel.Visibility = Visibility.Collapsed; return; }
            var pid = portfolios[target.SelectedIndex - 1].Id;
            JsonNode? answer = null;
            try
            {
                var (status, body) = await Client.PostOnceAsync($"/api/stocks/portfolios/{Enc(pid)}/import/missing", new JsonObject { ["rows"] = Keep() }, TimeSpan.FromSeconds(20));
                if (status is >= 200 and < 300 && Flag(body, "ok")) answer = body;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            if (request != missingRequest) return;
            var missing = Arr(answer, "missing").Where(m => Str(m, "symbol") is not null).ToList();
            missingNow.Clear();
            missingNow.AddRange(missing.Select(m => Str(m, "symbol")!));
            removeTicked.IntersectWith(missingNow);
            missingPanel.Children.Clear();
            if (missing.Count == 0) { missingPanel.Visibility = Visibility.Collapsed; return; }
            string Label(JsonNode? m) => Str(m, "name") is { Length: > 0 } nm && (Str(m, "symbol")!.StartsWith("FI-", StringComparison.Ordinal) || Str(m, "symbol")!.StartsWith("CASH", StringComparison.Ordinal) || Str(m, "symbol")!.StartsWith("OT-", StringComparison.Ordinal)) ? nm : Str(m, "symbol")!;
            missingPanel.Children.Add(Colored($"Not in this import: {string.Join(", ", missing.Select(Label))} — remove?", "WarnBrush", 14));
            missingPanel.Children.Add(Muted("They're in the portfolio but not in this import (sold since, or just not shown). Tick the ones to remove when you save; unticked ones are kept.", 12));
            foreach (var m in missing)
            {
                var sym = Str(m, "symbol")!;
                var detail = string.Join(" · ", new[] { KindLabel(Str(m, "kind") ?? "stock"), Str(m, "kind") is null or "stock" && D(m, "shares") is { } sh ? $"{Shares(sh)} shares" : null, D(m, "value") is { } v ? A(v) : null }.Where(s => s is not null));
                var box = new CheckBox { Content = $"Remove {Label(m)} ({detail})", IsChecked = removeTicked.Contains(sym) };
                box.Checked += (_, _) => removeTicked.Add(sym);
                box.Unchecked += (_, _) => removeTicked.Remove(sym);
                missingPanel.Children.Add(box);
            }
            missingPanel.Visibility = Visibility.Visible;
        }
        target.SelectionChanged += (_, _) => _ = RefreshMissingAsync();
        replace.Checked += (_, _) => _ = RefreshMissingAsync();
        replace.Unchecked += (_, _) => _ = RefreshMissingAsync();
        foreach (var r in rows)
        {
            r.Include.Checked += (_, _) => _ = RefreshMissingAsync();
            r.Include.Unchecked += (_, _) => _ = RefreshMissingAsync();
            r.Symbol.LostFocus += (_, _) => _ = RefreshMissingAsync();
        }
        head.Children.Add(missingPanel);
        _ = RefreshMissingAsync();

        var content = Stack(12, head, new ScrollViewer { Content = grid, MaxHeight = 560 });
        var choice = await Desk.DialogChoiceAsync("Review import", content, "Save ticked rows", isImage ? "Add more screenshots" : null, 1100);
        missingRequest++; // a late answer mustn't touch the closed dialog
        if (choice == ContentDialogResult.Secondary)
        {
            // Set the review aside as edited; the screenshot list opens for more pictures.
            var edited = new JsonArray();
            foreach (var r in rows)
            {
                var o = r.Original.DeepClone().AsObject();
                o["include"] = r.Include.IsChecked == true;
                o["symbol"] = r.Symbol.Text.Trim().ToUpperInvariant();
                o["kind"] = KindOf(r);
                o["isCash"] = KindOf(r) == "cash";
                var sh = ParseNum(r.Shares.Text);
                var cost = ParseNum(r.Cost.Text);
                if (sh != D(r.Original, "shares")) { o["shares"] = sh; o.Remove("totalCost"); }
                if (cost != D(r.Original, "costPerShare")) { o["costPerShare"] = cost; o.Remove("totalCost"); }
                if (ParseNum(r.Price.Text) is { } pr) o["price"] = pr;
                edited.Add(o);
            }
            var parked = review.DeepClone();
            parked["rows"] = edited;
            _parked = parked;
            _parkedSource = source;
            _parkedTarget = target.SelectedIndex;
            _parkedName = name.Text;
            DrawShots();
            Desk.Say("Pick, drop or paste the other screenshots, then Read.");
            return;
        }
        if (choice != ContentDialogResult.Primary) return;

        var keep = Keep();
        if (keep.Count == 0) { Desk.Say("Nothing to save: tick rows with a symbol (or name) and an amount.", error: true); return; }
        var isNew = target.SelectedIndex <= 0;
        var id = isNew ? NewPortfolioId() : portfolios[target.SelectedIndex - 1].Id;
        var body = new JsonObject { ["rows"] = keep };
        if (isNew) body["name"] = string.IsNullOrWhiteSpace(name.Text) ? "Imported" : name.Text.Trim();
        else body["mode"] = replace.IsChecked == true ? "replace" : "add";
        // Holdings left out of the import that you ticked to remove (replace only; the kiosk removes only ones no row matches).
        var remove = !isNew && replace.IsChecked == true ? missingNow.Where(removeTicked.Contains).ToList() : [];
        if (remove.Count > 0) body["remove"] = new JsonArray(remove.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
        var count = keep.Count;
        if ((await Desk.Send($"/api/stocks/portfolios/{Enc(id)}/holdings/bulk", body, "Import holdings",
                $"Saved {count} holding{(count == 1 ? "" : "s")}" + (remove.Count > 0 ? $", removed {remove.Count}" : ""))).Accepted)
        {
            OpenPortfolio(id);
            await ReloadAsync();
        }
    }

    /// <summary>The "Update cost basis only" review: each row's new cost basis (and acquired / lots) against the
    /// holding already in the portfolio; saved with holdings/bulk mode "basis" (shares and holdings never change).</summary>
    private async Task BasisReviewAsync(JsonNode review, string source)
    {
        if (_pid is null || _portfolio is null) { Desk.Say("Open the portfolio to update first.", error: true); return; }
        var held = Arr(_portfolio, "holdings").Where(h => Str(h, "symbol") is not null).ToDictionary(h => Str(h, "symbol")!, h => h, StringComparer.OrdinalIgnoreCase);
        var rows = Arr(review, "rows").Where(r => r is not null && Str(r, "kind") != "cash").Select(r => r!).ToList();
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
        foreach (var w in new[] { 40.0, 110, 150, 160, 0 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w > 0 ? new GridLength(w) : new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var heads = new[] { "", "Symbol", "Cost / share", "Was", "Note" };
        for (var c = 0; c < heads.Length; c++) { var t = Muted(heads[c], 12); Grid.SetColumn(t, c); grid.Children.Add(t); }
        var picks = new List<(CheckBox Box, JsonNode Row)>();
        var i = 1;
        foreach (var r in rows)
        {
            var sym = Str(r, "symbol") ?? "";
            var cps = D(r, "costPerShare") ?? (D(r, "totalCost") is { } tc && D(r, "shares") is { } sh && sh > 0 ? tc / sh : null);
            var isHeld = held.TryGetValue(sym, out var h);
            var old = isHeld ? D(h, "costPerShare") : null;
            var note = !isHeld ? "not in this portfolio: skipped" : cps is null ? "no cost in the file" : old is null ? "new" : Math.Abs(old.Value - cps.Value) > 0.005 ? "changed" : "same";
            if (Arr(r, "lots").Count() > 1) note += $" · {Arr(r, "lots").Count()} lots";
            if (Str(r, "acquired") is { } acq) note += " · since " + acq;
            var box = new CheckBox { IsChecked = isHeld && cps is not null && note.StartsWith("new") || note.StartsWith("changed"), IsEnabled = isHeld && cps is not null, MinWidth = 0 };
            picks.Add((box, r));
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            UIElement[] cells = [box, Body(sym, 13), Body(cps is { } v ? v.ToString("0.00##", Us) : "--", 13), Muted(old is { } o ? o.ToString("0.00##", Us) : "none", 13), Colored(note, note.StartsWith("new") || note.StartsWith("changed") ? "AccentText" : "MutedText", 12)];
            for (var c = 0; c < cells.Length; c++) { Grid.SetRow((FrameworkElement)cells[c], i); Grid.SetColumn((FrameworkElement)cells[c], c); grid.Children.Add(cells[c]); }
            i++;
        }
        var content = Stack(10, Muted($"{source} · {Str(review, "format")} · {rows.Count} row{(rows.Count == 1 ? "" : "s")}. Only cost basis (and acquired dates and lots) change on holdings already in {Str(_portfolio, "name")}: shares never do.", 13),
            new ScrollViewer { Content = grid, MaxHeight = 560 });
        if (!await Desk.DialogAsync("Update cost basis", content, "Update ticked holdings", 900)) return;
        var keep = new JsonArray();
        foreach (var (box, r) in picks.Where(p => p.Box.IsChecked == true))
        {
            var o = new JsonObject { ["symbol"] = Str(r, "symbol"), ["kind"] = Str(r, "kind") ?? "stock", ["shares"] = D(r, "shares"), ["costPerShare"] = D(r, "costPerShare"), ["totalCost"] = D(r, "totalCost"), ["acquired"] = Str(r, "acquired"), ["description"] = Str(r, "description"), ["maturity"] = Str(r, "maturity") };
            if (r["lots"] is JsonArray lots && lots.Count > 0) o["lots"] = lots.DeepClone();
            keep.Add(o);
        }
        if (keep.Count == 0) { Desk.Say("Nothing ticked to update.", error: true); return; }
        var n = keep.Count;
        if ((await Desk.Send($"/api/stocks/portfolios/{Enc(_pid)}/holdings/bulk", new JsonObject { ["rows"] = keep, ["mode"] = "basis" }, "Update cost basis",
                $"Updated cost basis on {n} holding{(n == 1 ? "" : "s")}")).Accepted)
            await ReloadAsync();
    }
}
