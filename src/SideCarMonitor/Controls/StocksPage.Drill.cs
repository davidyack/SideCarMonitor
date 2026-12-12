using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Services;

namespace SideCarMonitor.Controls;

/// <summary>
/// Drill-downs on the kiosk ("See options" on a concern, Scenarios on a holding, the risk panel): renders a
/// <see cref="StocksDrilldowns"/> document — stats, text, tables (scroll sideways), bar and range charts, cards,
/// choices, a slider, inputs (touch keyboard), sources — with big touch targets, and runs its actions in-process
/// (Send to Workstream, reminders, research, Ask opens chat). Back returns to where it was opened.
/// </summary>
public sealed partial class StocksPage
{
    /// <summary>The drill-downs (set by the kiosk once stocks start).</summary>
    public StocksDrilldowns? Drilldowns { get; set; }

    private string? _drillPath;
    private JsonObject? _drillDoc;
    private string? _drillError;
    private bool _drillLoading;
    private readonly Stack<(View View, string? Path, Tab Tab)> _drillBack = new();
    private readonly Dictionary<string, string> _drillInputs = new();
    private DispatcherTimer? _sliderTimer;
    private int _drillLoad;

    /// <summary>A drill-down changed on the kiosk (research finished, a send): redraw the open one.</summary>
    public void DrillChanged()
    {
        if (_view == View.Drill && _drillPath is not null && !_drillLoading) _ = LoadDrillAsync(_drillPath, top: false, autoResearch: false);
        else if (_view == View.Overview) Render(top: false);
    }

    /// <summary>Opens a drill-down document (a path like /api/stocks/scenarios/OWL?portfolio=…).</summary>
    public void OpenDrill(string path)
    {
        if (Drilldowns is null) return;
        _drillBack.Push((_view, _view == View.Drill ? _drillPath : null, _tab));
        _drillPath = path;
        _drillDoc = null;
        _drillError = null;
        _drillInputs.Clear();
        _drillChartRange = null;
        _view = View.Drill;
        Render(top: true);
        _ = LoadDrillAsync(path, top: true, autoResearch: true);
    }

    private void DrillBack()
    {
        if (_drillBack.Count == 0) { Go(View.Overview); return; }
        var (view, path, tab) = _drillBack.Pop();
        _tab = tab;
        if (view == View.Drill && path is not null)
        {
            _drillPath = path;
            _drillDoc = null;
            _view = View.Drill;
            Render(top: true);
            _ = LoadDrillAsync(path, top: true, autoResearch: false);
            return;
        }
        _drillPath = null;
        Go(view);
    }

