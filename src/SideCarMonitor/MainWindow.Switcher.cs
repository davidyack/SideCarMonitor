using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace SideCarMonitor;

/// <summary>
/// Tile switcher: a small round "tiles" button just above the mic button on every page (hidden on Home) slides
/// down a panel with every tile, the 3 most recent pages first. A tap runs the same handler as the home tile,
/// after hiding whatever page is showing, so each page opens exactly as it does from Home.
/// </summary>
public sealed partial class MainWindow
{
    private sealed record SwitchTile(string Key, string Name, string Glyph, string Brush, bool TextIcon = false);

    private static readonly SwitchTile[] SwitchTiles =
    [
        new("home", "Home", "", "TileSteel"),
        new("cameras", "Cameras", "", "TileCobalt"),
        new("activity", "Activity", "", "TileCrimson"),
        new("weather", "Weather", "", "TileAmber"),
        new("tasks", "To-do", "", "TileEmerald"),
        new("house", "House", "", "TileTeal"),
        new("linkedin", "LinkedIn", "", "TileSky"),
        new("x", "X", "\U0001D54F", "TileInk", TextIcon: true),
        new("ideas", "Ideas", "", "TileMauve"),
        new("workstream", "Workstream", "\uE8FD", "TileCrimson"),
        new("stocks", "Stocks", "\uE9D2", "TileEmerald"),
        new("mail", "Mail", "", "TileCobalt"),
        new("notes", "Notes", "", "TileMauve"),
        new("calendar", "Day", "", "TileSteel"),
    ];

    /// <summary>Two rows of tiles, however many there are.</summary>
    private static int SwitcherColumns => (SwitchTiles.Length + 1) / 2;

    private readonly List<string> _recentPages = [];
    private Button? _switcherButton;
    private Grid? _switcher;
    private Grid? _switcherTiles;
    private TranslateTransform? _switcherSlide;

    private static T Res<T>(string key) => (T)Application.Current.Resources[key];

    private void StartSwitcher()
    {
        _switcherButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Width = Res<double>("FabSize"),
            Height = Res<double>("FabSize"),
            CornerRadius = Res<CornerRadius>("FabCorner"),
            // Just above the assistant's mic button, so the lower-left stays free (e.g. Cameras' "All cameras").
            Margin = new Thickness(0, 0, Res<Thickness>("FabMargin").Right, Res<Thickness>("FabMargin").Bottom + Res<double>("FabSize") + Res<double>("Gap") * 2),
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Res<Brush>("TileSteel"),
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            Content = new FontIcon { Glyph = "", FontSize = Res<double>("FontTileValue") },
            Visibility = HomePage.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_switcherButton, "Switch tiles");
        ToolTipService.SetToolTip(_switcherButton, "Tiles");
        _switcherButton.Click += (_, _) => OpenSwitcher();
        Assistant.TilesRequested += OpenSwitcher; // the chat panel covers the button, so its header has a Tiles button

