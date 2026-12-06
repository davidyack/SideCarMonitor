using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace SideCarDesk.Pages;

/// <summary>
/// The Fluent look (Windows 11 dark) shared by every page except the home tiles; the same tokens as the phone's
/// Fluent.kt: layered dark surfaces, one accent, four text sizes, three button kinds (primary for the page's one main
/// action, secondary, quiet). Pages build their views in code, so these are builders.
/// </summary>
public static class Fluent
{
    public static SolidColorBrush Page { get; } = Hex(0xFF1C1C1C);
    public static SolidColorBrush Card { get; } = Hex(0xFF262626);
    public static SolidColorBrush CardHover { get; } = Hex(0xFF2E2E2E);
    public static SolidColorBrush Stroke { get; } = Hex(0x14FFFFFF);
    public static SolidColorBrush StrokeStrong { get; } = Hex(0x1FFFFFFF);
    public static SolidColorBrush Subtle { get; } = Hex(0x0FFFFFFF);
    public static SolidColorBrush Selected { get; } = Hex(0xFF3A3A3A);
    public static SolidColorBrush Text { get; } = Hex(0xFFF5F5F5);
    public static SolidColorBrush Text2 { get; } = Hex(0xFFC8C8C8);
    public static SolidColorBrush Caption { get; } = Hex(0xFFBDBDBD);
    public static SolidColorBrush Accent { get; } = Hex(0xFF60CDFF);
    public static SolidColorBrush AccentHover { get; } = Hex(0xFF7AD6FF);
    public static SolidColorBrush OnAccent { get; } = Hex(0xFF00131F);
    public static SolidColorBrush AccentSoft { get; } = Hex(0x2160CDFF);
    public static SolidColorBrush Good { get; } = Hex(0xFF6CCB5F);
    public static SolidColorBrush GoodSoft { get; } = Hex(0x246CCB5F);
    public static SolidColorBrush Caution { get; } = Hex(0xFFFCE100);
    public static SolidColorBrush Critical { get; } = Hex(0xFFFF99A4);
    public static SolidColorBrush Clear { get; } = new(Colors.Transparent);

