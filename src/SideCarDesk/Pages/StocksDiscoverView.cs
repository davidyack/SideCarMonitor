using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SideCarDesk.Services;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The Stocks page's Discover tab (<c>GET /api/stocks/discover</c>, read cache): a search box (the Add holding dialog's
/// lookup; a pick or Enter on a ticker opens <c>/api/stocks/discover/SYM</c>), "Worth a look" (Refresh ideas, live only,
/// never queued), "Your watchlist" and "Recently viewed". Each row has the SideCar Rating chip, today's move, where it
/// came from, the fit and why; a click opens the stock's Discover page in the drill view (with its "chart" block, drawn
/// here: range chips + the price chart, the range kept while the page reloads).
/// </summary>
public sealed partial class StocksPage
{
    private readonly StackPanel _discover = new() { Spacing = 12 };
    private JsonNode? _discoverData;
    private string? _discoverError;
    private DateTime _discoverAt = DateTime.MinValue;
    private bool _discoverLoading;
    private DispatcherTimer? _discoverPoll;
    private AutoSuggestBox? _discoverSearch;
    private TextBlock? _discoverSearchNote;

    private static readonly Regex TickerLike = new(@"^[A-Za-z][A-Za-z0-9.\-]{0,9}$", RegexOptions.CultureInvariant);

    /// <summary>The rating chip's colour: green for Buy / Strong Buy, red for Sell / Strong Sell, neutral otherwise.</summary>
    internal static string RatingBrush(string? rating) => rating switch
    {
        "Buy" or "Strong Buy" => "OkBrush",
        "Sell" or "Strong Sell" => "AlertBrush",
        _ => "MutedText",
    };

    private static Border RatingChip(string? rating) => Chip(rating is { Length: > 0 } r ? r : "Not rated yet", RatingBrush(rating));

    /// <summary>Opens a stock's Discover page (the ticker card's Full page). The window shows Stocks right after.</summary>
    public void OpenDiscover(string path)
    {
        _drillBack.Clear();
        _drillPath = null;
        _drillDoc = null;
        OpenDrill(path);
    }

    private async Task LoadDiscoverAsync()
    {
        if (_discoverLoading) return;
        _discoverLoading = true;
        _discoverAt = DateTime.Now;
        try
        {
            _discoverData = await Client.GetJsonAsync("/api/stocks/discover");
            _discoverError = null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or KioskOfflineException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _discoverError = ex is KioskOfflineException ? "The kiosk is out of reach and Discover hasn't been saved on this PC yet."
                : ex.Message.Contains("404") || ex.Message.Contains("Unknown") ? "This kiosk needs an update for Discover."
                : ex.Message;
        }
        finally { _discoverLoading = false; }
        if (_tab == StocksTab.Discover && _drillPath is null) Draw();
        // While new ideas are being written, look again every 15 s.
        if (Flag(_discoverData, "writing") && _visible)
        {
            _discoverPoll ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _discoverPoll.Tick -= DiscoverPollTick;
            _discoverPoll.Tick += DiscoverPollTick;
            _discoverPoll.Start();
        }
        else _discoverPoll?.Stop();
    }

    private void DiscoverPollTick(object? sender, object e)
    {
        _discoverPoll?.Stop();
        if (_visible && _tab == StocksTab.Discover) _ = LoadDiscoverAsync();
    }

