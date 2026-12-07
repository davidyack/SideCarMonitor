using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Services;
using SideCarTasks;

namespace SideCarMonitor.Controls;

/// <summary>
/// Tap-a-ticker on the kiosk: text with stock tickers as accent-coloured links (rule: <see cref="TickerLinks.Find"/>,
/// known set from <see cref="TickerBriefs.KnownSymbols"/>); a tap opens a touch-sized card (name, price and day change,
/// description, sector · market cap · P/E · yield, 52-week range, next earnings, "You hold it") with Open in Stocks,
/// Scenarios and Ask. Use <see cref="Set"/> / <see cref="AddText"/> from code, or <c>local:TickerText.Text</c> in XAML.
/// </summary>
public sealed class TickerText
{
    private TickerText() { }

    /// <summary>The service answering the cards (set by the window once Stocks is up; null = plain text).</summary>
    public static TickerBriefs? Briefs { get; set; }
    /// <summary>Open the holding in Stocks (symbol, portfolio id).</summary>
    public static Action<string, string>? OpenInStocks { get; set; }
    /// <summary>Open Scenarios for a held symbol (symbol, portfolio id).</summary>
    public static Action<string, string>? OpenScenarios { get; set; }
    /// <summary>Open the chat with this text in the box.</summary>
    public static Action<string>? Ask { get; set; }

    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private static T Res<T>(string key) => (T)Application.Current.Resources[key];
    private static double Font(string key) => Res<double>(key);

