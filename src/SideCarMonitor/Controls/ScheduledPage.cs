using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Services;
using SideCarTasks;

namespace SideCarMonitor.Controls;

/// <summary>
/// Scheduled jobs (Settings menu): work the assistant scheduled for itself, with when it runs next, how it repeats,
/// where the result goes and the last result. Cancel asks for a second tap.
/// </summary>
public sealed partial class ScheduledPage : UserControl
{
    private static T Res<T>(string key) => (T)Application.Current.Resources[key];
    private static double Font(string key) => Res<double>(key);

    private ScheduledJobs? _jobs;
    private string? _armed;
    private DispatcherTimer? _armTimer;
    private string _note = "";
    private readonly TextBlock _subtitle = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly ScrollViewer _scroll;

    public event Action? HomeRequested;
    /// <summary>A research brief's Open note: the kiosk note id.</summary>
    public event Action<string>? OpenNoteRequested;

    public ScheduledPage()
    {
        _subtitle.FontSize = Font("FontCaption");
        _subtitle.Foreground = Res<Brush>("MutedText");
        var root = new Grid { Background = Res<Brush>("KioskBackground"), Padding = Res<Thickness>("PagePadding"), RowSpacing = Res<double>("Gap") };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { ColumnSpacing = Res<double>("Gap") };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.Children.Add(Btn("", "Home", "PanelBorder", () => HomeRequested?.Invoke()));
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = "Scheduled jobs", FontSize = Font("FontTitle"), FontWeight = FontWeights.SemiBold });
        titles.Children.Add(_subtitle);
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        root.Children.Add(header);

        _scroll = new ScrollViewer { Content = _list };
        Grid.SetRow(_scroll, 1);
        root.Children.Add(_scroll);
        Content = root;
    }

    public void Initialize(ScheduledJobs? jobs) => _jobs = jobs;

    public void Show()
    {
        _note = "";
        _armed = null;
        Render();
        _scroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    public void Refresh() => Render();

    private void Render()
    {
        var offset = _scroll.VerticalOffset;
        _list.Children.Clear();
        if (_jobs is null)
        {
            _subtitle.Text = "Needs the assistant (assistant settings)";
            return;
        }
        var all = _jobs.List();
        var active = all.Count(j => j.Active);
        _subtitle.Text = active == 0 ? "Nothing scheduled" : $"{active} scheduled · results go to Workstream";
        if (_note.Length > 0) _list.Children.Add(Caption(_note, "AccentText"));
        if (all.Count == 0)
            _list.Children.Add(Caption("Ask SideCar to do something later, e.g. “On Sunday afternoon, check the weather for my drive to Boulder Monday night.”", "MutedText"));
        foreach (var j in all) _list.Children.Add(Card(j));
        _scroll.ChangeView(null, offset, null, disableAnimation: true);
    }

    private Border Card(ScheduledJob j)
    {
        var panel = new StackPanel { Spacing = 4 };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (j.IsBrief)
            titleRow.Children.Add(new Border
            {
                Background = Res<Brush>("TileMauve"), CornerRadius = Res<CornerRadius>("SmallCorner"), Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "Brief", FontSize = Font("FontCaption"), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
            });
        titleRow.Children.Add(new TextBlock { Text = j.Title, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(titleRow);
        var when = j.Active
            ? (j.NextRun is { } n ? $"Next: {n:ddd MMM d, h:mm tt}" : "Next: —")
            : j.Status switch { "cancelled" => $"Cancelled {j.CancelledAt:ddd MMM d}", "missed" => "Missed (the kiosk was off)", _ => "Done" };
        var meta = string.Join(" · ", new[] { when, j.IsBrief ? (j.Repeats ? ResearchBriefRules.CadenceText(j.Repeat, j.When) : "") : ScheduledJobRules.RepeatText(j.Repeat, j.When), ScheduledJobRules.DeliverText(j.Deliver) }.Where(s => s.Length > 0));
        panel.Children.Add(Caption(meta, "MutedText"));
        if (j.OriginalRequest.Length > 0) panel.Children.Add(Caption($"You asked: “{ScheduledJobRules.Short(j.OriginalRequest, 240)}”", "MutedText"));
        if (j.LastResult.Length > 0)
            panel.Children.Add(TickerCaption($"Last ({j.LastRun:ddd h:mm tt}): {j.LastResult}" + (j.LastDeliveredTo.StartsWith("activity", StringComparison.Ordinal) ? " · Workstream was down, see Activity" : ""),
                j.LastStatus is "error" or "missed" ? "AlertBrush" : "MutedText"));
        if (j.IsBrief && j.LastNoteId.Length > 0)
        {
            var id = j.LastNoteId;
            var open = Btn("", "Open note", "TileCobalt", () => OpenNoteRequested?.Invoke(id));
            open.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(open);
        }
        if (j.Active)
        {
            var armed = _armed == j.Id;
            var cancel = Btn("", armed ? "Tap again to cancel" : "Cancel", armed ? "AlertBrush" : "PanelBorder", () =>
            {
                if (_armed != j.Id) { Arm(j.Id); return; }
                _armed = null;
                var error = _jobs?.Cancel(j.Id, "kiosk");
                _note = error is null ? $"Cancelled: {j.Title}" : $"Couldn't cancel: {error}";
                Render();
            });
            cancel.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(cancel);
        }
        return new Border
        {
            Child = panel, Background = Res<Brush>("PanelBackground"), Padding = Res<Thickness>("TilePadding"), CornerRadius = Res<CornerRadius>("SmallCorner"),
            Opacity = j.Active ? 1 : 0.7,
        };
    }

    private void Arm(string id)
    {
        _armed = id;
        _armTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _armTimer.Stop();
        _armTimer.Tick -= Disarm;
        _armTimer.Tick += Disarm;
        _armTimer.Start();
        Render();
    }

    private void Disarm(object? sender, object e)
    {
        _armTimer?.Stop();
        if (_armed is null) return;
        _armed = null;
        Render();
    }

    private static TextBlock TickerCaption(string text, string brush)
    {
        var tb = Caption(text, brush);
        TickerText.Set(tb, text);
        return tb;
    }

    private static TextBlock Caption(string text, string brush) => new()
    {
        Text = text, FontSize = Font("FontCaption"), Foreground = Res<Brush>(brush), TextWrapping = TextWrapping.Wrap,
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
