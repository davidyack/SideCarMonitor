using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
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
/// The Stocks tile: your portfolios with market data from the kiosk (the Tradier token never leaves it). Left:
/// Insights (total, today, gain, market, movers, concentration) and a card per portfolio with a month sparkline.
/// Right: the selected portfolio's holdings (sort, Add holding with symbol search, Import CSV, screenshot, Rename,
/// Delete) or a holding's price, ranges, volume, 1D/1M/1Y/5Y chart and your position (Edit, Remove). Imports are
/// parsed on the kiosk, live only (a file picker, a dropped .csv, or a picture picked, pasted with Ctrl+V or dropped),
/// and open a review dialog; the reviewed rows and every other change go through the outbox (Desk.Send).
/// </summary>
public sealed class StocksPage(Desk desk) : DeskPage(desk)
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

    public override string Title => "Stocks";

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
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.Children.Add(Row(
            Btn("Add portfolio", AddPortfolioAsync, "", accent: true),
            Btn("Import CSV", () => PickCsvAsync(), ""),
            Btn("From screenshot", () => PickImageAsync(), ""),
            Btn("Paste screenshot", () => PasteAsync(fromButton: true), "")));
        _status.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_status, 1);
        top.Children.Add(_status);

        var body = new Grid { ColumnSpacing = 16, Margin = new Thickness(24, 0, 24, 16) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 340 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        body.Children.Add(new ScrollViewer { Content = _left });
        var right = new Border
        {
            Background = Res("PanelBackground"), BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(1), Padding = new Thickness(16),
            Child = new ScrollViewer { Content = _right },
        };
        Grid.SetColumn(right, 1);
        body.Children.Add(right);

        var root = new Grid { AllowDrop = true, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(top);
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        // Drop a .csv or a picture anywhere on the page; Ctrl+V pastes a screenshot.
        root.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems) && !e.DataView.Contains(StandardDataFormats.Bitmap)) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            if (e.DragUIOverride is { } ui) ui.Caption = "Import holdings";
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
        return root;
    }

    public override async Task LoadAsync()
    {
        _data = await Client.GetJsonAsync("/api/stocks");
        if (_pid is not null && !Arr(_data, "portfolios").Any(p => Str(p, "id") == _pid)) { _pid = null; _symbol = null; _portfolio = null; }
        _pid ??= Str(Arr(_data, "portfolios").FirstOrDefault(), "id");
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
        _status.Text = _importing ? "Reading the import on the kiosk…" : why ?? AsOf(_data) ?? "";
        _status.Foreground = Res(why is null && !_importing ? "MutedText" : "WarnBrush");
        DrawLeft(available);
        DrawRight();
    }

    private void DrawLeft(bool available)
    {
        _left.Children.Clear();
        if (!available) return;
        var t = _data!["totals"];
        var priced = Int(t, "priced") > 0;
        var ins = new StackPanel { Spacing = 4 };
        ins.Children.Add(Muted("Insights", 13));
        ins.Children.Add(new TextBlock { Text = priced ? Money(D(t, "value")) : "--", FontSize = 32, FontWeight = FontWeights.SemiBold });
        ins.Children.Add(Colored("Today " + Change(priced ? D(t, "dayChange") : null, D(t, "dayChangePct")), UpDown(D(t, "dayChange"))));
        if (D(t, "gain") is { } gain)
            ins.Children.Add(Colored("Gain " + Change(gain, D(t, "gainPct")) + (Int(t, "costCovered") < Int(t, "priced") ? $" · {Int(t, "costCovered")} of {Int(t, "priced")} with cost" : ""), UpDown(gain), 14));
        var m = _data["market"];
        var market = m is null ? null : (Str(m, "description") is { Length: > 0 } d ? d : Str(m, "state"))
            + (Str(m, "nextChange") is { Length: > 0 } nc && Str(m, "nextState") is { Length: > 0 } ns ? $" · {ns} at {nc} ET" : "");
        ins.Children.Add(Muted(string.Join(" · ", new[] { market, AsOf(_data), Int(t, "unpriced") > 0 ? $"{Int(t, "unpriced")} without a price" : null }.Where(s => !string.IsNullOrEmpty(s))), 13));
        var movers = Arr(_data["insights"], "up").Concat(Arr(_data["insights"], "down")).ToList();
        if (movers.Count > 0)
        {
            ins.Children.Add(Muted("Top movers", 13));
            foreach (var mv in movers) ins.Children.Add(MoverLine(mv));
        }
        foreach (var c in Arr(_data["insights"], "concentration"))
            ins.Children.Add(Colored($"⚠ {Str(c, "symbol")} is {D(c, "weight") ?? 0:0}% of {Str(c, "portfolio") ?? "everything"}", "WarnBrush", 14));
        _left.Children.Add(Card(ins));

        var portfolios = Arr(_data, "portfolios").Where(p => p is not null).ToList();
        if (portfolios.Count == 0) _left.Children.Add(Muted("No portfolios yet. Add one, or import a CSV or a screenshot from your broker (or drop the file here)."));
        foreach (var p in portfolios) _left.Children.Add(PortfolioCard(p!));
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
        text.Children.Add(new TextBlock { Text = priced ? Money(D(p, "value")) : "--", FontSize = 22 });
        text.Children.Add(Colored(Change(priced ? D(p, "dayChange") : null, D(p, "dayChangePct")), UpDown(D(p, "dayChange")), 14));
        if (D(p, "gain") is { } gain) text.Children.Add(Colored("Gain " + Change(gain, D(p, "gainPct")), UpDown(gain), 13));
        var movers = Arr(p, "topMovers").Select(mv => $"{Str(mv, "symbol")} {Pct(D(mv, "changePct"))}").ToList();
        var n = Int(p, "holdingsCount");
        text.Children.Add(Muted($"{n} holding{(n == 1 ? "" : "s")}" + (movers.Count > 0 ? " · " + string.Join("  ", movers) : ""), 13));
        g.Children.Add(text);
        var line = Arr(p, "sparkline").Select(v => v is JsonValue jv && jv.TryGetValue<double>(out var d) ? d : (double?)null).OfType<double>().ToList();
        if (line.Count >= 2)
        {
            var chart = LineChart(line, 60, Res(line[^1] >= line[0] ? "OkBrush" : "AlertBrush"));
            chart.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(chart, 1);
            g.Children.Add(chart);
        }
        var b = new Button
        {
            Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(14), Background = Res(id == _pid ? "PanelBorder" : "PanelBackground"),
        };
        b.Click += async (_, _) =>
        {
            _pid = id; _symbol = null; _portfolio = null;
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
        if (_portfolio is null || Str(_portfolio, "id") != _pid) { _right.Children.Add(Muted(KioskOffline ? "Not saved on this PC yet; it shows once the kiosk is in reach." : "Loading…")); return; }
        if (_symbol is not null) { DrawHolding(); return; }

        var p = _portfolio;
        var holdings = Arr(p, "holdings").Where(h => h is not null).Select(h => h!).ToList();
        var priced = holdings.Any(h => D(h, "value") is not null);
        _right.Children.Add(Heading(Str(p, "name") ?? "Portfolio", 22));
        _right.Children.Add(new TextBlock { Text = priced ? Money(D(p, "value")) : "--", FontSize = 30, FontWeight = FontWeights.SemiBold });
        _right.Children.Add(Colored("Today " + Change(priced ? D(p, "dayChange") : null, D(p, "dayChangePct")), UpDown(D(p, "dayChange"))));
        if (D(p, "gain") is { } gain) _right.Children.Add(Colored("Gain " + Change(gain, D(p, "gainPct")), UpDown(gain)));
        foreach (var c in Arr(p, "concentration"))
            _right.Children.Add(Colored($"⚠ {Str(c, "symbol")} is {D(c, "weight") ?? 0:0}% of this portfolio", "WarnBrush", 14));
        var line = Arr(p, "sparkline").Select(v => v is JsonValue jv && jv.TryGetValue<double>(out var d) ? d : (double?)null).OfType<double>().ToList();
        if (line.Count >= 2) _right.Children.Add(LineChart(line, 90, Res(line[^1] >= line[0] ? "OkBrush" : "AlertBrush")));

        _right.Children.Add(Actions(
            Btn("Add holding", () => HoldingDialogAsync(null), "", accent: true),
            Btn("Import CSV", () => PickCsvAsync(), ""),
            Btn("From screenshot", () => PickImageAsync(), ""),
            Btn("Rename", RenameAsync, ""),
            Btn("Delete", DeleteAsync, "")));

        var sorts = new (string Key, string Label)[] { ("value", "Value"), ("day", "Today"), ("gain", "Gain"), ("weight", "Weight"), ("symbol", "A–Z") };
        _right.Children.Add(Tabs(sorts.Select(s => s.Label), sorts.First(s => s.Key == _sort).Label, label => { _sort = sorts.First(s => s.Label == label).Key; DrawRight(); }));

        IEnumerable<JsonNode> sorted = _sort switch
        {
            "day" => holdings.OrderByDescending(h => D(h, "changePct") ?? double.NegativeInfinity),
            "gain" => holdings.OrderByDescending(h => D(h, "gainPct") ?? double.NegativeInfinity),
            "weight" => holdings.OrderByDescending(h => D(h, "weight") ?? -1),
            "symbol" => holdings.OrderBy(h => Str(h, "symbol"), StringComparer.Ordinal),
            _ => holdings.OrderByDescending(h => D(h, "value") ?? -1),
        };
        if (holdings.Count == 0) _right.Children.Add(Muted("No holdings yet. Add one, import a CSV, or drop a screenshot of your positions here."));
        foreach (var h in sorted) _right.Children.Add(HoldingRow(h));
        if (Str(p, "problem") is { } problem) _right.Children.Add(Colored(problem, "WarnBrush", 13));
    }

    private Button HoldingRow(JsonNode h)
    {
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var weight = D(h, "weight") is { } w ? $"{w.ToString("0.0", Us)}%" : null;
        g.Children.Add(Line(Str(h, "symbol") ?? "", string.Join(" · ", new[] { Str(h, "description"), $"{Shares(D(h, "shares"))} sh", weight }.Where(s => !string.IsNullOrEmpty(s)))));
        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(new TextBlock { Text = Money(D(h, "value")), HorizontalAlignment = HorizontalAlignment.Right, FontSize = 15 });
        right.Children.Add(new TextBlock { Text = Pct(D(h, "changePct")) is { Length: > 0 } pc ? pc : "--", Foreground = Res(UpDown(D(h, "changePct"))), HorizontalAlignment = HorizontalAlignment.Right, FontSize = 13 });
        if (D(h, "gainPct") is { } gp) right.Children.Add(new TextBlock { Text = "Gain " + Pct(gp), Foreground = Res(UpDown(gp)), HorizontalAlignment = HorizontalAlignment.Right, FontSize = 12 });
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        var b = new Button { Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10) };
        b.Click += (_, _) => { _symbol = Str(h, "symbol"); DrawRight(); };
        return b;
    }

    private void DrawHolding()
    {
        var sym = _symbol!;
        var held = Arr(_portfolio, "holdings").FirstOrDefault(h => Str(h, "symbol") == sym);
        _right.Children.Add(Btn("Back to " + (Str(_portfolio, "name") ?? "the portfolio"), () => { _symbol = null; DrawRight(); }, ""));
        _right.Children.Add(Heading(sym, 24));
        var desc = Muted(Str(held, "description") ?? "", 14);
        _right.Children.Add(desc);
        var price = new TextBlock { Text = Money(D(held, "last")), FontSize = 30, FontWeight = FontWeights.SemiBold };
        _right.Children.Add(price);
        var change = Colored(Change(D(held, "change"), D(held, "changePct")), UpDown(D(held, "change")));
        _right.Children.Add(change);

        var chartHost = new Grid { Height = 220, Background = Res("PanelBorder") };
        var chartNote = Muted("Loading…", 13);
        chartNote.HorizontalAlignment = HorizontalAlignment.Center; chartNote.VerticalAlignment = VerticalAlignment.Center;
        chartHost.Children.Add(chartNote);
        var chartLabels = Muted("", 12);
        var ranges = new (string Key, string Label)[] { ("1d", "1D"), ("1m", "1M"), ("1y", "1Y"), ("5y", "5Y") };
        _right.Children.Add(Tabs(ranges.Select(r => r.Label), ranges.First(r => r.Key == _range).Label, label =>
        {
            _range = ranges.First(r => r.Label == label).Key;
            _ = LoadChartAsync(sym, chartHost, chartLabels);
        }));
        _right.Children.Add(chartHost);
        _right.Children.Add(chartLabels);

        var stats = new StackPanel { Spacing = 4 };
        _right.Children.Add(stats);

        if (held is not null)
        {
            var pos = new StackPanel { Spacing = 4 };
            pos.Children.Add(Muted("Your position", 13));
            pos.Children.Add(Stat("Shares", Shares(D(held, "shares"))));
            pos.Children.Add(Stat("Value", Money(D(held, "value"))));
            pos.Children.Add(Stat("Today", Change(D(held, "dayChange"), D(held, "changePct")), UpDown(D(held, "dayChange"))));
            pos.Children.Add(Stat("Cost per share", D(held, "costPerShare") is { } cps ? Money(cps) : "Not known"));
            if (D(held, "costBasis") is { } cb) pos.Children.Add(Stat("Cost basis", Money(cb)));
            if (D(held, "gain") is { } g) pos.Children.Add(Stat("Gain", Change(g, D(held, "gainPct")), UpDown(g)));
            if (D(held, "weight") is { } w) pos.Children.Add(Stat("Weight", w.ToString("0.0", Us) + "%"));
            if (Str(held, "acquired") is { } acq) pos.Children.Add(Stat("Acquired", acq));
            if (Str(held, "note") is { Length: > 0 } note) pos.Children.Add(Stat("Note", note));
            pos.Children.Add(Actions(
                Btn("Edit", () => HoldingDialogAsync(held), "", accent: true),
                Btn("Remove", () => RemoveAsync(sym), "")));
            _right.Children.Add(Card(pos));
        }

        _ = LoadChartAsync(sym, chartHost, chartLabels);
        _ = LoadQuoteAsync(sym, desc, price, change, stats);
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

    private async Task LoadChartAsync(string sym, Grid host, TextBlock labels)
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
            var note = Muted(problem ?? Str(c, "problem") ?? "No chart data", 13);
            note.HorizontalAlignment = HorizontalAlignment.Center; note.VerticalAlignment = VerticalAlignment.Center;
            host.Children.Add(note);
            return;
        }
        var values = points.Select(p => p.P).ToList();
        var baseline = range == "1d" ? D(c, "prevClose") : null;
        var up = values[^1] >= (baseline ?? values[0]);
        var chart = LineChart(values, 204, Res(up ? "OkBrush" : "AlertBrush"), baseline);
        chart.Margin = new Thickness(8);
        host.Children.Add(chart);
        labels.Text = $"{points[0].T.Replace('T', ' ')}   ·   {Num(values.Min())} – {Num(values.Max())}   ·   {points[^1].T.Replace('T', ' ')}";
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
        if (r.Accepted) { _pid = id; _symbol = null; await ReloadAsync(); }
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

    /// <summary>Add a holding (null) or edit one. Add searches symbols and company names on the kiosk as you type.</summary>
    private async Task HoldingDialogAsync(JsonNode? held)
    {
        if (_pid is not { } id) return;
        var symbol = new AutoSuggestBox { Header = "Symbol or company", Text = Str(held, "symbol") ?? "", IsEnabled = held is null, MinWidth = 420 };
        var shares = new TextBox { Header = "Shares", Text = Shares(D(held, "shares")) };
        var cost = new TextBox { Header = "Cost per share (optional)", Text = D(held, "costPerShare") is { } c ? Shares(c) : "" };
        var acquired = new TextBox { Header = "Acquired, YYYY-MM-DD (optional)", Text = Str(held, "acquired") ?? "" };
        var lookupNote = Muted("", 12);
        CancellationTokenSource? typing = null;
        var found = new List<(string Symbol, string Label)>();
        symbol.TextChanged += async (s, e) =>
        {
            if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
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
        var content = Stack(10, symbol, lookupNote, shares, cost, acquired,
            Muted(held is null ? "A new symbol is checked on the kiosk: one that doesn't quote is refused." : "Leave cost empty if you don't know it.", 12));
        if (!await Desk.DialogAsync(held is null ? "Add holding" : $"Edit {Str(held, "symbol")}", content, held is null ? "Add" : "Save", 560)) return;

        var sym = (held is null ? symbol.Text : Str(held, "symbol") ?? "").Trim().ToUpperInvariant();
        var pick = found.FirstOrDefault(f => f.Label == sym);
        if (pick.Symbol is { Length: > 0 }) sym = pick.Symbol;
        var n = ParseNum(shares.Text);
        var cps = cost.Text.Trim().Length == 0 ? null : ParseNum(cost.Text);
        if (sym.Length == 0 || sym.Contains(' ')) { Desk.Say("Give the symbol (e.g. MSFT).", error: true); return; }
        if (n is not > 0) { Desk.Say("Shares must be more than 0.", error: true); return; }
        if (cost.Text.Trim().Length > 0 && cps is not >= 0) { Desk.Say("Cost per share isn't a number.", error: true); return; }
        DateOnly? date = null;
        if (acquired.Text.Trim().Length > 0)
        {
            if (!DateOnly.TryParse(acquired.Text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) { Desk.Say("Acquired must be a date like 2024-03-15.", error: true); return; }
            date = d;
        }
        var body = new JsonObject
        {
            ["symbol"] = sym, ["shares"] = n, ["costPerShare"] = cps,
            ["acquired"] = date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        var path = held is null ? $"/api/stocks/portfolios/{Enc(id)}/holdings" : $"/api/stocks/portfolios/{Enc(id)}/holdings/{Enc(Str(held, "symbol")!)}/update";
        if ((await Desk.Send(path, body, held is null ? "Add holding" : "Edit holding", held is null ? $"Added {sym}" : $"Saved {sym}")).Accepted)
            await ReloadAsync();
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
            if (file is null) return;
            await ImportCsvAsync(await File.ReadAllBytesAsync(file.Path), Path.GetFileName(file.Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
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
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            await ImportImageAsync(() => ImageAttachments.FromFileAsync(file.Path), Path.GetFileName(file.Path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Desk.Say($"Couldn't open that picture: {ex.Message}", error: true);
        }
    }

    /// <summary>Ctrl+V or the button: a copied screenshot (or a copied .csv / picture file). False when there's nothing to import.</summary>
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
                if (files.FirstOrDefault(f => ImageAttachments.IsImageFile(f.Name) || f.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) is { } img)
                {
                    await ImportImageAsync(async () =>
                    {
                        if (!string.IsNullOrEmpty(img.Path) && File.Exists(img.Path)) return await ImageAttachments.FromFileAsync(img.Path);
                        using var s = await img.OpenReadAsync();
                        return await ImageAttachments.FromStreamAsync(s);
                    }, img.Name);
                    return;
                }
            }
            if (view.Contains(StandardDataFormats.Bitmap))
            {
                var reference = await view.GetBitmapAsync();
                await ImportImageAsync(async () =>
                {
                    using var s = await reference.OpenReadAsync();
                    return await ImageAttachments.FromStreamAsync(s);
                }, "pasted screenshot");
                return;
            }
            Desk.Say("Drop a .csv positions file or a screenshot of your holdings.", error: true);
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
        await RunImportAsync(() => Client.PostOnceAsync("/api/stocks/import/csv", new JsonObject { ["csv"] = text }, TimeSpan.FromMinutes(2)), source);
    }

    private async Task ImportImageAsync(Func<Task<PendingImage>> make, string source)
    {
        PendingImage image;
        try { image = await make(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { Desk.Say($"Couldn't open that picture: {ex.Message}", error: true); return; }
        try
        {
            await RunImportAsync(async () =>
            {
                var id = await Client.UploadAttachmentAsync(image.File);
                return await Client.PostOnceAsync("/api/stocks/import/image", new JsonObject { ["attachment"] = id }, TimeSpan.FromMinutes(3));
            }, source);
        }
        finally { ImageAttachments.Delete([image.File]); }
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
        finally { _importing = false; Draw(); }
        if (r.Status is < 200 or > 299 || !Flag(r.Body, "ok"))
        {
            Desk.Say(Str(r.Body, "error") ?? (r.Status == 404 ? "The kiosk doesn't support importing yet (it needs an update)." : $"The kiosk returned HTTP {r.Status}"), error: true);
            return;
        }
        await ReviewAsync(r.Body!, source);
    }

    private sealed record ReviewRow(CheckBox Include, TextBox Symbol, TextBox Shares, TextBox Cost, string? Account);

    /// <summary>Tick the rows to keep, fix symbol / shares / cost, pick the portfolio, then save (outbox).</summary>
    private async Task ReviewAsync(JsonNode review, string source)
    {
        var portfolios = Arr(_data, "portfolios").Where(p => p is not null).Select(p => (Id: Str(p, "id")!, Name: Str(p, "name") ?? "Portfolio")).ToList();
        var target = new ComboBox { Header = "Save into", MinWidth = 260 };
        target.Items.Add("New portfolio");
        foreach (var p in portfolios) target.Items.Add(p.Name);
        var current = portfolios.FindIndex(p => p.Id == _pid);
        target.SelectedIndex = current >= 0 ? current + 1 : 0;
        var name = new TextBox { Header = "New portfolio's name", Text = "Imported", MinWidth = 260 };
        name.Visibility = target.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        target.SelectionChanged += (_, _) => name.Visibility = target.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;

        var head = new StackPanel { Spacing = 6 };
        var rowsJson = Arr(review, "rows").Where(r => r is not null).ToList();
        head.Children.Add(Muted($"{source} · {Str(review, "format")} · {rowsJson.Count} row{(rowsJson.Count == 1 ? "" : "s")}" + (Flag(review, "checked") ? "" : " · symbols not checked"), 13));
        foreach (var w in Arr(review, "warnings")) if (w?.GetValue<string>() is { } ws) head.Children.Add(Colored(ws, "WarnBrush", 13));
        head.Children.Add(Row(target, name));

        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 6 };
        foreach (var width in new[] { 40.0, 120, 120, 120 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var rows = new List<ReviewRow>();
        var i = 0;
        foreach (var r in rowsJson)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = new ReviewRow(
                new CheckBox { IsChecked = Flag(r, "include"), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center },
                new TextBox { Text = Str(r, "symbol") ?? "", PlaceholderText = "Symbol" },
                new TextBox { Text = Shares(D(r, "shares")), PlaceholderText = "Shares" },
                new TextBox { Text = D(r, "costPerShare") is { } c ? Shares(c) : "", PlaceholderText = "Cost/sh" },
                Str(r, "account"));
            rows.Add(row);
            var flag = Str(r, "flag");
            var info = Muted(string.Join(" · ", new[] { Str(r, "description"), row.Account, flag }.Where(s => !string.IsNullOrEmpty(s))), 12);
            if (flag is not null and not "No cost basis") info.Foreground = Res("WarnBrush");
            info.VerticalAlignment = VerticalAlignment.Center;
            UIElement[] cells = [row.Include, row.Symbol, row.Shares, row.Cost, info];
            for (var col = 0; col < cells.Length; col++)
            {
                Grid.SetRow((FrameworkElement)cells[col], i);
                Grid.SetColumn((FrameworkElement)cells[col], col);
                grid.Children.Add(cells[col]);
            }
            i++;
        }
        if (rows.Count == 0) head.Children.Add(Muted("Nothing to import was found."));
        var content = Stack(12, head, new ScrollViewer { Content = grid, MaxHeight = 560 });
        if (!await Desk.DialogAsync("Review import", content, "Save ticked rows", 1000)) return;

        var keep = new JsonArray();
        foreach (var r in rows.Where(r => r.Include.IsChecked == true))
        {
            var sym = r.Symbol.Text.Trim().ToUpperInvariant();
            var n = ParseNum(r.Shares.Text);
            if (sym.Length == 0 || sym.Contains(' ') || n is not > 0) continue;
            var o = new JsonObject { ["symbol"] = sym, ["shares"] = n };
            if (ParseNum(r.Cost.Text) is >= 0 and var c) o["costPerShare"] = c;
            if (r.Account is { } a) o["note"] = $"Imported from {a}";
            keep.Add(o);
        }
        if (keep.Count == 0) { Desk.Say("Nothing to save: tick rows with a symbol and shares.", error: true); return; }
        var isNew = target.SelectedIndex <= 0;
        var id = isNew ? NewPortfolioId() : portfolios[target.SelectedIndex - 1].Id;
        var body = new JsonObject { ["rows"] = keep };
        if (isNew) body["name"] = string.IsNullOrWhiteSpace(name.Text) ? "Imported" : name.Text.Trim();
        var count = keep.Count;
        if ((await Desk.Send($"/api/stocks/portfolios/{Enc(id)}/holdings/bulk", body, "Import holdings", $"Saved {count} holding{(count == 1 ? "" : "s")}")).Accepted)
        {
            _pid = id; _symbol = null;
            await ReloadAsync();
        }
    }
}
