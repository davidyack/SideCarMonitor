using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Services;
using SideCarTasks;

namespace SideCarMonitor.Controls;

/// <summary>
/// Stocks › Discover on the kiosk: a search box (ticker or company name, results as you type; a tap or Enter opens the
/// stock's page, the <see cref="StocksDrilldowns"/> document /api/stocks/discover/{symbol}), then "Worth a look" (stocks
/// you don't own: the daily AI picks and the weekly pitches' runners-up, with Refresh ideas), your watchlist and what you
/// looked at recently — each row with the SideCar Rating, today's move and how it fits you. The lists refresh in place,
/// so a background update never wipes the search box.
/// </summary>
public sealed partial class StocksPage
{
    public StocksDiscover? Discover { get; set; }
    public StockRatings? Ratings { get; set; }

    private string _discoverQuery = "";
    private StackPanel? _discoverLists;
    private int _discoverLoad;
    private string? _discoverNote;

    private static string DiscoverPath(string symbol) => "/api/stocks/discover/" + Uri.EscapeDataString(StockMath.NormalizeSymbol(symbol));

    private void RenderDiscoverTab()
    {
        var p = new StackPanel { Spacing = 10 };
        p.Children.Add(PanelTitle("Find a stock"));
        var box = Box("Ticker or company name, e.g. NVDA or nvidia", _discoverQuery);
        var results = new StackPanel { Spacing = 6 };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        var searchId = 0;
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            var q = box.Text.Trim();
            var id = ++searchId;
            if (q.Length < 1 || _svc?.HasToken != true) { results.Children.Clear(); return; }
            IReadOnlyList<Tradier.Security> found;
            try { found = await Task.Run(() => _svc.Client.FindAsync(q, 8)); }
            catch (Tradier.TradierException) { return; }
            if (id != searchId) return;
            results.Children.Clear();
            foreach (var s in found)
            {
                var rating = Ratings?.Summary(s.Symbol) is { } e && StockRating.Rank(e.Rating) >= 0 ? " · " + e.Rating : "";
                results.Children.Add(Wide(Btn("", $"{s.Symbol} · {s.Description}{rating}", "PanelBorder", () => OpenDrill(DiscoverPath(s.Symbol)))));
            }
            if (found.Count == 0) results.Children.Add(Caption($"Nothing matches “{q}”.", "MutedText"));
        };
        box.TextChanged += (_, _) => { _discoverQuery = box.Text; timer.Stop(); timer.Start(); };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            var q = StockMath.NormalizeSymbol(box.Text.Trim());
            if (StockImportReview.IsValidSymbol(q) && q.Length <= 6 && !q.Contains(' ')) { e.Handled = true; OpenDrill(DiscoverPath(q)); }
        };
        p.Children.Add(box);
        p.Children.Add(results);
        p.Children.Add(Caption("Opens its page: price and chart, the SideCar Rating with factor grades against its sector, how it fits you, key data, filings and the analyst's view.", "MutedText"));
        _body.Children.Add(Panel(p));
        if (_discoverQuery.Length > 0) timer.Start();

        _discoverLists = new StackPanel { Spacing = Res<double>("Gap") };
        _discoverLists.Children.Add(Panel(Caption(Discover is null ? "Discover needs Stocks on the kiosk." : "Loading ideas…", "MutedText")));
        _body.Children.Add(_discoverLists);
        _ = LoadDiscoverAsync();
    }

    /// <summary>Redraws just the Discover lists (keeps the search box and what's typed in it).</summary>
    private bool RefreshDiscoverLists()
    {
        if (_view != View.Overview || _tab != Tab.Discover || _discoverLists is null) return false;
        _ = LoadDiscoverAsync();
        return true;
    }

    private async Task LoadDiscoverAsync()
    {
        if (Discover is not { } d) return;
        var n = ++_discoverLoad;
        JsonObject j;
        try { j = await Task.Run(d.ToJsonAsync); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { j = new JsonObject { ["error"] = ex.Message }; }
        if (n != _discoverLoad || _discoverLists is not { } host || _view != View.Overview || _tab != Tab.Discover) return;
        host.Children.Clear();
        if (_discoverNote is { } note) { host.Children.Add(Panel(Caption(note, "AccentText"))); _discoverNote = null; }

        var worth = new StackPanel { Spacing = 8 };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(PanelTitle("Worth a look"));
        if (j["canRefresh"]?.GetValue<bool>() == true)
        {
            var refresh = Btn("", "Refresh ideas", "PanelBorder", () =>
            {
                _discoverNote = d.RefreshNow() ?? "Looking for ideas… (a few minutes; this list updates when they're in)";
                RefreshDiscoverLists();
            });
            Grid.SetColumn(refresh, 1);
            head.Children.Add(refresh);
        }
        worth.Children.Add(head);
        worth.Children.Add(Caption(Str(j["about"]), "MutedText"));
        if (Str(j["refreshNote"]) is { Length: > 0 } rn) worth.Children.Add(Caption(rn, j["writing"]?.GetValue<bool>() == true ? "AccentText" : "MutedText"));
        if (Str(j["picksAt"]) is { Length: > 0 } pa && DateTime.TryParse(pa, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at))
            worth.Children.Add(Caption("AI picks from " + at.ToString(at.Date == DateTime.Today ? "h:mm tt" : "ddd MMM d", CultureInfo.InvariantCulture), "MutedText"));
        var items = j["worth"] as JsonArray ?? [];
        if (items.Count == 0) worth.Children.Add(Caption("No ideas yet: they come after the close on weekdays (or tap Refresh ideas), and from the weekly pitches' runners-up.", "MutedText"));
        foreach (var it in items) if (it is JsonObject o) worth.Children.Add(DiscoverRow(o));
        host.Children.Add(Panel(worth));

        foreach (var (key, title, empty) in new[] { ("watch", "Your watchlist", "Add names from a stock's page (Add to watchlist). They also feed the cash-secured put ideas."), ("recent", "Recently viewed", "") })
        {
            var list = j[key] as JsonArray ?? [];
            if (list.Count == 0 && empty.Length == 0) continue;
            var s = new StackPanel { Spacing = 8 };
            s.Children.Add(PanelTitle(title));
            if (list.Count == 0) s.Children.Add(Caption(empty, "MutedText"));
            foreach (var it in list) if (it is JsonObject o) s.Children.Add(DiscoverRow(o));
            host.Children.Add(Panel(s));
        }
        if (Str(j["error"]) is { Length: > 0 } err) host.Children.Add(Panel(Caption(err, "TileAmber")));
    }

    private static string RatingBrush(string? rating) => StockRating.Tone(rating) switch { "up" => "TileEmerald", "down" => "TileCrimson", _ => "PanelBorder" };

    /// <summary>One stock: symbol and name, the rating chip, today's move; source, sector and fit; the why. Tap = its page.</summary>
    private Button DiscoverRow(JsonObject o)
    {
        var sym = Str(o["symbol"]);
        var g = new Grid { ColumnSpacing = 12 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { Spacing = 2 };
        var title = new TextBlock { FontSize = Font("FontBody"), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) };
        title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = sym, FontWeight = FontWeights.SemiBold });
        if (Str(o["name"]) is { Length: > 0 } nm) title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "  " + nm, Foreground = Res<Brush>("MutedText") });
        left.Children.Add(title);
        var meta = new List<string> { Str(o["source"]) };
        if (Str(o["sector"]) is { Length: > 0 } sec) meta.Add(sec);
        if (Str(o["fit"]) is { Length: > 0 } fit) meta.Add($"Fit: {fit}" + (Str(o["fitWhy"]) is { Length: > 0 } fw ? " — " + fw : ""));
        if (o["held"]?.GetValue<bool>() == true) meta.Add("you hold it");
        left.Children.Add(Caption(string.Join(" · ", meta.Where(x => x.Length > 0)), Str(o["fit"]) == "Poor" ? "TileAmber" : "MutedText"));
        if (Str(o["why"]) is { Length: > 0 } why) left.Children.Add(Caption(why, "MutedText"));
        g.Children.Add(left);
        var rating = Str(o["rating"]);
        var chip = Chip(rating.Length > 0 ? rating : "Not rated yet", RatingBrush(rating));
        Grid.SetColumn(chip, 1);
        g.Children.Add(chip);
        var pct = o["changePct"] is JsonValue pv && pv.TryGetValue<decimal>(out var p) ? p : (decimal?)null;
        var move = new TextBlock
        {
            Text = pct is { } x ? x.ToString("+0.00;-0.00", CultureInfo.InvariantCulture) + "%" : "--", FontSize = Font("FontBody"),
            Foreground = pct is { } y ? ChangeBrush(y) : Res<Brush>("MutedText"), VerticalAlignment = VerticalAlignment.Center, MinWidth = Font("FontBody") * 4,
            TextAlignment = TextAlignment.Right,
        };
        Grid.SetColumn(move, 2);
        g.Children.Add(move);
        var b = new Button
        {
            Content = g, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = Res<double>("TouchTarget"), Padding = Res<Thickness>("PanelPadding"), CornerRadius = Res<CornerRadius>("SmallCorner"),
            Background = Res<Brush>("PanelBorder") is SolidColorBrush pb ? new SolidColorBrush(pb.Color) { Opacity = 0.45 } : null,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, $"{sym} {rating}");
        b.Click += (_, _) => OpenDrill(DiscoverPath(sym));
        return b;
    }

    /// <summary>The rating chip for a holding row / detail (null when it isn't rated).</summary>
    private Border? RatingChip(string symbol, bool withScore = false)
    {
        if (Ratings?.Summary(symbol) is not { } e || StockRating.Rank(e.Rating) < 0) return null;
        return Chip(e.Rating + (withScore && e.Score is { } s ? $" · {s:0}" : ""), RatingBrush(e.Rating));
    }
}