    public static SolidColorBrush Hex(uint argb) => new(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));

    public static FontFamily Display { get; } = new("Segoe UI Variable Display");

    /// <summary>A card: the one surface style.</summary>
    public static Border FCard(UIElement child, double padding = 20) => new()
    {
        Child = child, Background = Card, BorderBrush = Stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
        Padding = new Thickness(padding),
    };

    /// <summary>Small all-caps label over a headline ("TODAY'S BRIEFING · READY").</summary>
    public static TextBlock Eyebrow(string text, Brush? brush = null) => new()
    {
        Text = text.ToUpperInvariant(), FontSize = 12, FontWeight = FontWeights.SemiBold, CharacterSpacing = 40, Foreground = brush ?? Accent,
    };

    public static TextBlock Headline(string text, double size = 34) => new()
    {
        Text = text, FontFamily = Display, FontSize = size, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = Text,
    };

    public static TextBlock Body(string text, double size = 15, Brush? brush = null, int maxLines = 0) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = brush ?? Text, MaxLines = maxLines, TextTrimming = TextTrimming.WordEllipsis,
    };

    public static TextBlock Small(string text, Brush? brush = null) => new() { Text = text, FontSize = 13, Foreground = brush ?? Caption, TextWrapping = TextWrapping.Wrap };

    /// <summary>The page's one main action: filled accent, 52 px tall in a hero, 36 px elsewhere.</summary>
    public static Button Primary(string text, Func<Task> onClick, string? glyph = null, double height = 36)
    {
        var b = Make(text, glyph, onClick);
        b.Background = Accent; b.Foreground = OnAccent; b.BorderThickness = new Thickness(0);
        b.FontWeight = FontWeights.SemiBold; b.MinHeight = height; b.FontSize = height > 40 ? 16 : 14;
        b.Padding = new Thickness(height > 40 ? 24 : 18, 0, height > 40 ? 24 : 18, 0);
        b.Resources["ButtonBackgroundPointerOver"] = AccentHover; b.Resources["ButtonForegroundPointerOver"] = OnAccent;
        b.Resources["ButtonBackgroundPressed"] = Hex(0xFF4DB8EA); b.Resources["ButtonForegroundPressed"] = OnAccent;
        return b;
    }

    /// <summary>Other actions that matter (Update, Review): outlined.</summary>
    public static Button Secondary(string text, Func<Task> onClick, string? glyph = null)
    {
        var b = Make(text, glyph, onClick);
        b.Background = Subtle; b.BorderBrush = StrokeStrong; b.BorderThickness = new Thickness(1); b.Foreground = Text;
        b.MinHeight = 36; b.Padding = new Thickness(14, 0, 14, 0);
        return b;
    }

    /// <summary>Small actions on a card (Not useful, Make to-do, Open): text only until hovered.</summary>
    public static Button Quiet(string text, Func<Task> onClick, string? glyph = null)
    {
        var b = Make(text, glyph, onClick);
        b.Background = Clear; b.BorderThickness = new Thickness(0); b.Foreground = Hex(0xFFE0E0E0);
        b.MinHeight = 32; b.Padding = new Thickness(10, 0, 10, 0); b.FontSize = 13;
        b.Resources["ButtonBackgroundPointerOver"] = Hex(0x12FFFFFF);
        return b;
    }

    public static Button Quiet(string text, Action onClick, string? glyph = null) => Quiet(text, () => { onClick(); return Task.CompletedTask; }, glyph);

    private static Button Make(string text, string? glyph, Func<Task> onClick)
    {
        var b = new Button { CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center };
        b.Content = glyph is null ? text : new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } },
        };
        b.Click += async (_, _) =>
        {
            b.IsEnabled = false;
            try { await onClick(); }
            catch (Exception ex) { Ui.ReportError(ex); }
            finally { b.IsEnabled = true; }
        };
        return b;
    }

    /// <summary>Segmented tabs; a trailing number in a label shows in grey ("Signal 60").</summary>
    public static Border Segmented(IEnumerable<(string Key, string Label)> tabs, string selected, Action<string> onPick)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var (key, label) in tabs)
        {
            var parts = label.Split(' ');
            var hasCount = parts.Length > 1 && int.TryParse(parts[^1], out _);
            var on = key == selected;
            var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            text.Children.Add(new TextBlock { Text = hasCount ? string.Join(' ', parts[..^1]) : label, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, Foreground = on ? Text : Hex(0xFFD6D6D6) });
            if (hasCount) text.Children.Add(new TextBlock { Text = parts[^1], Foreground = on ? Text2 : Hex(0xFFA8A8A8) });
            var b = new Button
            {
                Content = text, Background = on ? Selected : Clear, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(6),
                MinHeight = 32, Padding = new Thickness(14, 0, 14, 0), FontSize = 14,
            };
            b.Resources["ButtonBackgroundPointerOver"] = on ? Selected : Hex(0x0DFFFFFF);
            b.Click += (_, _) => onPick(key);
            row.Children.Add(b);
        }
        return new Border
        {
            Child = row, Background = Subtle, BorderBrush = Stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(3), HorizontalAlignment = HorizontalAlignment.Left,
        };
    }

    /// <summary>A small rounded tag (Now discussing, Promoted, Saved…).</summary>
    public static Border Tag(string text, Brush? fg = null, Brush? bg = null) => new()
    {
        Child = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.Medium, Foreground = fg ?? Hex(0xFFE0E0E0) },
        Background = bg ?? Hex(0x14FFFFFF), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>Initials in a circle, coloured from the name so each person keeps their colour (same palette as the phone).</summary>
    public static Border Avatar(string name, double size = 22)
    {
        (uint bg, uint fg)[] palette = [(0xFF0A4A6E, 0xFF99EBFF), (0xFF3B2A5C, 0xFFD7C2FF), (0xFF14502E, 0xFFA6F0BE), (0xFF4A3B1F, 0xFFFFD98A), (0xFF4A1F2A, 0xFFFFB3BB)];
        var (b, f) = palette[(int)((uint)StableHash(name) % (uint)palette.Length)];
        var initials = string.Concat(name.Split(' ', '@').Where(s => s.Length > 0).Take(2).Select(s => char.ToUpperInvariant(s[0])));
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Hex(b), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = initials, FontSize = size * 0.45, FontWeight = FontWeights.SemiBold, Foreground = Hex(f), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }

    private static int StableHash(string s) { unchecked { var h = 0; foreach (var c in s) h = h * 31 + c; return h & 0x7fffffff; } }

    /// <summary>"3 hours ago", "12 min ago", "5 days ago".</summary>
    public static string Ago(DateTime at)
    {
        var m = Math.Max(1, (int)(DateTime.Now - at).TotalMinutes);
        return m < 60 ? $"{m} min ago" : m < 96 * 60 ? $"{m / 60} {(m / 60 == 1 ? "hour" : "hours")} ago" : $"{m / 1440} days ago";
    }
}
