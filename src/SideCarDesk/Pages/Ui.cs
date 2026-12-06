using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using SideCarDesk.Services;

namespace SideCarDesk.Pages;

/// <summary>Small builders and JSON readers shared by the pages (they build their views in code).</summary>
public static class Ui
{
    // ---- JSON ----
    public static string? Str(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    public static bool Flag(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    public static int Int(JsonNode? n, string key) => n?[key] is JsonValue v ? v.TryGetValue<int>(out var i) ? i : v.TryGetValue<double>(out var d) ? (int)d : 0 : 0;
    public static double Dbl(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;
    public static DateTime? When(JsonNode? n, string key) => Str(n, key) is { } s && DateTime.TryParse(s, out var d) ? d : null;
    public static IEnumerable<JsonNode?> Arr(JsonNode? n, string key) => n?[key] as JsonArray ?? [];

    // ---- Look ----
    public static Brush Res(string key) => (Brush)Application.Current.Resources[key];
    public static Brush White { get; } = new SolidColorBrush(Microsoft.UI.Colors.White);

    /// <summary>The theme's normal text color (use instead of null, which hides the text).</summary>
    public static Brush Text => Res("TextFillColorPrimaryBrush");

    public static Border Card(UIElement child, string? background = null) => new()
    {
        Child = child, Background = Res(background ?? "PanelBackground"), BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(1),
        Padding = new Thickness(16, 12, 16, 12),
    };

    /// <summary>A line of text with an optional smaller, muted (or colored) detail line under it.</summary>
    public static StackPanel Line(string text, string? detail = null, string? detailBrush = null, double size = 15)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = size });
        if (!string.IsNullOrWhiteSpace(detail))
            sp.Children.Add(new TextBlock { Text = detail, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Res(detailBrush ?? "MutedText") });
        return sp;
    }

    public static TextBlock Muted(string text, double size = 14) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Res("MutedText"), FontSize = size };

    public static TextBlock Heading(string text, double size = 20) => new() { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };

    public static TextBlock Body(string text, double size = 15) => new() { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = size };

    public static Button Btn(string text, Action onClick, string? glyph = null, bool accent = false, string? background = null)
    {
        var b = new Button { Content = glyph is null ? text : IconText(glyph, text) };
        if (accent) b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        if (background is not null) { b.Background = Res(background); b.Foreground = White; }
        b.Click += (_, _) => onClick();
        return b;
    }

    /// <summary>A button whose async work disables it until done.</summary>
    public static Button Btn(string text, Func<Task> onClick, string? glyph = null, bool accent = false, string? background = null)
    {
        Button b = null!;
        b = Btn(text, (Action)(async () =>
        {
            b.IsEnabled = false;
            try { await onClick(); }
            catch (Exception ex) { ReportError(ex); }
            finally { b.IsEnabled = true; }
        }), glyph, accent, background);
        return b;
    }

    /// <summary>Where a button's unexpected exception is shown (the window sets it to an error message at the top).</summary>
    public static Action<string>? ErrorSink { get; set; }

    /// <summary>
    /// Shows an exception that escaped a button's async work (a pairing reset, a dropped connection, a disk error)
    /// instead of letting it end the app, and logs it to crash.log.
    /// </summary>
    public static void ReportError(Exception ex)
    {
        App.LogCrash("Button", ex);
        var text = ex switch
        {
            KioskOfflineException => "Kiosk out of reach, try again.",
            UnauthorizedAccessException => ex.Message,
            TimeoutException => "The kiosk didn't answer in time. Refresh to see whether it went through.",
            _ => "Something went wrong: " + ex.Message,
        };
        try { ErrorSink?.Invoke(text); } catch (Exception) { }
    }

    public static StackPanel IconText(string glyph, string text) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children = { new FontIcon { Glyph = glyph, FontSize = 15 }, new TextBlock { Text = text } },
    };

    public static StackPanel Row(params UIElement[] items)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var i in items) sp.Children.Add(i);
        return sp;
    }

    /// <summary>Wrapping row of buttons (actions under a card); each keeps its own width.</summary>
    public static WrapPanel Actions(params UIElement[] items)
    {
        var g = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var i in items) g.Children.Add(i);
        return g;
    }

    public static StackPanel Stack(double spacing = 8, params UIElement[] items)
    {
        var sp = new StackPanel { Spacing = spacing };
        foreach (var i in items) sp.Children.Add(i);
        return sp;
    }

    /// <summary>A row of tabs (toggle buttons, one checked). Calls <paramref name="onPick"/> with the picked label.</summary>
    public static StackPanel Tabs(IEnumerable<string> labels, string selected, Action<string> onPick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var label in labels)
        {
            var t = new ToggleButton { Content = label, IsChecked = label == selected, MinWidth = 80 };
            t.Click += (_, _) =>
            {
                foreach (var other in row.Children.OfType<ToggleButton>()) other.IsChecked = other == t;
                onPick(label);
            };
            row.Children.Add(t);
        }
        return row;
    }

    /// <summary>A link-styled button that opens a URL in the browser.</summary>
    public static HyperlinkButton Link(string text, string url) => new()
    {
        Content = text, NavigateUri = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u : null, Padding = new Thickness(0),
    };

    /// <summary>"3:05" from seconds.</summary>
    public static string Clock(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)) is var t && t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
}

/// <summary>Lays children left to right and wraps to a new line when the row is full (WinUI has none built in).</summary>
public sealed class WrapPanel : Panel
{
    public double Gap { get; set; } = 8;

    protected override Windows.Foundation.Size MeasureOverride(Windows.Foundation.Size available)
    {
        double x = 0, y = 0, row = 0, width = 0;
        foreach (var c in Children)
        {
            c.Measure(new Windows.Foundation.Size(available.Width, double.PositiveInfinity));
            var d = c.DesiredSize;
            if (x > 0 && x + d.Width > available.Width) { y += row + Gap; x = 0; row = 0; }
            x += d.Width + Gap;
            row = Math.Max(row, d.Height);
            width = Math.Max(width, x - Gap);
        }
        return new Windows.Foundation.Size(double.IsInfinity(available.Width) ? width : Math.Min(width, available.Width), y + row);
    }

    protected override Windows.Foundation.Size ArrangeOverride(Windows.Foundation.Size final)
    {
        double x = 0, y = 0, row = 0;
        foreach (var c in Children)
        {
            var d = c.DesiredSize;
            if (x > 0 && x + d.Width > final.Width) { y += row + Gap; x = 0; row = 0; }
            c.Arrange(new Windows.Foundation.Rect(x, y, d.Width, d.Height));
            x += d.Width + Gap;
            row = Math.Max(row, d.Height);
        }
        return final;
    }
}
