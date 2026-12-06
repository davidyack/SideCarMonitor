using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace SideCarDesk;

/// <summary>
/// Tile rail: a narrow column of tile icons (the home tiles' colours, tooltips) on the left of every page,
/// the current one marked. Clicking switches straight to that page through Show(). Ctrl+1..9 open the
/// first nine tiles after Home, Ctrl+0 goes Home.
/// </summary>
public sealed partial class MainWindow
{
    private const double RailWidth = 56;

    private sealed record RailTile(string Page, string Name, string Glyph, string Brush, bool TextIcon = false);

    // Home first, then the home screen's order.
    private static readonly RailTile[] RailTiles =
    [
        new("", "Home", "", "TileSteel"),
        new("Calendar", "Day", "", "TileSteel"),
        new("House", "House", "", "TileTeal"),
        new("Cameras", "Cameras", "", "TileCobalt"),
        new("LinkedIn", "LinkedIn", "", "TileSky"),
        new("X", "X", "\U0001D54F", "TileInk", TextIcon: true),
        new("Activity", "Activity", "", "TileCrimson"),
        new("Weather", "Weather", "", "TileAmber"),
        new("To-do", "To-do", "", "TileEmerald"),
        new("Ideas", "Ideas", "", "TileMauve"),
        new("Notes", "Notes", "", "TileIndigo"),
        new("Mail", "Mail", "", "TileCobalt"),
        // Last, so the Ctrl+1..9 shortcuts people already use don't move.
        new("Workstream", "Workstream", "", "TileCrimson"),
        new("Stocks", "Stocks", "\uE9D2", "TileEmerald"),
    ];

    private readonly List<(RailTile Tile, Border Frame)> _railButtons = [];

    private void BuildRail()
    {
        for (var i = 0; i < RailTiles.Length; i++)
        {
            var t = RailTiles[i];
            var key = i == 0 ? "Ctrl+0" : i <= 9 ? $"Ctrl+{i}" : null;
            UIElement icon = t.TextIcon
                ? new TextBlock { Text = t.Glyph, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                : new FontIcon { Glyph = t.Glyph, FontSize = 18 };
            var b = new Button
            {
                Style = (Style)Application.Current.Resources["MetroTile"],
                Background = Res(t.Brush),
                Width = 40,
                Height = 40,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = icon,
                Tag = t.Page,
            };
            ToolTipService.SetToolTip(b, key is null ? t.Name : $"{t.Name} ({key})");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, t.Name);
            b.Click += Tile_Click;
            var frame = new Border { Padding = new Thickness(2), BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), Child = b };
            TileRail.Children.Add(frame);
            _railButtons.Add((t, frame));

            if (key is null) continue;
            var acc = new KeyboardAccelerator { Key = VirtualKey.Number0 + i, Modifiers = VirtualKeyModifiers.Control };
            var page = t.Page;
            acc.Invoked += (_, e) => { if (TileRailHost.Visibility == Visibility.Visible) { Show(page); e.Handled = true; } };
            RootGrid.KeyboardAccelerators.Add(acc);
        }
        HighlightRail();
    }

    /// <summary>Marks the page showing now with a white frame.</summary>
    private void HighlightRail()
    {
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        foreach (var (t, frame) in _railButtons)
            frame.BorderBrush = t.Page == _page ? white : null;
    }
}
