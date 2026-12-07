using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Services;

namespace SideCarMonitor.Controls;

/// <summary>
/// The Workstream tile's page (built in code): the cards waiting in CoWorkStream Personal on the left, newest first,
/// filtered All / Needs you / Review / Watch; the selected card on the right with its text, a decision's options (one
/// Approve per option, the recommended one marked), sources, and the card's verbs. Approve, Reject, Resolved and Escalate
/// take a second tap within 4 seconds.
/// </summary>
public sealed partial class WorkStreamPage : UserControl
{
    private static T Res<T>(string key) => (T)Application.Current.Resources[key];
    private static double Font(string key) => Res<double>(key);

    private CoWorkStream? _ws;
    private string _filter = "all";
    private string? _selected;
    private string _note = "";
    private string? _armed;               // "id|action|option" waiting for its second tap
    private DispatcherTimer? _armTimer;
    private bool _busy;

    private readonly TextBlock _subtitle = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly StackPanel _detail = new() { Spacing = 10 };
    private readonly ScrollViewer _listScroll;
    private readonly ScrollViewer _detailScroll;

    public event Action? HomeRequested;
    /// <summary>"Open in SideCar" on a card SideCar published (MainWindow opens Stocks on the target).</summary>
    public Action<SideCarTasks.SideCarTarget>? OpenInSideCar { get; set; }

