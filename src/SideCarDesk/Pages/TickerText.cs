using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using SideCarDesk.Services;
using SideCarTasks;

namespace SideCarDesk.Pages;

/// <summary>
/// Tap-a-ticker on the desk: text with stock tickers as accent-coloured links (rule: <see cref="TickerLinks.Find"/>, the
/// bare-word set from the kiosk's <c>GET /api/stocks/symbols</c>, read cache, refreshed every 10 minutes); a click opens
/// a Flyout card from <c>GET /api/stocks/brief/{symbol}</c> (read cache: the last card shows when the kiosk is out of
/// reach) with the SideCar Rating, Open in Stocks, Full page (the Discover page), Scenarios (held) and Ask.
/// </summary>
internal static class TickerText
{
    /// <summary>The desk services (set by the window once paired; null = plain text).</summary>
    public static Desk? Desk { get; set; }
    /// <summary>Open a symbol on the Stocks page (symbol, portfolio id or null).</summary>
    public static Action<string, string?>? OpenInStocks { get; set; }
    /// <summary>Open Scenarios for a held symbol (symbol, portfolio id).</summary>
    public static Action<string, string>? OpenScenarios { get; set; }
    /// <summary>Open a stock's Discover page (the brief's <c>discoverPath</c>).</summary>
    public static Action<string>? OpenDiscover { get; set; }

    private static IReadOnlyList<string> s_known = [];
    private static DateTime s_knownAt = DateTime.MinValue;
    private static bool s_loading;
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>The bare-word ticker set (empty until the first answer; a refresh starts in the background when stale).</summary>
    public static IReadOnlyList<string> Known
    {
        get
        {
            if (DateTime.Now - s_knownAt > TimeSpan.FromMinutes(10)) _ = RefreshKnownAsync();
            return s_known;
        }
    }

    /// <summary>Reloads the known set now (Stocks loaded, after pairing).</summary>
    public static async Task RefreshKnownAsync()
    {
        if (Desk is not { } desk || s_loading) return;
        s_loading = true;
        try
        {
            var j = await desk.Client.GetJsonAsync("/api/stocks/symbols");
            if (j?["symbols"] is JsonArray a)
                s_known = a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList();
            s_knownAt = DateTime.Now;
        }
        catch (Exception ex) when (ex is KioskOfflineException or InvalidOperationException or System.Text.Json.JsonException or HttpRequestException or UnauthorizedAccessException)
        {
            s_knownAt = DateTime.Now.AddMinutes(-8); // try again in about 2 minutes
        }
        finally { s_loading = false; }
    }

    /// <summary>Replaces the TextBlock's content with this text, tickers as links.</summary>
    public static void Set(TextBlock tb, string text)
    {
        tb.Inlines.Clear();
        AddText(tb, tb.Inlines, text);
    }

    /// <summary>Rebuilds a TextBlock's own text with tickers as links (keeps its font, colour and wrapping).</summary>
    public static TextBlock Tick(TextBlock tb)
    {
        Set(tb, tb.Text);
        return tb;
    }