    // ---- XAML: local:TickerText.Text="{x:Bind Text, Mode=OneWay}" on a TextBlock ----

    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(TickerText), new PropertyMetadata(null, (d, e) => { if (d is TextBlock tb) Set(tb, e.NewValue as string ?? ""); }));

    public static string GetText(DependencyObject o) => (string)o.GetValue(TextProperty);
    public static void SetText(DependencyObject o, string value) => o.SetValue(TextProperty, value);

    /// <summary>Replaces the TextBlock's content with this text, tickers as links.</summary>
    public static void Set(TextBlock tb, string text)
    {
        tb.Inlines.Clear();
        AddText(tb, tb.Inlines, text);
    }

    /// <summary>A wrapping TextBlock with this text, tickers as links.</summary>
    public static TextBlock Block(string text, double? size = null, Brush? foreground = null, bool selectable = true)
    {
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = selectable };
        if (size is { } s) tb.FontSize = s;
        if (foreground is not null) tb.Foreground = foreground;
        Set(tb, text);
        return tb;
    }

    /// <summary>Appends <paramref name="text"/> to <paramref name="target"/> (the TextBlock's own inlines, or a Bold/Span
    /// inside it), with tickers as links whose card opens on <paramref name="anchor"/>.</summary>
    public static void AddText(TextBlock anchor, InlineCollection target, string text, Brush? foreground = null)
    {
        var spans = Briefs is { } b ? TickerLinks.Find(text, b.KnownSymbols()) : [];
        var at = 0;
        foreach (var s in spans)
        {
            if (s.Start > at) target.Add(new Run { Text = text[at..s.Start] });
            var link = new Hyperlink { Foreground = Res<Brush>("AccentText") };
            link.Inlines.Add(new Run { Text = text.Substring(s.Start, s.Length) });
            var symbol = s.Symbol;
            link.Click += (_, _) => ShowCard(anchor, symbol);
            target.Add(link);
            at = s.Start + s.Length;
        }
        if (at < text.Length) target.Add(new Run { Text = text[at..] });
    }

    // ---- The card ----

    public static void ShowCard(FrameworkElement anchor, string symbol)
    {
        if (Briefs is not { } briefs || anchor.XamlRoot is null) return;
        var touch = Res<double>("TouchTarget");
        var body = new StackPanel { Spacing = 10, Width = Math.Min(touch * 10, anchor.XamlRoot.Size.Width - touch) };
        body.Children.Add(new TextBlock { Text = symbol, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold });
        body.Children.Add(new ProgressRing { IsActive = true, Width = touch * 0.6, Height = touch * 0.6, HorizontalAlignment = HorizontalAlignment.Left });
        var presenter = new Style(typeof(FlyoutPresenter));
        presenter.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 4000.0));
        presenter.Setters.Add(new Setter(Control.BackgroundProperty, Res<Brush>("PanelBackground")));
        presenter.Setters.Add(new Setter(Control.BorderBrushProperty, Res<Brush>("PanelBorder")));
        presenter.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(touch * 0.4)));
        var flyout = new Flyout { Content = body, FlyoutPresenterStyle = presenter, Placement = FlyoutPlacementMode.Auto };
        flyout.ShowAt(anchor);
        var dq = anchor.DispatcherQueue;
        _ = Task.Run(async () =>
        {
            JsonObject? brief = null;
            string? error = null;
            try { brief = await briefs.BriefAsync(symbol); }
            catch (Exception ex) when (ex is Tradier.TradierException or IOException or HttpRequestException or InvalidOperationException or TaskCanceledException) { error = "Couldn't look that up right now."; }
            dq.TryEnqueue(() => Fill(body, symbol, brief, error, flyout));
        });
    }

    private static string? S(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
    private static decimal? D(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : o[k] is JsonValue v2 && v2.TryGetValue<double>(out var f) ? (decimal)f : null;

    private static void Fill(StackPanel body, string symbol, JsonObject? b, string? error, Flyout flyout)
    {
        body.Children.Clear();
        var touch = Res<double>("TouchTarget");
        var caption = Font("FontCaption");
        TextBlock Line(string text, Brush? brush = null, double? size = null) =>
            new() { Text = text, FontSize = size ?? caption, TextWrapping = TextWrapping.Wrap, Foreground = brush ?? Res<Brush>("MutedText") };

        if (b is null || b["ok"]?.GetValue<bool>() != true)
        {
            body.Children.Add(new TextBlock { Text = symbol, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold });
            body.Children.Add(Line(error ?? (b is not null ? S(b, "error") : null) ?? $"Not found: {symbol}."));
            return;
        }
        var name = S(b, "name") ?? symbol;
        var head = new TextBlock { FontSize = Font("FontBody"), TextWrapping = TextWrapping.Wrap };
        head.Inlines.Add(new Run { Text = symbol, FontWeight = FontWeights.SemiBold });
        if (!name.Equals(symbol, StringComparison.OrdinalIgnoreCase)) head.Inlines.Add(new Run { Text = "  " + name });
        body.Children.Add(head);

        var price = D(b, "price");
        var chg = D(b, "change");
        var pct = D(b, "changePct");
        if (price is { } p)
        {
            var row = new TextBlock { FontSize = Font("FontBody"), TextWrapping = TextWrapping.Wrap };
            row.Inlines.Add(new Run { Text = p.ToString(p < 1 ? "$0.0000" : "$#,0.00", Us), FontWeight = FontWeights.SemiBold });
            if (chg is not null || pct is not null)
            {
                var up = (pct ?? chg) > 0;
                var down = (pct ?? chg) < 0;
                var arrow = up ? "▲" : down ? "▼" : "";
                var text = $"   {arrow} {(chg is { } c ? c.ToString("+#,0.00;-#,0.00;0.00", Us) : "")}{(pct is { } pc ? $" ({pc.ToString("+0.00;-0.00;0.00", Us)}%)" : "")}";
                row.Inlines.Add(new Run { Text = text, Foreground = Res<Brush>(up ? "OkBrush" : down ? "AlertBrush" : "MutedText") });
            }
            body.Children.Add(row);
        }
        var typeLabel = S(b, "type") switch { "etf" => "ETF", "fund" => "Fund", "index" => "Index", _ => "Stock" };
        var marketText = S(b, "market") switch { "open" => "Market open", "premarket" => "Pre-market", "postmarket" => "After hours", "closed" => "Market closed", _ => null };
        body.Children.Add(Line(string.Join(" · ", new[] { typeLabel, S(b, "exchange"), marketText }.Where(x => x is { Length: > 0 }))));
        if (S(b, "description") is { } desc) body.Children.Add(new TextBlock { Text = desc, FontSize = caption, TextWrapping = TextWrapping.Wrap });

        var facts = new List<string>();
        if (S(b, "sector") is { } sec) facts.Add(S(b, "theme") is { } th && th != sec ? $"{sec} ({th})" : sec);
        if (S(b, "marketCapText") is { } cap) facts.Add($"{cap} market cap");
        if (D(b, "pe") is { } pe) facts.Add($"P/E {pe.ToString("0.0", Us)}");
        if (D(b, "dividendYield") is { } y) facts.Add($"Yield {y.ToString("0.00", Us)}%");
        if (facts.Count > 0) body.Children.Add(Line(string.Join(" · ", facts)));

        if (D(b, "week52Low") is { } lo && D(b, "week52High") is { } hi && hi > lo)
        {
            var pos = b["rangePos"] is JsonValue rv && rv.TryGetValue<double>(out var rp) ? rp : 0.5;
            var range = new Grid { ColumnSpacing = 10 };
            range.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            range.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            range.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var l = Line(lo.ToString("$#,0.00", Us)); l.VerticalAlignment = VerticalAlignment.Center;
            var h = Line(hi.ToString("$#,0.00", Us)); h.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(h, 2);
            var bar = new Grid { Height = touch * 0.25, VerticalAlignment = VerticalAlignment.Center };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(pos, 0.0001), GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - pos, 0.0001), GridUnitType.Star) });
            var track = new Border { Background = Res<Brush>("PanelBorder"), CornerRadius = new CornerRadius(3), Height = touch * 0.1, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumnSpan(track, 2);
            bar.Children.Add(track);
            var marker = new Border { Background = Res<Brush>("AccentText"), Width = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-2, 0, 0, 0) };
            Grid.SetColumn(marker, 1);
            bar.Children.Add(marker);
            Grid.SetColumn(bar, 1);
            range.Children.Add(l);
            range.Children.Add(bar);
            range.Children.Add(h);
            body.Children.Add(Line("52-week range"));
            body.Children.Add(range);
        }
        var dates = new List<string>();
        if (S(b, "nextEarnings") is { } ne && DateOnly.TryParse(ne, Us, DateTimeStyles.None, out var nd)) dates.Add($"Next earnings {nd.ToString("ddd MMM d", Us)}");
        if (S(b, "nextExDate") is { } nx && DateOnly.TryParse(nx, Us, DateTimeStyles.None, out var xd)) dates.Add($"Ex-dividend {xd.ToString("MMM d", Us)}");
        if (dates.Count > 0) body.Children.Add(Line(string.Join(" · ", dates)));

        var held = b["held"] as JsonObject;
        string? pid = held is null ? null : S(held, "portfolioId");
        if (held is not null)
        {
            var parts = new List<string>();
            if (D(held, "shares") is { } sh) parts.Add($"{sh.ToString("#,0.####", Us)} shares" + (D(held, "inAccounts") is { } n && n > 1 ? $" in {n:0} accounts" : ""));
            if (D(held, "weightPct") is { } w) parts.Add($"{w.ToString("0.#", Us)}% of everything");
            if (D(held, "gainPct") is { } g) parts.Add($"{g.ToString("+0.#;-0.#;0", Us)}% gain");
            var mon = held["monitored"] is JsonValue mv && mv.TryGetValue<bool>(out var m) && m;
            var line = new TextBlock { FontSize = caption, TextWrapping = TextWrapping.Wrap };
            line.Inlines.Add(new Run { Text = "You hold it: ", FontWeight = FontWeights.SemiBold });
            line.Inlines.Add(new Run { Text = string.Join(" · ", parts) });
            if (mon) line.Inlines.Add(new Run { Text = " · ◉ monitored", Foreground = Res<Brush>("AccentText") });
            body.Children.Add(line);
        }
        if (S(b, "problem") is { } prob) body.Children.Add(Line(prob, Res<Brush>("TileAmber")));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        Button Btn(string text, string brush, Action click)
        {
            var btn = new Button
            {
                Content = text, FontSize = caption, MinHeight = touch, Padding = new Thickness(16, 6, 16, 6),
                CornerRadius = Res<CornerRadius>("SmallCorner"), Background = Res<Brush>(brush), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            };
            btn.Click += (_, _) => { flyout.Hide(); click(); };
            return btn;
        }
        if (pid is not null && OpenInStocks is { } open) buttons.Children.Add(Btn("Open in Stocks", "TileCobalt", () => open(symbol, pid)));
        if (pid is not null && b["canScenarios"]?.GetValue<bool>() == true && OpenScenarios is { } scen) buttons.Children.Add(Btn("Scenarios", "TileSteel", () => scen(symbol, pid)));
        if (Ask is { } ask) buttons.Children.Add(Btn("Ask", "TileTeal", () => ask($"Tell me about {symbol}")));
        if (buttons.Children.Count > 0) body.Children.Add(new ScrollViewer { Content = buttons, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled });
    }
}
