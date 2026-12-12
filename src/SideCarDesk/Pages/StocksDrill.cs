using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarDesk.Services;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// Drill-downs on the desk ("See options" on a concern, Scenarios on a holding, the risk panel): renders the kiosk's
/// drill-down document (GET through the read cache, so it shows offline from the last visit) — stats, text, tables,
/// bar and range charts, a price chart with range chips (StocksDiscoverView.cs), cards, choices, a slider, inputs, sources — and runs its actions: posts are sent once, live
/// (never queued), Ask opens the chat, Retirement opens that tab. Back returns to where it was opened.
/// </summary>
public sealed partial class StocksPage
{
    private string? _drillPath;
    private JsonNode? _drillDoc;
    private string? _drillError;
    private readonly Stack<string> _drillBack = new();
    private readonly StackPanel _drill = new() { Spacing = 12 };
    private ScrollViewer? _drillView;
    private readonly Dictionary<string, string> _drillInputs = new();
    private DispatcherTimer? _drillSlider;
    private (string Param, string Value)? _drillPending;
    private int _drillLoad;
    private DispatcherTimer? _drillPoll;

    /// <summary>Opens a drill-down document path (e.g. /api/stocks/scenarios/OWL?portfolio=…).</summary>
    private void OpenDrill(string path)
    {
        if (_drillPath is not null) _drillBack.Push(_drillPath);
        _drillPath = path;
        _drillDoc = null;
        _drillError = null;
        _drillInputs.Clear();
        Draw();
        _ = LoadDrillAsync();
    }

    private void CloseDrill()
    {
        if (_drillBack.Count > 0) { _drillPath = _drillBack.Pop(); _drillDoc = null; Draw(); _ = LoadDrillAsync(); return; }
        _drillPath = null;
        _drillDoc = null;
        _drillPoll?.Stop();
        Draw();
    }

    private async Task LoadDrillAsync()
    {
        if (_drillPath is not { } path) return;
        var n = ++_drillLoad;
        try
        {
            var doc = await Client.GetJsonAsync(path);
            if (n != _drillLoad) return;
            _drillDoc = doc;
            _drillError = null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or KioskOfflineException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            if (n != _drillLoad) return;
            _drillError = ex is KioskOfflineException ? "The kiosk is out of reach and this view hasn't been saved on this PC yet." : ex.Message.Contains("404") || ex.Message.Contains("Unknown") ? "This kiosk needs an update for this view." : ex.Message;
        }
        Draw();
        // While the analyst researches, look again every 20 s.
        if (Str(_drillDoc, "status") == "writing")
        {
            _drillPoll ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            _drillPoll.Tick -= DrillPollTick;
            _drillPoll.Tick += DrillPollTick;
            _drillPoll.Start();
        }
        else _drillPoll?.Stop();
    }

    private void DrillPollTick(object? sender, object e)
    {
        _drillPoll?.Stop();
        if (_drillPath is not null && _visible) _ = LoadDrillAsync();
    }