        _switcherTiles = new Grid { ColumnSpacing = Res<double>("Gap"), RowSpacing = Res<double>("Gap") };
        for (var c = 0; c < SwitcherColumns; c++) _switcherTiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var r = 0; r < 2; r++) _switcherTiles.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Res<double>("TouchTarget") * 2.4) });

        var title = new TextBlock { Text = "Go to", FontSize = Res<double>("FontTitle"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button
        {
            Content = "Close", HorizontalAlignment = HorizontalAlignment.Right, FontSize = Res<double>("FontBody"),
            Height = Res<double>("TouchTarget"), Padding = Res<Thickness>("PanelPadding"), CornerRadius = Res<CornerRadius>("SmallCorner"),
        };
        close.Click += (_, _) => CloseSwitcher();
        var header = new Grid();
        header.Children.Add(title);
        header.Children.Add(close);

        var stack = new StackPanel { Spacing = Res<double>("Gap") };
        stack.Children.Add(header);
        stack.Children.Add(_switcherTiles);

        _switcherSlide = new TranslateTransform();
        var panel = new Border
        {
            VerticalAlignment = VerticalAlignment.Top,
            Background = Res<Brush>("PanelBackground"),
            BorderBrush = Res<Brush>("PanelBorder"),
            BorderThickness = new Thickness(0, 0, 0, Res<Thickness>("TileBorder").Bottom),
            Padding = Res<Thickness>("PagePadding"),
            Child = stack,
            RenderTransform = _switcherSlide,
        };
        panel.Tapped += (_, e) => e.Handled = true; // taps between tiles don't close it

        _switcher = new Grid { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xB3, 0, 0, 0)) };
        _switcher.Tapped += (_, _) => CloseSwitcher();
        _switcher.Children.Add(panel);

        // Above the pages, below the pairing page, popups, reminder bar, brief and assistant.
        var at = Root.Children.IndexOf(PairingPage);
        Root.Children.Insert(at, _switcher);
        Root.Children.Insert(at, _switcherButton);

        HomePage.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
            _switcherButton.Visibility = HomePage.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible);
        foreach (var (key, page) in SwitchPages())
            page.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => { if (page.Visibility == Visibility.Visible) TouchRecent(key); });
    }

    /// <summary>The pages that sit over Home and Cameras, by tile key.</summary>
    private IEnumerable<(string Key, UIElement Page)> SwitchPages() =>
    [
        ("activity", ActivityView), ("weather", WeatherPage), ("tasks", TasksPageView), ("house", HouseView),
        ("linkedin", LinkedInView), ("x", XView), ("ideas", IdeasView), ("mail", MailView), ("notes", NotesView),
        ("calendar", CalendarView), ("workstream", WorkStreamView), ("stocks", StocksView),
    ];

    /// <summary>The page showing now (the top-most visible page; Cameras when nothing covers it).</summary>
    private string CurrentPageKey()
    {
        string? top = null;
        foreach (var (key, page) in SwitchPages()) if (page.Visibility == Visibility.Visible) top = key;
        return top ?? (HomePage.Visibility == Visibility.Visible ? "home" : "cameras");
    }

    private void TouchRecent(string key)
    {
        if (key == "home") return;
        _recentPages.Remove(key);
        _recentPages.Insert(0, key);
        if (_recentPages.Count > 8) _recentPages.RemoveAt(_recentPages.Count - 1);
    }

    private bool SwitcherOpen => _switcher?.Visibility == Visibility.Visible;

    private void OpenSwitcher()
    {
        if (_switcher is null || _switcherTiles is null || _switcherSlide is null) return;
        var current = CurrentPageKey();
        TouchRecent(current);
        if (current == "notes") NotesView.SavePending(); // an open note's last edits are saved before you go anywhere

        var recent = _recentPages.Where(k => k != current).Take(3).ToList();
        var ordered = recent.Select(k => SwitchTiles.First(t => t.Key == k))
            .Concat(SwitchTiles.Where(t => !recent.Contains(t.Key))).ToList();

        _switcherTiles.Children.Clear();
        for (var i = 0; i < ordered.Count; i++)
        {
            var t = ordered[i];
            var tile = MakeSwitchTile(t, isCurrent: t.Key == current, isRecent: i < recent.Count);
            Grid.SetColumn(tile, i % SwitcherColumns);
            Grid.SetRow(tile, i / SwitcherColumns);
            _switcherTiles.Children.Add(tile);
        }

        _switcher.Visibility = Visibility.Visible;
        var slide = new DoubleAnimation
        {
            From = -Res<double>("TouchTarget") * 6, To = 0, Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(slide, _switcherSlide);
        Storyboard.SetTargetProperty(slide, "Y");
        var sb = new Storyboard();
        sb.Children.Add(slide);
        sb.Begin();
    }

    private void CloseSwitcher()
    {
        if (_switcher is not null) _switcher.Visibility = Visibility.Collapsed;
    }

    private FrameworkElement MakeSwitchTile(SwitchTile t, bool isCurrent, bool isRecent)
    {
        UIElement icon = t.TextIcon
            ? new TextBlock { Text = t.Glyph, FontSize = Res<double>("FontIcon") * 1.4 }
            : new FontIcon { Glyph = t.Glyph, FontSize = Res<double>("FontIcon") * 1.4 };
        var content = new Grid();
        content.Children.Add(new Border { Child = icon, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top });
        if (isRecent)
            content.Children.Add(new FontIcon
            {
                Glyph = "", FontSize = Res<double>("FontCaption"), Opacity = 0.8,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            });
        content.Children.Add(new TextBlock
        {
            Text = isCurrent ? t.Name + " · here" : t.Name, FontSize = Res<double>("FontBody"),
            VerticalAlignment = VerticalAlignment.Bottom, TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var b = new Button
        {
            Style = Res<Style>("MetroTile"),
            Background = Res<Brush>(t.Brush),
            Padding = Res<Thickness>("TilePadding"),
            Content = content,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, t.Name);
        b.Click += (_, _) => SwitchTo(t.Key);
        if (!isCurrent) return b;
        // MetroTile's template draws no border, so the page you're on gets a white frame around it.
        return new Border
        {
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.White),
            BorderThickness = new Thickness(Res<double>("SmallGap")),
            Child = b,
        };
    }

    /// <summary>Opens a page exactly as its home tile does, from wherever we are.</summary>
    private void SwitchTo(string key)
    {
        CloseSwitcher();
        if (key == CurrentPageKey()) return;
        var args = new RoutedEventArgs();
        if (key == "home") { ShowHome(); return; }
        if (key != "mail") HideOverlayPages(); // Mail may open in its own window on the desk monitor
        switch (key)
        {
            case "cameras": CamerasTile_Click(this, args); break;
            case "activity": ActivityTile_Click(this, args); break;
            case "weather": WeatherTile_Click(this, args); break;
            case "tasks": TasksTile_Click(this, args); break;
            case "house": HouseTile_Click(this, args); break;
            case "linkedin": LinkedInTile_Click(this, args); break;
            case "x": XTile_Click(this, args); break;
            case "ideas": IdeasTile_Click(this, args); break;
            case "workstream": ShowWorkStream(); break;
            case "stocks": ShowStocks(); break;
            case "mail": MailTile_Click(this, args); break;
            case "notes": NotesTile_Click(this, args); break;
            case "calendar": ShowCalendar(); break;
        }
        TouchRecent(key);
    }
}