    /// <summary>A wrapping, selectable TextBlock with this text, tickers as links.</summary>
    public static TextBlock Block(string text, double size = 14, Brush? foreground = null)
    {
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = size };
        if (foreground is not null) tb.Foreground = foreground;
        Set(tb, text);
        return tb;
    }

    /// <summary>Appends <paramref name="text"/> to <paramref name="target"/> (the TextBlock's inlines or a Span inside it),
    /// tickers as links whose card opens on <paramref name="anchor"/>.</summary>
    public static void AddText(TextBlock anchor, InlineCollection target, string text)
    {
        var spans = Desk is null ? [] : TickerLinks.Find(text, Known);
        var at = 0;
        foreach (var s in spans)
        {
            if (s.Start > at) target.Add(new Run { Text = text[at..s.Start] });
            var link = new Hyperlink { Foreground = Res("AccentText"), UnderlineStyle = UnderlineStyle.Single };
            link.Inlines.Add(new Run { Text = text.Substring(s.Start, s.Length) });
            var symbol = s.Symbol;
            ToolTipService.SetToolTip(link, $"{symbol}: click for a quick look");
            link.Click += (_, _) => ShowCard(anchor, symbol);
            target.Add(link);
            at = s.Start + s.Length;
        }
        if (at < text.Length) target.Add(new Run { Text = text[at..] });
    }

    // ---- The card ----

    public static void ShowCard(FrameworkElement anchor, string symbol)
    {
        if (Desk is not { } desk || anchor.XamlRoot is null) return;
        var body = new StackPanel { Spacing = 8, Width = 380 };
        body.Children.Add(new TextBlock { Text = symbol, FontSize = 16, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Left });
        var presenter = new Style(typeof(FlyoutPresenter));
        presenter.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 600.0));
        presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(16)));
        var flyout = new Flyout { Content = body, FlyoutPresenterStyle = presenter, Placement = FlyoutPlacementMode.Auto };
        flyout.ShowAt(anchor);
        _ = LoadAsync();

        async Task LoadAsync()
        {
            JsonNode? b = null;
            string? error = null;
            try { b = await desk.Client.GetJsonAsync($"/api/stocks/brief/{Uri.EscapeDataString(symbol)}"); }
            catch (KioskOfflineException) { error = "Kiosk out of reach, and there's no saved card for this one."; }
            catch (Exception ex) when (ex is InvalidOperationException or System.Text.Json.JsonException or HttpRequestException or UnauthorizedAccessException) { error = ex.Message; }
            var offline = desk.Client.Link == Link.Offline;
            Fill(body, symbol, b as JsonObject, error, offline, flyout);
        }
    }

    private static string? S(JsonNode? o, string k) => o?[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
    private static decimal? D(JsonNode? o, string k) => o?[k] is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : o?[k] is JsonValue v2 && v2.TryGetValue<double>(out var f) ? (decimal)f : null;

    private static void Fill(StackPanel body, string symbol, JsonObject? b, string? error, bool offline, Flyout flyout)
    {
        body.Children.Clear();
        TextBlock Line(string text, string brush = "MutedText", double size = 13) =>
            new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = Res(brush) };
        if (b is null || b["ok"]?.GetValue<bool>() != true)
        {
            body.Children.Add(new TextBlock { Text = symbol, FontSize = 16, FontWeight = FontWeights.SemiBold });
            body.Children.Add(Line(error ?? S(b, "error") ?? $"Not found: {symbol}."));
            return;
        }
        var name = S(b, "name") ?? symbol;
        var head = new TextBlock { FontSize = 16, TextWrapping = TextWrapping.Wrap };
        head.Inlines.Add(new Run { Text = symbol, FontWeight = FontWeights.SemiBold });
        if (!name.Equals(symbol, StringComparison.OrdinalIgnoreCase)) head.Inlines.Add(new Run { Text = "  " + name });
        body.Children.Add(head);
        if (D(b, "price") is { } p)
        {
            var chg = D(b, "change");
            var pct = D(b, "changePct");
            var row = new TextBlock { FontSize = 18, TextWrapping = TextWrapping.Wrap };
            row.Inlines.Add(new Run { Text = p.ToString(p < 1 ? "$0.0000" : "$#,0.00", Us), FontWeight = FontWeights.SemiBold });
            var dir = pct ?? chg;
            var arrow = dir > 0 ? "▲" : dir < 0 ? "▼" : "";
            if (chg is not null || pct is not null)
                row.Inlines.Add(new Run
                {
                    Text = $"   {arrow} {(chg is { } c ? c.ToString("+#,0.00;-#,0.00;0.00", Us) : "")}{(pct is { } pc ? $" ({pc.ToString("+0.00;-0.00;0.00", Us)}%)" : "")}",
                    Foreground = Res(dir > 0 ? "OkBrush" : dir < 0 ? "AlertBrush" : "MutedText"), FontSize = 15,
                });
            body.Children.Add(row);
        }
        var typeLabel = S(b, "type") switch { "etf" => "ETF", "fund" => "Fund", "index" => "Index", _ => "Stock" };
        var market = S(b, "market") switch { "open" => "Market open", "premarket" => "Pre-market", "postmarket" => "After hours", "closed" => "Market closed", _ => null };
        body.Children.Add(Line(string.Join(" · ", new[] { typeLabel, S(b, "exchange"), market, offline ? "saved card (kiosk out of reach)" : null }.Where(x => x is { Length: > 0 })), offline ? "WarnBrush" : "MutedText"));
        if (S(b, "description") is { } desc) body.Children.Add(new TextBlock { Text = desc, FontSize = 13, TextWrapping = TextWrapping.Wrap });

        // The SideCar Rating: a chip (green Buy, red Sell, neutral otherwise) and its one-line why.
        if (S(b, "rating") is { } rating)
        {
            var chip = new Border
            {
                Background = Res(StocksPage.RatingBrush(rating)), CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 1, 7, 2), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = rating == "Not rated" ? "Not rated yet" : rating, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
            };
            var rr = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            rr.Children.Add(new TextBlock { Text = "SideCar Rating", FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            rr.Children.Add(chip);
            body.Children.Add(rr);
            if (S(b, "ratingWhy") is { } rw) body.Children.Add(Line(rw));
        }

        var facts = new List<string>();
        if (S(b, "sector") is { } sec) facts.Add(S(b, "theme") is { } th && th != sec ? $"{sec} ({th})" : sec);
        if (S(b, "marketCapText") is { } cap) facts.Add($"{cap} market cap");
        if (D(b, "pe") is { } pe) facts.Add($"P/E {pe.ToString("0.0", Us)}");
        if (D(b, "dividendYield") is { } y) facts.Add($"Yield {y.ToString("0.00", Us)}%");
        if (facts.Count > 0) body.Children.Add(Line(string.Join(" · ", facts)));

        if (D(b, "week52Low") is { } lo && D(b, "week52High") is { } hi && hi > lo)
        {
            var pos = b["rangePos"] is JsonValue rv && rv.TryGetValue<double>(out var rp) ? rp : 0.5;
            body.Children.Add(Line("52-week range", size: 12));
            var range = new Grid { ColumnSpacing = 8 };
            range.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            range.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            range.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var l = Line(lo.ToString("$#,0.00", Us), size: 12);
            var h = Line(hi.ToString("$#,0.00", Us), size: 12);
            Grid.SetColumn(h, 2);
            var bar = new Grid { Height = 10, VerticalAlignment = VerticalAlignment.Center };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(pos, 0.0001), GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - pos, 0.0001), GridUnitType.Star) });
            var track = new Border { Background = Res("PanelBorder"), Height = 4, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumnSpan(track, 2);
            bar.Children.Add(track);
            var marker = new Border { Background = Res("AccentText"), Width = 3, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-1.5, 0, 0, 0) };
            Grid.SetColumn(marker, 1);
            bar.Children.Add(marker);
            Grid.SetColumn(bar, 1);
            range.Children.Add(l);
            range.Children.Add(bar);
            range.Children.Add(h);
            body.Children.Add(range);
        }
        var dates = new List<string>();
        if (S(b, "nextEarnings") is { } ne && DateOnly.TryParse(ne, Us, DateTimeStyles.None, out var nd)) dates.Add($"Next earnings {nd.ToString("ddd MMM d", Us)}");
        if (S(b, "nextExDate") is { } nx && DateOnly.TryParse(nx, Us, DateTimeStyles.None, out var xd)) dates.Add($"Ex-dividend {xd.ToString("MMM d", Us)}");
        if (dates.Count > 0) body.Children.Add(Line(string.Join(" · ", dates)));

        var held = b["held"] as JsonObject;
        var pid = S(held, "portfolioId");
        if (held is not null)
        {
            var parts = new List<string>();
            if (D(held, "shares") is { } sh) parts.Add($"{sh.ToString("#,0.####", Us)} shares" + (D(held, "inAccounts") is { } n && n > 1 ? $" in {n:0} accounts" : ""));
            if (D(held, "weightPct") is { } w) parts.Add($"{w.ToString("0.#", Us)}% of everything");
            if (D(held, "gainPct") is { } g) parts.Add($"{g.ToString("+0.#;-0.#;0", Us)}% gain");
            var line = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap };
            line.Inlines.Add(new Run { Text = "You hold it: ", FontWeight = FontWeights.SemiBold });
            line.Inlines.Add(new Run { Text = string.Join(" · ", parts) });
            if (held["monitored"] is JsonValue mv && mv.TryGetValue<bool>(out var mon) && mon) line.Inlines.Add(new Run { Text = " · ◉ monitored", Foreground = Res("AccentText") });
            body.Children.Add(line);
        }
        if (S(b, "problem") is { } prob) body.Children.Add(Line(prob, "WarnBrush"));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        Button Btn(string text, Action click, bool accent = false)
        {
            var btn = new Button { Content = text };
            if (accent) btn.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            btn.Click += (_, _) => { flyout.Hide(); click(); };
            return btn;
        }
        if (OpenInStocks is { } open) buttons.Children.Add(Btn("Open in Stocks", () => open(symbol, pid), accent: true));
        if (S(b, "discoverPath") is { } dp && OpenDiscover is { } disc) buttons.Children.Add(Btn("Full page", () => disc(dp)));
        if (pid is not null && b["canScenarios"]?.GetValue<bool>() == true && OpenScenarios is { } scen) buttons.Children.Add(Btn("Scenarios", () => scen(symbol, pid)));
        if (Desk?.AskInChat is { } ask) buttons.Children.Add(Btn("Ask", () => ask($"Tell me about {symbol}")));
        body.Children.Add(buttons);
    }
}
