using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SideCarMonitor.Models;
using SideCarMonitor.Services;

namespace SideCarMonitor.Controls;

/// <summary>
/// The Activity page: the whole-house feed (camera events, locks/doors, automations, SideCar's actions) with
/// filters on the left, and the tapped event's pictures and details on the right.
/// </summary>
public sealed partial class ActivityPage : UserControl
{
    private ObservableCollection<MotionEvent>? _all;
    private readonly ObservableCollection<MotionEvent> _shown = [];
    private string _filter = "all";
    private MotionEvent? _selected;
    /// <summary>Show routine events too (remembered on this kiosk); by default only events worth a look show.</summary>
    private bool _showAll = LoadShowAll();
    private readonly HashSet<MotionEvent> _watched = [];

    private static readonly string ViewStatePath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "activity-view.json");

    private static bool LoadShowAll()
    {
        try
        {
            return System.IO.File.Exists(ViewStatePath)
                && System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(ViewStatePath)).RootElement.TryGetProperty("showAll", out var v)
                && v.ValueKind == System.Text.Json.JsonValueKind.True;
        }
        catch (Exception) { return false; }
    }

    private void SaveShowAll()
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ViewStatePath)!);
            System.IO.File.WriteAllText(ViewStatePath, System.Text.Json.JsonSerializer.Serialize(new { showAll = _showAll }));
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[activity] couldn't save the view: {ex.Message}"); }
    }

    private void ShowAll_Click(object sender, RoutedEventArgs e)
    {
        _showAll = !_showAll;
        SaveShowAll();
        Rebuild();
    }

    public event Action? HomeRequested;
    /// <summary>You tapped Clear: the window saves the events.</summary>
    public event Action? Cleared;
    private bool _history;

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        foreach (var ev in _all ?? []) ev.Cleared = true;
        _history = false;
        Rebuild();
        Cleared?.Invoke();
    }

    private void History_Click(object sender, RoutedEventArgs e) { _history = !_history; Rebuild(); }
    /// <summary>Camera index to show live.</summary>
    public event Action<int>? WatchLiveRequested;

    public ActivityPage()
    {
        InitializeComponent();
        FeedList.ItemsSource = _shown;
    }

    public void Initialize(ObservableCollection<MotionEvent> events)
    {
        _all = events;
        events.CollectionChanged += OnEventsChanged;
        Rebuild();
    }

    public void Show() => Rebuild();

    private void OnEventsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // New events arrive at the top; keep it cheap and keep the selection.
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewStartingIndex == 0 && e.NewItems is { } items)
        {
            foreach (MotionEvent ev in items) { Watch(ev); if (Matches(ev)) _shown.Insert(0, ev); }
            UpdateSubtitle();
        }
        else Rebuild();
    }

    /// <summary>A verdict or odd-activity score can arrive after the event: re-check whether it should show.</summary>
    private void Watch(MotionEvent ev)
    {
        if (_watched.Add(ev)) ev.PropertyChanged += (_, e) =>
        {
            // The labels and the written description arrive after the picture: refresh the open detail.
            if (e.PropertyName is nameof(MotionEvent.Description) or nameof(MotionEvent.VerdictText) && _selected == ev) ShowDetailText(ev);
            if (e.PropertyName != nameof(MotionEvent.Worth) || _all?.Contains(ev) != true) return;
            if (Matches(ev) != _shown.Contains(ev)) Rebuild(); else UpdateSubtitle();
        };
    }

    private bool Matches(MotionEvent ev) => MatchesFilter(ev) && (_showAll || ev.Worth);

    /// <summary>History and the filter buttons, before hiding routine events.</summary>
    private bool MatchesFilter(MotionEvent ev) => (_history || !ev.Cleared) && _filter switch
    {
        "camera" => ev.IsCamera,
        "door" => ev.Source == "door",
        "house" => ev.Source is "house" or "sidecar",
        "weather" => ev.Source == "weather",
        "stocks" => ev.Source == "stocks",
        "system" => ev.Source is "system" or "sidecar",
        _ => true,
    };

    private void Rebuild()
    {
        _shown.Clear();
        foreach (var ev in _all ?? []) { Watch(ev); if (Matches(ev)) _shown.Add(ev); }
        foreach (var b in Filters.Children.OfType<Button>().Where(b => (string)b.Tag != "-"))
            b.Background = (Brush)Application.Current.Resources[(string)b.Tag == _filter ? "TileCobalt" : "PanelBackground"];
        HistoryButton.Background = (Brush)Application.Current.Resources[_history ? "TileAmber" : "PanelBackground"];
        HistoryButton.Content = _history ? "History: on" : "History";
        UpdateSubtitle();
    }

    private void UpdateSubtitle()
    {
        var routine = (_all ?? []).Count(e => MatchesFilter(e) && !e.Worth);
        EmptyText.Text = routine > 0 && !_showAll ? "Nothing worth a look" : "Nothing here yet";
        EmptyText.Visibility = _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowAllButton.Visibility = routine > 0 || _showAll ? Visibility.Visible : Visibility.Collapsed;
        ShowAllButton.Content = _showAll ? $"Hide routine ({routine})" : $"Show all ({routine} routine)";
        ShowAllButton.Background = (Brush)Application.Current.Resources[_showAll ? "TileAmber" : "PanelBackground"];
        var today = (_all ?? []).Count(e => e.Start.Date == DateTime.Today && !e.Cleared && e.Worth);
        var routineToday = (_all ?? []).Count(e => e.Start.Date == DateTime.Today && !e.Cleared && !e.Worth);
        var hidden = (_all ?? []).Count(e => e.Cleared);
        SubtitleText.Text = _history ? $"History: everything from the last 7 days ({hidden} cleared)"
            : $"{today} worth a look today" + (routineToday > 0 ? $" \u00B7 {routineToday} routine" : "") + (hidden > 0 ? $" \u00B7 {hidden} cleared" : "");
    }

    private void Filter_Click(object sender, RoutedEventArgs e)
    {
        _filter = (string)((Button)sender).Tag;
        Rebuild();
    }

    private void Home_Click(object sender, RoutedEventArgs e) => HomeRequested?.Invoke();

    private void WatchLive_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is { IsCamera: true, CameraIndex: >= 0 } ev) WatchLiveRequested?.Invoke(ev.CameraIndex);
    }

    private void ShowDetailText(MotionEvent ev)
    {
        DetailAi.Text = ev.IsCamera ? (ev.VerdictText.Length > 0 ? $"AI: {ev.VerdictText}" : "") : (ev.Alert ? "Worth a look" : "");
        TickerText.Set(DetailDescription, ev.Description);
        DetailDescription.Visibility = ev.HasDescription ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FeedList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not MotionEvent ev) return;
        _selected = ev;
        PickText.Visibility = Visibility.Collapsed;
        DetailScroll.Visibility = Visibility.Visible;
        TickerText.Set(DetailTitle, $"{ev.Label} \u00B7 {ev.CameraName}");
        TickerText.Set(DetailWhen, ev.IsCamera
            ? $"{ev.Start:dddd h:mm:ss tt} \u00B7 lasted {ev.DurationText}"
            : $"{ev.Start:dddd h:mm:ss tt}" + (ev.Detail.Length > 0 ? $" \u00B7 {ev.Detail}" : ""));
        ShowDetailText(ev);
        WatchLiveButton.Visibility = ev.IsCamera && ev.CameraIndex >= 0 ? Visibility.Visible : Visibility.Collapsed;

        DetailPictures.Children.Clear();
        foreach (var n in ev.Snapshots)
        {
            if (EventStore.SnapshotPath(ev.Id, n) is not { } path) continue;
            DetailPictures.Children.Add(new Image
            {
                Source = new BitmapImage(new Uri(path)) { DecodePixelWidth = 1280 },
                Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left,
            });
            DetailPictures.Children.Add(new TextBlock
            {
                Text = n == 1 ? "When it started" : $"When it was seen as a {ev.Label.ToLowerInvariant()}",
                FontSize = (double)Application.Current.Resources["FontCaption"],
                Foreground = (Brush)Application.Current.Resources["MutedText"],
            });
        }
        if (ev.IsCamera && ev.Snapshots.Count == 0)
            DetailPictures.Children.Add(new TextBlock { Text = "No picture was saved for this event", Foreground = (Brush)Application.Current.Resources["MutedText"] });
    }
}