    private async Task LoadDrillAsync(string path, bool top, bool autoResearch)
    {
        if (Drilldowns is not { } d) return;
        var n = ++_drillLoad;
        _drillLoading = true;
        try
        {
            var p = autoResearch ? path : WithParam(path, "research", "0");
            var a = await Task.Run(() => d.GetAsync(p));
            if (n != _drillLoad || _view != View.Drill) return;
            if (a.Status == 200) { _drillDoc = a.Body; _drillError = null; }
            else _drillError = a.Body["error"]?.ToString() ?? "That view isn't available.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _drillError = "Couldn't build that view (" + ex.GetType().Name + ")."; }
        finally { if (n == _drillLoad) _drillLoading = false; }
        if (_view == View.Drill) Render(top);
    }

    /// <summary>The path with one query parameter set (added or replaced).</summary>
    public static string WithParam(string path, string key, string value)
    {
        var i = path.IndexOf('?');
        var basePath = i < 0 ? path : path[..i];
        var parts = (i < 0 ? "" : path[(i + 1)..]).Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.Split('=')[0].Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
        parts.Add(Uri.EscapeDataString(key) + "=" + Uri.EscapeDataString(value));
        return basePath + "?" + string.Join("&", parts);
    }

    private void RenderDrill()
    {
        _title.Text = _drillDoc?["title"]?.ToString() ?? "Options";
        _subtitle.Text = _drillDoc?["subtitle"]?.ToString() ?? "";
        if (_drillNote is { } note) { _body.Children.Add(Caption(note, "AccentText")); _drillNote = null; }
        if (_drillError is { } err) { _body.Children.Add(Panel(Caption(err, "TileAmber"))); }
        if (_drillDoc is null)
        {
            if (_drillError is null) _body.Children.Add(Panel(Caption("Working out the options…", "MutedText")));
            return;
        }
        if (_drillDoc["actions"] is JsonArray top && top.Count > 0) _body.Children.Add(HScroll(ActionRow(top)));
        var i = 0;
        foreach (var block in _drillDoc["blocks"] as JsonArray ?? [])
            if (block is JsonObject b) _body.Children.Add(DrillBlock(b, i++, _drillPath ?? ""));
        if (_drillDoc["actions"] is JsonArray acts && acts.Count > 0) _body.Children.Add(HScroll(ActionRow(acts)));
        if (_drillDoc["disclaimer"]?.ToString() is { Length: > 0 } disc) _body.Children.Add(Caption(disc, "MutedText"));
    }

    private string? _drillNote;
    private string? _drillChartRange;
    private int _drillChartRequest;

    private async Task LoadDrillChartAsync(string symbol, string range, Grid host)
    {
        var request = ++_drillChartRequest;
        IReadOnlyList<(DateTime Time, decimal Price)> points;
        string? error = null;
        try { points = await Task.Run(() => _svc!.ChartAsync(symbol, range)); }
        catch (Exception ex) when (ex is Tradier.TradierException or HttpRequestException) { points = []; error = ex.Message; }
        if (request != _drillChartRequest || _view != View.Drill) return;
        host.Children.Clear();
        if (points.Count < 2) { host.Children.Add(Caption(error ?? "No chart data for this range.", "MutedText")); return; }
        var prevClose = _svc!.Quote(symbol)?.PrevClose;
        var values = points.Select(p => p.Price).ToList();
        var baseline = range == "1D" && prevClose is { } pc ? pc : values[0];
        var change = values[^1] - baseline;
        var fmt = range == "1D" ? "h:mm tt" : range == "5Y" ? "MMM yyyy" : "MMM d, yyyy";
        var chart = InteractiveChart(points, Font("FontBody") * 6.5, ChangeBrush(change), range == "1D" ? prevClose : null, null, fmt, ChartTouched);
        var label = range == "1D" ? (points[0].Time.Date == DateTime.Today ? "Today" : points[0].Time.ToString("ddd MMM d", CultureInfo.InvariantCulture)) : range;
        var wrap = new StackPanel { Spacing = 6 };
        wrap.Children.Add(Text($"{label}: {Change(change, SideCarTasks.StockMath.PercentChange(baseline, values[^1]))}", "FontCaption", Brush(change)));
        wrap.Children.Add(chart);
        host.Children.Add(wrap);
    }

    private static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToString() ?? "";
    private static double Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;

    private static Brush ToneBrush(string? tone) => tone switch
    {
        "up" => Res<Brush>("TileEmerald"), "down" => Res<Brush>("TileCrimson"), "warn" => Res<Brush>("TileAmber"), "accent" => Res<Brush>("AccentText"),
        "muted" => Res<Brush>("MutedText"), _ => new SolidColorBrush(Microsoft.UI.Colors.White),
    };

    private static Brush ToneText(string? tone) => tone switch
    {
        "up" => ChangeBrush(1m), "down" => ChangeBrush(-1m), "warn" => Res<Brush>("TileAmber"), "accent" => Res<Brush>("AccentText"), "muted" => Res<Brush>("MutedText"),
        _ => new SolidColorBrush(Microsoft.UI.Colors.White),
    };

    /// <summary>One block of a drill-down document (also used inline by the Insights risk panel).</summary>
    private UIElement DrillBlock(JsonObject b, int index, string docPath)
    {
        var s = new StackPanel { Spacing = 8 };
        if (Str(b["title"]) is { Length: > 0 } title) s.Children.Add(PanelTitle(title));
        switch (Str(b["type"]))
        {
            case "stats":
            {
                var g = new Grid { ColumnSpacing = 24, RowSpacing = 8 };
                for (var c = 0; c < 3; c++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var k = 0;
                foreach (var it in b["items"] as JsonArray ?? [])
                {
                    if (k % 3 == 0) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var cell = new StackPanel();
                    cell.Children.Add(Caption(Str(it?["label"]), "MutedText"));
                    cell.Children.Add(new TextBlock { Text = Str(it?["value"]), FontSize = Font("FontTitle"), Foreground = ToneText(Str(it?["tone"])), TextWrapping = TextWrapping.Wrap });
                    Grid.SetRow(cell, k / 3);
                    Grid.SetColumn(cell, k % 3);
                    g.Children.Add(cell);
                    k++;
                }
                s.Children.Add(g);
                break;
            }
            case "text":
                s.Children.Add(new TextBlock { Text = Str(b["body"]), FontSize = Font("FontBody"), TextWrapping = TextWrapping.Wrap, Foreground = ToneText(Str(b["tone"]) is "muted" or "warn" ? Str(b["tone"]) : null) });
                if (Str(b["note"]) is { Length: > 0 } note) s.Children.Add(Caption(note, "MutedText"));
                if (b["actions"] is JsonArray ta && ta.Count > 0) s.Children.Add(HScroll(ActionRow(ta)));
                break;
            case "status":
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                if (Str(b["state"]) == "writing") row.Children.Add(new ProgressRing { IsActive = true, Width = Font("FontBody") * 1.4, Height = Font("FontBody") * 1.4 });
                row.Children.Add(Text(Str(b["text"]), "FontBody", Str(b["state"]) == "error" ? "TileAmber" : "MutedText"));
                s.Children.Add(row);
                break;
            }
            case "cards":
                foreach (var it in b["items"] as JsonArray ?? [])
                {
                    if (it is not JsonObject c) continue;
                    var cs = new StackPanel { Spacing = 6, Padding = new Thickness(12, 10, 12, 10) };
                    var head = new Grid { ColumnSpacing = 10 };
                    head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    head.Children.Add(new TextBlock { Text = (c["star"] is not null ? "★ " : "") + Str(c["title"]), FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) });
                    if (Str(c["badge"]) is { Length: > 0 } badge)
                    {
                        var chip = Chip(badge, Str(c["tone"]) switch { "up" => "TileEmerald", "down" => "TileCrimson", "warn" => "TileAmber", "accent" => "TileCobalt", _ => "PanelBorder" });
                        Grid.SetColumn(chip, 1);
                        head.Children.Add(chip);
                    }
                    cs.Children.Add(head);
                    foreach (var line in c["lines"] as JsonArray ?? [])
                        cs.Children.Add(Text(Str(line), "FontCaption", Str(line).StartsWith('⚠') ? "TileAmber" : "MutedText"));
                    if (c["actions"] is JsonArray ca && ca.Count > 0) cs.Children.Add(HScroll(ActionRow(ca)));
                    s.Children.Add(new Border
                    {
                        Child = cs, BorderBrush = ToneBrush(Str(c["tone"]) is { Length: > 0 } t ? t : "accent"), BorderThickness = new Thickness(4, 0, 0, 0), CornerRadius = new CornerRadius(4),
                        Background = Res<Brush>("PanelBorder") is SolidColorBrush pb ? new SolidColorBrush(pb.Color) { Opacity = 0.35 } : null,
                    });
                }
                break;
            case "table":
                s.Children.Add(HScroll(DrillTable(b)));
                if (Str(b["note"]) is { Length: > 0 } tn) s.Children.Add(Caption(tn, "MutedText"));
                break;
            case "bars":
                s.Children.Add(DrillBars(b));
                if (Str(b["note"]) is { Length: > 0 } bn) s.Children.Add(Caption(bn, "MutedText"));
                break;
            case "chart":
            {
                // A price chart (Discover's stock page): range chips and the same touch chart as a holding.
                var sym = Str(b["symbol"]);
                var ranges = (b["ranges"] as JsonArray)?.Select(x => Str(x)).Where(x => x.Length > 0).ToList() ?? ["1D", "1M", "1Y", "5Y"];
                if (_drillChartRange is null || !ranges.Contains(_drillChartRange)) _drillChartRange = Str(b["range"]) is { Length: > 0 } r0 && ranges.Contains(r0) ? r0 : ranges[^1];
                var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                foreach (var r in ranges)
                    chips.Children.Add(Btn("", r, _drillChartRange == r ? "TileCobalt" : "PanelBorder", () => { _drillChartRange = r; Render(top: false); }));
                var host = new Grid { MinHeight = Font("FontBody") * 7 };
                host.Children.Add(Caption(_svc?.HasToken == true ? "Loading chart…" : "Charts need the Tradier token.", "MutedText"));
                s.Children.Add(HScroll(chips));
                s.Children.Add(host);
                if (_svc?.HasToken == true && sym.Length > 0) _ = LoadDrillChartAsync(sym, _drillChartRange, host);
                break;
            }
            case "ranges":
                s.Children.Add(DrillRanges(b));
                if (Str(b["note"]) is { Length: > 0 } rn) s.Children.Add(Caption(rn, "MutedText"));
                break;
            case "sources":
                foreach (var it in b["items"] as JsonArray ?? [])
                    s.Children.Add(Caption("• " + Str(it?["title"]) + (Uri.TryCreate(Str(it?["url"]), UriKind.Absolute, out var u) ? " — " + u.Host : ""), "MutedText"));
                break;
            case "choices":
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var param = Str(b["param"]);
                var post = Str(b["post"]);
                foreach (var it in b["items"] as JsonArray ?? [])
                {
                    var id = Str(it?["id"]);
                    var sel = it?["selected"] is JsonValue sv && sv.TryGetValue<bool>(out var x) && x;
                    row.Children.Add(Btn("", Str(it?["label"]), sel ? "TileCobalt" : "PanelBorder", async () =>
                    {
                        if (post.Length > 0) await RunDrillAction(new JsonObject { ["kind"] = "post", ["path"] = post, ["body"] = new JsonObject { ["value"] = id } });
                        else if (_drillPath is { } p) { _drillPath = WithParam(p, param, id); await LoadDrillAsync(_drillPath, top: false, autoResearch: false); }
                    }));
                }
                s.Children.Add(HScroll(row));
                break;
            }
            case "slider":
            {
                var param = Str(b["param"]);
                var unit = Str(b["unit"]);
                var slider = new Slider
                {
                    Minimum = Num(b["min"]), Maximum = Math.Max(Num(b["min"]) + 0.01, Num(b["max"])), StepFrequency = Num(b["step"]) is > 0 and var st ? st : 1, Value = Num(b["value"]),
                    MinHeight = Res<double>("TouchTarget"), HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                string Show(double v) => unit == "$" ? "$" + v.ToString("#,0", Us) : v.ToString("0.##", Us) + unit;
                var label = Caption($"{Str(b["label"])}: {Show(slider.Value)}", "MutedText");
                slider.ValueChanged += (_, e) =>
                {
                    label.Text = $"{Str(b["label"])}: {Show(e.NewValue)}";
                    _sliderTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                    _sliderTimer.Stop();
                    _sliderTimer.Tick -= SliderTick;
                    _pendingSlider = (param, e.NewValue.ToString(CultureInfo.InvariantCulture));
                    _sliderTimer.Tick += SliderTick;
                    _sliderTimer.Start();
                };
                s.Children.Add(label);
                s.Children.Add(slider);
                break;
            }
            case "input":
            {
                var fields = new StackPanel { Spacing = 6 };
                foreach (var f in b["fields"] as JsonArray ?? [])
                {
                    var key = $"{index}|{Str(f?["key"])}";
                    if (!_drillInputs.ContainsKey(key)) _drillInputs[key] = Str(f?["value"]);
                    var box = Box(Str(f?["label"]) + (Str(f?["hint"]) is { Length: > 0 } h ? $" ({h})" : ""), _drillInputs[key], number: !Str(f?["key"]).Contains("acquired"));
                    box.TextChanged += (_, _) => _drillInputs[key] = box.Text;
                    fields.Children.Add(box);
                }
                s.Children.Add(fields);
                if (b["action"] is JsonObject act)
                    s.Children.Add(Btn("", Str(act["label"]) is { Length: > 0 } l ? l : "Save", "TileCobalt", async () =>
                    {
                        var body = act["body"] is JsonObject ob ? (JsonObject)ob.DeepClone() : new JsonObject();
                        foreach (var f in b["fields"] as JsonArray ?? [])
                            if (_drillInputs.GetValueOrDefault($"{index}|{Str(f?["key"])}") is { Length: > 0 } v) body[Str(f?["key"])] = v.Trim();
                        var a2 = (JsonObject)act.DeepClone();
                        a2["body"] = body;
                        await RunDrillAction(a2);
                    }));
                break;
            }
        }
        var panel = Panel(s);
        if (Str(b["tone"]) == "warn") { panel.BorderBrush = Res<Brush>("TileAmber"); panel.BorderThickness = new Thickness(2); }
        return panel;
    }

