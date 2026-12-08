using System.Runtime.InteropServices.WindowsRuntime;
using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SideCarMonitor.Controls;
using SideCarMonitor.Models;
using SideCarMonitor.Services;

namespace SideCarMonitor;

public sealed partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly List<CameraTile> _tiles = [];
    private readonly ObservableCollection<MotionEvent> _events = [];
    private readonly DispatcherQueueTimer _clock;
    private readonly WeatherFormat _wx;
    private MotionMonitor? _monitor;
    private TempestListener? _tempest;
    private TempestCloud? _wxCloud;
    private AgentHost? _agent;
    private Gateway? _gateway;
    private SideCarTasks.TaskService? _taskService;
    private TaskAssistant? _taskTools;
    private List<CameraConfig> _cameraConfigs = [];
    private VoiceService? _voice;
    private EventJudge? _judge;
    private HomeAssistantBridge? _home;

    private void HouseTile_Click(object sender, RoutedEventArgs e)
    {
        XView.Visibility = Visibility.Collapsed;
        CalendarView.Visibility = Visibility.Collapsed;
        LinkedInView.Visibility = Visibility.Collapsed;
        ActivityView.Visibility = Visibility.Collapsed;
        WeatherPage.Visibility = Visibility.Collapsed;
        HomePage.Visibility = Visibility.Collapsed;
        TasksPageView.Visibility = Visibility.Collapsed;
        HouseView.Visibility = Visibility.Visible;
        HouseView.Show();
    }

    private DateTime _lastHouseRefresh;

    /// <summary>Keeps the House tile's "lights on" count fresh while the home screen shows.</summary>
    private void RefreshHouseTile()
    {
        if (_home is null || DateTime.Now - _lastHouseRefresh < TimeSpan.FromSeconds(60)) return;
        _lastHouseRefresh = DateTime.Now;
        _ = HouseView.RefreshAsync();
    }

    private void UpdateHouseTile(int lightsOn, int lights)
    {
        HouseTileValue.Text = lightsOn.ToString();
        HouseTileDetail.Text = _home?.PausedReason is not null ? "SideCar control paused"
                             : $"light{(lightsOn == 1 ? "" : "s")} on of {lights}";
        HouseTile.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
            _home?.PausedReason is not null ? "TileCrimson" : "TileTeal"];
    }

    private void ShowHomePaused(string? reason)
    {
        if (_lastHouseRefresh != default) _lastHouseRefresh = default; // tile picks up the paused state on next tick
        HomePausedBanner.Visibility = reason is null ? Visibility.Collapsed : Visibility.Visible;
        HomePausedText.Text = reason is null ? "" : $"Home control paused: {reason}";
    }

    private void ResumeHome_Click(object sender, RoutedEventArgs e) => _home?.Resume();
    private CameraTile? _focused;

    public MainWindow(AppSettings settings, bool createdNewSettings)
    {
        _settings = settings;
        _wx = new WeatherFormat(settings.Weather.Imperial);
        InitializeComponent();
        StartTempest();
        StartTasks();
        StartAssistant();
        StartSwitcher();

        PlaceOnKioskMonitor();

        SystemEvents.Reported += OnSystemEvent;
        TrackTouches();
        MotionEvent.WatchesFor = i => i >= 0 && i < _cameraConfigs.Count ? _cameraConfigs[i].Watches : null;
        LoadSavedEvents();
        ActivityView.Initialize(_events);
        ActivityView.HomeRequested += ShowHome;
        ActivityView.Cleared += () => { SaveEvents(); RebuildShownEvents(); UpdateActivitySummary(); UpdateCamerasTileEvent(); };
        ActivityView.WatchLiveRequested += i => { ActivityView.Visibility = Visibility.Collapsed; ShowCameras(); if (i < _tiles.Count) { _focused = _tiles[i]; LayoutTiles(); } };
        EventList.ItemsSource = _shownEvents;
        _events.CollectionChanged += (_, _) => { RebuildShownEvents(); UpdateActivitySummary(); };
        RebuildShownEvents();
        StartHouseEvents();
        StartWorkStream();
        StartStocks();
        UpdateActivitySummary();

        _clock = DispatcherQueue.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(1);
        _clock.Tick += (_, _) => Tick();
        ShowHome();
        _clock.Start();
        Tick();

        BuildCameras(createdNewSettings);
        Closed += OnClosed;

        // The kiosk lives on its own touchscreen: no taskbar button or Alt+Tab entry; the tray icon shows it or quits.
        HideFromTaskbar();
        Activated += (_, _) => HideFromTaskbar(); // Windows only honours it once the window is showing
        _tray = new TrayIcon("SideCar kiosk");
        _tray.OpenRequested += ShowKiosk;
        _tray.QuitRequested += () => Close();
    }

    private TrayIcon? _tray;

    // WinUI resets the window's ex-styles, so ask the taskbar itself to drop the button (ITaskbarList.DeleteTab),
    // and keep it out of Alt+Tab. Re-applied on activation and after full-screen changes, which can bring it back.
    private void HideFromTaskbar()
    {
        try { AppWindow.IsShownInSwitchers = false; } catch (Exception) { }
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            _taskbar ??= (ITaskbarList)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"))!)!;
            _taskbar.HrInit();
            _taskbar.DeleteTab(hwnd);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[taskbar] {ex.Message}"); }
    }

    private ITaskbarList? _taskbar;

    [System.Runtime.InteropServices.ComImport, System.Runtime.InteropServices.Guid("56FDF342-FD6D-11d0-958A-006097C9A090"),
     System.Runtime.InteropServices.InterfaceType(System.Runtime.InteropServices.ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
    }

    private void ShowKiosk()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } op) op.Restore();
        AppWindow.Show();
        Activate();
    }

    // ---- Window placement -------------------------------------------------

    private void PlaceOnKioskMonitor()
    {
        var bounds = PickDisplay().OuterBounds;
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(bounds.X, bounds.Y, bounds.Width, bounds.Height));
        SetFullScreen(_settings.Display.FullScreen);
    }

    private DisplayArea PickDisplay()
    {
        // DisplayArea.FindAll() must be indexed, not enumerated (projection quirk).
        var all = DisplayArea.FindAll();
        var displays = new List<DisplayArea>();
        for (var i = 0; i < all.Count; i++) displays.Add(all[i]);

        if (_settings.Display.MonitorIndex is int idx && idx >= 0 && idx < displays.Count)
            return displays[idx];

        var primaryId = DisplayArea.Primary.DisplayId.Value;
        return displays.FirstOrDefault(d => d.DisplayId.Value != primaryId &&
                                            d.OuterBounds.Width == 1920 && d.OuterBounds.Height == 1080)
            ?? DisplayArea.Primary;
    }

    private void SetFullScreen(bool on)
    {
        AppWindow.SetPresenter(on ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Overlapped);
        HideFromTaskbar();
        FullScreenButtonText.Text = on ? "Exit full screen" : "Full screen";
    }

    private bool IsFullScreen => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;

    // ---- Cameras ------------------------------------------------------------

    private void BuildCameras(bool createdNewSettings)
    {
        var cameras = _cameraConfigs = _settings.Cameras.Where(c => c.IsConfigured).ToList();
        if (cameras.Count == 0)
        {
            EmptyState.Visibility = Visibility.Visible;
            EmptyStateDetail.Text = (createdNewSettings ? "A settings file was created for you. " : "") +
                                    $"Add your Reolink cameras to:\n{AppSettings.SettingsPath}\nthen restart the app.";
            StatusText.Text = "Waiting for configuration";
            return;
        }

        foreach (var camera in cameras)
        {
            var tile = new CameraTile(camera);
            tile.Tapped += (s, _) => ToggleFocus((CameraTile)s);
            tile.AspectChanged += (_, _) => LayoutTiles();
            CameraGrid.Children.Add(tile);
            _tiles.Add(tile);
        }
        LayoutTiles();

        _monitor = new MotionMonitor(cameras, TimeSpan.FromSeconds(_settings.MotionPollSeconds), DispatcherQueue);
        _monitor.StateChanged += (i, kinds) => _tiles[i].SetDetection(kinds);
        _monitor.ApiStatusChanged += (i, err) =>
        {
            _tiles[i].SetApiError(err);
            if (err is not null) SystemEvents.Report($"Camera offline: {cameras[i].Name}", err, dedupe: TimeSpan.FromHours(2));
            else if (_cameraWasDown.Remove(i)) SystemEvents.Report($"Camera back online: {cameras[i].Name}");
            if (err is not null) _cameraWasDown.Add(i);
        };
        _monitor.EventStarted += OnEventStarted;
        _monitor.Start();
    }

    private void CameraGrid_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutTiles();

    /// <summary>
    /// Arranges the visible tiles in whichever rows x columns makes each 16:9 video largest
    /// for the space available. In focus mode only the focused tile is visible.
    /// </summary>
    private void LayoutTiles()
    {
        if (_tiles.Count == 0) return;
        List<CameraTile> visible = _focused is null ? _tiles : [_focused];
        if (CameraGrid.ActualWidth <= 0 || CameraGrid.ActualHeight <= 0) return;

        // Each tile is sized to its camera's real aspect ratio. LibVLC's swap chain top-aligns letterboxed
        // video, so a tile with the wrong shape leaves dead space; an exact-shape tile has none.
        var gap = (double)Application.Current.Resources["Gap"];
        var rects = JustifiedLayout.Compute(visible.Select(t => t.VideoAspect).ToList(),
                                            CameraGrid.ActualWidth, CameraGrid.ActualHeight, gap);

        foreach (var t in _tiles)
            t.Visibility = visible.Contains(t) ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < visible.Count; i++)
        {
            var r = rects[i];
            var tile = visible[i];
            tile.HorizontalAlignment = HorizontalAlignment.Left;
            tile.VerticalAlignment = VerticalAlignment.Top;
            tile.Margin = new Thickness(r.X, r.Y, 0, 0);
            tile.Width = Math.Max(1, r.Width);
            tile.Height = Math.Max(1, r.Height);
        }

        BackButton.Visibility = _focused is null ? Visibility.Collapsed : Visibility.Visible;
    }


    /// <summary>Tap a tile to fill the camera area with it; tap it again or press "All cameras" to go back.</summary>
    private void ToggleFocus(CameraTile tile)
    {
        _focused = _focused == tile ? null : tile;
        LayoutTiles();
    }

    private void Unfocus()
    {
        if (_focused is null) return;
        _focused = null;
        LayoutTiles();
    }

    // ---- Events ---------------------------------------------------------------

    private static readonly TimeSpan EventRetention = TimeSpan.FromDays(7);

    /// <summary>Restores the last week of activity (with its pictures) after a restart.</summary>
    private void LoadSavedEvents()
    {
        EventStore.Prune(EventRetention);
        foreach (var ev in EventStore.Load(EventRetention).Take(Math.Max(10, _settings.MaxEvents)))
        {
            WatchEvent(ev);
            _events.Add(ev);
        }
        _ = JudgeUnlabeledAsync();
    }

    private string? CameraWatches(MotionEvent ev) =>
        ev.CameraIndex < _cameraConfigs.Count ? _cameraConfigs[ev.CameraIndex].Watches : null;

    /// <summary>Labels saved event pictures that haven't been judged yet (e.g. from before the decision model was set up).</summary>
    private async Task JudgeUnlabeledAsync()
    {
        if (_judge is null) return;
        foreach (var ev in _events.Where(e => (e.Verdict?.Version ?? 0) < EventVerdict.CurrentVersion && e.Snapshots.Count > 0).Take(20).ToList())
        {
            try
            {
                var jpeg = await File.ReadAllBytesAsync(EventStore.SnapshotPath(ev.Id, ev.Snapshots[^1])!);
                ev.Verdict = await _judge.JudgeAsync(jpeg, ev.CameraName, CameraWatches(ev), CancellationToken.None);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[events] judge failed for {ev.Id}: {ex.Message}");
                await File.AppendAllTextAsync(Path.Combine(EventStore.Directory, "judge.log"), $"{DateTime.Now:s} {ev.Id}: {ex.Message}\n");
            }
        }
        SaveEvents();
    }

    private void WatchEvent(MotionEvent ev) => ev.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName == nameof(MotionEvent.IsActive)) { UpdateActivitySummary(); SaveEvents(); }
        // Take a second picture when motion turns out to be a person or vehicle.
        if (e.PropertyName == nameof(MotionEvent.Label) && ev.Label is "Person" or "Vehicle" && ev.IsActive)
            CaptureEventPicture(ev, 2);
    };

    private void OnEventStarted(MotionEvent ev)
    {
        WatchEvent(ev);
        _events.Insert(0, ev);
        while (_events.Count > Math.Max(10, _settings.MaxEvents))
            _events.RemoveAt(_events.Count - 1);
        CaptureEventPicture(ev, 1);
        SaveEvents();
    }

    private readonly HashSet<string> _capturing = [];

    /// <summary>Grabs a still from the event's camera and saves it with the event (once per picture number).</summary>
    private async void CaptureEventPicture(MotionEvent ev, int n)
    {
        if (!_capturing.Add($"{ev.Id}-{n}") || ev.Snapshots.Contains(n)) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            if (await SnapshotAsync(ev.CameraIndex, cts.Token) is not { Length: > 0 } jpeg) return;
            await EventStore.SaveSnapshotAsync(ev.Id, n, jpeg);
            _gateway?.Cameras?.Offer(ev.CameraIndex, jpeg); // the camera's latest picture for the phone and desk
            ev.AddSnapshot(n); // back on the UI thread after the awaits
            SaveEvents();
            ShowEventPopup(ev); // shows the picture now; the analysis fills in below when it arrives
            if (_judge is not null)
            {
                // Ask the decision model what's in the picture (the later picture wins).
                using var judgeCts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
                ev.Verdict = await _judge.JudgeAsync(jpeg, ev.CameraName, CameraWatches(ev), judgeCts.Token) ?? ev.Verdict;
                SaveEvents();
                if (_popupEvent == ev) FillEventPopup(ev);
            }
            await DescribeEventPictureAsync(ev, n, jpeg);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[events] picture failed for {ev.Id}: {ex.Message}");
            try { File.AppendAllText(Path.Combine(EventStore.Directory, "judge.log"), $"{DateTime.Now:s} {ev.Id}: {ex.Message}\n"); } catch { }
        }
    }

    private EventDescriber? _describer;

    private readonly HashSet<string> _describing = [];

    /// <summary>
    /// Adds a written description of picture n (after the labels, so they show first). Every picture is described
    /// (plain motion gets a short "Nothing visible — ..." line); skipped when a later picture of the event is already in,
    /// or this picture is already described or being described.
    /// </summary>
    private async Task DescribeEventPictureAsync(MotionEvent ev, int n, byte[] jpeg)
    {
        if (_describer is null || !_settings.Assistant.DescribeMotion) return;
        if (ev.Snapshots.Count > 0 && ev.Snapshots[^1] > n) return; // the newer picture gets described instead
        if (ev.HasDescription && ev.DescriptionPicture >= n) return;
        var key = $"{ev.Id}-{n}";
        if (!_describing.Add(key)) return; // one call per picture
        string? text;
        try
        {
            var watches = CameraWatches(ev);
            text = await _describer.DescribeAsync(jpeg, ev.CameraName, watches, EventDescriber.BriefOnly(ev.Verdict, ev.Kinds, watches));
        }
        finally { _describing.Remove(key); }
        if (!ev.SetDescription(text, n)) return; // back on the UI thread
        SaveEvents();
        if (_popupEvent == ev) FillEventPopup(ev);
    }

    private DateTime _lastPrune = DateTime.Now;

    private void SaveEvents()
    {
        var snapshot = _events.ToList();
        var prune = DateTime.Now - _lastPrune > TimeSpan.FromHours(6);
        if (prune) _lastPrune = DateTime.Now;
        _ = Task.Run(() =>
        {
            EventStore.Save(snapshot);
            if (prune) EventStore.Prune(EventRetention);
        });
    }

    // ---- Combined feed: house events from Home Assistant and SideCar's own actions ----

    private readonly ObservableCollection<MotionEvent> _shownEvents = [];
    private readonly HashSet<int> _cameraWasDown = [];

    // ---- Camera event popup --------------------------------------------------------------------
    // When a camera event's picture arrives and the kiosk is idle (nobody touched it for a minute and the
    // assistant isn't in use), show the picture and the AI's analysis for 30 s, with Watch live.

    private static readonly TimeSpan IdleBeforePopup = TimeSpan.FromSeconds(60);
    private const int PopupSeconds = 30;
    private DateTime _lastTouch = DateTime.MinValue;
    private MotionEvent? _popupEvent;
    private DispatcherQueueTimer? _popupTimer;
    private int _popupLeft;

    private void TrackTouches()
    {
        if (Content is UIElement root)
            root.AddHandler(UIElement.PointerPressedEvent,
                new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => _lastTouch = DateTime.Now), handledEventsToo: true);
    }

    private bool KioskIsBusy =>
        DateTime.Now - _lastTouch < IdleBeforePopup || Assistant.IsBusy || PairingPage.Visibility == Visibility.Visible;

    private void ShowEventPopup(MotionEvent ev)
    {
        if (!ev.IsCamera || ev.Snapshots.Count == 0) return;
        // Already showing one? Switch to the newer event. Otherwise only when nobody is using the kiosk.
        if (EventPopup.Visibility != Visibility.Visible && KioskIsBusy) return;
        _popupEvent = ev;
        _popupJoinUrl = null;
        _popupWeather = false;
        _popupWorkstream = null;
        if (EventPopup.Visibility != Visibility.Visible) PlayChime();
        EventPopupImage.Visibility = Visibility.Visible;
        EventPopupAction.Visibility = Visibility.Visible;
        EventPopupActionText.Text = "Watch live";
        EventPopupActionIcon.Glyph = "\uE714";
        FillEventPopup(ev);
        EventPopup.Visibility = Visibility.Visible;
        StartPopupCountdown(PopupSeconds);
    }

    private void StartPopupCountdown(int seconds)
    {
        _popupLeft = seconds;
        EventPopupCountdown.Maximum = seconds;
        EventPopupCountdown.Value = _popupLeft;
        if (_popupTimer is null)
        {
            _popupTimer = DispatcherQueue.CreateTimer();
            _popupTimer.Interval = TimeSpan.FromSeconds(1);
            _popupTimer.Tick += (_, _) =>
            {
                EventPopupCountdown.Value = --_popupLeft;
                if (_popupLeft <= 0) CloseEventPopup();
            };
        }
        _popupTimer.Start();
    }

    // ---- A very subtle chime when a camera event pops up ----
    private static byte[]? _chime;
    private Windows.Media.Playback.MediaPlayer? _chimePlayer;

    /// <summary>Soft two-note "ding" (E6 then A5), quiet, with smooth fades so it never clicks. Made once, in memory.</summary>
    private static byte[] MakeChime()
    {
        const int rate = 24000;
        var notes = new (double Hz, double Seconds)[] { (1318.5, 0.14), (880.0, 0.26) };
        var samples = new List<short>();
        foreach (var (hz, secs) in notes)
        {
            var n = (int)(rate * secs);
            for (var i = 0; i < n; i++)
            {
                var t = (double)i / rate;
                var attack = Math.Min(1, t / 0.008);                // 8 ms fade in
                var decay = Math.Exp(-t * 9);                        // bell-like tail
                var env = attack * decay;
                var v = Math.Sin(2 * Math.PI * hz * t) * 0.6 + Math.Sin(2 * Math.PI * hz * 2 * t) * 0.15;
                samples.Add((short)(v * env * 0.10 * short.MaxValue)); // about 10% volume: very subtle
            }
        }
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + samples.Count * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(samples.Count * 2);
        foreach (var s in samples) w.Write(s);
        return ms.ToArray();
    }

    private async void PlayChime()
    {
        try
        {
            _chime ??= MakeChime();
            var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream)) { writer.WriteBytes(_chime); await writer.StoreAsync(); writer.DetachStream(); }
            stream.Seek(0);
            _chimePlayer?.Dispose();
            _chimePlayer = new Windows.Media.Playback.MediaPlayer { Source = Windows.Media.Core.MediaSource.CreateFromStream(stream, "audio/wav"), Volume = 0.6 };
            _chimePlayer.Play();
        }
        catch { /* a chime must never break the popup */ }
    }

    private void FillEventPopup(MotionEvent ev)
    {
        EventPopupTitle.Text = $"{ev.Label} \u00B7 {ev.CameraName}";
        EventPopupWhen.Text = ev.Start.ToString("dddd h:mm:ss tt");
        EventPopupAi.Text = (ev.Verdict is { } v ? $"AI: {v.Summary}" : "Analyzing…") + (ev.HasDescription ? $"\n{ev.Description}" : "");
        if (ev.Snapshots.Count > 0 && EventStore.SnapshotPath(ev.Id, ev.Snapshots[^1]) is { } path)
            EventPopupImage.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(path)) { DecodePixelWidth = 1400 };
    }

    private void CloseEventPopup()
    {
        _popupTimer?.Stop();
        EventPopup.Visibility = Visibility.Collapsed;
        EventPopupImage.Source = null;
        _popupEvent = null;
        _popupWeather = false;
        _popupWorkstream = null;
    }

    private void EventPopupDismiss_Click(object sender, RoutedEventArgs e) => CloseEventPopup();
    private void EventPopupScrim_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => CloseEventPopup();
    private void EventPopupCard_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => e.Handled = true; // taps on the card don't dismiss

    private void EventPopupLive_Click(object sender, RoutedEventArgs e)
    {
        if (_popupWorkstream is { } card)
        {
            CloseEventPopup();
            ShowWorkStream(card);
            return;
        }
        if (_popupWeather)
        {
            CloseEventPopup();
            ShowWeather();
            return;
        }
        if (_popupJoinUrl is { } join)
        {
            CloseEventPopup();
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(join) { UseShellExecute = true }); } catch { }
            return;
        }
        var index = _popupEvent?.CameraIndex ?? -1;
        CloseEventPopup();
        if (index < 0) return;
        ShowCameras();
        if (index < _tiles.Count) { _focused = _tiles[index]; LayoutTiles(); }
    }

    private void OnSystemEvent(string what, string detail, bool alert) => DispatcherQueue.TryEnqueue(() =>
        AddFeedEvent(MotionEvent.House("system", "SideCar", what, alert ? "\uE7BA" : "\uE9D9", DateTime.Now, detail, alert)));

    private void ShowActivity()
    {
        XView.Visibility = Visibility.Collapsed;
        CalendarView.Visibility = Visibility.Collapsed;
        LinkedInView.Visibility = Visibility.Collapsed;
        HouseView.Visibility = Visibility.Collapsed;
        TasksPageView.Visibility = Visibility.Collapsed;
        WeatherPage.Visibility = Visibility.Collapsed;
        HomePage.Visibility = Visibility.Collapsed;
        ActivityView.Visibility = Visibility.Visible;
        ActivityView.Show();
    }

    private void ActivityTile_Click(object sender, RoutedEventArgs e) => ShowActivity();

    // ---- Calendars: next meeting on the clock tile, amber 15 min before, popup 5 min before ----
    private CalendarService? _calendar;
    private CalendarTools? _calendarTools;
    private readonly HashSet<string> _meetingPopups = [];
    private string? _popupJoinUrl;

    private void ClockTile_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => ShowCalendar();

    private void ShowCalendar()
    {
        XView.Visibility = Visibility.Collapsed;
        HideOverlayPages();
        HomePage.Visibility = Visibility.Collapsed;
        CalendarView.Visibility = Visibility.Visible;
        CalendarView.Show();
    }

    private CalEvent? NextMeeting() => _calendar?.Events
        .Where(e => !e.AllDay && e.ShowAs != "free" && e.End > DateTime.Now && e.Start.Date == DateTime.Today)
        .OrderBy(e => e.Start).FirstOrDefault();

    private void UpdateMeetingTile()
    {
        var next = NextMeeting();
        if (next is null)
        {
            NextMeetingWhen.Text = _calendar?.Problems.Count > 0 ? string.Join(", ", _calendar.Problems.Keys) + " needs sign-in" : "";
            NextMeetingText.Text = _calendar?.Calendars.Count > 0 ? "No more meetings today" : "";
            ClockTile.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["PanelBackground"];
            return;
        }
        var until = next.Start - DateTime.Now;
        NextMeetingWhen.Text = until <= TimeSpan.Zero ? $"Now \u00B7 until {next.End:h:mm} \u00B7 {next.Calendar}"
            : until <= TimeSpan.FromMinutes(60) ? $"In {Math.Ceiling(until.TotalMinutes)} min \u00B7 {next.Calendar}"
            : $"{next.Start:h:mm tt} \u00B7 {next.Calendar}";
        NextMeetingText.Text = next.Subject;
        var soon = until <= TimeSpan.FromMinutes(15) && until > TimeSpan.FromMinutes(-5);
        ClockTile.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[soon ? "TileAmber" : "PanelBackground"];
    }

    // ---- Idea radar: look at newly read posts every 10 minutes (the first time, everything stored) ----
    private IdeaRadar? _ideas;
    private DateTime _lastIdeaCheck = DateTime.Now.AddMinutes(-9); // first look about a minute after start

    private void CheckIdeas()
    {
        if (_ideas is null || _ideas.Busy || DateTime.Now - _lastIdeaCheck < TimeSpan.FromMinutes(10)) return;
        _lastIdeaCheck = DateTime.Now;
        var since = DateTime.Now.AddDays(-14);
        var posts = new List<IdeaRadar.Post>();
        if (_linkedIn is { } li)
            posts.AddRange(li.State.Posts.Values.Where(p => !p.FromProfile && !p.Promoted && p.FirstSeen >= since)
                .Select(p => new IdeaRadar.Post("linkedin", p.Id, p.Author, p.Text, p.Link, p.FirstSeen)));
        if (_x is { } x)
            posts.AddRange(x.State.Posts.Values.Where(p => p.FirstSeen >= since)
                .Select(p => new IdeaRadar.Post("x", p.Id, p.Author, p.Text, p.Link, p.Created)));
        var radar = _ideas;
        _ = Task.Run(() => radar.CatchUpAsync(posts));
    }

    private SideCarMonitor.Mail.MailTriage? _mail;
    private DateTime _lastMailCheck = DateTime.MinValue;

    /// <summary>Hourly mail triage (the first pass a couple of minutes after start).</summary>
    private void CheckMail()
    {
        if (_mail is null || _mail.Busy || DateTime.Now - _lastMailCheck < TimeSpan.FromMinutes(2)) return;
        _lastMailCheck = DateTime.Now;
        if (!_mail.IsDue(DateTime.Now)) return;
        var mail = _mail;
        _ = Task.Run(() => mail.RunAsync());
    }

    private MeetingPrep? _meetingPrep;
    private DateTime _lastMeetingCheck;
    private void CheckMeetings()
    {
        if (_calendar is null || DateTime.Now - _lastMeetingCheck < TimeSpan.FromSeconds(15)) return;
        _lastMeetingCheck = DateTime.Now;
        if (_calendar.IsStale) _ = _calendar.RefreshAsync();
        UpdateMeetingTile();
        // The heads-up: prep note ~30 minutes before (written in the background, then shown and spoken).
        if (_meetingPrep is { } prep && _agent is not null)
            foreach (var e in prep.Due(_calendar.Events, DateTime.Now).Take(1).ToList())
            {
                var facts = MeetingFacts(e);
                _ = Task.Run(() => prep.MakeAsync(e, facts));
            }
        foreach (var e in _calendar.Events.Where(e => !e.AllDay && e.ShowAs != "free"))
        {
            var until = e.Start - DateTime.Now;
            if (until > TimeSpan.Zero && until <= TimeSpan.FromMinutes(5) && _meetingPopups.Add($"{e.Calendar}|{e.Subject}|{e.Start:o}"))
            {
                ShowMeetingPopup(e);
                break;
            }
        }
    }

    /// <summary>What the kiosk knows that the agent can't look up itself: the rest of today and feed posts by these people.</summary>
    private string MeetingFacts(CalEvent e)
    {
        var lines = new List<string>();
        var today = _calendar!.Events.Where(o => !o.AllDay && o.Start.Date == e.Start.Date && o != e).OrderBy(o => o.Start).ToList();
        if (today.Count > 0)
            lines.Add("REST OF THE DAY: " + string.Join("; ", today.Select(o => $"{o.Start:h:mm}-{o.End:h:mm} {o.Subject} ({o.ShowAs}{(o.IsOrganizer ? ", yours" : "")})")));
        var names = (e.Attendees ?? []).Select(a => a.Split('<')[0].Trim()).Append(e.Organizer)
            .Where(n => n.Length > 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var posts = new List<string>();
        foreach (var n in names)
        {
            if (_linkedIn is { } li)
                posts.AddRange(li.State.Posts.Values.Where(p => p.Author.Equals(n, StringComparison.OrdinalIgnoreCase)).OrderByDescending(p => p.FirstSeen).Take(2)
                    .Select(p => $"LinkedIn, {p.Author} ({p.FirstSeen:MMM d}): {(p.Text.Length > 300 ? p.Text[..300] + "\u2026" : p.Text)}"));
            if (_x is { } x)
                posts.AddRange(x.State.Posts.Values.Where(p => p.Author.Equals(n, StringComparison.OrdinalIgnoreCase)).OrderByDescending(p => p.Created).Take(2)
                    .Select(p => $"X, {p.Author} ({p.Created:MMM d}): {(p.Text.Length > 300 ? p.Text[..300] + "\u2026" : p.Text)}"));
        }
        if (posts.Count > 0) lines.Add("RECENT POSTS BY THESE PEOPLE:\n" + string.Join("\n", posts.Take(6)));
        return string.Join("\n", lines);
    }

    /// <summary>The heads-up popup: the prep note with Join; spoken briefly unless you're busy with the assistant or a brief.</summary>
    private void ShowMeetingPrep(MeetingPrep.Prep p)
    {
        if (PairingPage.Visibility == Visibility.Visible || p.Start < DateTime.Now) return;
        _popupEvent = null;
        _popupWeather = false;
        _popupWorkstream = null;
        _popupJoinUrl = p.JoinUrl.Length > 0 ? p.JoinUrl : null;
        var mins = Math.Max(1, (int)Math.Ceiling((p.Start - DateTime.Now).TotalMinutes));
        EventPopupTitle.Text = $"Heads-up: {p.Subject}";
        EventPopupWhen.Text = $"{p.Start:h:mm tt}\u2013{p.End:h:mm tt} \u00B7 in {mins} min \u00B7 {p.Calendar}";
        EventPopupAi.Text = VoiceService.PlainText(p.Text);
        EventPopupImage.Source = null;
        EventPopupImage.Visibility = Visibility.Collapsed;
        EventPopupAction.Visibility = _popupJoinUrl is null ? Visibility.Collapsed : Visibility.Visible;
        EventPopupActionText.Text = "Join";
        EventPopupActionIcon.Glyph = "\uE8AA";
        EventPopup.Visibility = Visibility.Visible;
        StartPopupCountdown(600);
        if (_voice is { } voice && !Assistant.IsBusy && _briefSpeech is null)
        {
            var goal = p.Text.Split('\n').Select(l => l.Trim().TrimStart('-', '*', ' ')).FirstOrDefault(l => l.StartsWith("Goal", StringComparison.OrdinalIgnoreCase));
            _ = voice.SpeakAsync($"Heads-up: {p.Subject} starts in {mins} minutes. The prep note is on screen." + (goal is null ? "" : " " + goal), CancellationToken.None);
        }
    }

    /// <summary>The 5-minute reminder: same popup as camera events, with Join for online meetings.</summary>
    private void ShowMeetingPopup(CalEvent e)
    {
        if (PairingPage.Visibility == Visibility.Visible) return;
        _popupEvent = null;
        _popupWeather = false;
        _popupWorkstream = null;
        _popupJoinUrl = e.JoinUrl.Length > 0 ? e.JoinUrl : null;
        EventPopupTitle.Text = e.Subject;
        EventPopupWhen.Text = $"{e.Start:h:mm tt}\u2013{e.End:h:mm tt} \u00B7 in {Math.Max(1, Math.Ceiling((e.Start - DateTime.Now).TotalMinutes))} min \u00B7 {e.Calendar}";
        EventPopupAi.Text = _meetingPrep?.Find(e) is { } prep ? VoiceService.PlainText(prep.Text)
            : string.Join(" \u00B7 ", new[] { e.Location, e.Organizer.Length > 0 ? $"Organizer: {e.Organizer}" : "", e.JoinUrl.Length > 0 ? "Online meeting" : "" }.Where(s => s.Length > 0));
        EventPopupImage.Source = null;
        EventPopupImage.Visibility = Visibility.Collapsed;
        EventPopupAction.Visibility = _popupJoinUrl is null ? Visibility.Collapsed : Visibility.Visible;
        EventPopupActionText.Text = "Join";
        EventPopupActionIcon.Glyph = "\uE8AA";
        EventPopup.Visibility = Visibility.Visible;
        StartPopupCountdown(300); // stays up until it starts (or you dismiss it)
    }

    // ---- Reminders: due ones stay on screen until handled; spoken when due and every 15 minutes while ignored ----
    private ReminderService? _reminders;
    private readonly Dictionary<string, DateTime> _reminderSpoken = [];

    private void UpdateReminderBar()
    {
        var due = _reminders?.Due(DateTime.Now) ?? [];
        ReminderBar.Visibility = due.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (due.Count == 0) return;
        var r = due[0];
        ReminderBar.Tag = r.Id;
        ReminderText.Text = r.Text;
        ReminderWhen.Text = $"Reminder \u00B7 due {r.Due:ddd h:mm tt}" + (r.Repeats ? $" \u00B7 {r.RepeatText}" : "") +
                            (r.Snoozes > 0 ? $" \u00B7 snoozed {r.Snoozes}\u00D7" : "") + (due.Count > 1 ? $" \u00B7 {due.Count - 1} more" : "");
    }

    private DateTime _lastReminderCheck;
    private void CheckReminders()
    {
        if (_reminders is null || DateTime.Now - _lastReminderCheck < TimeSpan.FromSeconds(10)) return;
        _lastReminderCheck = DateTime.Now;
        UpdateReminderBar();
        // Say it out loud when it comes due, and again every 15 minutes while it's ignored (not while you're using the assistant).
        foreach (var r in _reminders.Due(DateTime.Now))
        {
            if (_reminderSpoken.TryGetValue(r.Id, out var at) && DateTime.Now - at < TimeSpan.FromMinutes(15)) continue;
            if (Assistant.IsBusy || _briefSpeech is not null) break;
            _reminderSpoken[r.Id] = DateTime.Now;
            _ = SayAsync($"Reminder: {r.Text}");
            break;
        }
    }

    private async Task SayAsync(string text)
    {
        if (_voice is null) return;
        try
        {
            var wav = await _voice.SynthesizeWavAsync(text, CancellationToken.None);
            var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream)) { writer.WriteBytes(wav); await writer.StoreAsync(); writer.DetachStream(); }
            stream.Seek(0);
            var player = new Windows.Media.Playback.MediaPlayer { Source = Windows.Media.Core.MediaSource.CreateFromStream(stream, "audio/wav") };
            player.MediaEnded += (_, _) => player.Dispose();
            player.Play();
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[reminder] couldn't speak: {ex.Message}"); }
    }

    private void Reminder_Click(object sender, RoutedEventArgs e)
    {
        if (_reminders is null || ReminderBar.Tag is not string id) return;
        var tag = (string)((Button)sender).Tag;
        var error = tag switch
        {
            "done" => _reminders.Act(id, "done"),
            "todo" => _reminders.Act(id, "todo"),
            _ => _reminders.Act(id, "snooze", int.Parse(tag)),
        };
        if (error is not null) ReminderWhen.Text = error;
        _reminderSpoken.Remove(id);
        UpdateReminderBar();
    }

    // ---- decide: quick judgements by Microsoft-Decision (read-only, rate limited) ----
    private DecisionTool? _decide;

    // ---- Web search (Foundry Web IQ) ----
    private WebSearch? _webSearch;

    private async Task<object?> WebSearchAsync(AgentHost.ToolCall call)
    {
        if (_webSearch is null) return new { error = "Web search isn't set up (assistant.foundryProject in settings)." };
        var q = call.Args?["query"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
        if (q.Length == 0) return new { error = "Need a query." };
        try { return await Task.Run(() => _webSearch.SearchAsync(q)); }
        catch (Exception ex) { return new { error = ex.Message }; }
    }

    // ---- Vision: attached pictures and camera pictures (the agent gets text, never the bytes) ----
    private Vision? _vision;
    private ShareService? _share;
    private CameraFeed? _cameraFeed;
    /// <summary>Camera pictures shared by the gateway (phone, desk) and the agent's camera_look.</summary>
    private CameraFeed Cameras => _cameraFeed ??= new CameraFeed(() => _cameraConfigs);

    private static string ArgText(AgentHost.ToolCall call, string key) =>
        call.Args?[key] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";

    private async Task<object?> LookAtImageAsync(AgentHost.ToolCall call)
    {
        if (_share is null) return new { error = "Pictures aren't available." };
        var id = ArgText(call, "attachment");
        if (!Attachments.IsValidId(id)) return new { error = "Pass the attachment id from the message, like att_0123456789ab." };
        var question = ArgText(call, "question");
        return new { attachment = id, sees = await Task.Run(() => _share.LookAsync(id, question.Length > 0 ? question : null)) };
    }

    private async Task<object?> CameraLookAsync(AgentHost.ToolCall call)
    {
        if (_vision is null) return new { error = "The kiosk can't look at pictures (assistant.foundryProject isn't set)." };
        var feed = Cameras;
        var names = feed.Names;
        var name = ArgText(call, "camera");
        var index = names.ToList().FindIndex(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (index < 0 && name.Length > 0)
        {
            var partial = names.Select((n, i) => (n, i)).Where(x => x.n.Contains(name, StringComparison.OrdinalIgnoreCase)
                || name.Contains(x.n, StringComparison.OrdinalIgnoreCase)).ToList();
            if (partial.Count == 1) index = partial[0].i;
        }
        if (index < 0) return new { error = $"No camera called '{name}'.", cameras = names };
        var battery = feed.IsBattery(index);
        // Never wake a battery camera from a background turn (no user words behind it).
        var background = _agent?.TurnText(call.Turn) is null;
        var fresh = battery && !background && call.Args?["fresh"] is System.Text.Json.Nodes.JsonValue fv && fv.TryGetValue<bool>(out var f) && f;
        var shot = await feed.GetAsync(index, fresh, CancellationToken.None);
        if (shot is null) return new { error = $"No picture from {names[index]} yet." + (battery && !fresh ? " It's a battery camera: ask with fresh=true to wake it." : "") };
        var question = ArgText(call, "question");
        try
        {
            var sees = await Task.Run(() => _vision.LookAsync(shot.Full, "image/jpeg", question.Length > 0 ? question : null));
            var age = DateTime.Now - shot.At;
            return new
            {
                camera = names[index], battery, sees,
                takenAt = shot.At.ToString("ddd MMM d h:mm:ss tt"),
                minutesAgo = Math.Round(age.TotalMinutes, 1),
                lastStoredPicture = (battery && !fresh) || age > TimeSpan.FromMinutes(1),
                note = battery && !fresh ? (background ? "Battery camera: its last stored picture (background tasks never wake it)." : "Battery camera: its last stored picture; fresh=true wakes it.") : null,
            };
        }
        catch (Exception ex) { return new { error = ex.Message }; }
    }

    // ---- Context.dev MCP (assistant.contextDev; the key stays in the kiosk) ----
    private ContextDevMcp? _contextDev;

    private Task<object?> ContextDevAsync(AgentHost.ToolCall call)
    {
        if (_contextDev is null)
            return Task.FromResult<object?>(new { error = "Context.dev isn't set up (no context-dev-key.txt)." });
        var userText = _agent?.TurnText(call.Turn); // read on the UI thread
        return Task.Run(() => _contextDev.HandleAsync(call, userText));
    }

    // ---- Flights (Duffel, read-only) ----
    private FlightSearch? _flights;

    private async Task<object?> FlightSearchAsync(AgentHost.ToolCall call)
    {
        _flights ??= FlightSearch.Create();
        if (_flights is null) return new { error = "Flight search isn't set up (no duffel-token.txt)." };
        var a = call.Args;
        string S(string k) => a?[k] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
        DateOnly? D(string k) => DateOnly.TryParse(S(k), out var d) ? d : null;
        if (D("departFrom") is not { } df) return new { error = "Need departFrom as a date, e.g. 2026-12-10." };
        try
        {
            var airline = S("airline");
            var nonstop = a?["nonstopOnly"] is System.Text.Json.Nodes.JsonValue nv && nv.TryGetValue<bool>(out var b) && b;
            var result = await Task.Run(() => _flights.SearchAsync(S("from").ToUpperInvariant(), S("to").ToUpperInvariant(), df, D("departTo") ?? df,
                D("returnFrom"), D("returnTo"), airline.Length == 0 ? "UA" : airline, nonstop));
            SystemEvents.Report("Flight search", $"{S("from")}-{S("to")} {df:MMM d}" + (_flights.TestMode ? " (test data)" : ""));
            return result;
        }
        catch (Exception ex) { return new { error = ex.Message }; }
    }

    // ---- Morning (8 AM) and evening (8 PM) briefs ----
    private BriefService? _briefs;
    private Brief? _shownBrief;
    private DateTime _lastBriefAttempt;

    private void CheckBriefs()
    {
        if (_briefs?.Due(DateTime.Now) is not { } kind || DateTime.Now - _lastBriefAttempt < TimeSpan.FromMinutes(15)) return;
        _lastBriefAttempt = DateTime.Now;
        _ = Task.Run(() => _briefs.MakeAsync(kind));
    }

    private void ShowBrief(Brief? b)
    {
        _shownBrief = b;
        BriefTitle.Text = b?.Title ?? "No brief yet";
        Controls.TickerText.Set(BriefText, b?.Text ?? "Briefs are made at 8 AM and 8 PM. Tap Make it now for one now.");
        BriefRemake.Content = "Make it now";
        BriefRemake.IsEnabled = true;
        BriefPopup.Visibility = Visibility.Visible;
    }

    private CancellationTokenSource? _briefSpeech;
    private Windows.Media.Playback.MediaPlayer? _briefPlayer;

    /// <summary>
    /// Reads the brief aloud in the assistant's MAI voice. The audio is synthesized first and played by our own
    /// player (not straight to the speaker), so Stop and Dismiss cut it off immediately.
    /// </summary>
    private async void BriefPlay_Click(object sender, RoutedEventArgs e)
    {
        if (_briefSpeech is not null) { StopBriefSpeech(); return; }
        if (_voice is null || _shownBrief is null) { BriefPlayText.Text = "No voice"; return; }
        var cts = _briefSpeech = new CancellationTokenSource();
        BriefPlayText.Text = "Stop";
        BriefPlayIcon.Glyph = "\uE71A";
        try
        {
            // Read it as speech: drop the "- " bullets, end each line as a sentence.
            var spoken = $"{_shownBrief.Title.Replace(" \u00B7 ", ", ")}. " +
                         string.Join(" ", _shownBrief.Text.Split('\n').Select(l => l.Trim().TrimStart('-', ' ').Trim()).Where(l => l.Length > 0)
                             .Select(l => l.EndsWith('.') ? l : l + "."));
            var wav = await _voice.SynthesizeWavAsync(spoken, cts.Token);
            if (cts.IsCancellationRequested) return;
            var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            using (var writer = new Windows.Storage.Streams.DataWriter(stream))
            {
                writer.WriteBytes(wav);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            if (cts.IsCancellationRequested) return;
            var player = _briefPlayer = new Windows.Media.Playback.MediaPlayer
            {
                Source = Windows.Media.Core.MediaSource.CreateFromStream(stream, "audio/wav"),
            };
            player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() => { if (_briefPlayer == player) StopBriefSpeech(); });
            PlaybackMemory.Track(player, $"brief:{_shownBrief.At:o}");
            player.Play();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            BriefText.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"\n\n(Couldn't play: {ex.Message})" });
            StopBriefSpeech();
        }
    }

    /// <summary>Stops brief playback right away (Stop, Dismiss, or when it finishes).</summary>
    private void StopBriefSpeech()
    {
        _briefSpeech?.Cancel();
        _briefSpeech?.Dispose();
        _briefSpeech = null;
        if (_briefPlayer is { } player)
        {
            _briefPlayer = null;
            player.Pause();
            player.Source = null;
            player.Dispose();
        }
        BriefPlayText.Text = "Play";
        BriefPlayIcon.Glyph = "\uE768";
    }

    private void BriefDismiss_Click(object sender, RoutedEventArgs e)
    {
        StopBriefSpeech();
        if (_shownBrief is { } b) _briefs?.Dismiss(b);
        BriefPopup.Visibility = Visibility.Collapsed;
    }

    private async void BriefRemake_Click(object sender, RoutedEventArgs e)
    {
        if (_briefs is null) return;
        BriefRemake.IsEnabled = false;
        BriefRemake.Content = "Making it\u2026";
        var kind = DateTime.Now.Hour is >= 4 and < 15 ? "morning" : "evening";
        var b = await Task.Run(() => _briefs.MakeAsync(kind));
        if (b is null) { BriefRemake.Content = "Couldn't make it"; BriefRemake.IsEnabled = true; }
    }

    /// <summary>Called from the brief's background thread: gathers the facts on the UI thread, where they live.</summary>
    private System.Text.Json.Nodes.JsonObject GatherBriefFactsOnUi(string kind)
    {
        var done = new TaskCompletionSource<System.Text.Json.Nodes.JsonObject>();
        if (!DispatcherQueue.TryEnqueue(() =>
            {
                try { done.SetResult(GatherBriefFacts(kind)); } catch (Exception ex) { done.SetException(ex); }
            }))
            throw new InvalidOperationException("The kiosk is closing");
        return done.Task.WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult();
    }

    /// <summary>The facts a brief is written from (UI thread).</summary>
    private System.Text.Json.Nodes.JsonObject GatherBriefFacts(string kind)
    {
        var J = (object? o) => System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(o));
        var now = DateTime.Now;
        var morning = kind == "morning";
        var since = morning ? now.Date.AddDays(-1).AddHours(20) : now.Date.AddHours(6);
        var calDay = morning ? now.Date : now.Date.AddDays(1);
        object? weather = null;
        try { weather = _tempest is null ? null : LocalWeatherForAgent(); } catch { }

        var events = (_calendar?.Events ?? []).Where(e => e.Start.Date == calDay || (e.AllDay && e.Start.Date <= calDay && e.End.Date > calDay))
            .Select(e => new { e.Calendar, e.Subject, start = e.AllDay ? "all day" : e.Start.ToString("h:mm tt"), end = e.End.ToString("h:mm tt"), online = e.JoinUrl.Length > 0, e.Location });

        object? tasks = null;
        try
        {
            if (_taskService is { } ts)
            {
                var today = DateOnly.FromDateTime(now);
                tasks = new
                {
                    today = ts.View(SideCarTasks.TaskView.Today).Select(t => new { t.Title, date = t.Date?.ToString("ddd MMM d") }),
                    needsMe = ts.View(SideCarTasks.TaskView.NeedsMe).Select(t => t.Title),
                    upcoming = ts.View(SideCarTasks.TaskView.Upcoming).Where(t => t.Date is { } d && d <= today.AddDays(3)).Select(t => new { t.Title, date = t.Date?.ToString("ddd MMM d") }),
                    doneToday = morning ? null : ts.View(SideCarTasks.TaskView.Done).Take(15).Select(t => t.Title),
                };
            }
        }
        catch { }

        var feed = _events.ToList().Where(e => e.Start >= since).ToList();
        var activity = new
        {
            cameraEvents = feed.Count(e => e.IsCamera),
            worthALook = feed.Where(e => e.Alert).Take(10).Select(e => $"{e.Start:h:mm tt} {e.Label} at {e.CameraName}: {e.VerdictText}" + (e.HasDescription ? $" ({e.Description})" : "")),
            doorsAndLocks = feed.Where(e => e.Source == "door").Take(10).Select(e => $"{e.Start:h:mm tt} {e.Label}: {e.CameraName} {e.Detail}"),
            weatherAlerts = feed.Where(e => e.Source == "weather").Take(8).Select(e => $"{e.Start:h:mm tt} {e.Label}: {e.Detail}"),
            sidecarSafeguards = feed.Where(e => e.Source is "system" or "sidecar" && (e.Alert || e.Label.StartsWith("Stopped") || e.Label.Contains("blocked"))).Take(8).Select(e => $"{e.Start:h:mm tt} {e.Label} {e.Detail}"),
        };

        var li = _linkedIn?.State;
        var facts = new System.Text.Json.Nodes.JsonObject
        {
            ["now"] = now.ToString("dddd MMMM d, h:mm tt"),
            ["kind"] = kind,
            ["weather_now"] = J(weather),
            ["weather_coming"] = J(WeatherOutlookForBrief(morning)),
            [morning ? "meetings_today" : "meetings_tomorrow"] = J(events),
            ["todos"] = J(tasks),
            [morning ? "activity_overnight" : "activity_today"] = J(activity),
            ["house"] = J(new { lightsOn = HouseTileValue.Text, homeControlPaused = _home?.PausedReason }),
            ["linkedin_digest"] = morning && li?.DigestAt?.Date == now.Date ? li.Digest : null,
        };
        AddMoneyBriefFacts(facts, morning); // workstream, stocks, retirement, scheduled (MainWindow.BriefFacts.cs)
        return facts;
    }

    // ---- X tile ----
    private XFeed? _x;

    private void XTile_Click(object sender, RoutedEventArgs e)
    {
        HideOverlayPages();
        HomePage.Visibility = Visibility.Collapsed;
        XView.Visibility = Visibility.Visible;
        XView.Show();
    }

    private void UpdateXTile()
    {
        if (_x is null) { XTileValue.Text = "--"; XTileDetail.Text = "Not signed in"; return; }
        var signal = _x.Signal.ToList();
        XTileValue.Text = _x.State.LastUpdate is null ? "--" : signal.Count.ToString();
        XTileDetail.Text = _x.State.LastUpdate is null ? "Tap, then Update" : string.Join(", ", signal.Select(p => p.Author).Distinct().Take(3));
    }

    // ---- LinkedIn tile ----
    private LinkedInFeed? _linkedIn;

    private Window? _mailWindow;

    // ---- Notes (the master copy in notes.folder; the page here, the gateway for the desk and phone) ----

    private NoteStore? _notes;
    private bool _notesTried;

    /// <summary>The notes store, made on first use (null if the folder can't be used; reported once).</summary>
    private NoteStore? Notes
    {
        get
        {
            if (_notesTried) return _notes;
            _notesTried = true;
            try { _notes = new NoteStore(_settings.Notes.Folder); }
            catch (Exception ex) { SystemEvents.Report("Notes folder unavailable", $"{_settings.Notes.Folder}: {ex.Message}", alert: true); return null; }
            NotesView.Initialize(_notes);
            NotesView.HomeRequested += ShowHome;
            NotesView.SwitcherRequested += OpenSwitcher;
            _ = WatchNotesTileAsync(_notes);
            return _notes;
        }
    }

    private void NotesTile_Click(object sender, RoutedEventArgs e)
    {
        _ = Notes;
        HideOverlayPages();
        HomePage.Visibility = Visibility.Collapsed;
        NotesView.Visibility = Visibility.Visible;
        NotesView.Show();
    }

    /// <summary>Notes tile: how many notes, kept current as they change anywhere.</summary>
    private async Task WatchNotesTileAsync(NoteStore store)
    {
        long seen = 0;
        while (true)
        {
            try
            {
                var count = await Task.Run(() => store.List().Notes.Count);
                DispatcherQueue.TryEnqueue(() => NotesTileValue.Text = count.ToString());
                seen = await store.WaitForChangeAsync(seen == 0 ? store.Stamp : seen, TimeSpan.FromMinutes(5), CancellationToken.None);
            }
            catch (Exception) { await Task.Delay(TimeSpan.FromMinutes(1)); }
        }
    }

    /// <summary>
    /// Mail opens in its own window, maximized on the main display (not the kiosk's), sized for a desk monitor.
    /// With only the kiosk screen connected it opens as a page here.
    /// </summary>
    private bool OpenMailWindow()
    {
        var kioskArea = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest);
        var areas = Microsoft.UI.Windowing.DisplayArea.FindAll();
        Microsoft.UI.Windowing.DisplayArea? target = null;
        for (var n = 0; n < areas.Count; n++)
        {
            var d = areas[n];
            if (d.DisplayId.Value == kioskArea.DisplayId.Value) continue;
            if (target is null || d.IsPrimary || (!target.IsPrimary && d.WorkArea.Width * d.WorkArea.Height > target.WorkArea.Width * target.WorkArea.Height)) target = d;
        }
        if (target is null) return false;
        if (_mailWindow is not null)
        {
            try { _mailWindow.Activate(); return true; } catch { _mailWindow = null; }
        }
        var page = new Controls.MailPage(0.55) { InWindow = true };
        page.Initialize(_mail);
        var w = new Window { Title = "SideCar Mail", Content = page };
        if (_mail is not null)
        {
            Action changed = () => w.DispatcherQueue.TryEnqueue(() => page.Render());
            _mail.Changed += changed;
            w.Closed += (_, _) => { _mail.Changed -= changed; _mailWindow = null; };
        }
        else w.Closed += (_, _) => _mailWindow = null;
        var wa = target.WorkArea;
        w.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(wa.X + 40, wa.Y + 40, Math.Max(800, wa.Width - 80), Math.Max(600, wa.Height - 80)));
        if (w.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op) op.Maximize();
        _mailWindow = w;
        w.Activate();
        page.Show();
        return true;
    }

    private void MailTile_Click(object sender, RoutedEventArgs e)
    {
        if (OpenMailWindow()) return;
        HideOverlayPages();
        HomePage.Visibility = Visibility.Collapsed;
        MailView.Visibility = Visibility.Visible;
        MailView.Show();
    }

    /// <summary>Mail tile: how many were sorted in the last 24 hours, and how many were kept for you.</summary>
    private void UpdateMailTile()
    {
        if (_mail is null) { MailTileValue.Text = "--"; MailTileDetail.Text = "Not set up"; return; }
        var open = _mail.OpenDigests();
        MailTileValue.Text = open.Sum(g => g.Sorted).ToString();
        MailTileDetail.Text = (_mail.Data.Trial ? "Trial · " : "") + (_mail.Busy && _mail.Progress.Length > 0 ? _mail.Progress : open.Count == 0 ? (_mail.Busy ? "Triaging…" : "All caught up")
            : $"{open.Count} digest{(open.Count == 1 ? "" : "s")} to hear");
    }

    private void IdeasTile_Click(object sender, RoutedEventArgs e)
    {
        HideOverlayPages();
        HomePage.Visibility = Visibility.Collapsed;
        IdeasView.Visibility = Visibility.Visible;
        IdeasView.Show();
    }

    /// <summary>Ideas tile: how many new ideas, and the best one's title.</summary>
    private void UpdateIdeasTile()
    {
        if (_ideas is null) { IdeasTileValue.Text = "--"; IdeasTileDetail.Text = "Add pmcollab-profile.md to turn on"; return; }
        var ranked = _ideas.Ranked().ToList();
        IdeasTileValue.Text = ranked.Count(i => i.Status == "new").ToString();
        IdeasTileDetail.Text = ranked.FirstOrDefault()?.Title ?? (_ideas.Busy ? "Reading your feeds" : "No ideas yet");
    }

    private void LinkedInTile_Click(object sender, RoutedEventArgs e)
    {
        XView.Visibility = Visibility.Collapsed;
        HideOverlayPages();
        HomePage.Visibility = Visibility.Collapsed;
        LinkedInView.Visibility = Visibility.Visible;
        LinkedInView.Show();
    }

    private void UpdateLinkedInTile()
    {
        if (_linkedIn is null) return;
        var s = _linkedIn.State;
        var today = _linkedIn.Signal.Where(p => p.FirstSeen.Date == DateTime.Today).ToList();
        LinkedInTileValue.Text = s.LastRun is null ? "--" : today.Count.ToString();
        LinkedInTileDetail.Text = s.NeedsAttention ? "Needs sign-in" : s.LastRun is null ? "Not read yet"
            : today.Count > 0 ? string.Join(", ", today.Select(p => p.Author).Distinct().Take(3)) : "Nothing worth it today";
    }

    /// <summary>Daily read (about 7 AM), checked once a minute from the clock.</summary>
    private DateTime _lastLinkedInCheck;
    private void CheckLinkedInSchedule()
    {
        if (_linkedIn is null || DateTime.Now - _lastLinkedInCheck < TimeSpan.FromMinutes(1)) return;
        _lastLinkedInCheck = DateTime.Now;
        if (!_linkedIn.IsRunning && _linkedIn.IsDue(DateTime.Now)) _ = Task.Run(() => _linkedIn.RunAsync(manual: false));
    }

    /// <summary>Hides the full-screen pages that sit over Home and Cameras.</summary>
    private void HideOverlayPages()
    {
        ActivityView.Visibility = Visibility.Collapsed;
        HouseView.Visibility = Visibility.Collapsed;
        TasksPageView.Visibility = Visibility.Collapsed;
        WeatherPage.Visibility = Visibility.Collapsed;
        LinkedInView.Visibility = Visibility.Collapsed;
        CalendarView.Visibility = Visibility.Collapsed;
        XView.Visibility = Visibility.Collapsed;
        IdeasView.Visibility = Visibility.Collapsed;
        WorkStreamView.Visibility = Visibility.Collapsed;
        StocksView.Visibility = Visibility.Collapsed;
        MailView.Visibility = Visibility.Collapsed;
        ScheduledView.Visibility = Visibility.Collapsed;
        if (NotesView.Visibility == Visibility.Visible) { NotesView.Hide(); NotesView.Visibility = Visibility.Collapsed; }
    }
    private string _activityFilter = "all";
    private HomeEventStream? _houseEvents;

    private void ActivityFilter_Click(object sender, RoutedEventArgs e)
    {
        _activityFilter = (string)((Button)sender).Tag;
        RebuildShownEvents();
    }

    private bool ShowInFilter(MotionEvent ev) => !ev.Cleared && _activityFilter switch
    {
        "camera" => ev.IsCamera,
        "door" => ev.Source == "door",
        "house" => ev.Source is "house" or "sidecar",
        "system" => ev.Source is "system" or "sidecar",
        _ => true,
    };

    private void RebuildShownEvents()
    {
        _shownEvents.Clear();
        foreach (var ev in _events) if (ShowInFilter(ev)) _shownEvents.Add(ev);
        foreach (var b in ActivityFilters.Children.OfType<Button>())
            b.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
                (string)b.Tag == _activityFilter ? "TileCobalt" : "PanelBackground"];
        NoEventsText.Visibility = _shownEvents.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void StartHouseEvents()
    {
        _houseEvents = HomeEventStream.Create(_settings.Assistant.HomeAssistantUrl, _settings.Cameras.Select(c => c.Name).ToList());
        if (_houseEvents is not null)
        {
            _houseEvents.Happened += e => DispatcherQueue.TryEnqueue(() => AddHouseEvent(e));
            _houseEvents.Start();
        }
        if (_home is not null)
            _home.AgentActed += (where, what, blocked) => DispatcherQueue.TryEnqueue(() =>
                AddFeedEvent(MotionEvent.House("sidecar", where, blocked ? $"SideCar blocked: {what.ToLowerInvariant()}" : $"SideCar: {what.ToLowerInvariant()}",
                    "\uE99A", DateTime.Now, blocked ? "Paused home control" : null, alert: blocked)));
    }

    private void AddFeedEvent(MotionEvent ev)
    {
        _events.Insert(0, ev);
        while (_events.Count > Math.Max(10, _settings.MaxEvents)) _events.RemoveAt(_events.Count - 1);
        SaveEvents();
    }

    private async void AddHouseEvent(HouseEvent e)
    {
        var who = e.Who switch { "device" => "", "automation" => "by an automation", _ => $"by {e.Who}" };
        var ev = MotionEvent.House(e.Source, e.Where, e.What, e.Glyph, e.At, who, alert: e.Risky && _judge is null);
        AddFeedEvent(ev);
        if (e.Source != "door" || _judge is null) return;
        try
        {
            // The decision model decides whether a door, lock, garage or alarm event deserves a "Look now".
            var recent = new System.Text.Json.Nodes.JsonArray(_events.Where(x => x.Source == "door" && x != ev).Take(8)
                .Select(x => (System.Text.Json.Nodes.JsonNode)System.Text.Json.Nodes.JsonValue.Create($"{x.Start:ddd h:mm tt} {x.Label}: {x.CameraName}")!).ToArray());
            var odd = await _judge.OddHouseEventAsync(new System.Text.Json.Nodes.JsonObject
            {
                ["now"] = DateTime.Now.ToString("dddd h:mm tt"),
                ["event"] = $"{e.What}: {e.Where}",
                ["who"] = e.Who,
                ["recent_events"] = recent,
            });
            if (odd >= 0.6) { ev.Alert = true; SaveEvents(); }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[events] house judge failed: {ex.Message}");
            if (e.Risky) { ev.Alert = true; SaveEvents(); }
        }
    }

    private void EventList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MotionEvent ev && ev.CameraIndex >= 0 && ev.CameraIndex < _tiles.Count)
        {
            _focused = _tiles[ev.CameraIndex];
            LayoutTiles();
        }
    }

    private void UpdateActivitySummary()
    {
        NoEventsText.Visibility = _shownEvents.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var active = _events.Count(e => e.IsActive);
        ActiveCountText.Text = active > 0 ? $"{active} active" : "";
    }

    private void Tick()
    {
        var now = DateTime.Now;
        HomeClockText.Text = now.ToString("h:mm");
        HomeDateText.Text = now.ToString("dddd, MMMM d");
        CamerasClockText.Text = now.ToString("h:mm");
        WeatherClockText.Text = now.ToString("h:mm");
        foreach (var ev in _events)
            if (ev.IsActive) ev.UpdateDuration();

        var live = _tiles.Count(t => t.IsPlaying);
        if (_tiles.Count > 0)
            StatusText.Text = $"{live} of {_tiles.Count} cameras live";
        UpdateLiveTiles(live);
        CheckReminders();
        CheckScheduledJobs();
        CheckBriefs();
        CheckMeetings();
        CheckIdeas();
        CheckMail();
        CheckLinkedInSchedule();
        if (HomePage.Visibility == Visibility.Visible) RefreshHouseTile();
        UpdateWeatherStatus();
    }

    // ---- Navigation -----------------------------------------------------------------
    // The Cameras page is always underneath; Weather and Home are opaque pages layered on top.

    // ---- To-do --------------------------------------------------------------------------------

    private void StartTasks()
    {
        try
        {
            var store = new SideCarTasks.TaskStore(App.TasksPath);
            _taskService = new SideCarTasks.TaskService(store);
            TasksPageView.Initialize(_taskService, null);
            TasksPageView.HomeRequested += ShowHome;
            store.Changed += _ => DispatcherQueue.TryEnqueue(UpdateTasksTile);
            UpdateTasksTile();
            // Durable daily rollover + brief, even when the kiosk isn't running.
            var exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (exe is not null)
                _ = Task.Run(() => System.Diagnostics.Debug.WriteLine("[tasks] scheduled task: " + TaskAssistant.RegisterScheduledTask(exe)));
        }
        catch (Exception ex)
        {
            TasksTileDetail.Text = "To-do unavailable";
            System.Diagnostics.Debug.WriteLine($"[tasks] failed to start: {ex.Message}");
        }
    }

    private void UpdateTasksTile()
    {
        if (_taskService is null) return;
        var today = _taskService.View(SideCarTasks.TaskView.Today);
        var needs = _taskService.View(SideCarTasks.TaskView.NeedsMe);
        TasksTileValue.Text = today.Count.ToString();
        TasksTileDetail.Text = needs.Count > 0 ? $"{needs.Count} need{(needs.Count == 1 ? "s" : "")} you"
                             : today.FirstOrDefault() is { } first ? first.Title : "Nothing for today";
        TasksTile.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[needs.Count > 0 ? "TileCrimson" : "TileEmerald"];
    }

    private void TasksTile_Click(object sender, RoutedEventArgs e) => ShowTasks();

    private void ShowTasks()
    {
        XView.Visibility = Visibility.Collapsed;
        CalendarView.Visibility = Visibility.Collapsed;
        LinkedInView.Visibility = Visibility.Collapsed;
        ActivityView.Visibility = Visibility.Collapsed;
        HouseView.Visibility = Visibility.Collapsed;
        WeatherPage.Visibility = Visibility.Collapsed;
        HomePage.Visibility = Visibility.Collapsed;
        TasksPageView.Visibility = Visibility.Visible;
        TasksPageView.Show();
    }

    private void ShowHome()
    {
        if (NotesView.Visibility == Visibility.Visible) { NotesView.Hide(); NotesView.Visibility = Visibility.Collapsed; }
        XView.Visibility = Visibility.Collapsed;
        IdeasView.Visibility = Visibility.Collapsed;
        WorkStreamView.Visibility = Visibility.Collapsed;
        StocksView.Visibility = Visibility.Collapsed;
        MailView.Visibility = Visibility.Collapsed;
        ScheduledView.Visibility = Visibility.Collapsed;
        CalendarView.Visibility = Visibility.Collapsed;
        LinkedInView.Visibility = Visibility.Collapsed;
        ActivityView.Visibility = Visibility.Collapsed;
        HouseView.Visibility = Visibility.Collapsed;
        TasksPageView.Visibility = Visibility.Collapsed;
        WeatherPage.Visibility = Visibility.Collapsed;
        HomePage.Visibility = Visibility.Visible;
    }

    private void ShowCameras()
    {
        XView.Visibility = Visibility.Collapsed;
        CalendarView.Visibility = Visibility.Collapsed;
        LinkedInView.Visibility = Visibility.Collapsed;
        ActivityView.Visibility = Visibility.Collapsed;
        HouseView.Visibility = Visibility.Collapsed;
        TasksPageView.Visibility = Visibility.Collapsed;
        WeatherPage.Visibility = Visibility.Collapsed;
        HomePage.Visibility = Visibility.Collapsed;
        LayoutTiles();
    }

    private void ShowWeather()
    {
        XView.Visibility = Visibility.Collapsed;
        CalendarView.Visibility = Visibility.Collapsed;
        LinkedInView.Visibility = Visibility.Collapsed;
        ActivityView.Visibility = Visibility.Collapsed;
        HouseView.Visibility = Visibility.Collapsed;
        TasksPageView.Visibility = Visibility.Collapsed;
        WeatherPage.Visibility = Visibility.Visible;
        HomePage.Visibility = Visibility.Collapsed;
    }

    private void WeatherTile_Click(object sender, RoutedEventArgs e) => ShowWeather();

    // ---- Voice assistant ----------------------------------------------------------------

    private void StartAssistant()
    {
        var a = _settings.Assistant;
        if (!a.IsConfigured)
        {
            Assistant.Initialize(null, null, "Set assistant.foundryBaseUrl and assistant.speechEndpoint in settings to turn on the assistant.");
            return;
        }
        // The kiosk owns the Entra sign-in: the Azure CLI login first, then an interactive browser sign-in as a fallback.
        var credential = new Azure.Identity.ChainedTokenCredential(
            new Azure.Identity.AzureCliCredential(),
            new Azure.Identity.InteractiveBrowserCredential());
        _agent = new AgentHost(a, credential, DispatcherQueue);
        if (!string.Equals(a.LocalLlm.Mode, "off", StringComparison.OrdinalIgnoreCase)) _agent.Local = new LocalLlm(a.LocalLlm);
        _voice = new VoiceService(a, credential);
        _judge = EventJudge.Create(a, credential);
        _webSearch = WebSearch.Create(a, credential);
        _vision = Vision.Create(a, credential);
        _describer = _vision is null ? null : new EventDescriber(_vision) { OurVehicles = a.OurVehicles };
        if (_judge is not null) _judge.OurVehicles = a.OurVehicles;
        _contextDev = ContextDevMcp.Create(a.ContextDevMcp);
        if (_contextDev is not null) _contextDev.Enabled = a.ContextDev;
        if (_judge is not null) _judge.Interests = a.Interests;
        _decide = DecisionTool.Create(_judge);
        if (a.MeetingPrepMinutes > 0)
        {
            _meetingPrep = new MeetingPrep(_agent) { LeadMinutes = a.MeetingPrepMinutes, UseWeb = a.MeetingPrepWebSearch };
            _meetingPrep.Ready += p => DispatcherQueue.TryEnqueue(() => ShowMeetingPrep(p));
        }
        _linkedIn = new LinkedInFeed(_judge, _agent) { Voice = _voice, Tasks = _taskService, Interests = a.Interests };
        if (XClient.Create() is { SignedIn: true } xClient)
            _x = new XFeed(xClient, _judge, _agent) { Voice = _voice, Tasks = _taskService, Interests = a.Interests };
        XView.Initialize(_x);
        XView.HomeRequested += ShowHome;
        if (_x is not null) _x.Changed += () => DispatcherQueue.TryEnqueue(UpdateXTile);
        UpdateXTile();
        LinkedInView.Initialize(_linkedIn);
        // Briefing memory: the episodes made before the ledger existed count as already briefed.
        if (_linkedIn?.State is { PodcastAt: { } liAt, PodcastScript.Length: > 0 } li) BriefingLedger.Record("LinkedIn", liAt, li.PodcastScript.Split("\n\n"));
        if (_x?.State is { PodcastAt: { } xAt, PodcastScript.Length: > 0 } xs) BriefingLedger.Record("X", xAt, xs.PodcastScript.Split("\n\n"));
        // Idea radar: PMCollab opportunities and wild ideas from the feeds (needs %APPDATA%\SideCarMonitor\pmcollab-profile.md).
        var profilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SideCarMonitor", "pmcollab-profile.md");
        var pmc = new PmCollabMcp(a.PmCollabMcp);
        if (_agent is not null && File.Exists(profilePath))
        {
            _ideas = new IdeaRadar(_agent, File.ReadAllText(profilePath))
            {
                Tasks = _taskService, PmCollab = pmc.SignedIn ? pmc : null, UseContextDev = _contextDev is { Enabled: true },
                Research = a.IdeaResearch,
            };
            _ideas.Changed += () => DispatcherQueue.TryEnqueue(() =>
            {
                UpdateIdeasTile();
                if (IdeasView.Visibility == Visibility.Visible) IdeasView.Show();
                if (LinkedInView.Visibility == Visibility.Visible) LinkedInView.Show();
                if (XView.Visibility == Visibility.Visible) XView.Show();
            });
            LinkedInView.Ideas = _ideas;
            IdeasView.Initialize(_ideas);
            XView.Ideas = _ideas;
            Controls.IdeaCards.Voice = _voice; // Ask's Speak button
        }
        UpdateIdeasTile();
        _share = new ShareService(_agent, _vision)
        {
            Tasks = _taskService, Ideas = _ideas, PmCollab = pmc.SignedIn ? pmc : null, Notes = () => Notes, LinkedIn = _linkedIn,
        };
        LinkedInView.HomeRequested += ShowHome;
        IdeasView.HomeRequested += ShowHome;
        _linkedIn.Changed += () => DispatcherQueue.TryEnqueue(UpdateLinkedInTile);
        UpdateLinkedInTile();
        _reminders = new ReminderService(_taskService);
        _reminders.Changed += () => DispatcherQueue.TryEnqueue(UpdateReminderBar);
        StartScheduledJobs();
        _calendar = new CalendarService();
        // Mail triage (CTC), ported from DailMailManager v4: hourly, on Microsoft-Decision.
        if (_judge is not null && _agent is not null && _calendar.Has("CTC"))
            _mail = new SideCarMonitor.Mail.MailTriage(_calendar, new SideCarMonitor.Mail.TypeSafeClient(_judge.Endpoint, _judge.Deployment, _judge.BearerAsync), _agent)
            { Interests = a.Interests, Voice = _voice, Tasks = _taskService };
        MailView.Initialize(_mail);
        MailView.HomeRequested += ShowHome;
        if (_mail is not null)
            _mail.Changed += () => DispatcherQueue.TryEnqueue(() =>
            {
                UpdateMailTile();
                if (MailView.Visibility == Visibility.Visible) MailView.Render();
            });
        UpdateMailTile();
        // Once at start (it raises Changed when done, so it must never run from the Changed handler).
        if (_mail is { } mt) _ = Task.Run(() => mt.UpgradeDigestsAsync()); // tag older digests' lines with their messages
        _calendarTools = new CalendarTools(_calendar, _judge);
        _calendar.Changed += () => DispatcherQueue.TryEnqueue(UpdateMeetingTile);
        CalendarView.Initialize(_calendar, _calendarTools);
        CalendarView.HomeRequested += ShowHome;
        CalendarView.BriefRequested += () => ShowBrief(_briefs?.Latest);
        _briefs = new BriefService(_agent, GatherBriefFactsOnUi);
        _briefs.Ready += b => DispatcherQueue.TryEnqueue(() => ShowBrief(b));
        if (_briefs.Latest is { Dismissed: false } pending && pending.At > DateTime.Now.AddHours(-14)) ShowBrief(pending);
        _ = _calendar.RefreshAsync();
        _home = HomeAssistantBridge.Create(a.HomeAssistantUrl, _judge);
        HouseView.Initialize(_home);
        HouseView.HomeRequested += ShowHome;
        HouseView.CountsChanged += UpdateHouseTile;
        if (_home is null) HouseTileDetail.Text = "Not set up";
        if (_home is not null)
            _home.PausedChanged += reason => DispatcherQueue.TryEnqueue(() => ShowHomePaused(reason));
        _agent.ToolHandler = call => call.Name switch
        {
            "get_local_weather" => Task.FromResult<object?>(LocalWeatherForAgent()),
            "get_weather_forecast" => Task.FromResult<object?>(WeatherForecastForAgent(
                ArgInt(call, "hours", 24, 0, 220), ArgInt(call, "days", 3, 0, 10), ArgInt(call, "pastHours", 0, 0, 24))),
            "flight_search" => FlightSearchAsync(call),
            "web_search" => WebSearchAsync(call),
            "look_at_image" => LookAtImageAsync(call),
            "camera_look" => CameraLookAsync(call),
            "decide" => _decide is null
                ? Task.FromResult<object?>(new { error = "The decision model isn't set up (assistant.decisionDeployment)." })
                : Task.Run<object?>(() => _decide.HandleAsync(call.Args as System.Text.Json.Nodes.JsonObject)),
            "context_tools" or "context_call" => ContextDevAsync(call),
            _ when CoWorkStreamTools.Handles(call.Name) => CoWorkStreamTools.RunAsync(_workStream, call, _agent?.TurnText(call.Turn)),
            _ when StockTools.Handles(call.Name) => StockToolAsync(call),
            _ when RetirementTools.Handles(call.Name) => RetirementToolAsync(call), // MainWindow.Retirement.cs
            "schedule_task" or "list_scheduled" or "cancel_scheduled" or "research_brief" =>
                Task.FromResult<object?>(_scheduled?.Handle(call, _agent?.TurnText(call.Turn)) ?? new { error = "Scheduled jobs aren't available." }),
            _ when call.Name.StartsWith("reminder_") => Task.FromResult<object?>(_reminders?.Handle(call, _agent?.TurnText(call.Turn)) ?? new { error = "Reminders aren't available." }),
            _ when call.Name.StartsWith("calendar_") => _calendarTools is null
                ? Task.FromResult<object?>(new { error = "Calendars aren't set up." })
                : _calendarTools.HandleAsync(call, _agent?.TurnText(call.Turn)),
            _ when call.Name.StartsWith("home_") => _home is null
                ? Task.FromResult<object?>(new { error = "Home Assistant isn't set up (no token file)." })
                : _home.HandleAsync(call, _agent?.TurnText(call.Turn)),
            _ when call.Name.StartsWith("task") => _taskTools?.HandleAsync(call) ?? Task.FromResult<object?>(new { error = "The to-do list isn't available." }),
            _ => Task.FromResult<object?>(new { error = $"Unknown tool '{call.Name}'." }),
        };
        Assistant.Initialize(_agent, _voice, null);
        // "it" in chat/voice means the task you're looking at.
        Assistant.ContextProvider = () =>
            TasksPageView.Visibility == Visibility.Visible && TasksPageView.SelectedTask is { } t
                ? $"[Context: the user is looking at task {t.Id} \"{t.Title}\"]" : null;
        if (_taskService is not null)
        {
            _taskTools = new TaskAssistant(_taskService, _agent, DispatcherQueue);
            TasksPageView.Initialize(_taskService, _taskTools);
            TasksPageView.Voice = _voice;
            _ = _taskTools.RunDueJobsAsync();
        }
        _ = StartGatewayAsync();
    }

    /// <summary>Snapshot of the Tempest readings for the agent's get_local_weather tool.</summary>
    private object LocalWeatherForAgent()
    {
        if (_tempest?.State is not { LastObservation: DateTime last } s)
            return new { error = "No reading from the Tempest weather station yet." };
        return new
        {
            station = "Tempest weather station at the user's home",
            observedAt = last.ToString("h:mm tt"),
            minutesAgo = (int)(DateTime.Now - last).TotalMinutes,
            condition = WeatherFormat.Condition(s),
            temperature = _wx.Temp(s.TemperatureC),
            feelsLike = _wx.Temp(s.FeelsLikeC),
            humidity = s.HumidityPct is double rh ? $"{rh:0}%" : null,
            dewPoint = _wx.Temp(s.DewPointC),
            wind = $"{_wx.Speed(s.RapidWindMs ?? s.WindAvgMs)} from {WeatherFormat.Direction(s.RapidWindDirDeg ?? s.WindDirDeg)}",
            windGust = _wx.Speed(s.WindGustMs),
            // The station's own daily total (from the cloud) beats the local count, which only starts with the kiosk.
            rainToday = _wxCloud?.Outlook?.RainTodayMm is double cloudRain && _wxCloud.Outlook.FetchedAt.Date == DateTime.Today
                ? _wx.Rain(Math.Max(cloudRain, s.RainTodayMm))
                : _wx.Rain(s.RainTodayMm) + " (counted since the kiosk started)",
            precipitationNow = WeatherFormat.PrecipText(s.PrecipType) is { Length: > 0 } p ? p : "none",
            pressure = $"{_wx.Pressure(s.StationPressureMb)} station pressure, {_wx.PressureTrend(s.PressureTrendMb)}",
            uvIndex = s.Uv,
            lightningStrikesToday = s.StrikesToday,
            lastLightning = s.LastStrike is DateTime ls ? $"{ls:h:mm tt}, {_wx.Distance(s.LastStrikeKm)} away" : null,
        };
    }

    private static int ArgInt(AgentHost.ToolCall call, string name, int fallback, int min, int max)
    {
        var n = call.Args?[name] is System.Text.Json.Nodes.JsonValue v
            ? v.TryGetValue<int>(out var i) ? i
            : v.TryGetValue<double>(out var d) ? (int)Math.Round(d)
            : v.TryGetValue<string>(out var s) && int.TryParse(s, out var p) ? p : fallback
            : fallback;
        return Math.Clamp(n, min, max);
    }

    /// <summary>The phone's weather page: next 24 hours and 10 days as display-ready values (same icons as the kiosk).</summary>
    private object? WeatherForPhone()
    {
        if (_wxCloud?.Outlook is not { } o) return new { error = _wxCloud is null ? "The forecast isn't set up." : "No forecast yet." };
        var thisHour = DateTime.Now.Date.AddHours(DateTime.Now.Hour);
        var hours = o.Hourly.Where(h => h.Time >= thisHour).Take(24).ToList();
        var days = o.Daily.Take(10).ToList();
        return new
        {
            updated = o.FetchedAt.ToString("h:mm tt"),
            station = o.StationName,
            highlights = hours.Count > 0 ? ForecastHighlights(hours.Take(24).ToList()) : [],
            hourly = hours.Select((h, i) => new
            {
                time = h.Time == thisHour ? "Now" : h.Time.ToString("h tt").ToLowerInvariant(),
                icon = WeatherForecastView.Icon(h.Icon), temp = _wx.Temp(h.TempC), conditions = h.Conditions,
                rain = h.PrecipProbability >= 10 ? $"{h.PrecipProbability}%" : "",
                wind = _wx.Speed(h.WindAvgMs),
            }),
            daily = days.Select((d, i) => new
            {
                day = i == 0 ? "Today" : d.Date.ToString("ddd"), date = d.Date.ToString("MMM d"),
                icon = WeatherForecastView.Icon(d.Icon), conditions = d.Conditions,
                high = _wx.Temp(d.HighC), low = _wx.Temp(d.LowC), highC = d.HighC, lowC = d.LowC,
                rain = d.PrecipProbability >= 10 ? $"{d.PrecipProbability}%" : "",
                sunrise = d.Sunrise?.ToString("h:mm tt"), sunset = d.Sunset?.ToString("h:mm tt"),
            }),
            hours = hours.Take(12).Select(ForecastHourLine),
            days = days.Take(6).Select(ForecastDayLine),
        };
    }

    /// <summary>Forecast (hour by hour and by day) and the station's recent hours, for the get_weather_forecast tool.</summary>
    private object WeatherForecastForAgent(int hours, int days, int pastHours)
    {
        if (_wxCloud is null)
            return new { error = "The forecast isn't set up (no WeatherFlow token in settings). Only get_local_weather is available." };
        if (_wxCloud.Outlook is not { } o)
            return new { error = "No forecast yet" + (_wxCloud.LastError is { } e ? $": {e}" : " (first download in progress).") };
        var thisHour = DateTime.Now.Date.AddHours(DateTime.Now.Hour);
        var upcoming = o.Hourly.Where(h => h.Time >= thisHour).Take(hours).ToList();
        return new
        {
            station = $"{o.StationName} (the user's own Tempest station); forecast from WeatherFlow for this exact location",
            updated = o.FetchedAt.ToString("ddd h:mm tt"),
            stale = DateTime.Now - o.FetchedAt > TimeSpan.FromHours(2) ? $"Last successful update was {o.FetchedAt:ddd h:mm tt}" : null,
            rainToday = o.RainTodayMm is double rt ? _wx.Rain(rt) : null,
            rainYesterday = o.RainYesterdayMm is double ry ? _wx.Rain(ry) : null,
            highlights = upcoming.Count > 0 ? ForecastHighlights(upcoming) : null,
            hours = upcoming.Select(ForecastHourLine),
            days = o.Daily.Take(days).Select(ForecastDayLine),
            pastHours = pastHours > 0 ? o.PastHours.TakeLast(pastHours).Select(ObservedHourLine) : null,
        };
    }

    private string ForecastHourLine(HourForecast h)
    {
        var line = $"{h.Time:ddd h tt}: {_wx.Temp(h.TempC)}";
        if (h.FeelsLikeC is double f && h.TempC is double t && Math.Abs(f - t) >= 2) line += $" (feels {_wx.Temp(f)})";
        line += $", {h.Conditions}";
        if (h.PrecipProbability > 0) line += $", {h.PrecipType} {h.PrecipProbability}%" + (h.PrecipMm > 0 ? $" {_wx.Rain(h.PrecipMm.Value)}" : "");
        line += $", wind {_wx.Speed(h.WindAvgMs)} {WeatherFormat.Direction(h.WindDirDeg)} gusts {_wx.Speed(h.WindGustMs)}";
        return line;
    }

    private string ForecastDayLine(DayForecast d) =>
        $"{d.Date:ddd MMM d}: high {_wx.Temp(d.HighC)}, low {_wx.Temp(d.LowC)}, {d.Conditions}" +
        (d.PrecipProbability > 0 ? $", {d.PrecipType} {d.PrecipProbability}%" : "");

    private string ObservedHourLine(HourObserved h)
    {
        var line = $"{h.Hour:ddd h tt}: {_wx.Temp(h.TempAvgC)} (range {_wx.Temp(h.TempMinC)} to {_wx.Temp(h.TempMaxC)}), " +
                   $"wind {_wx.Speed(h.WindAvgMs)} gusts to {_wx.Speed(h.GustMaxMs)}";
        if (h.RainMm > 0) line += $", rain {_wx.Rain(h.RainMm)}";
        if (h.Strikes > 0) line += $", {h.Strikes} lightning strikes";
        return line;
    }

    /// <summary>The few things worth saying about a stretch of forecast hours: low, high, peak wind, best chance of precipitation, freeze.</summary>
    private List<string> ForecastHighlights(IReadOnlyList<HourForecast> hours)
    {
        var list = new List<string>();
        var temps = hours.Where(h => h.TempC is not null).ToList();
        if (temps.Count > 0)
        {
            var lo = temps.MinBy(h => h.TempC)!;
            var hi = temps.MaxBy(h => h.TempC)!;
            list.Add($"Low {_wx.Temp(lo.TempC)} at {lo.Time:ddd h tt}, high {_wx.Temp(hi.TempC)} at {hi.Time:ddd h tt}");
            if (hi.TempC - lo.TempC is double swing && swing >= 11) // ~20 °F
            {
                var degrees = _settings.Weather.Imperial ? $"{swing * 9 / 5:0} °F" : $"{swing:0} °C";
                list.Add($"Big temperature swing: {degrees} between {lo.Time:ddd h tt} and {hi.Time:ddd h tt}");
            }
            if (lo.TempC <= 0) list.Add($"At or below freezing from {temps.First(h => h.TempC <= 0).Time:ddd h tt}");
        }
        if (hours.Where(h => h.WindGustMs is not null).MaxBy(h => h.WindGustMs) is { } w)
            list.Add($"Strongest gusts {_wx.Speed(w.WindGustMs)} around {w.Time:ddd h tt}");
        if (hours.MaxBy(h => h.PrecipProbability) is { PrecipProbability: > 0 } p)
            list.Add($"Best chance of {p.PrecipType}: {p.PrecipProbability}% around {p.Time:ddd h tt}" +
                     (hours.Sum(h => h.PrecipMm ?? 0) is var total && total > 0 ? $", about {_wx.Rain(total)} total" : ""));
        return list;
    }

    /// <summary>Weather for a brief: what's coming (rest of today, or tonight and tomorrow morning) and the last 12 hours.</summary>
    private object? WeatherOutlookForBrief(bool morning)
    {
        if (_wxCloud?.Outlook is not { } o) return null;
        var now = DateTime.Now;
        var thisHour = now.Date.AddHours(now.Hour);
        var until = morning ? now.Date.AddDays(1) : now.Date.AddDays(1).AddHours(12);
        var hours = o.Hourly.Where(h => h.Time >= thisHour && h.Time < until).ToList();
        var past = o.PastHours.Where(h => h.Hour >= thisHour.AddHours(-12)).ToList();
        var pastTemps = past.Where(h => h.TempMinC is not null).ToList();
        return new
        {
            period = morning ? "rest of today" : "tonight and tomorrow morning",
            highlights = hours.Count > 0 ? ForecastHighlights(hours) : null,
            hours = hours.Where((h, i) => i % 2 == 0).Select(ForecastHourLine), // every other hour keeps it short
            nextDays = o.Daily.Where(d => d.Date > now.Date).Take(3).Select(ForecastDayLine),
            last12Hours = pastTemps.Count == 0 ? null : new
            {
                low = _wx.Temp(pastTemps.Min(h => h.TempMinC)),
                high = _wx.Temp(pastTemps.Max(h => h.TempMaxC)),
                strongestGust = _wx.Speed(past.Max(h => h.GustMaxMs)),
                rain = _wx.Rain(past.Sum(h => h.RainMm)),
                lightningStrikes = past.Sum(h => h.Strikes),
            },
            rainToday = o.RainTodayMm is double rt ? _wx.Rain(rt) : null,
        };
    }

    // ---- Weather (Tempest) ------------------------------------------------------------

    private void StartTempest()
    {
        // Forecast and station history from the WeatherFlow cloud (only with a token); independent of the local feed.
        _wxAlerts = new WeatherAlerts(_settings.Weather.Alerts, _wx);
        try
        {
            _wxCloud = TempestCloud.Create(_settings.Weather, DispatcherQueue);
            if (_wxCloud is not null)
            {
                _wxCloud.Updated += () => LookForWeatherAlerts(force: true);
                _wxCloud.Updated += RefreshForecastView;
            }
            _wxCloud?.Start();
        }
        catch (Exception ex)
        {
            _wxCloud = null;
            SystemEvents.Report("Weather forecast unavailable", ex.Message);
        }

        WeatherForecast.DayTapped += () => SetWeatherTab("hourly");
        SetWeatherTab("now");
        RefreshForecastView(); // a cached forecast from the last run shows straight away

        if (!_settings.Weather.TempestEnabled) return;
        try
        {
            _tempest = new TempestListener(DispatcherQueue);
            _tempest.Updated += UpdateWeather;
            _tempest.Updated += CheckWeatherAlerts;
            _tempest.Start();
            if (_tempest.State.LastObservation is not null) UpdateWeather(); // cached reading from last run
        }
        catch (Exception ex)
        {
            _tempest = null;
            WeatherTileDetail.Text = "Tempest unavailable";
            WeatherStatusText.Text = $"Can't listen on UDP {TempestListener.Port}: {ex.Message}";
        }
    }

    // ---- Weather page tabs (Now / Hourly / 10 days) and the tile's look-ahead line ----
    private string _weatherTab = "now";
    private DateTime _forecastDrawnHour;

    private void WeatherTab_Click(object sender, RoutedEventArgs e) => SetWeatherTab((string)((Button)sender).Tag);

    private void SetWeatherTab(string tab)
    {
        _weatherTab = tab;
        WeatherNowGrid.Visibility = tab == "now" ? Visibility.Visible : Visibility.Collapsed;
        WeatherForecast.Visibility = tab == "now" ? Visibility.Collapsed : Visibility.Visible;
        if (tab != "now") WeatherForecast.SetMode(tab);
        foreach (var b in WeatherTabs.Children.OfType<Button>())
            b.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[(string)b.Tag == tab ? "TileCobalt" : "PanelBackground"];
    }

    /// <summary>Redraws the Hourly / 10 days tabs and the tile line (on each forecast download and when the hour turns).</summary>
    private void RefreshForecastView()
    {
        var o = _wxCloud?.Outlook;
        var now = DateTime.Now;
        _forecastDrawnHour = now.Date.AddHours(now.Hour);
        var next24 = o?.Hourly.Where(h => h.Time >= _forecastDrawnHour && h.Time < _forecastDrawnHour.AddHours(24)).ToList() ?? [];
        var empty = _wxCloud is null
            ? "Add a WeatherFlow token (weather.tempestToken in settings.json) to see the hourly and 10-day forecast."
            : "Downloading the forecast…" + (_wxCloud.LastError is { } err ? $"\n{err}" : "");
        WeatherForecast.Show(o, _wx, next24.Count > 0 ? ForecastHighlights(next24) : [], empty);
        UpdateWeatherTileNext(o, now);
    }

    /// <summary>The tile's look-ahead: the next thing worth knowing in the coming 12 hours, else today's high or tonight's low.</summary>
    /// <summary>
    /// The next significant weather change in the coming 12 hours, for the kiosk and phone weather tiles:
    /// rain/snow likely, then freezing, strong gusts, a big temperature swing ("Down to 30° by 4 pm"), else today's high
    /// or tonight's low. Null when there's no fresh forecast.
    /// </summary>
    private string? NextWeatherChange(WeatherOutlook? o, DateTime now)
    {
        if (o is null || now - o.FetchedAt >= TimeSpan.FromHours(6)) return null;
        var thisHour = now.Date.AddHours(now.Hour);
        var soon = o.Hourly.Where(h => h.Time > thisHour && h.Time <= thisHour.AddHours(12)).ToList();
        var cfg = _settings.Weather.Alerts;
        var precip = soon.FirstOrDefault(h => h.PrecipProbability >= Math.Max(30, cfg.PrecipChancePercent));
        if (precip is not null)
        {
            var type = precip.PrecipType.Length > 0 ? char.ToUpperInvariant(precip.PrecipType[0]) + precip.PrecipType[1..] : "Rain";
            return $"{type} likely {precip.Time:h tt}";
        }
        var nowTemp = o.Hourly.FirstOrDefault(h => h.Time >= thisHour)?.TempC;
        if (nowTemp > 0 && soon.FirstOrDefault(h => h.TempC <= 0) is { } freeze)
            return $"Freezing by {freeze.Time:h tt} ({_wx.Temp(freeze.TempC)})";
        var gusty = soon.Where(h => h.WindGustMs * 2.23694 >= (cfg.GustMph > 0 ? cfg.GustMph : 20)).MaxBy(h => h.WindGustMs);
        if (gusty is not null) return $"Gusts to {_wx.Speed(gusty.WindGustMs)} {gusty.Time:h tt}";
        // A swing of about 10 °F or more: the extreme and when.
        if (nowTemp is double t0 && soon.Where(h => h.TempC is not null).MaxBy(h => Math.Abs(h.TempC!.Value - t0)) is { } swing
            && Math.Abs(swing.TempC!.Value - t0) >= 5.5)
            return $"{(swing.TempC < t0 ? "Down" : "Up")} to {_wx.Temp(swing.TempC)} by {swing.Time:h tt}";
        if (o.Daily.FirstOrDefault(d => d.Date == now.Date) is { } today)
            return now.Hour < 15 ? $"High {_wx.Temp(today.HighC)} today" : $"Low {_wx.Temp(o.Daily.ElementAtOrDefault(1)?.LowC ?? today.LowC)} tonight";
        return null;
    }

    private void UpdateWeatherTileNext(WeatherOutlook? o, DateTime now)
    {
        var text = NextWeatherChange(o, now);
        WeatherTileNext.Text = text ?? "";
        WeatherTileNext.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- Weather alerts: Activity feed always; popup, chime and voice per settings (no sound in quiet hours) ----
    private WeatherAlerts? _wxAlerts;
    private DateTime _lastWeatherLook;
    private bool _popupWeather;

    private void CheckWeatherAlerts()
    {
        if (_wxAlerts is null || _tempest is null) return;
        foreach (var a in _wxAlerts.Observe(_tempest.State, _wxCloud?.Outlook, DateTime.Now)) RaiseWeatherAlert(a);
        LookForWeatherAlerts(force: false);
    }

    /// <summary>Forecast-based alerts (rain or snow soon, wind picking up): on each forecast update and every 5 minutes.</summary>
    private void LookForWeatherAlerts(bool force)
    {
        if (_wxAlerts is null || (!force && DateTime.Now - _lastWeatherLook < TimeSpan.FromMinutes(5))) return;
        _lastWeatherLook = DateTime.Now;
        foreach (var a in _wxAlerts.Look(_tempest?.State, _wxCloud?.Outlook, DateTime.Now)) RaiseWeatherAlert(a);
    }

    private void RaiseWeatherAlert(WeatherAlert a)
    {
        AddFeedEvent(MotionEvent.House("weather", "Weather", a.Title, a.Glyph, DateTime.Now, a.Detail, alert: true));
        var cfg = _settings.Weather.Alerts;
        var hour = DateTime.Now.Hour;
        var quiet = cfg.QuietFrom > cfg.QuietUntil
            ? hour >= cfg.QuietFrom || hour < cfg.QuietUntil
            : hour >= cfg.QuietFrom && hour < cfg.QuietUntil;

        var shown = false;
        if (cfg.Popup && PairingPage.Visibility != Visibility.Visible && (EventPopup.Visibility == Visibility.Visible || !KioskIsBusy))
        {
            _popupEvent = null;
            _popupJoinUrl = null;
            _popupWeather = true;
            EventPopupTitle.Text = a.Title;
            EventPopupWhen.Text = $"Weather · {DateTime.Now:h:mm tt}";
            EventPopupAi.Text = a.Detail;
            EventPopupImage.Source = null;
            EventPopupImage.Visibility = Visibility.Collapsed;
            EventPopupAction.Visibility = Visibility.Visible;
            EventPopupActionText.Text = "Weather";
            EventPopupActionIcon.Glyph = a.Glyph;
            EventPopup.Visibility = Visibility.Visible;
            StartPopupCountdown(a.Serious ? 180 : 60);
            shown = true;
        }
        if (quiet) return;
        if (cfg.Speak && _voice is not null && !Assistant.IsBusy && _briefSpeech is null) _ = SayAsync(a.Spoken);
        else if (shown) PlayChime();
    }

    private void UpdateWeather()
    {
        if (_tempest is null) return;
        var s = _tempest.State;
        var condition = WeatherFormat.Condition(s);

        // Home tile
        WeatherTileValue.Text = _wx.Temp(s.TemperatureC);
        WeatherTileDetail.Text = string.Join(" · ", new[]
        {
            condition,
            s.WindAvgMs is not null ? $"{_wx.Speed(s.RapidWindMs ?? s.WindAvgMs)} {WeatherFormat.Direction(s.RapidWindDirDeg ?? s.WindDirDeg)}" : "",
        }.Where(x => x.Length > 0));

        // Weather page
        WxTemp.Text = _wx.Temp(s.TemperatureC);
        WxCondition.Text = condition;
        WxFeels.Text = $"Feels like {_wx.Temp(s.FeelsLikeC)}" + (s.Uv is double uv ? $"  ·  UV {uv:0.#}" : "");

        // rapid_wind (every 3 s) is the live number; obs_st gives the 1-minute average, gust and lull.
        var windMs = s.RapidWindMs ?? s.WindAvgMs;
        var windDir = s.RapidWindDirDeg ?? s.WindDirDeg;
        WxWind.Text = _wx.SpeedNumber(windMs);
        WxWindUnit.Text = _wx.SpeedUnit;
        WxWindDir.Text = windMs > 0 ? $"from {WeatherFormat.Direction(windDir)}" : "calm";
        WxWindArrow.Visibility = windMs > 0 && windDir is not null ? Visibility.Visible : Visibility.Collapsed;
        WxWindRotate.Angle = (windDir ?? 0) + 180; // arrow points the way the wind is blowing
        WxGust.Text = $"Gust {_wx.Speed(s.WindGustMs)}  ·  Avg {_wx.Speed(s.WindAvgMs)}";

        WxHumidity.Text = s.HumidityPct is double rh ? $"{rh:0}%" : "--";
        WxDew.Text = $"Dew point {_wx.Temp(s.DewPointC)}";

        WxRain.Text = _wx.Rain(s.RainTodayMm);
        var precip = WeatherFormat.PrecipText(s.PrecipType);
        WxRainDetail.Text = precip.Length > 0 ? precip
                          : s.LastRainStart is DateTime rs ? $"Started {rs:h:mm tt}"
                          : "Counted since app start";

        WxPressure.Text = _wx.Pressure(s.StationPressureMb);
        WxPressureTrend.Text = $"Station · {_wx.PressureTrend(s.PressureTrendMb)}";

        WxStrikes.Text = s.StrikesToday.ToString();
        WxStrikeDetail.Text = s.LastStrike is DateTime ls
            ? $"Last {ls:h:mm tt}, {_wx.Distance(s.LastStrikeKm)} away"
            : "None detected";

        UpdateWeatherStatus();
    }

    private void UpdateWeatherStatus()
    {
        // When the hour turns, the strip's "Now" and the tile's look-ahead move on.
        if (DateTime.Now.Date.AddHours(DateTime.Now.Hour) != _forecastDrawnHour) RefreshForecastView();
        if (_tempest?.State.LastObservation is not DateTime last) return;
        var age = DateTime.Now - last;
        var stale = age > TimeSpan.FromMinutes(5);
        WeatherStatusText.Text = stale
            ? $"No data from Tempest since {last:h:mm tt}"
            : $"Tempest {_tempest.State.StationSerial} · updated {(age.TotalSeconds < 60 ? $"{age.TotalSeconds:0}s" : $"{age.TotalMinutes:0}m")} ago" +
              (_tempest.State.BatteryVolts is double v ? $" · battery {v:0.00} V" : "");
        if (stale) WeatherTileDetail.Text = "No data from Tempest";
    }

    /// <summary>Keeps the Cameras and Activity tiles showing live information, like Windows Phone live tiles.</summary>
    private void UpdateLiveTiles(int live)
    {
        CamerasTileValue.Text = _tiles.Count == 0 ? "Set up" : $"{live}/{_tiles.Count}";
        CamerasTileDetail.Text = _tiles.Count == 0 ? "" : "live";
        UpdateCamerasTileEvent();

        // Counts what Activity shows by default (worth a look); routine events don't light the tile.
        var today = _events.Count(e => e.Start.Date == DateTime.Today && !e.Cleared && e.Worth);
        var active = _events.FirstOrDefault(e => e.IsActive && e.Worth);
        var last = _events.FirstOrDefault(e => !e.Cleared && e.Worth);
        ActivityTileValue.Text = today.ToString();
        ActivityTileDetail.Text = active is not null ? $"{active.Label} at {active.CameraName}"
                                : last is not null ? $"Last: {last.Label}, {last.TimeText}"
                                : "Nothing worth a look";
        ActivityTile.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[
            active is not null ? "AlertBrush" : "TileCrimson"];
    }

    /// <summary>
    /// The latest camera event on the Cameras tile while it started under 10 minutes ago (SideCarTasks.CameraTileRules):
    /// what (the description's first sentence, else the label), where and how long ago, over a faint copy of its picture,
    /// with an amber edge when it's worth a look. Runs on the clock tick, so it leaves on time.
    /// </summary>
    private void UpdateCamerasTileEvent()
    {
        var now = DateTime.Now;
        var ev = SideCarTasks.CameraTileRules.Recent(_events, e => e.Source, e => e.Start, now, e => e.Cleared);
        if (ev is null)
        {
            if (CamerasTileEvent.Visibility == Visibility.Visible)
            {
                CamerasTileEvent.Visibility = Visibility.Collapsed;
                CamerasTileBackdrop.Visibility = Visibility.Collapsed;
                CamerasTileImage.Source = null;
            }
            return;
        }
        if (CamerasTileBackdrop.Margin.Left == 0)
        {
            // The backdrop fills the whole tile, under the padding.
            var p = (Thickness)Application.Current.Resources["TilePadding"];
            CamerasTileBackdrop.Margin = new Thickness(-p.Left, -p.Top, -p.Right, -p.Bottom);
            CamerasTileAccent.BorderThickness = new Thickness(Math.Max(3, p.Top / 4));
        }
        CamerasTileEventWhat.Text = SideCarTasks.CameraTileRules.What(ev.Description, ev.Label);
        CamerasTileEventWhere.Text = $"{ev.CameraName} · {SideCarTasks.CameraTileRules.Ago(ev.Start, now)}";
        CamerasTileEvent.Visibility = Visibility.Visible;
        if (!ReferenceEquals(CamerasTileImage.Source, ev.Thumbnail)) CamerasTileImage.Source = ev.Thumbnail;
        CamerasTileAccent.Visibility = ev.Worth ? Visibility.Visible : Visibility.Collapsed;
        CamerasTileBackdrop.Visibility = ev.Thumbnail is not null || ev.Worth ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CamerasTile_Click(object sender, RoutedEventArgs e) => ShowCameras();

    private void HomeButton_Click(object sender, RoutedEventArgs e) => ShowHome();

    private void ComingSoonTile_Click(object sender, RoutedEventArgs e)
    {
        var tile = (FrameworkElement)sender;
        var flyout = new Flyout
        {
            Content = new TextBlock
            {
                Text = $"{tile.Tag} isn't connected yet.",
                FontSize = (double)Application.Current.Resources["FontBody"],
            },
        };
        flyout.ShowAt(tile);
    }

    // ---- Touch buttons ----------------------------------------------------------

    private void BackButton_Click(object sender, RoutedEventArgs e) => Unfocus();

    private void FullScreenButton_Click(object sender, RoutedEventArgs e)
    {
        MenuFlyout.Hide();
        SetFullScreen(!IsFullScreen);
    }

    private void QuitButton_Click(object sender, RoutedEventArgs e)
    {
        MenuFlyout.Hide();
        _ = ConfirmQuitAsync();
    }

    private bool _quitDialogOpen;

    /// <summary>Quit (menu or Ctrl+Q) asks first: closing the kiosk stops cameras, alerts, reminders and the phone gateway.</summary>
    private async Task ConfirmQuitAsync()
    {
        if (_quitDialogOpen) return;
        _quitDialogOpen = true;
        try
        {
            // The kiosk runs at 100% Windows scaling and sizes everything from UiScale, so the dialog has to as well.
            var res = Application.Current.Resources;
            double body = (double)res["FontBody"], title = (double)res["FontTitle"], touch = (double)res["TouchTarget"];
            Style Sized(Style? basedOn)
            {
                var s = new Style(typeof(Button)) { BasedOn = basedOn };
                s.Setters.Add(new Setter(Control.FontSizeProperty, body));
                s.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, touch));
                s.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch));
                return s;
            }
            var button = Sized(null);
            // Cancel is the safe choice, so it's the highlighted one. (Not via DefaultButton: the dialog then restyles it
            // as a standard-size accent button and ignores this style.)
            var accent = Sized(null);
            accent.Setters.Add(new Setter(Control.BackgroundProperty, res["TileCobalt"]));
            accent.Setters.Add(new Setter(Control.ForegroundProperty, new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White)));
            var dialog = new ContentDialog
            {
                Title = new TextBlock { Text = "Quit SideCar?", FontSize = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                Content = new TextBlock
                {
                    Text = "Cameras, weather alerts, reminders and the phone connection stop until SideCar is started again.",
                    FontSize = body, TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = "Quit",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.None,
                PrimaryButtonStyle = button,
                CloseButtonStyle = accent,
                XamlRoot = Content.XamlRoot,
            };
            dialog.Resources["ContentDialogMaxWidth"] = touch * 14;
            dialog.Resources["ContentDialogMinWidth"] = touch * 10;
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) Close();
        }
        finally { _quitDialogOpen = false; }
    }

    // ---- Phone/watch gateway and pairing ------------------------------------------------------

    private async Task StartGatewayAsync()
    {
        if (!_settings.Gateway.Enabled) return;
        try
        {
            _gateway = new Gateway(_settings.Gateway.Port, new Gateway.Dependencies(
                _agent, _voice, DispatcherQueue, StatusForPhone, SnapshotAsync, _taskService,
                _taskTools is null ? null : id => _taskTools.ReviewAsync(id, explicitRequest: true)));
            _gateway.Home = _home;
            _gateway.LinkedIn = _linkedIn;
            _gateway.Reminders = _reminders;
            _gateway.Scheduled = _scheduled;
            _gateway.X = _x;
            _gateway.Calendar = _calendar;
            _gateway.CalendarTools = _calendarTools;
            _gateway.Briefs = _briefs;
            _gateway.MeetingPrep = _meetingPrep;
            _gateway.Ideas = _ideas;
            _gateway.WorkStream = _workStream;
            _gateway.Stocks = _stocks;
            _gateway.StocksVision = () => _vision;
            _gateway.PositionFiles = _positionFiles;
            _gateway.Monitor = _positionMonitor;
            _gateway.Insights = _stocksInsights;
            _gateway.Pitches = _weeklyPitch; _gateway.OptionIdeas = _optionsIdeas; // MainWindow.Monitor.cs
            _gateway.Retirement = _retirement; _gateway.RetirementAdvisor = _retirementAdvisor; // MainWindow.Retirement.cs
            _gateway.Mail = _mail;
            _gateway.Cameras = Cameras;
            // Without the assistant, Share still saves to-dos and notes.
            _gateway.Share = _share ??= new ShareService(_agent, _vision) { Tasks = _taskService, Ideas = _ideas, Notes = () => Notes, LinkedIn = _linkedIn };
            _gateway.Notes = Notes;
            _gateway.Forecast = WeatherForPhone;
            _gateway.WeatherNext = () => NextWeatherChange(_wxCloud?.Outlook, DateTime.Now);
            if (_voice is { } voice) _gateway.Synthesize = text => voice.SynthesizeWavAsync(text, CancellationToken.None);
            _gateway.ClearActivity = () => // the gateway runs it on the UI thread and answers once it's done
            {
                foreach (var ev in _events) ev.Cleared = true;
                SaveEvents(); RebuildShownEvents(); UpdateActivitySummary(); UpdateCamerasTileEvent(); ActivityView.Show();
            };
            await _gateway.StartAsync();
        }
        catch (Exception ex)
        {
            _gateway = null;
            System.Diagnostics.Debug.WriteLine($"[gateway] failed to start: {ex.Message}");
        }
    }

    /// <summary>What the phone's home screen shows. Runs on the UI thread.</summary>
    private object StatusForPhone() => new
    {
        time = DateTime.Now,
        weather = _tempest is null ? null : LocalWeatherForAgent(),
        weatherSummary = $"{WeatherTileValue.Text} {WeatherTileDetail.Text}".Trim(),
        cameras = _cameraConfigs.Select((c, i) => new { index = i, name = c.Name, live = i < _tiles.Count && _tiles[i].IsPlaying, battery = c.StreamOnMotionOnly }),
        // The newest 80, plus older events worth a look (so routine ones can't push them out); worth = shown by default.
        activity = _events.Where((e, i) => i < 80 || e.Worth).Take(160).Select(e => new
        {
            id = e.Id, camera = e.CameraName, kind = e.Label, start = e.Start, active = e.IsActive, duration = e.DurationText,
            ai = e.VerdictText, attention = e.Verdict?.AttentionLabel ?? (e.Alert ? (e.Source switch { "weather" => "Weather alert", "stocks" => "Market move", "sidecar" when e.CameraName == "Research brief" => "Brief ready", _ => "Look now" }) : ""),
            alert = e.Alert, worth = e.Worth, source = e.Source, cleared = e.Cleared, detail = e.Detail,
            description = e.HasDescription ? e.Description : null,
            snapshots = e.Snapshots.ToArray(),
        }),
    };

    private async Task<byte[]?> SnapshotAsync(int index, CancellationToken ct)
    {
        if (index < 0 || index >= _cameraConfigs.Count) return null;
        using var client = new ReolinkClient(_cameraConfigs[index]);
        try { return await client.GetSnapshotAsync(ct); } catch (Exception) { return null; }
    }

    private async void PairPhone_Click(object sender, RoutedEventArgs e)
    {
        MenuFlyout.Hide();
        if (_gateway is null)
        {
            PairingUrl.Text = "The phone gateway isn't running (check gateway.enabled and the assistant settings).";
            PairingQr.Source = null;
        }
        else
        {
            PairingUrl.Text = _gateway.TailnetUrl is { } ts ? $"Home: {_gateway.Url}   Away (Tailscale): {ts}" : _gateway.Url;
            PairingQr.Source = await QrImageAsync(_gateway.PairingPayload);
        }
        PairingPage.Visibility = Visibility.Visible;
    }

    private async void ResetPairing_Click(object sender, RoutedEventArgs e)
    {
        if (_gateway is null) return;
        _gateway.ResetPairing();
        PairingQr.Source = await QrImageAsync(_gateway.PairingPayload);
    }

    private void ClosePairing_Click(object sender, RoutedEventArgs e)
    {
        PairingPage.Visibility = Visibility.Collapsed;
        PairingQr.Source = null; // don't leave the key on screen
    }

    private static async Task<Microsoft.UI.Xaml.Media.Imaging.BitmapImage> QrImageAsync(string payload)
    {
        using var generator = new QRCoder.QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCoder.QRCodeGenerator.ECCLevel.M);
        var png = new QRCoder.PngByteQRCode(data).GetGraphic(12);
        var image = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await stream.WriteAsync(png.AsBuffer());
        stream.Seek(0);
        await image.SetSourceAsync(stream);
        return image;
    }

    // ---- Keyboard (convenience only; everything is also reachable by touch) -----

    private void Quit_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        _ = ConfirmQuitAsync();
    }

    private void ToggleFullScreen_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        SetFullScreen(!IsFullScreen);
        args.Handled = true;
    }

    private void Escape_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (SwitcherOpen) CloseSwitcher();
        else if (_focused is not null) Unfocus(); else ShowHome();
        args.Handled = true;
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _tray?.Dispose(); _tray = null;
        _clock.Stop();
        _monitor?.Dispose();
        _tempest?.Dispose();
        _wxCloud?.Dispose();
        _taskTools?.Dispose();
        _voice?.Dispose();
        if (_gateway is not null) _ = _gateway.DisposeAsync().AsTask();
        if (_agent is not null) _ = _agent.DisposeAsync().AsTask();
        _agent?.Local?.Dispose();
        _workStreamPublisher?.Dispose();
        _workStream?.Dispose();
        foreach (var t in _tiles) t.Dispose();
    }
}