    public WorkStreamPage()
    {
        _subtitle.FontSize = Font("FontCaption");
        _subtitle.Foreground = Res<Brush>("MutedText");
        var root = new Grid { Background = Res<Brush>("KioskBackground"), Padding = Res<Thickness>("PagePadding"), RowSpacing = Res<double>("Gap") };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { ColumnSpacing = Res<double>("Gap") };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.Children.Add(Btn("", "Home", "PanelBorder", () => HomeRequested?.Invoke()));
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = "Workstream", FontSize = Font("FontTitle"), FontWeight = FontWeights.SemiBold });
        titles.Children.Add(_subtitle);
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        root.Children.Add(header);

        var barScroll = new ScrollViewer
        {
            Content = _bar, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled,
        };
        Grid.SetRow(barScroll, 1);
        root.Children.Add(barScroll);

        var body = new Grid { ColumnSpacing = Res<double>("Gap") };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        _listScroll = new ScrollViewer { Content = _list };
        body.Children.Add(_listScroll);
        _detailScroll = new ScrollViewer
        {
            Content = new Border { Child = _detail, Background = Res<Brush>("PanelBackground"), Padding = Res<Thickness>("TilePadding"), CornerRadius = Res<CornerRadius>("SmallCorner") },
        };
        Grid.SetColumn(_detailScroll, 1);
        body.Children.Add(_detailScroll);
        Grid.SetRow(body, 2);
        root.Children.Add(body);
        Content = root;
    }

    public void Initialize(CoWorkStream? ws) => _ws = ws;

    /// <summary>Opens the page; <paramref name="focus"/> selects that card (from the popup).</summary>
    public void Show(string? focus = null)
    {
        if (focus is not null) { _selected = focus; _filter = "all"; }
        _note = "";
        Render(keepScroll: false);
        if (_ws is { } ws) _ = Task.Run(ws.RefreshAsync);
    }

    /// <summary>Redraws after the list changed (call on the UI thread).</summary>
    public void Refresh() => Render(keepScroll: true);

    private void Render(bool keepScroll)
    {
        var listOffset = _listScroll.VerticalOffset;
        _list.Children.Clear();
        _detail.Children.Clear();
        RenderBar();
        if (_ws is null)
        {
            _subtitle.Text = "CoWorkStream is turned off (coWorkStream.enabled in settings)";
            _detail.Children.Add(Caption("Turn on coWorkStream in settings.json and run coworkstream on this PC.", "MutedText"));
            return;
        }
        var all = _ws.Cards;
        _subtitle.Text = (_ws.Connected ? "" : _ws.Problem + (all.Count > 0 && _ws.LastRead is { } at ? $" · showing the list from {at:h:mm tt} · " : " · "))
                         + (all.Count == 0 ? "Nothing waiting" : $"{all.Count} waiting · {all.Count(c => c.Group == "needs-you")} need you");
        var cards = all.Where(c => _filter == "all" || c.Group == _filter).ToList();
        if (_note.Length > 0) _list.Children.Add(Caption(_note, "AccentText"));
        if (cards.Count == 0)
            _list.Children.Add(Caption(all.Count == 0 ? "All clear: no agent is waiting on you." : "Nothing in this filter.", "MutedText"));
        if (_selected is null || cards.All(c => c.Id != _selected)) _selected = cards.FirstOrDefault()?.Id;
        foreach (var c in cards) _list.Children.Add(Row(c));
        if (cards.FirstOrDefault(c => c.Id == _selected) is { } sel) RenderDetail(sel);
        else _detail.Children.Add(Caption("Pick a card on the left.", "MutedText"));
        if (keepScroll) _listScroll.ChangeView(null, listOffset, null, disableAnimation: true);
        else _detailScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void RenderBar()
    {
        _bar.Children.Clear();
        foreach (var (key, label) in new[] { ("all", "All"), ("needs-you", "Needs you"), ("review", "Review"), ("watch", "Watch") })
        {
            var n = _ws?.Cards.Count(c => key == "all" || c.Group == key) ?? 0;
            _bar.Children.Add(Btn("", n > 0 ? $"{label} ({n})" : label, _filter == key ? "TileCobalt" : "PanelBorder", () => { _filter = key; _selected = null; Render(keepScroll: false); }));
        }
        if (_ws is not { } ws) return;
        _bar.Children.Add(Btn("", "Refresh", "PanelBorder", () => _ = Task.Run(ws.RefreshAsync)));
        _bar.Children.Add(Btn("", "Dashboard", "PanelBorder", () => _ = Windows.System.Launcher.LaunchUriAsync(ws.Dashboard)));
    }

    private Button Row(CoWorkStream.Card c)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new FontIcon
        {
            Glyph = c.Glyph, FontSize = Font("FontIcon"), VerticalAlignment = VerticalAlignment.Top,
            Foreground = c.Alert ? Res<Brush>("AlertBrush") : new SolidColorBrush(Microsoft.UI.Colors.White),
        });
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = c.Title, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(Caption(Meta(c), "MutedText"));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var b = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = Res<double>("TouchTarget"), Padding = Res<Thickness>("RowPadding"), CornerRadius = Res<CornerRadius>("SmallCorner"),
            Background = Res<Brush>(c.Id == _selected ? "TileCobalt" : "PanelBackground"), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        AutomationProperties.SetName(b, $"{c.CategoryLabel}: {c.Title}");
        b.Click += (_, _) => { _selected = c.Id; _armed = null; Render(keepScroll: true); _detailScroll.ChangeView(null, 0, null, disableAnimation: true); };
        return b;
    }

    private static string Meta(CoWorkStream.Card c) => string.Join(" · ", new[]
    {
        c.CategoryLabel + (c.Level.Length > 0 && c.Level != "medium" && c.Level != "info" ? $" ({c.Level})" : ""),
        Ago(c.Created), c.Attribution,
    }.Where(s => s.Length > 0));

    private static string Ago(DateTime at)
    {
        var d = DateTime.Now - at;
        return d.TotalMinutes < 1 ? "just now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min ago" : d.TotalDays < 1 ? $"{(int)d.TotalHours} h ago"
             : at.Date == DateTime.Today.AddDays(-1) ? $"yesterday {at:h:mm tt}" : $"{at:ddd MMM d}";
    }

    private void RenderDetail(CoWorkStream.Card c)
    {
        var heading = TickerText.Block(c.Title, Font("FontTitle"));
        heading.FontWeight = FontWeights.SemiBold;
        _detail.Children.Add(heading);
        _detail.Children.Add(Caption(Meta(c) + (c.Str("target") is { Length: > 0 } t ? $" · to {t}" : "") + (c.Str("source") is { Length: > 0 } s ? $" · from {s}" : ""), "MutedText"));

        // A decision: one Approve per option, recommended first and marked.
        var options = c.Options;
        if (c.Category == "decision" && options.Count > 0)
        {
            var rec = c.Str("recommended_option");
            foreach (var o in options.OrderByDescending(o => o.Id == rec))
            {
                var label = (o.Id == rec ? "★ " : "") + o.Label;
                _detail.Children.Add(Verb(c, "approve", label, "", o.Id == rec ? "TileEmerald" : "TileSteel", confirm: true, option: o.Id));
                if (o.Description.Length > 0) _detail.Children.Add(Caption(o.Description, "MutedText"));
            }
        }

        // A card SideCar published: open its source (the year-end tax plan, a concern, the retirement plan, a holding).
        if (c.Target is { } target && OpenInSideCar is { } open)
            _detail.Children.Add(Btn("", target.Label, "TileCobalt", () => open(target)));
        if (c.DisplayBody is { Length: > 0 } shown)
            _detail.Children.Add(IdeaCards.Markdown(shown, Font("FontBody")));
        if (c.Str("suggested_recovery") is { Length: > 0 } fix)
        {
            _detail.Children.Add(new TextBlock { Text = "Suggested recovery", FontSize = Font("FontCaption"), FontWeight = FontWeights.SemiBold, Foreground = Res<Brush>("MutedText") });
            _detail.Children.Add(TickerText.Block(VoiceService.PlainText(fix), Font("FontBody"), selectable: false));
        }
        foreach (var (title, url) in c.Sources)
            if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
                _detail.Children.Add(Btn("", title.Length > 0 ? title : u.Host, "PanelBorder", () => _ = Windows.System.Launcher.LaunchUriAsync(u)));

        foreach (var (action, label, confirm) in c.Verbs)
            _detail.Children.Add(Verb(c, action, label, VerbGlyph(action), action is "reject" or "escalate" ? "AlertBrush" : action is "approve" or "approve-bundle" or "resolve" ? "TileEmerald" : "TileCobalt", confirm));
    }

    private static string VerbGlyph(string action) => action switch
    {
        "approve" or "approve-bundle" or "resolve" => "",
        "reject" or "ignore" => "",
        "defer" => "",
        "escalate" => "",
        "investigate" or "need-more" => "",
        "request-changes" => "",
        _ => "",
    };

    /// <summary>A full-width verb button. With <paramref name="confirm"/> the first tap arms it ("Tap again to …") for 4 seconds.</summary>
    private Button Verb(CoWorkStream.Card c, string action, string label, string glyph, string brush, bool confirm, string? option = null)
    {
        var key = $"{c.Id}|{action}|{option}";
        var armed = _armed == key;
        var b = Btn(glyph, armed ? $"Tap again: {label}" : label, armed ? "AlertBrush" : brush, () =>
        {
            if (_busy) return;
            if (confirm && _armed != key) { Arm(key); return; }
            _armed = null;
            _ = DoAsync(c, action, label, option);
        });
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.HorizontalContentAlignment = HorizontalAlignment.Left;
        b.IsEnabled = !_busy && _ws is { Connected: true };
        return b;
    }

    private void Arm(string key)
    {
        _armed = key;
        _armTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _armTimer.Stop();
        _armTimer.Tick -= DisarmTick;
        _armTimer.Tick += DisarmTick;
        _armTimer.Start();
        Render(keepScroll: true);
    }

    private void DisarmTick(object? sender, object e)
    {
        _armTimer?.Stop();
        if (_armed is null) return;
        _armed = null;
        Render(keepScroll: true);
    }

    private async Task DoAsync(CoWorkStream.Card c, string action, string label, string? option)
    {
        if (_ws is null) return;
        _busy = true;
        Render(keepScroll: true);
        var error = await _ws.ActAsync(c.Id, action, option);
        _busy = false;
        _note = error is null ? $"{label}: {c.Title}" : $"Couldn't do that: {error}";
        if (error is null) _selected = null;
        Render(keepScroll: true);
    }

    private static TextBlock Caption(string text, string brush) => new()
    {
        Text = text, FontSize = Font("FontCaption"), Foreground = Res<Brush>(brush), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
    };

    private static Button Btn(string glyph, string text, string brush, Action onClick)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (glyph.Length > 0) content.Children.Add(new FontIcon { Glyph = glyph, FontSize = Font("FontIcon") });
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var b = new Button
        {
            Content = content, FontSize = Font("FontBody"), MinHeight = Res<double>("TouchTarget"), Padding = Res<Thickness>("PanelPadding"),
            CornerRadius = Res<CornerRadius>("SmallCorner"), Background = Res<Brush>(brush), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        AutomationProperties.SetName(b, text);
        b.Click += (_, _) => onClick();
        return b;
    }
}