    private static string WithParam(string path, string key, string value)
    {
        var i = path.IndexOf('?');
        var basePath = i < 0 ? path : path[..i];
        var parts = (i < 0 ? "" : path[(i + 1)..]).Split('&', StringSplitOptions.RemoveEmptyEntries).Where(p => !p.Split('=')[0].Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
        parts.Add(Uri.EscapeDataString(key) + "=" + Uri.EscapeDataString(value));
        return basePath + "?" + string.Join("&", parts);
    }

    private void DrawDrill()
    {
        _drill.Children.Clear();
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.Children.Add(Btn("Back", CloseDrill, ""));
        var titles = Stack(0, Heading(Str(_drillDoc, "title") ?? "Options", 22), Muted(Str(_drillDoc, "subtitle") ?? "", 13));
        Grid.SetColumn(titles, 1);
        head.Children.Add(titles);
        _drill.Children.Add(head);
        if (_drillError is { } err) _drill.Children.Add(Colored(err, "WarnBrush", 14));
        if (_drillDoc is null) { if (_drillError is null) _drill.Children.Add(Muted("Working out the options…")); return; }
        if (_drillDoc["actions"] is JsonArray acts && acts.Count > 0) _drill.Children.Add(DrillActions(acts));
        var blocks = new List<UIElement>();
        var i = 0;
        foreach (var b in _drillDoc["blocks"] as JsonArray ?? [])
            if (b is JsonObject o) blocks.Add(DrillBlock(o, i++));
        foreach (var b in blocks) _drill.Children.Add(b);
        if (_drillDoc["actions"] is JsonArray acts2 && acts2.Count > 0) _drill.Children.Add(DrillActions(acts2));
        if (Str(_drillDoc, "disclaimer") is { Length: > 0 } d) _drill.Children.Add(Muted(d, 12));
    }

    private static string ToneBrush(string? tone) => tone switch
    {
        "up" => "OkBrush", "down" => "AlertBrush", "warn" => "WarnBrush", "accent" => "AccentText", "muted" => "MutedText", _ => "TextFillColorPrimaryBrush",
    };

    private static double Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;
    private static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n?.ToString() ?? "";

    /// <summary>One document block (also the Insights risk panel's content).</summary>
    private UIElement DrillBlock(JsonObject b, int index)
    {
        var sp = new StackPanel { Spacing = 8 };
        switch (S(b["type"]))
        {
            case "stats":
            {
                var w = new WrapPanel { Gap = 28 };
                foreach (var it in b["items"] as JsonArray ?? [])
                    w.Children.Add(Stack(1, Muted(S(it?["label"]), 12), Colored(S(it?["value"]), ToneBrush(S(it?["tone"])), 18)));
                sp.Children.Add(w);
                break;
            }
            case "text":
                var body = Body(S(b["body"]), 14);
                if (S(b["tone"]) is "warn" or "muted") body.Foreground = Res(ToneBrush(S(b["tone"])));
                sp.Children.Add(body);
                if (S(b["note"]) is { Length: > 0 } note) sp.Children.Add(Muted(note, 12));
                if (b["actions"] is JsonArray ta && ta.Count > 0) sp.Children.Add(DrillActions(ta));
                break;
            case "status":
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                if (S(b["state"]) == "writing") row.Children.Add(new ProgressRing { IsActive = true, Width = 20, Height = 20 });
                row.Children.Add(Colored(S(b["text"]), S(b["state"]) == "error" ? "WarnBrush" : "MutedText", 14));
                sp.Children.Add(row);
                break;
            case "cards":
            {
                var w = new WrapPanel { Gap = 10 };
                foreach (var it in (b["items"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    var cs = new StackPanel { Spacing = 5, Padding = new Thickness(12, 8, 12, 10), MaxWidth = 560, MinWidth = 260 };
                    var hd = new Grid { ColumnSpacing = 8 };
                    hd.ColumnDefinitions.Add(new ColumnDefinition());
                    hd.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var t = Body((it["star"] is not null ? "★ " : "") + S(it["title"]), 15);
                    t.FontWeight = FontWeights.SemiBold;
                    hd.Children.Add(t);
                    if (S(it["badge"]) is { Length: > 0 } badge)
                    {
                        var chip = Chip(badge, S(it["tone"]) switch { "up" => "OkBrush", "down" => "AlertBrush", "warn" => "WarnBrush", _ => "AccentText" });
                        Grid.SetColumn(chip, 1);
                        hd.Children.Add(chip);
                    }
                    cs.Children.Add(hd);
                    foreach (var line in it["lines"] as JsonArray ?? [])
                    {
                        var l = Body(S(line), 13);
                        if (S(line).StartsWith('⚠')) l.Foreground = Res("WarnBrush");
                        cs.Children.Add(l);
                    }
                    if (it["actions"] is JsonArray ca && ca.Count > 0) cs.Children.Add(DrillActions(ca));
                    w.Children.Add(new Border { Child = cs, BorderBrush = Res(ToneBrush(S(it["tone"]) is { Length: > 0 } tn ? tn : "accent")), BorderThickness = new Thickness(4, 0, 0, 0), Background = Res("PanelBackground"), CornerRadius = new CornerRadius(4) });
                }
                sp.Children.Add(w);
                break;
            }
            case "table":
                sp.Children.Add(new ScrollViewer { Content = DrillTable(b), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Enabled });
                if (S(b["note"]) is { Length: > 0 } tn2) sp.Children.Add(Muted(tn2, 12));
                break;
            case "bars":
                sp.Children.Add(DrillBars(b));
                if (S(b["note"]) is { Length: > 0 } bn) sp.Children.Add(Muted(bn, 12));
                break;
            case "chart":
                sp.Children.Add(DrillChart(b));
                if (S(b["note"]) is { Length: > 0 } chn) sp.Children.Add(Muted(chn, 12));
                break;
            case "ranges":
                sp.Children.Add(DrillRanges(b));
                if (S(b["note"]) is { Length: > 0 } rn) sp.Children.Add(Muted(rn, 12));
                break;
            case "sources":
            {
                var w = new WrapPanel { Gap = 8 };
                foreach (var it in b["items"] as JsonArray ?? [])
                {
                    var url = S(it?["url"]);
                    w.Children.Add(new HyperlinkButton { Content = S(it?["title"]), NavigateUri = Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" ? u : null, Padding = new Thickness(4, 0, 4, 0) });
                }
                sp.Children.Add(w);
                break;
            }
            case "choices":
            {
                var w = new WrapPanel { Gap = 8 };
                var param = S(b["param"]);
                var post = S(b["post"]);
                foreach (var it in b["items"] as JsonArray ?? [])
                {
                    var id = S(it?["id"]);
                    var sel = it?["selected"] is JsonValue sv && sv.TryGetValue<bool>(out var x) && x;
                    w.Children.Add(Btn(S(it?["label"]), async () =>
                    {
                        if (post.Length > 0) await RunDrillAction(new JsonObject { ["kind"] = "post", ["path"] = post, ["body"] = new JsonObject { ["value"] = id } });
                        else if (_drillPath is { } p) { _drillPath = WithParam(p, param, id); await LoadDrillAsync(); }
                    }, accent: sel));
                }
                sp.Children.Add(w);
                break;
            }
            case "slider":
            {
                var param = S(b["param"]);
                var unit = S(b["unit"]);
                string Show(double v) => unit == "$" ? "$" + v.ToString("#,0", CultureInfo.InvariantCulture) : v.ToString("0.##", CultureInfo.InvariantCulture) + unit;
                var slider = new Slider { Minimum = Num(b["min"]), Maximum = Math.Max(Num(b["min"]) + 0.01, Num(b["max"])), StepFrequency = Num(b["step"]) is > 0 and var st ? st : 1, Value = Num(b["value"]), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 320 };
                var label = Muted($"{S(b["label"])}: {Show(slider.Value)}", 13);
                slider.ValueChanged += (_, e) =>
                {
                    label.Text = $"{S(b["label"])}: {Show(e.NewValue)}";
                    _drillPending = (param, e.NewValue.ToString(CultureInfo.InvariantCulture));
                    _drillSlider ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                    _drillSlider.Stop();
                    _drillSlider.Tick -= DrillSliderTick;
                    _drillSlider.Tick += DrillSliderTick;
                    _drillSlider.Start();
                };
                sp.Children.Add(label);
                sp.Children.Add(slider);
                break;
            }
            case "input":
            {
                var w = new WrapPanel { Gap = 8 };
                var fields = (b["fields"] as JsonArray ?? []).OfType<JsonObject>().ToList();
                foreach (var f in fields)
                {
                    var key = $"{index}|{S(f["key"])}";
                    if (!_drillInputs.ContainsKey(key)) _drillInputs[key] = S(f["value"]);
                    var box = new TextBox { Header = S(f["label"]), PlaceholderText = S(f["hint"]), Text = _drillInputs[key], MinWidth = 200 };
                    box.TextChanged += (_, _) => _drillInputs[key] = box.Text;
                    w.Children.Add(box);
                }
                if (b["action"] is JsonObject act)
                {
                    var save = Btn(S(act["label"]) is { Length: > 0 } l ? l : "Save", async () =>
                    {
                        var bodyObj = act["body"] is JsonObject ob ? (JsonObject)ob.DeepClone() : new JsonObject();
                        foreach (var f in fields)
                            if (_drillInputs.GetValueOrDefault($"{index}|{S(f["key"])}") is { Length: > 0 } v) bodyObj[S(f["key"])] = v.Trim();
                        var a2 = (JsonObject)act.DeepClone();
                        a2["body"] = bodyObj;
                        await RunDrillAction(a2);
                    }, accent: true);
                    save.VerticalAlignment = VerticalAlignment.Bottom;
                    w.Children.Add(save);
                }
                sp.Children.Add(w);
                break;
            }
        }
        var panel = Panel(S(b["title"]) is { Length: > 0 } title ? title : "", sp);
        if (S(b["tone"]) == "warn") { panel.BorderBrush = Res("WarnBrush"); panel.BorderThickness = new Thickness(1.5); }
        return panel;
    }

    private void DrillSliderTick(object? sender, object e)
    {
        _drillSlider?.Stop();
        if (_drillPending is not { } p || _drillPath is null) return;
        _drillPending = null;
        _drillPath = WithParam(_drillPath, p.Param, p.Value);
        _ = LoadDrillAsync();
    }

    private Grid DrillTable(JsonObject b)
    {
        var cols = (b["columns"] as JsonArray ?? []).Select(S).ToList();
        var rows = (b["rows"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var g = new Grid { ColumnSpacing = 16, RowSpacing = 5 };
        foreach (var (c, i) in cols.Select((c, i) => (c, i)))
        {
            var len = Math.Max(c.Length, rows.Select(r => S((r["cells"] as JsonArray)?.ElementAtOrDefault(i)).Length).DefaultIfEmpty(0).Max());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(len * 7.2, 48, 360)) });
        }
        if (rows.Any(r => r["actions"] is JsonArray { Count: > 0 })) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < cols.Count; i++)
        {
            var h = Muted(cols[i], 12);
            Grid.SetColumn(h, i);
            g.Children.Add(h);
        }
        var r0 = 1;
        foreach (var r in rows)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var star = r["star"] is not null;
            var cells = r["cells"] as JsonArray ?? [];
            for (var i = 0; i < cols.Count; i++)
            {
                var t = Body((i == 0 && star ? "★ " : "") + S(cells.ElementAtOrDefault(i)), 13);
                if (star) { t.FontWeight = FontWeights.SemiBold; t.Foreground = Res("AccentText"); }
                else if (S(r["tone"]) is "warn" or "muted") t.Foreground = Res(ToneBrush(S(r["tone"])));
                t.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(t, r0);
                Grid.SetColumn(t, i);
                g.Children.Add(t);
            }
            if (r["actions"] is JsonArray ra && ra.Count > 0)
            {
                var ar = DrillActions(ra);
                Grid.SetRow(ar, r0);
                Grid.SetColumn(ar, cols.Count);
                g.Children.Add(ar);
            }
            r0++;
        }
        return g;
    }

    private static UIElement DrillBars(JsonObject b)
    {
        var items = (b["items"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var max = items.Select(i => Math.Max(Num(i["a"]), Num(i["b"]))).DefaultIfEmpty(0).Max();
        var s = new StackPanel { Spacing = 5 };
        var legend = (b["legend"] as JsonArray ?? []).Select(S).ToList();
        if (legend.Count == 2) s.Children.Add(Row(Colored("■ " + legend[0], "AccentText", 12), Colored("■ " + legend[1], "OkBrush", 12)));
        foreach (var it in items)
        {
            var g = new Grid { ColumnSpacing = 10 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            g.Children.Add(Body(S(it["label"]), 13));
            var tracks = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            tracks.Children.Add(Track(Num(it["a"]), max, S(it["tone"]) is { Length: > 0 } t ? ToneBrush(t) : "AccentText"));
            if (it["b"] is JsonValue) tracks.Children.Add(Track(Num(it["b"]), max, "OkBrush"));
            Grid.SetColumn(tracks, 1);
            g.Children.Add(tracks);
            var txt = Muted(S(it["aText"]) + (it["bText"] is JsonValue ? " → " + S(it["bText"]) : "") + (S(it["note"]) is { Length: > 0 } n ? " · " + n : ""), 12);
            Grid.SetColumn(txt, 2);
            g.Children.Add(txt);
            s.Children.Add(g);
        }
        return s;
    }

    private static Grid Track(double v, double max, string brush)
    {
        var track = new Grid { Height = 8, Background = Res("ControlStrokeColorDefaultBrush"), CornerRadius = new CornerRadius(3) };
        var frac = max > 0 ? Math.Clamp(v / max, 0, 1) : 0;
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(frac, 0.001), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - frac, 0.001), GridUnitType.Star) });
        track.Children.Add(new Border { Background = Res(brush), CornerRadius = new CornerRadius(3) });
        return track;
    }

    private static UIElement DrillRanges(JsonObject b)
    {
        var items = (b["items"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var lo = items.Select(i => Math.Min(Num(i["lo"]), i["now"] is JsonValue ? Num(i["now"]) : double.MaxValue)).DefaultIfEmpty(0).Min();
        var hi = items.Select(i => Math.Max(Num(i["hi"]), Num(i["now"]))).DefaultIfEmpty(1).Max();
        if (hi <= lo) hi = lo + 1;
        double F(double v) => Math.Clamp((v - lo) / (hi - lo), 0, 1);
        var s = new StackPanel { Spacing = 6 };
        foreach (var it in items)
        {
            var g = new Grid { ColumnSpacing = 10 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            var name = Body(S(it["label"]), 13);
            if (S(it["tone"]) == "accent") name.FontWeight = FontWeights.SemiBold;
            g.Children.Add(name);
            var lane = new Grid { Height = 18, VerticalAlignment = VerticalAlignment.Center };
            lane.Children.Add(new Border { Height = 2, Background = Res("ControlStrokeColorDefaultBrush"), VerticalAlignment = VerticalAlignment.Center });
            var band = new Grid();
            foreach (var p in new[] { F(Num(it["lo"])), F(Num(it["hi"])) - F(Num(it["lo"])), 1 - F(Num(it["hi"])) })
                band.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(p, 0.0001), GridUnitType.Star) });
            var seg = new Border { Background = Res(ToneBrush(S(it["tone"]) is { Length: > 0 } t ? t : "accent")), Opacity = 0.55, CornerRadius = new CornerRadius(4), Height = 11, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(seg, 1);
            band.Children.Add(seg);
            lane.Children.Add(band);
            Mark(lane, F(Num(it["mid"])), "TextFillColorPrimaryBrush", 18);
            if (it["now"] is JsonValue) Mark(lane, F(Num(it["now"])), "WarnBrush", 12);
            Grid.SetColumn(lane, 1);
            g.Children.Add(lane);
            var val = Muted(S(it["text"]), 12);
            Grid.SetColumn(val, 2);
            g.Children.Add(val);
            s.Children.Add(g);
        }
        s.Children.Add(Muted("Band = P10 to P90 · tick = median · amber = today's value", 11));
        return s;
    }

    private static void Mark(Grid lane, double frac, string brush, double height)
    {
        var m = new Grid();
        m.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(frac, 0.0001), GridUnitType.Star) });
        m.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        m.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - frac, 0.0001), GridUnitType.Star) });
        var tick = new Border { Width = 3, Height = height, Background = Res(brush), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(tick, 1);
        m.Children.Add(tick);
        lane.Children.Add(m);
    }

    private WrapPanel DrillActions(JsonArray actions)
    {
        var w = new WrapPanel { Gap = 8 };
        foreach (var a in actions.OfType<JsonObject>())
        {
            if (S(a["kind"]) == "ask" && Desk.AskInChat is null) continue;
            var label = S(a["label"]);
            var primary = a["primary"] is JsonValue pv && pv.TryGetValue<bool>(out var p) && p && !label.StartsWith("In Workstream", StringComparison.Ordinal);
            var btn = Btn(label, () => RunDrillAction(a), accent: primary);
            if (S(a["kind"]) == "post") btn.IsEnabled = !KioskOffline;
            w.Children.Add(btn);
        }
        return w;
    }

    private readonly HashSet<string> _drillBusy = [];

    private async Task RunDrillAction(JsonObject a)
    {
        switch (S(a["kind"]))
        {
            case "ask": Desk.AskInChat?.Invoke(S(a["text"])); return;
            case "drill": OpenDrill(S(a["path"])); return;
            case "retirement": _drillPath = null; _drillBack.Clear(); SetTab(StocksTab.Retirement); return;
            case "importbasis":
                if (a["body"]?["portfolio"]?.ToString() is { } pid)
                {
                    _drillPath = null;
                    _drillBack.Clear();
                    OpenPortfolio(pid);
                    _portfolio = null;
                    await ReloadAsync();
                    await BasisImportAsync();
                }
                return;
            case "post":
                var path = S(a["path"]);
                var key = path + (a["body"]?.ToJsonString() ?? "");
                if (!_drillBusy.Add(key)) return;
                try
                {
                    var body = a["body"] is JsonObject ob ? (JsonObject)ob.DeepClone() : new JsonObject();
                    body["device"] = "desk";
                    var (code, answer) = await Client.PostOnceAsync(path, body, TimeSpan.FromSeconds(120));
                    Desk.Say(Str(answer, "message") ?? Str(answer, "error") ?? (code is >= 200 and < 300 ? "Done." : code == 404 ? "This kiosk needs an update for that." : $"The kiosk refused it ({code})."), error: code is < 200 or >= 300);
                }
                catch (Exception ex) when (ex is KioskOfflineException or TimeoutException or InvalidOperationException or UnauthorizedAccessException)
                {
                    Desk.Say(ex is KioskOfflineException ? "The kiosk is out of reach: try again when it's back." : ex.Message, error: true);
                }
                finally { _drillBusy.Remove(key); }
                if (_drillPath is not null) await LoadDrillAsync(); else await ReloadAsync();
                return;
        }
    }

    /// <summary>"Update cost basis only" for the open portfolio: a cost-basis export (CSV) or screenshots of a cost-basis page.</summary>
    private async Task BasisImportAsync()
    {
        var how = new RadioButtons { Header = "From" };
        how.Items.Add("A cost-basis or unrealized gain/loss export (CSV)");
        how.Items.Add("Screenshots of a cost-basis page");
        how.SelectedIndex = 0;
        if (!await Desk.DialogAsync($"Update cost basis in {Str(_portfolio, "name") ?? "this portfolio"}", Stack(10, how,
                Muted("Only sets cost basis (and acquired dates and lots when the file has them) on holdings already here. Shares never change; nothing is added or removed.", 12)), "Continue", 560)) { EndBasisImportIfIdle(); return; }
        _basisImport = true;
        if (how.SelectedIndex == 0) await PickCsvAsync();
        else await PickImageAsync();
    }
}