    private void DrawDiscover(bool available)
    {
        _discover.Children.Clear();
        if (_data is not null && !available) { _discover.Children.Add(Muted(Str(_data, "problem") ?? "Stocks is turned off on the kiosk.")); return; }
        if (DateTime.Now - _discoverAt > TimeSpan.FromSeconds(60)) _ = LoadDiscoverAsync();
        _discover.Children.Add(DiscoverSearch());
        if (_discoverError is { } err) _discover.Children.Add(Colored(err, "WarnBrush", 14));
        if (_discoverData is not { } d)
        {
            if (_discoverError is null) _discover.Children.Add(Muted("Loading Discover…"));
            return;
        }
        if (KioskOffline) _discover.Children.Add(Colored("Kiosk out of reach · showing saved ideas", "WarnBrush", 13));

        // Worth a look: the AI picks and pitch runners-up, with Refresh ideas.
        var worth = new StackPanel { Spacing = 6 };
        if (Str(d, "about") is { Length: > 0 } about) worth.Children.Add(Muted(about, 12));
        var picks = Arr(d, "worth").OfType<JsonNode>().ToList();
        if (picks.Count == 0)
            worth.Children.Add(Muted(Flag(d, "writing") ? "Finding names worth a look…" : "No ideas yet: click Refresh ideas.", 13));
        foreach (var it in picks) worth.Children.Add(DiscoverRow(it));
        var meta = new List<string>();
        if (When(d, "picksAt") is { } at) meta.Add("Ideas from " + (at.Date == DateTime.Today ? at.ToString("h:mm tt", Us) : at.ToString("ddd MMM d", Us)));
        if (Str(d, "refreshNote") is { Length: > 0 } rn) meta.Add(rn);
        if (meta.Count > 0) worth.Children.Add(Muted(string.Join(" · ", meta), 12));
        UIElement? action = null;
        if (Flag(d, "writing"))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new ProgressRing { IsActive = true, Width = 18, Height = 18 });
            row.Children.Add(Muted("Writing ideas…", 13));
            action = row;
        }
        else if (Flag(d, "canRefresh"))
        {
            var refresh = Btn("Refresh ideas", RefreshDiscoverAsync, "");
            refresh.IsEnabled = !KioskOffline;
            action = refresh;
        }
        _discover.Children.Add(Panel("Worth a look", worth, null, action));

        var watch = new StackPanel { Spacing = 6 };
        var watched = Arr(d, "watch").OfType<JsonNode>().ToList();
        if (watched.Count == 0) watch.Children.Add(Muted("Add names from a stock's page (Add to watchlist). They also feed the cash-secured put ideas.", 13));
        foreach (var it in watched) watch.Children.Add(DiscoverRow(it));
        _discover.Children.Add(Panel("Your watchlist", watch));

        var recent = Arr(d, "recent").OfType<JsonNode>().ToList();
        if (recent.Count > 0)
        {
            var rs = new StackPanel { Spacing = 6 };
            foreach (var it in recent) rs.Children.Add(DiscoverRow(it));
            _discover.Children.Add(Panel("Recently viewed", rs));
        }
        _discover.Children.Add(Muted("The SideCar Rating compares each name with its sector's peers; fit is about your accounts. Ideas only: SideCar never trades.", 12));
    }

    /// <summary>The search box (made once, so its text and focus survive redraws).</summary>
    private UIElement DiscoverSearch()
    {
        if (_discoverSearch is null)
        {
            var box = new AutoSuggestBox
            {
                PlaceholderText = "Look up any stock or ETF by symbol or name", QueryIcon = new SymbolIcon(Symbol.Find), MaxWidth = 560,
                HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 420,
            };
            AutomationProperties.SetName(box, "Look up a stock");
            var note = Muted("", 12);
            CancellationTokenSource? typing = null;
            var found = new List<(string Symbol, string Label)>();
            box.TextChanged += async (s, e) =>
            {
                if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
                typing?.Cancel();
                var cts = typing = new CancellationTokenSource();
                var q = s.Text.Trim();
                if (q.Length == 0) { s.ItemsSource = null; note.Text = ""; return; }
                try
                {
                    await Task.Delay(350, cts.Token);
                    var (status, body) = await Client.SendLiveAsync(HttpMethod.Get, $"/api/stocks/lookup?q={Enc(q)}", ct: cts.Token);
                    if (cts.IsCancellationRequested) return;
                    found = Arr(body, "results").Select(r => (Str(r, "symbol") ?? "", $"{Str(r, "symbol")}  ·  {Str(r, "description")}  ·  {Str(r, "type")}")).Where(r => r.Item1.Length > 0).ToList();
                    s.ItemsSource = found.Select(f => f.Label).ToList();
                    note.Text = Str(body, "error") ?? (status == 404 ? "The kiosk doesn't support lookup yet (it needs an update)." : "");
                }
                catch (OperationCanceledException) { }
                catch (KioskOfflineException) { note.Text = "Kiosk out of reach: type the exact symbol."; }
                catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or HttpRequestException) { note.Text = ex.Message; }
            };
            box.SuggestionChosen += (s, e) =>
            {
                var pick = found.FirstOrDefault(f => f.Label == e.SelectedItem as string);
                if (pick.Symbol is { Length: > 0 }) s.Text = pick.Symbol;
            };
            box.QuerySubmitted += (s, e) =>
            {
                string? sym = null;
                if (e.ChosenSuggestion is string label) sym = found.FirstOrDefault(f => f.Label == label).Symbol;
                sym ??= e.QueryText?.Trim();
                if (sym is null || !TickerLike.IsMatch(sym))
                {
                    note.Text = "Pick a name from the list, or type a ticker such as MSFT.";
                    return;
                }
                sym = sym.ToUpperInvariant();
                typing?.Cancel();
                s.ItemsSource = null;
                s.Text = "";
                note.Text = "";
                OpenDrill($"/api/stocks/discover/{Enc(sym)}");
            };
            _discoverSearch = box;
            _discoverSearchNote = note;
        }
        // Detach from the previous (cleared) panel before re-adding.
        if (_discoverSearch.Parent is Microsoft.UI.Xaml.Controls.Panel p) p.Children.Remove(_discoverSearch);
        if (_discoverSearchNote!.Parent is Microsoft.UI.Xaml.Controls.Panel p2) p2.Children.Remove(_discoverSearchNote);
        return Stack(4, _discoverSearch, _discoverSearchNote);
    }

    /// <summary>A Discover row: symbol + name, the rating chip, today's %, "source · sector · Fit: X — why · you hold it", and why.</summary>
    private Button DiscoverRow(JsonNode it)
    {
        var sym = Str(it, "symbol") ?? "";
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 2 };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        top.Children.Add(new TextBlock { Text = sym, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (Str(it, "name") is { Length: > 0 } name && !name.Equals(sym, StringComparison.OrdinalIgnoreCase))
        {
            var n = Muted(name, 14);
            n.TextWrapping = TextWrapping.NoWrap; n.TextTrimming = TextTrimming.CharacterEllipsis; n.MaxWidth = 420; n.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(n);
        }
        var chip = RatingChip(Str(it, "rating") is "Not rated" ? null : Str(it, "rating"));
        if (Str(it, "ratingWhy") is { Length: > 0 } rw) ToolTipService.SetToolTip(chip, rw);
        top.Children.Add(chip);
        text.Children.Add(top);
        var parts = new List<string?> { Str(it, "source"), Str(it, "sector") };
        if (Str(it, "fit") is { Length: > 0 } fit) parts.Add("Fit: " + fit + (Str(it, "fitWhy") is { Length: > 0 } fw ? " — " + fw : ""));
        if (Flag(it, "held")) parts.Add("you hold it");
        var line = Muted(string.Join(" · ", parts.Where(s => !string.IsNullOrEmpty(s))), 12);
        text.Children.Add(line);
        if (Str(it, "why") is { Length: > 0 } why) text.Children.Add(TickerText.Tick(Body(why, 13)));
        g.Children.Add(text);
        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        if (D(it, "last") is { } last) right.Children.Add(NumCell(Money(last), size: 15));
        right.Children.Add(NumCell(D(it, "changePct") is { } pc ? PctA(pc) : "--", UpDown(D(it, "changePct")), 13));
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        var b = new Button
        {
            Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 8, 12, 8), Background = Res("PanelBackground"), BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Res("PanelBorder"),
        };
        AutomationProperties.SetName(b, $"{sym}, {Str(it, "rating") ?? "not rated"}");
        var path = Str(it, "path") is { Length: > 0 } pp ? pp : $"/api/stocks/discover/{Enc(sym)}";
        b.Click += (_, _) => OpenDrill(path);
        return b;
    }

    private async Task RefreshDiscoverAsync()
    {
        try
        {
            var (code, body) = await Client.PostOnceAsync("/api/stocks/discover/refresh", new JsonObject { ["device"] = "desk" }, TimeSpan.FromSeconds(20));
            if (code is >= 200 and < 300) Desk.Say(Str(body, "message") ?? "Finding new ideas on the kiosk…");
            else Desk.Say("Refresh ideas: " + (Str(body, "error") ?? (code == 404 ? "this kiosk needs an update" : $"the kiosk refused it ({code})")), error: true);
        }
        catch (Exception ex) when (ex is KioskOfflineException or TimeoutException or InvalidOperationException or UnauthorizedAccessException)
        {
            Desk.Say("Refresh ideas: " + (ex is KioskOfflineException ? "the kiosk is out of reach" : ex.Message), error: true);
        }
        await LoadDiscoverAsync();
    }

    // ---- The drill document's "chart" block (the Discover stock page) ----

    /// <summary>The chosen range per symbol, kept while the document reloads (research polling, actions).</summary>
    private readonly Dictionary<string, string> _drillChartRange = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Recent chart answers per symbol + range, so a reload redraws at once instead of flashing "Loading".</summary>
    private readonly Dictionary<string, (DateTime At, JsonNode? Doc)> _drillChartCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Range chips over a price chart from <c>/api/stocks/chart/{symbol}?range=</c>, with "Range: +x.xx% (+$y)".</summary>
    private UIElement DrillChart(JsonObject b)
    {
        var sym = S(b["symbol"]);
        var ranges = (b["ranges"] as JsonArray ?? []).Select(S).Where(r => r.Length > 0).ToList();
        if (ranges.Count == 0) ranges = ["1D", "1M", "6M", "YTD", "1Y", "5Y"];
        var start = _drillChartRange.TryGetValue(sym, out var kept) && ranges.Contains(kept) ? kept : S(b["range"]) is { Length: > 0 } r0 && ranges.Contains(r0) ? r0 : ranges[Math.Min(ranges.Count - 1, 4)];
        double? cost = b["cost"] is JsonValue cv && cv.TryGetValue<double>(out var c) ? c : null;
        var host = new Grid { Height = 260 };
        var labels = Muted("", 12);
        var sp = new StackPanel { Spacing = 8 };
        sp.Children.Add(Tabs(ranges, start, label =>
        {
            _drillChartRange[sym] = label;
            _ = LoadDrillChartAsync(sym, label, host, labels, cost);
        }));
        sp.Children.Add(host);
        sp.Children.Add(labels);
        if (sym.Length == 0) { labels.Text = "No symbol for this chart."; return sp; }
        if (_drillChartCache.TryGetValue(sym + "|" + start, out var hit) && DateTime.Now - hit.At < TimeSpan.FromMinutes(2)) ShowDrillChart(hit.Doc, null, start, host, labels, cost);
        else _ = LoadDrillChartAsync(sym, start, host, labels, cost);
        return sp;
    }

    private async Task LoadDrillChartAsync(string sym, string label, Grid host, TextBlock labels, double? cost)
    {
        if (host.Children.Count == 0)
        {
            var wait = Muted("Loading the chart…", 13);
            wait.HorizontalAlignment = HorizontalAlignment.Center; wait.VerticalAlignment = VerticalAlignment.Center;
            host.Children.Add(wait);
        }
        JsonNode? doc = null;
        string? problem = null;
        try { doc = await Client.GetJsonAsync($"/api/stocks/chart/{Enc(sym)}?range={label.ToLowerInvariant()}"); }
        catch (Exception ex) when (ex is InvalidOperationException or KioskOfflineException or UnauthorizedAccessException or System.Text.Json.JsonException) { problem = ex is KioskOfflineException ? "Kiosk out of reach, and this range hasn't been saved on this PC." : ex.Message; }
        // Another range was picked meanwhile: that one draws.
        if ((_drillChartRange.TryGetValue(sym, out var now) ? now : label) != label) return;
        if (doc is not null) _drillChartCache[sym + "|" + label] = (DateTime.Now, doc);
        ShowDrillChart(doc, problem, label, host, labels, cost);
    }

    private static void ShowDrillChart(JsonNode? c, string? problem, string label, Grid host, TextBlock labels, double? cost)
    {
        var range = label.ToLowerInvariant();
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
        var baseline = range == "1d" ? D(c, "prevClose") : null;
        host.Children.Add(PriceChart(points, 260, baseline, cost, range));
        var first = baseline ?? points[0].P;
        var move = points[^1].P - first;
        var pct = first != 0 ? move / first * 100 : (double?)null;
        string When(string t) => DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? (range == "1d" ? d.ToString("h:mm tt", Us) : d.ToString("MMM d, yyyy", Us)) : t;
        labels.Text = $"Range: {(pct is { } p ? Pct(p) : "--")} ({(move >= 0 ? "+" : "-")}{Money(Math.Abs(move))})  ·  {When(points[0].T)} – {When(points[^1].T)}  ·  low {Money(points.Min(x => x.P))}  ·  high {Money(points.Max(x => x.P))}";
        labels.Foreground = Res(move > 0 ? "OkBrush" : move < 0 ? "AlertBrush" : "MutedText");
    }
}