    private (string Param, string Value)? _pendingSlider;

    private void SliderTick(object? sender, object e)
    {
        _sliderTimer?.Stop();
        if (_pendingSlider is not { } p || _drillPath is null) return;
        _pendingSlider = null;
        _drillPath = WithParam(_drillPath, p.Param, p.Value);
        _ = LoadDrillAsync(_drillPath, top: false, autoResearch: false);
    }

    private FrameworkElement DrillTable(JsonObject b)
    {
        var cols = (b["columns"] as JsonArray ?? []).Select(Str).ToList();
        var rows = (b["rows"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var anyActions = rows.Any(r => r["actions"] is JsonArray { Count: > 0 });
        var unit = Font("FontCaption") * 0.62;
        var widths = cols.Select((c, i) => Math.Clamp(Math.Max(c.Length, rows.Select(r => Str((r["cells"] as JsonArray)?.ElementAtOrDefault(i)).Length).DefaultIfEmpty(0).Max()) * unit, unit * 5, unit * 46)).ToList();
        var g = new Grid { ColumnSpacing = 18, RowSpacing = 6 };
        foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        if (anyActions) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < cols.Count; i++)
        {
            var h = Head(cols[i], right: false);
            Grid.SetColumn(h, i);
            g.Children.Add(h);
        }
        var r0 = 1;
        foreach (var r in rows)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tone = Str(r["tone"]);
            var star = r["star"] is not null;
            var cells = r["cells"] as JsonArray ?? [];
            for (var i = 0; i < cols.Count; i++)
            {
                var t = new TextBlock
                {
                    Text = (i == 0 && star ? "★ " : "") + Str(cells.ElementAtOrDefault(i)), FontSize = Font("FontCaption"), TextWrapping = TextWrapping.Wrap,
                    FontWeight = star ? FontWeights.SemiBold : FontWeights.Normal, Foreground = star ? Res<Brush>("AccentText") : ToneText(tone is "warn" or "muted" ? tone : null), VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetRow(t, r0);
                Grid.SetColumn(t, i);
                g.Children.Add(t);
            }
            if (r["actions"] is JsonArray ra && ra.Count > 0)
            {
                var ar = ActionRow(ra);
                Grid.SetRow(ar, r0);
                Grid.SetColumn(ar, cols.Count);
                g.Children.Add(ar);
            }
            r0++;
        }
        return g;
    }

    private FrameworkElement DrillBars(JsonObject b)
    {
        var items = (b["items"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var max = items.Select(i => Math.Max(Num(i["a"]), Num(i["b"]))).DefaultIfEmpty(0).Max();
        var legend = (b["legend"] as JsonArray ?? []).Select(Str).ToList();
        var s = new StackPanel { Spacing = 6 };
        if (legend.Count == 2)
        {
            var lg = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
            lg.Children.Add(Text("■ " + legend[0], "FontCaption", "TileCobalt"));
            lg.Children.Add(Text("■ " + legend[1], "FontCaption", "AccentText"));
            s.Children.Add(lg);
        }
        foreach (var it in items)
        {
            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.6, GridUnitType.Star) });
            g.Children.Add(Cell(Str(it["label"])));
            var tracks = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            tracks.Children.Add(Track(Num(it["a"]), max, Str(it["tone"]) is { Length: > 0 } t ? ToneBrush(t) : Res<Brush>("TileCobalt")));
            if (it["b"] is JsonValue) tracks.Children.Add(Track(Num(it["b"]), max, Res<Brush>("AccentText")));
            Grid.SetColumn(tracks, 1);
            g.Children.Add(tracks);
            var txt = Str(it["aText"]) + (it["bText"] is JsonValue ? " → " + Str(it["bText"]) : "") + (Str(it["note"]) is { Length: > 0 } n ? " · " + n : "");
            var val = Fig(txt);
            val.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(val, 2);
            g.Children.Add(val);
            s.Children.Add(g);
        }
        return s;
    }

    private static Grid Track(double v, double max, Brush brush)
    {
        var track = new Grid { Height = Font("FontCaption") * 0.55, Background = Res<Brush>("PanelBorder"), CornerRadius = new CornerRadius(3) };
        var frac = max > 0 ? Math.Clamp(v / max, 0, 1) : 0;
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(frac, 0.001), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - frac, 0.001), GridUnitType.Star) });
        track.Children.Add(new Border { Background = brush, CornerRadius = new CornerRadius(3) });
        return track;
    }

    /// <summary>A fan per row on one shared scale: the P10–P90 band, a tick at P50 and a marker at today's value.</summary>
    private FrameworkElement DrillRanges(JsonObject b)
    {
        var items = (b["items"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var lo = items.Select(i => Math.Min(Num(i["lo"]), i["now"] is JsonValue ? Num(i["now"]) : double.MaxValue)).DefaultIfEmpty(0).Min();
        var hi = items.Select(i => Math.Max(Num(i["hi"]), Num(i["now"]))).DefaultIfEmpty(1).Max();
        if (hi <= lo) hi = lo + 1;
        var s = new StackPanel { Spacing = 8 };
        double F(double v) => Math.Clamp((v - lo) / (hi - lo), 0, 1);
        foreach (var it in items)
        {
            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3.2, GridUnitType.Star) });
            g.Children.Add(Cell(Str(it["label"]), bold: Str(it["tone"]) == "accent"));
            var h = Font("FontCaption") * 1.1;
            var lane = new Grid { Height = h, VerticalAlignment = VerticalAlignment.Center };
            void Cols(Grid x, params double[] parts) { foreach (var p in parts) x.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(p, 0.0001), GridUnitType.Star) }); }
            var band = new Grid();
            Cols(band, F(Num(it["lo"])), F(Num(it["hi"])) - F(Num(it["lo"])), 1 - F(Num(it["hi"])));
            var seg = new Border { Background = ToneBrush(Str(it["tone"]) is { Length: > 0 } t ? t : "accent"), Opacity = 0.55, CornerRadius = new CornerRadius(4), Height = h * 0.6, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(seg, 1);
            band.Children.Add(seg);
            lane.Children.Add(new Border { Height = 2, Background = Res<Brush>("PanelBorder"), VerticalAlignment = VerticalAlignment.Center });
            lane.Children.Add(band);
            Marker(lane, F(Num(it["mid"])), new SolidColorBrush(Microsoft.UI.Colors.White), h);
            if (it["now"] is JsonValue) Marker(lane, F(Num(it["now"])), Res<Brush>("TileAmber"), h * 0.7);
            Grid.SetColumn(lane, 1);
            g.Children.Add(lane);
            var val = Fig(Str(it["text"]));
            val.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(val, 2);
            g.Children.Add(val);
            s.Children.Add(g);
        }
        s.Children.Add(Caption("Band = P10 to P90 · white tick = median · amber = today's value", "MutedText"));
        return s;
    }

    private static void Marker(Grid lane, double frac, Brush brush, double height)
    {
        var m = new Grid();
        m.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(frac, 0.0001), GridUnitType.Star) });
        m.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        m.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - frac, 0.0001), GridUnitType.Star) });
        var tick = new Border { Width = 3, Height = height, Background = brush, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(tick, 1);
        m.Children.Add(tick);
        lane.Children.Add(m);
    }

    private StackPanel ActionRow(JsonArray actions)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var a in actions.OfType<JsonObject>())
        {
            var label = Str(a["label"]);
            var primary = a["primary"] is JsonValue pv && pv.TryGetValue<bool>(out var p) && p;
            var done = label.StartsWith("In Workstream", StringComparison.Ordinal);
            if (Str(a["kind"]) == "ask" && AskRequested is null) continue;
            row.Children.Add(Btn("", label, primary && !done ? "TileCobalt" : "PanelBorder", () => RunDrillAction(a)));
        }
        return row;
    }

    private readonly HashSet<string> _drillBusy = [];

    private async Task RunDrillAction(JsonObject a)
    {
        var kind = Str(a["kind"]);
        switch (kind)
        {
            case "ask": AskRequested?.Invoke(Str(a["text"])); return;
            case "drill": OpenDrill(Str(a["path"])); return;
            case "retirement": _tab = Tab.Retirement; _drillBack.Clear(); Go(View.Overview); return;
            case "importbasis":
                if (a["body"]?["portfolio"]?.ToString() is { } pid && _svc?.Find(pid) is not null) { _pid = pid; Go(View.AddToPortfolio); }
                return;
            case "post":
                if (Drilldowns is not { } d) return;
                var path = Str(a["path"]);
                var key = path + (a["body"]?.ToJsonString() ?? "");
                if (!_drillBusy.Add(key)) return;
                _drillNote = "Working…";
                Render(top: false);
                try
                {
                    var r = await Task.Run(() => d.PostAsync(path, a["body"] as JsonObject is { } ob ? (JsonObject)ob.DeepClone() : new JsonObject(), "kiosk"));
                    _drillNote = r.Body["message"]?.ToString() ?? r.Body["error"]?.ToString() ?? (r.Status == 200 ? "Done." : "That didn't work.");
                }
                finally { _drillBusy.Remove(key); }
                if (_view == View.Drill && _drillPath is not null) await LoadDrillAsync(_drillPath, top: false, autoResearch: false);
                else Render(top: false);
                return;
        }
    }
}
