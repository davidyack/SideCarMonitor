using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SideCarDesk.Pages;
using SideCarDesk.Services;
using Windows.System;

namespace SideCarDesk;

public sealed partial class MainWindow : Window
{
    private KioskClient? _client;
    private NoteSync? _notes;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _refreshTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _clockTimer;
    private bool _loading;
    private DateTime? _lastGood;

    // The latest of each kiosk read, so a tile's page can draw without waiting.
    private JsonNode? _status, _summary, _week, _reminders, _ideas, _mail, _meetings, _brief;

    private readonly AudioPlayer _player = new();
    private Desk? _desk;
    private readonly Dictionary<string, DeskPage> _pages = [];
    private DeskPage? _current;

    /// <summary>The page showing: "" for home, or a tile's name.</summary>
    private string _page = "";
    private bool _chatOpen;

    // Chat: one assistant bubble per turn, like the phone; "message" replaces the streamed text.
    private ChatConnection? _chat;
    private string? _replyId;
    private TextBlock? _replyText;
    private TextBlock? _replyTools;
    private readonly List<string> _tools = [];

    public MainWindow()
    {
        InitializeComponent();
        Pages.Ui.ErrorSink = text => DispatcherQueue.TryEnqueue(() => Say(text, true));
        BuildRail();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1400, 860));

        _refreshTimer = DispatcherQueue.CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromSeconds(60);
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();
        _clockTimer = DispatcherQueue.CreateTimer();
        _clockTimer.Interval = TimeSpan.FromSeconds(10);
        _clockTimer.Tick += (_, _) => ShowClock();
        _clockTimer.Start();
        ShowClock();
        _player.Changed += () => DispatcherQueue.TryEnqueue(ShowPlayer);
        Activated += async (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated && !_chatOpen) await RefreshAsync(); };
        Closed += async (_, _) => { _alerts?.Unregister(); _player.Dispose(); if (_chat is not null) await _chat.DisposeAsync(); _client?.Dispose(); };
        // Closing the window minimizes it to the taskbar, so SideCar keeps running (reminders, meetings and alerts keep
        // coming); Quit in the menu ends it. (The tray icon belongs to the kiosk, which has no taskbar button.)
        AppWindow.Closing += (_, e) => { if (_quitting) return; e.Cancel = true; HideToTray(); };
        StartWithWindowsItem.IsChecked = StartWithWindows;
        SetUpAttachments();

        if (PairingStore.Load() is { } pairing) StartWith(pairing);
        else ShowPairing();
    }

    // ---- Tray and Start with Windows ----------------------------------------------------------

    private bool _quitting, _toldAboutTray;

    /// <summary>Minimizes the window to the taskbar; SideCar keeps running. The first time, a notification says so.
    /// (Named for history: it used to hide to a tray icon.)</summary>
    public void HideToTray(bool quietly = false)
    {
        _current?.Hidden();
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op) op.Minimize();
        if (quietly || _toldAboutTray) return;
        _toldAboutTray = true;
        try
        {
            Microsoft.Windows.AppNotifications.AppNotificationManager.Default.Show(new Microsoft.Windows.AppNotifications.Builder.AppNotificationBuilder()
                .AddText("SideCar is still running").AddText("Reminders and alerts keep coming. It's on the taskbar; use Quit in the menu to end it.").BuildNotification());
        }
        catch (Exception) { }
    }

    public void ShowFromTray()
    {
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter op && op.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized) op.Restore();
        AppWindow.Show();
        Activate();
    }

    private void Quit()
    {
        _quitting = true;
        Close();
        Application.Current.Exit();
    }

    private void Quit_Click(object sender, RoutedEventArgs e) => Quit();

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Starts at sign-in, hidden in the tray (a per-user Run entry).</summary>
    private static bool StartWithWindows
    {
        get
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue("SideCarDesk") is string;
        }
        set
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("SideCarDesk", $"\"{Environment.ProcessPath}\" --background");
            else k.DeleteValue("SideCarDesk", throwOnMissingValue: false);
        }
    }

    private void StartWithWindows_Click(object sender, RoutedEventArgs e)
    {
        try { StartWithWindows = StartWithWindowsItem.IsChecked; }
        catch (Exception ex) { Say($"Couldn't change Start with Windows: {ex.Message}", true); StartWithWindowsItem.IsChecked = StartWithWindows; }
    }

    // ---- Pairing ----------------------------------------------------------------------------

    private void ShowPairing()
    {
        PairingPage.Visibility = Visibility.Visible;
        ShowChat(false);
        HomePage.Visibility = PageHost.Visibility = ChatFab.Visibility = TileRailHost.Visibility = Visibility.Collapsed;
        BackButton.Visibility = RefreshButton.Visibility = Visibility.Collapsed;
        PageTitle.Text = "SideCar";
        SetLinkLine("Not paired", "MutedText");
    }

    private async void Pair_Click(object sender, RoutedEventArgs e)
    {
        PairingMessage.Text = "";
        if (Pairing.Parse(PairingInput.Text) is not { } pairing)
        {
            PairingMessage.Text = "That doesn't look like a SideCar pairing code.";
            return;
        }
        PairButton.IsEnabled = false;
        PairingBusy.IsActive = true;
        try
        {
            using var test = new KioskClient(pairing);
            if (!await test.ConnectAsync())
            {
                PairingMessage.Text = $"Couldn't reach the kiosk at {string.Join(" or ", pairing.Addresses)}. Check that Tailscale is connected on this PC.";
                return;
            }
            PairingStore.Save(pairing);
            PairingInput.Text = "";
            StartWith(pairing);
        }
        catch (UnauthorizedAccessException ex) { PairingMessage.Text = ex.Message; }
        finally
        {
            PairButton.IsEnabled = true;
            PairingBusy.IsActive = false;
        }
    }

    /// <summary>Settings menu: the jobs SideCar scheduled for itself on the kiosk.</summary>
    private void Scheduled_Click(object sender, RoutedEventArgs e) => Show("Scheduled");

    private async void Unpair_Click(object sender, RoutedEventArgs e)
    {
        _refreshTimer.Stop();
        if (_chat is not null) { await _chat.DisposeAsync(); _chat = null; }
        _notes?.Dispose();
        _notes = null;
        _client?.Dispose();
        _client = null;
        PairingStore.Clear();
        ShowPairing();
    }

    private void StartWith(Pairing pairing)
    {
        _client = new KioskClient(pairing);
        _client.LinkChanged += () => DispatcherQueue.TryEnqueue(() => { ShowLink(); if (_client?.Link is Link.Home or Link.Tailscale) { _ = _client.FlushOutboxAsync(); _notes?.SyncSoon(); } });
        _client.Outbox.Changed += () => DispatcherQueue.TryEnqueue(ShowLink);
        _client.Sent += (item, r) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!r.Ok || r.Error is not null) Say($"{item.Label} (sent later): {r.Error ?? "refused"}", error: true);
            else if (item.Path == "/api/ask" && Str(r.Body, "reply") is { Length: > 0 } reply)
            {
                // The reply goes into its chat (saved there on the kiosk); if another chat is open, say where it went.
                var conv = Str(JsonNode.Parse(item.Body), "conversation");
                if (conv is null || conv == _conversation) { AddBubble(reply, fromUser: false); _chatHasLines = true; }
                else Say("A queued chat message was answered; open History to see the reply.", false);
            }
        });
        _pages.Clear();
        _desk = new Desk(_client, _player, DispatcherQueue, () => Content.XamlRoot, Say, Show) { WindowId = AppWindow.Id };
        _desk.TileShortcut = n => { if (n >= 0 && n <= 9 && n < RailTiles.Length) Show(RailTiles[n].Page); };
        _desk.AskInChat = text =>
        {
            ShowChat(true);
            ChatInput.Text = text;
            ChatInput.SelectionStart = ChatInput.Text.Length;
            ChatInput.Focus(FocusState.Programmatic);
        };
        // Tap-a-ticker: tickers in chat, Workstream, Activity and Stocks texts open a quick-look card.
        TickerText.Desk = _desk;
        TickerText.OpenInStocks = (sym, pid) => { if (PageFor("Stocks") is StocksPage sp) sp.OpenSymbol(sym, pid); Show("Stocks"); };
        TickerText.OpenScenarios = (sym, pid) => { if (PageFor("Stocks") is StocksPage sp) sp.OpenScenarios(sym, pid); Show("Stocks"); };
        TickerText.OpenDiscover = path => { if (PageFor("Stocks") is StocksPage sp) sp.OpenDiscover(path); Show("Stocks"); };
        _desk.OpenNote = (id, path) => { if (PageFor("Notes") is NotesPage np) np.Focus(id, path); Show("Notes"); };
        _desk.OpenInSideCar = (kind, value) => { if (PageFor("Stocks") is StocksPage sp) sp.OpenTarget(kind, value); Show("Stocks"); };
        _ = TickerText.RefreshKnownAsync();
        _notes?.Dispose();
        try { _notes = new NoteSync(_client); _desk.Notes = _notes; }
        catch (Exception ex) { Say($"Notes: couldn't start syncing ({ex.Message})", true); }
        PairingPage.Visibility = Visibility.Collapsed;
        RefreshButton.Visibility = Visibility.Visible;
        Show("");
        SetLinkLine("Connecting…", "MutedText");
        _refreshTimer.Start();
        StartAlerts();
        CleanUpAttachments(_client);
        ShowShareRow();
        LoadChatView();
        _ = RefreshChatPanelAsync();
        _ = _client.FlushOutboxAsync();
        _ = RefreshAsync();
        // "--page <tile>" opens a page at start (e.g. --page Mail).
        var cl = Environment.GetCommandLineArgs();
        var i = Array.FindIndex(cl, a => a.Equals("--page", StringComparison.OrdinalIgnoreCase));
        if (i >= 0 && cl.ElementAtOrDefault(i + 1) is { } start) Show(start);
    }

    // ---- Connection line ----------------------------------------------------------------------

    private void ShowLink()
    {
        if (_client is null) return;
        KioskAddressItem.Text = _client.Address is { } a ? $"Kiosk: {new Uri(a).Host}" : "Kiosk out of reach";
        switch (_client.Link)
        {
            case Link.Home: SetLinkLine("Connected · home", "OkBrush"); break;
            case Link.Tailscale: SetLinkLine("Connected · Tailscale", "OkBrush"); break;
            case Link.Offline: SetLinkLine(ReadCache.OfflineLine(_lastGood ?? ReadCache.NewestAt()), "AlertBrush"); break;
        }
        if (_client.Outbox.Count is var waiting and > 0) LinkText.Text += $" · {waiting} waiting to send";
    }

    private void SetLinkLine(string text, string brush)
    {
        LinkText.Text = text;
        LinkDot.Fill = Res(brush);
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    // ---- Pages ------------------------------------------------------------------------------

    private DeskPage? PageFor(string name)
    {
        if (_desk is null) return null;
        if (_pages.TryGetValue(name, out var page)) return page;
        page = name switch
        {
            "To-do" => new TodoPage(_desk),
            "Mail" => new MailPage(_desk),
            "LinkedIn" => new LinkedInPage(_desk),
            "X" => new XPage(_desk),
            "Ideas" => new IdeasPage(_desk),
            "Workstream" => new WorkStreamPage(_desk),
            "Scheduled" => new ScheduledPage(_desk),
            "Stocks" => new StocksPage(_desk),
            "Notes" => new NotesPage(_desk),
            "Calendar" => new CalendarPage(_desk),
            "House" => new HousePage(_desk),
            "Cameras" => new CamerasPage(_desk),
            "Activity" => new ActivityPage(_desk),
            "Weather" => new WeatherPage(_desk),
            _ => null,
        };
        if (page is not null) _pages[name] = page;
        return page;
    }

    /// <summary>Shows home (""), or a tile's page; "Chat" opens the chat beside the page.</summary>
    private void Show(string page)
    {
        if (page == "Chat") { ShowChat(true); return; }
        var next = page == "" ? null : PageFor(page);
        if (page != "" && next is null) page = "";
        if (_current is not null && _current != next) _current.Hidden();
        _current = next;
        _page = page;
        HighlightRail();
        TileRailHost.Visibility = Visibility.Visible;
        HomePage.Visibility = page == "" ? Visibility.Visible : Visibility.Collapsed;
        PageHost.Visibility = next is not null ? Visibility.Visible : Visibility.Collapsed;
        ChatFab.Visibility = Visibility.Visible;
        BackButton.Visibility = page == "" ? Visibility.Collapsed : Visibility.Visible;
        PageTitle.Text = next?.Title ?? (page == "" ? "SideCar" : page);
        if (next is not null)
        {
            PageHost.Content = next.View;
            _ = LoadPageAsync(next);
        }
        else if (page == "") _ = RefreshAsync();
    }

    private async Task LoadPageAsync(DeskPage page)
    {
        try { await page.LoadAsync(); }
        catch (UnauthorizedAccessException ex) { SetLinkLine(ex.Message, "AlertBrush"); }
        catch (Exception ex) when (ex is KioskOfflineException or InvalidOperationException or System.Text.Json.JsonException or HttpRequestException)
        {
            Say($"{page.Title}: {ex.Message}", error: true);
        }
    }

    private void Tile_Click(object sender, RoutedEventArgs e) => Show((string)((FrameworkElement)sender).Tag);
    private void Back_Click(object sender, RoutedEventArgs e) => Show("");
    private void ChatFab_Click(object sender, RoutedEventArgs e) => ShowChat(!_chatOpen);
    private void ChatClose_Click(object sender, RoutedEventArgs e) => ShowChat(false);

    /// <summary>The chat docks on the right; the page (or home) keeps working beside it.</summary>
    private void ShowChat(bool open)
    {
        // Opening it reads the chat again (it may have gone on from the kiosk or phone) and what Local is.
        if (open && !_chatOpen && _client is not null) _ = RefreshChatPanelAsync();
        _chatOpen = open;
        ChatPage.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        var side = new Thickness(RailWidth, 0, open ? ChatPage.Width : 0, 0);
        HomePage.Margin = side;
        PageHost.Margin = side;
        if (open) ChatInput.Focus(FocusState.Programmatic);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
        if (_current is not null) await LoadPageAsync(_current);
    }

    // ---- Messages -----------------------------------------------------------------------------

    private void Say(string text, bool error)
    {
        Message.Severity = error ? InfoBarSeverity.Error : InfoBarSeverity.Informational;
        Message.Message = text;
        Message.IsOpen = true;
        if (error) return;
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromSeconds(5);
        t.IsRepeating = false;
        t.Tick += (_, _) => { if (Message.Message == text) Message.IsOpen = false; };
        t.Start();
    }

    // ---- Audio bar ----------------------------------------------------------------------------

    private bool _settingSlider;

    private void ShowPlayer()
    {
        var p = _player;
        AudioBar.Visibility = p.Loading || p.Title.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AudioTitle.Text = p.Title;
        AudioPlayIcon.Glyph = p.IsPlaying ? "" : "";
        var duration = p.Duration;
        AudioTime.Text = p.Loading ? "Loading…" : duration > 0 ? $"{Ui.Clock(p.Position)} / {Ui.Clock(duration)}" : "";
        _settingSlider = true;
        AudioSlider.Maximum = Math.Max(1, duration);
        AudioSlider.Value = Math.Min(p.Position, AudioSlider.Maximum);
        _settingSlider = false;
        AudioExtra.Visibility = p.Extra is null ? Visibility.Collapsed : Visibility.Visible;
        AudioExtra.Content = p.Extra?.Label;
    }

    private void AudioPlay_Click(object sender, RoutedEventArgs e) => _player.Toggle();
    private void AudioBack_Click(object sender, RoutedEventArgs e) => _player.Skip(-15);
    private void AudioFwd_Click(object sender, RoutedEventArgs e) => _player.Skip(30);
    private void AudioPrev_Click(object sender, RoutedEventArgs e) => _player.Topic(-1);
    private void AudioNext_Click(object sender, RoutedEventArgs e) => _player.Topic(1);
    private void AudioClose_Click(object sender, RoutedEventArgs e) => _player.Stop();

    private void AudioSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (!_settingSlider && Math.Abs(e.NewValue - _player.Position) > 1.5) _player.Seek(e.NewValue);
    }

    private async void AudioExtra_Click(object sender, RoutedEventArgs e)
    {
        if (_player.Extra is not { } extra) return;
        AudioExtra.IsEnabled = false;
        try { await extra.Run(_player.Position); }
        finally { AudioExtra.IsEnabled = true; }
    }

    // ---- Reading the kiosk --------------------------------------------------------------------

    private async Task RefreshAsync()
    {
        if (_client is not { } client || _loading) return;
        _loading = true;
        try
        {
            // Each read stands alone, so one failing endpoint doesn't blank the rest.
            var status = Try(client.GetJsonAsync("/api/status"));
            var summary = Try(client.GetJsonAsync("/api/summary"));
            var reminders = Try(client.GetJsonAsync("/api/reminders"));
            var week = Try(client.GetJsonAsync("/api/tasks/week"));
            var ideas = Try(client.GetJsonAsync("/api/ideas"));
            var mail = Try(client.GetJsonAsync("/api/mail"));
            var meetings = Try(client.GetJsonAsync("/api/meetings"));
            var brief = Try(client.GetJsonAsync("/api/brief"));
            await Task.WhenAll(status, summary, reminders, week, ideas, mail, meetings, brief);
            _status = await status ?? _status;
            _summary = await summary ?? _summary;
            _reminders = await reminders ?? _reminders;
            _week = await week ?? _week;
            _ideas = await ideas ?? _ideas;
            _mail = await mail ?? _mail;
            _meetings = await meetings ?? _meetings;
            _brief = await brief ?? _brief;
            if (client.Link != Link.Offline) _lastGood = DateTime.Now;
            DrawTiles();
            ShowLink();
            _alerts?.Check(_status, _reminders, _meetings);
            await CheckWorkStreamAlertsAsync(client);
        }
        catch (UnauthorizedAccessException ex) { SetLinkLine(ex.Message, "AlertBrush"); }
        finally { _loading = false; }
    }

    /// <summary>
    /// Workstream toasts need the kiosk's live list (never the read cache): read only when the kiosk answered and its
    /// summary has Workstream; a summary without it means Workstream is off there, so any shown toasts go.
    /// </summary>
    private async Task CheckWorkStreamAlertsAsync(KioskClient client)
    {
        if (_alerts is null || _summary is null || client.Link == Link.Offline) return;
        if (_summary["workstream"] is null) { _alerts.CheckWorkStream(new JsonObject { ["available"] = false }); return; }
        try
        {
            var (code, body) = await client.SendLiveAsync(HttpMethod.Get, "/api/workstream");
            if (code == 200) _alerts.CheckWorkStream(body);
        }
        catch (Exception ex) when (ex is KioskOfflineException or HttpRequestException or TaskCanceledException) { }
    }

    private static async Task<JsonNode?> Try(Task<JsonNode?> load)
    {
        try { return await load; }
        catch (Exception ex) when (ex is KioskOfflineException or InvalidOperationException or System.Text.Json.JsonException) { return null; }
    }

    private static string? Str(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static bool Flag(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    private static int Int(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;
    private static DateTime? When(JsonNode? n, string key) => Str(n, key) is { } s && DateTime.TryParse(s, out var d) ? d : null;
    private static IEnumerable<JsonNode?> Arr(JsonNode? n, string key) => n?[key] as JsonArray ?? [];

    // Notes are on this PC (until the kiosk keeps them): count them and show the last one edited.
    private void DrawNotesTile()
    {
        try
        {
            var notes = NoteStore.AllNotes(new NoteStore().Tree()).Select(n => new FileInfo(n.Path)).ToList();
            NotesValue.Text = notes.Count.ToString();
            NotesDetail.Text = notes.MaxBy(f => f.LastWriteTimeUtc) is { } last ? Path.GetFileNameWithoutExtension(last.Name) : "No notes yet";
        }
        catch { NotesValue.Text = "--"; }
    }

    // ---- Tiles (same values as the kiosk's) -----------------------------------------------------

    private void DrawTiles()
    {
        DrawNotesTile();
        // Weather: "28° Night · 1 mph SSE" → value + detail, and the look-ahead line.
        if (Str(_status, "weatherSummary") is { Length: > 0 } wx)
        {
            var cut = wx.IndexOf(' ');
            WeatherValue.Text = cut > 0 ? wx[..cut] : wx;
            WeatherDetail.Text = cut > 0 ? wx[(cut + 1)..] : "";
        }
        WeatherNext.Text = Str(_summary, "weatherNext") ?? "";
        WeatherNext.Visibility = WeatherNext.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_summary?["house"] is { } h)
        {
            HouseValue.Text = Int(h, "lightsOn").ToString();
            var unlocked = Arr(h, "unlocked").Select(n => n?.ToString()).ToList();
            HouseDetail.Text = Str(h, "paused") is { Length: > 0 } ? "SideCar control paused"
                : unlocked.Count > 0 ? $"Unlocked: {string.Join(", ", unlocked)}" : $"lights on · {Int(h, "lights")} total";
        }
        else if (_summary is not null) HouseDetail.Text = "Not reachable";

        var cams = Arr(_status, "cameras").ToList();
        if (_status is not null)
        {
            CamerasValue.Text = cams.Count == 0 ? "Set up" : $"{cams.Count(c => Flag(c, "live"))}/{cams.Count}";
            CamerasDetail.Text = cams.Count == 0 ? "" : "live";
        }

        if (_summary?["linkedin"] is { } li) { LinkedInValue.Text = Int(li, "signal").ToString(); LinkedInDetail.Text = Author(Str(li, "newest")) ?? "Signal"; }
        if (_summary?["x"] is { } x) { XValue.Text = Int(x, "signal").ToString(); XDetail.Text = Author(Str(x, "newest")) ?? "Signal"; }
        DrawWorkStreamTile();
        DrawStocksTile();

        if (_status is not null)
        {
            var today = Arr(_status, "activity").Where(a => When(a, "start")?.Date == DateTime.Today && !Flag(a, "cleared")).ToList();
            ActivityValue.Text = today.Count >= 80 ? "80+" : today.Count.ToString(); // the status feed stops at 80 events
            ActivityDetail.Text = today.FirstOrDefault(a => Flag(a, "active")) is { } active ? $"{Str(active, "kind")} at {Str(active, "camera")}"
                : today.FirstOrDefault() is { } last ? $"Last: {Str(last, "kind")} at {When(last, "start"):h:mm tt}" : "Quiet today";
        }

        if (_week is not null)
        {
            var todayTasks = Arr(_week, "days").FirstOrDefault(d => Flag(d, "isToday")) is { } day ? Arr(day, "tasks").ToList() : [];
            var needs = todayTasks.Count(t => Flag(t, "needsMe"));
            TasksValue.Text = todayTasks.Count.ToString();
            TasksDetail.Text = needs > 0 ? $"{needs} need{(needs == 1 ? "s" : "")} you" : Str(todayTasks.FirstOrDefault(), "title") ?? "Nothing for today";
        }

        if (_ideas is not null)
        {
            if (!Flag(_ideas, "available")) { IdeasValue.Text = "--"; IdeasDetail.Text = "Not set up"; }
            else
            {
                var list = Arr(_ideas, "ideas").ToList();
                IdeasValue.Text = list.Count(i => Str(i, "status") == "new").ToString();
                IdeasDetail.Text = Str(list.FirstOrDefault(), "title") ?? "No ideas yet";
            }
        }

        if (_mail is not null)
        {
            if (!Flag(_mail, "available")) { MailValue.Text = "--"; MailDetail.Text = "Not set up"; }
            else
            {
                var open = Arr(_mail, "digests").ToList();
                MailValue.Text = open.Sum(g => Int(g, "sorted")).ToString();
                MailDetail.Text = (Flag(_mail, "trial") ? "Trial · " : "") + (Flag(_mail, "busy") && Str(_mail, "progress") is { Length: > 0 } p ? p
                    : open.Count == 0 ? "All caught up" : $"{open.Count} digest{(open.Count == 1 ? "" : "s")}");
            }
        }

        DrawDueReminders();
        ShowClock();
    }

    /// <summary>"Dona Sarkar: The #MSIgnite keynote…" → "Dona Sarkar".</summary>
    private static string? Author(string? snippet) => snippet is not null && snippet.IndexOf(':') is var i and > 0 ? snippet[..i] : snippet;

    private string? _camerasEventPicture;

    /// <summary>
    /// The latest camera event on the Cameras tile while it started under 10 minutes ago (SideCarTasks.CameraTileRules,
    /// like the kiosk): what, where, how long ago, over a faint copy of its picture, amber edge when worth a look.
    /// Redrawn on the clock tick (10 s), so it leaves on time.
    /// </summary>
    private void DrawCamerasEvent()
    {
        var now = DateTime.Now;
        var ev = SideCarTasks.CameraTileRules.Recent(Arr(_status, "activity"), a => Str(a, "source") ?? "camera", a => When(a, "start"), now, a => Flag(a, "cleared"));
        if (ev is null || When(ev, "start") is not { } start)
        {
            CamerasEvent.Visibility = Visibility.Collapsed;
            CamerasBackdrop.Visibility = Visibility.Collapsed;
            CamerasImage.Source = null;
            _camerasEventPicture = null;
            return;
        }
        CamerasEventWhat.Text = SideCarTasks.CameraTileRules.What(Str(ev, "description"), Str(ev, "kind"));
        CamerasEventWhere.Text = $"{Str(ev, "camera")} · {SideCarTasks.CameraTileRules.Ago(start, now)}";
        CamerasEvent.Visibility = Visibility.Visible;
        var worth = ev["worth"] is null || Flag(ev, "worth"); // older kiosks don't send it
        CamerasAccent.Visibility = worth ? Visibility.Visible : Visibility.Collapsed;
        CamerasBackdrop.Visibility = Visibility.Visible;

        // The event's latest picture (the one Activity shows), fetched once per picture.
        var id = Str(ev, "id");
        var shot = Arr(ev, "snapshots").Select(n => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : -1).Where(i => i >= 0).DefaultIfEmpty(-1).Max();
        var key = id is { Length: > 0 } && shot >= 0 ? $"{id}/{shot}" : null;
        if (key == _camerasEventPicture) return;
        _camerasEventPicture = key;
        CamerasImage.Source = null;
        if (key is not null && _client is { } client) _ = LoadCamerasPictureAsync(client, key);
    }

    private async Task LoadCamerasPictureAsync(KioskClient client, string key)
    {
        try
        {
            var slash = key.LastIndexOf('/');
            var bytes = await client.GetBytesAsync($"/api/events/{Uri.EscapeDataString(key[..slash])}/snapshot/{key[(slash + 1)..]}");
            if (_camerasEventPicture != key) return; // a newer event meanwhile
            var bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 480 };
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await stream.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(bytes));
            stream.Seek(0);
            await bmp.SetSourceAsync(stream);
            if (_camerasEventPicture == key) CamerasImage.Source = bmp;
        }
        catch (Exception) { } // no picture: the tile still shows the text
    }

    private void ShowClock()
    {
        DrawCamerasEvent();
        ClockText.Text = DateTime.Now.ToString("h:mm");
        DateText.Text = DateTime.Now.ToString("ddd, MMM d");
        var next = Arr(_meetings, "meetings").FirstOrDefault(m => When(m, "end") > DateTime.Now);
        if (next is null || When(next, "start") is not { } start)
        {
            NextMeetingWhen.Text = "";
            NextMeetingText.Text = "";
            ClockTile.Background = Res("PanelBackground");
            return;
        }
        var minutes = (start - DateTime.Now).TotalMinutes;
        NextMeetingWhen.Text = minutes <= 0 ? "Now" : minutes < 60 ? $"In {Math.Ceiling(minutes)} min" : start.Date == DateTime.Today ? start.ToString("h:mm tt") : $"Tomorrow {start:h:mm tt}";
        NextMeetingText.Text = Str(next, "subject") ?? "";
        ClockTile.Background = minutes <= 15 ? Res("TileAmber") : Res("PanelBackground");
    }

    /// <summary>Banners above the tiles: due reminders (Done / Snooze / To-do, like the kiosk's) and an unread brief.</summary>
    private void DrawDueReminders()
    {
        DueReminders.Children.Clear();
        foreach (var r in Arr(_reminders, "due"))
        {
            var id = Str(r, "id") ?? "";
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock
            {
                Text = $"Reminder · {Str(r, "text")}   ({Str(r, "dueText")})", FontSize = 16, Foreground = Ui.White,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            });
            var snooze = new MenuFlyout();
            foreach (var (label, minutes) in new[] { ("10 minutes", 10), ("1 hour", 60), ("Tomorrow", -1) })
            {
                var item = new MenuFlyoutItem { Text = label };
                item.Click += async (_, _) => await ReminderAsync(id, "snooze", minutes);
                snooze.Items.Add(item);
            }
            var buttons = Ui.Row(
                Ui.Btn("Done", () => ReminderAsync(id, "done"), background: "TileEmerald"),
                new DropDownButton { Content = "Snooze", Flyout = snooze },
                Ui.Btn("To-do", () => ReminderAsync(id, "todo"), background: "TileCobalt"));
            Grid.SetColumn(buttons, 1);
            grid.Children.Add(buttons);
            DueReminders.Children.Add(new Border { Background = Res("TileAmber"), Padding = new Thickness(16, 8, 8, 8), Child = grid });
        }

        // The latest morning/evening brief until it's dismissed (the kiosk shows it full screen).
        if (Flag(_brief, "available") && !Flag(_brief, "dismissed") && When(_brief, "at") is { } at && DateTime.Now - at < TimeSpan.FromHours(14))
        {
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = $"{Str(_brief, "title")} is ready", FontSize = 16, Foreground = Ui.White, VerticalAlignment = VerticalAlignment.Center });
            var buttons = Ui.Row(
                Ui.Btn("Read", () => Show("Calendar")),
                Ui.Btn("Play", () => _player.PlayAsync($"brief:{Str(_brief, "at")}", Str(_brief, "title") ?? "Brief",
                    () => _client!.GetBytesAsync("/api/brief/audio")), glyph: "\uE768"),
                Ui.Btn("Dismiss", async () => { if ((await _desk!.Send("/api/brief/dismiss", null, "Dismiss brief")).Accepted) { _brief = null; DrawDueReminders(); } }));
            Grid.SetColumn(buttons, 1);
            grid.Children.Add(buttons);
            DueReminders.Children.Add(new Border { Background = Res("TileCobalt"), Padding = new Thickness(16, 8, 8, 8), Child = grid });
        }
    }

    private async Task ReminderAsync(string id, string action, int minutes = 60)
    {
        if (_desk is null) return;
        var body = new JsonObject { ["action"] = action, ["minutes"] = minutes };
        if ((await _desk.Send($"/api/reminders/{id}/action", body, "Reminder", action == "todo" ? "Added to your to-dos." : null)).Accepted)
        {
            if (_reminders?["due"] is JsonArray due)
                foreach (var r in due.Where(r => Str(r, "id") == id).ToList()) due.Remove(r);
            DrawDueReminders();
        }
    }

    // ---- Notifications ------------------------------------------------------------------------

    private Alerts? _alerts;

    private void StartAlerts()
    {
        _alerts ??= new Alerts();
        _alerts.Invoked += args => DispatcherQueue.TryEnqueue(async () =>
        {
            ShowFromTray();
            if (args.TryGetValue("reminder", out var id) && args.TryGetValue("action", out var action))
                await ReminderAsync(id, action);
            else if (args.TryGetValue("card", out var card) && PageFor("Workstream") is WorkStreamPage ws)
            {
                ws.Focus(card); // a Workstream toast: that card opens on the page
                Show("Workstream");
            }
            else if (args.TryGetValue("notePath", out var notePath))
                _desk.OpenNote?.Invoke(null, notePath); // a "Brief ready" toast: Notes on that brief
            else if (args.TryGetValue("target", out var target) && PageFor("Stocks") is StocksPage sp)
            {
                sp.OpenTarget(target, ""); // a market move toast: Stocks on the Insights tab
                Show("Stocks");
            }
            else if (args.TryGetValue("page", out var page)) Show(page);
        });
    }

    // ---- Chat -------------------------------------------------------------------------------

    private void ChatInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Enter sends; Shift+Enter adds a line.
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (e.Key == VirtualKey.Enter && !shift)
        {
            e.Handled = true;
            Send_Click(sender, e);
        }
    }

    private TaskCompletionSource<string?>? _replyDone;

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        var text = ChatInput.Text.Trim();
        if ((text.Length == 0 && _pending.Count == 0) || _client is null || !SendButton.IsEnabled) return;
        if (_preparing > 0) { Say("Still preparing a picture, one moment.", error: false); return; }
        ChatInput.Text = "";
        await AskAsync(text, TakePending());
    }

    /// <summary>
    /// Sends one message and waits for the whole reply (a turn is only finished at "idle"). When the kiosk
    /// can't be reached the message is queued (the outbox sends it to /api/ask later and the reply lands here).
    /// Returns the reply text, or null on an error or when queued.
    /// </summary>
    private async Task<string?> AskAsync(string text, IReadOnlyList<PendingImage>? images = null)
    {
        if (_client is null) return null;
        images ??= [];
        AddBubble(text, fromUser: true, images);
        _chatHasLines = true;
        ++_loadSerial; // a chat read still on its way mustn't redraw over this turn
        SendButton.IsEnabled = false;
        StartReply();
        var done = _replyDone = new TaskCompletionSource<string?>();
        try
        {
            // Pictures go up first (POST /api/attachments); the message then carries their ids.
            var ids = new List<string>();
            if (images.Count > 0 && _replyTools is not null) _replyTools.Text = images.Count == 1 ? "Sending the picture…" : $"Sending {images.Count} pictures…";
            foreach (var img in images) ids.Add(await _client.UploadAttachmentAsync(img.File));
            if (images.Count > 0 && _replyTools is not null) _replyTools.Text = "Thinking…";
            if (_chat is not { IsOpen: true })
            {
                if (_chat is not null) await _chat.DisposeAsync();
                _chat = await _client.OpenChatAsync();
                _ = ReadChatAsync(_chat);
            }
            await _chat.SendChatAsync(text, ids, _conversation, _local && _localAvailable);
            ImageAttachments.Delete(images.Select(i => i.File));
        }
        catch (KioskOfflineException)
        {
            // Queued for /api/ask; the downscaled pictures wait on disk and are uploaded when the kiosk is back.
            _ = _client.PostAsync("/api/ask", new JsonObject { ["text"] = text, ["conversation"] = _conversation }, "Chat message", files: images.Select(i => i.File).ToList(), slow: true);
            EndReply(images.Count > 0
                ? "The kiosk is out of reach. Your message and pictures are saved and will be sent and answered here when it's back."
                : "The kiosk is out of reach. Your message is saved and will be answered here when it's back.");
            return null;
        }
        catch (InvalidOperationException ex) when (images.Count > 0)
        {
            // The kiosk refused a picture (e.g. it hasn't been updated to take them): give the message back to try again.
            EndReply($"Couldn't send the pictures: {ex.Message}");
            RestorePending(images);
            if (ChatInput.Text.Length == 0) ChatInput.Text = text;
            return null;
        }
        catch (Exception ex)
        {
            EndReply($"Couldn't send: {ex.Message}");
            return null;
        }
        return await done.Task;
    }

    // ---- Voice: talk, hear the reply, and the mic reopens for a follow-up (like the phone and kiosk) ----

    private CancellationTokenSource? _voice;
    private CancellationTokenSource? _listening;
    private static readonly string[] EndPhrases = ["that's all", "that is all", "thanks", "thank you", "stop", "never mind", "goodbye"];

    private async void Mic_Click(object sender, RoutedEventArgs e)
    {
        // While listening, the mic button means "I'm done talking".
        if (_listening is { } l) { l.Cancel(); return; }
        if (_voice is not null || _client is null) return;
        var voice = _voice = new CancellationTokenSource();
        VoicePanel.Visibility = Visibility.Visible;
        MicIcon.Glyph = ""; // check: done talking
        var first = true;
        try
        {
            while (!voice.IsCancellationRequested)
            {
                SetVoice("Listening… (click ✓ when done)");
                byte[]? wav;
                using (_listening = CancellationTokenSource.CreateLinkedTokenSource(voice.Token))
                {
                    wav = await Task.Run(() => MicRecorder.RecordAsync(
                        level => DispatcherQueue.TryEnqueue(() => MicLevel.Value = level), _listening.Token,
                        endSilence: 2.5, waitForSpeech: first ? 10 : 8));
                }
                _listening = null;
                MicLevel.Value = 0;
                first = false;
                if (wav is null || voice.IsCancellationRequested) break;

                SetVoice("Transcribing…");
                var heard = JsonNode.Parse(await _client.PostForBytesAsync("/api/listen", () =>
                {
                    var content = new ByteArrayContent(wav);
                    content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("audio/wav");
                    return content;
                }, voice.Token));
                var text = Str(heard, "text")?.Trim() ?? "";
                if (text.Length == 0) break;
                if (EndPhrases.Any(p => text.TrimEnd('.', '!', ' ').Equals(p, StringComparison.OrdinalIgnoreCase))) { AddBubble(text, fromUser: true); break; }

                SetVoice("Thinking…");
                var reply = await AskAsync(text);
                if (reply is null || voice.IsCancellationRequested) break;

                SetVoice("Speaking…");
                var speech = await _client.PostForBytesAsync("/api/speak", () =>
                    new StringContent(new JsonObject { ["text"] = SpokenText(reply) }.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), voice.Token);
                await _player.SpeakAsync(speech, voice.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Say($"Voice: {ex.Message}", error: true); }
        finally
        {
            _listening = null;
            _voice = null;
            voice.Dispose();
            VoicePanel.Visibility = Visibility.Collapsed;
            MicIcon.Glyph = "";
        }
    }

    private void VoiceStop_Click(object sender, RoutedEventArgs e)
    {
        _voice?.Cancel();
        _player.Pause();
    }

    private void SetVoice(string text) => VoiceState.Text = text;

    /// <summary>Markdown out, so the voice doesn't read symbols: links keep their text, no *, #, `.</summary>
    private static string SpokenText(string markdown)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(markdown, @"\[([^\]]+)\]\([^)]+\)", "$1");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"https?://\S+", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"[*_`#>]+", "");
        return System.Text.RegularExpressions.Regex.Replace(s, @"^\s*[-•]\s+", "", System.Text.RegularExpressions.RegexOptions.Multiline).Trim();
    }

    private async void NewChat_Click(object sender, RoutedEventArgs e)
    {
        await StartNewChatAsync();
        ChatInput.Focus(FocusState.Programmatic);
    }

    private async Task ReadChatAsync(ChatConnection chat)
    {
        await foreach (var ev in chat.Events.ReadAllAsync())
            DispatcherQueue.TryEnqueue(() => OnChatEvent(ev));
    }

    private void OnChatEvent(ChatEvent e)
    {
        switch (e.Type)
        {
            case "accepted" when _replyText is not null && _replyId is null:
                _replyId = e.Id;
                break;
            case "delta" when e.Id == _replyId && e.Text is not null && _replyText is not null:
                _replyText.Text += e.Text;
                ScrollChatToEnd();
                break;
            case "message" when e.Id == _replyId && !string.IsNullOrWhiteSpace(e.Text) && _replyText is not null:
                // A turn can have several messages around tool calls; keep the latest full text.
                _replyText.Text = e.Text;
                ScrollChatToEnd();
                break;
            case "tool" when e.Id == _replyId && _replyTools is not null && e.Name == "starting_local_model":
                // The kiosk's own model is loading (first Local reply after a while): a status, not a tool used.
                _replyTools.Text = "Starting the local model…";
                _replyTools.Visibility = Visibility.Visible;
                break;
            case "tool" when e.Id == _replyId && _replyTools is not null:
                _tools.Add(ToolLabel(e.Name ?? ""));
                _replyTools.Text = string.Join(" · ", _tools.Distinct());
                _replyTools.Visibility = Visibility.Visible;
                break;
            case "idle" when e.Id == _replyId:
                EndReply(null);
                break;
            case "error" when e.Id is null || e.Id == _replyId:
                EndReply(e.Message ?? "The assistant had a problem");
                break;
        }
    }

    private void StartReply()
    {
        _replyId = null;
        _tools.Clear();
        (_replyText, _replyTools) = AddBubble("", fromUser: false, local: _local && _localAvailable);
        _replyText.Text = "";
        _replyTools!.Text = "Thinking…";
        _replyTools.Visibility = Visibility.Visible;
    }

    private void EndReply(string? error)
    {
        _replyDone?.TrySetResult(error is null ? _replyText?.Text : null);
        _replyDone = null;
        if (_replyText is not null)
        {
            if (error is not null) _replyText.Text = string.IsNullOrEmpty(_replyText.Text) ? error : $"{_replyText.Text}\n\n{error}";
            // The finished reply: tickers become links (streamed text stays plain while it grows).
            if (_replyText.Text is { Length: > 0 } full) TickerText.Set(_replyText, full);
            if (_replyTools is not null)
            {
                _replyTools.Text = string.Join(" · ", _tools.Distinct());
                _replyTools.Visibility = _tools.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        _replyId = null;
        _replyText = _replyTools = null;
        SendButton.IsEnabled = true;
        ScrollChatToEnd();
    }

    /// <summary>A chat bubble; <paramref name="local"/> tags a reply from the kiosk's own model.</summary>
    private (TextBlock Text, TextBlock? Tools) AddBubble(string text, bool fromUser, IReadOnlyList<PendingImage>? images = null, bool local = false)
    {
        var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 15 };
        if (text.Length > 0) TickerText.Set(body, text);
        TextBlock? tools = null;
        var content = new StackPanel { Spacing = 4 };
        if (!fromUser)
        {
            if (local) content.Children.Add(LocalBadge());
            tools = new TextBlock { FontSize = 12, Foreground = (Brush)Application.Current.Resources["MutedText"], Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
            content.Children.Add(tools);
        }
        if (images is { Count: > 0 })
        {
            content.Children.Add(BubblePictures(images));
            if (text.Length == 0) body.Visibility = Visibility.Collapsed;
        }
        content.Children.Add(body);
        var menu = CopyMenu(body);
        body.ContextFlyout = menu;
        ChatList.Children.Add(new Border
        {
            Child = content,
            ContextFlyout = menu,
            Padding = new Thickness(14, 10, 14, 10),
            CornerRadius = new CornerRadius(10),
            MaxWidth = 760,
            HorizontalAlignment = fromUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = (Brush)Application.Current.Resources[fromUser ? "UserBubble" : "DeskBackground"],
        });
        ScrollChatToEnd();
        return (body, tools);
    }

    /// <summary>Right-click on a bubble: Copy (the selection, or the whole message) and Select all.</summary>
    private static MenuFlyout CopyMenu(TextBlock body)
    {
        var menu = new MenuFlyout();
        var copy = new MenuFlyoutItem { Text = "Copy", Icon = new FontIcon { Glyph = "\uE8C8" } };
        copy.Click += (_, _) =>
        {
            var text = body.SelectedText is { Length: > 0 } sel ? sel : body.Text;
            if (text.Length == 0) return;
            var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
            data.SetText(text);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
        };
        var all = new MenuFlyoutItem { Text = "Select all", Icon = new FontIcon { Glyph = "\uE8B3" } };
        all.Click += (_, _) => body.SelectAll();
        menu.Opening += (_, _) => copy.Text = body.SelectedText is { Length: > 0 } ? "Copy" : "Copy message";
        menu.Items.Add(copy);
        menu.Items.Add(all);
        return menu;
    }

    private void ScrollChatToEnd()
    {
        ChatList.UpdateLayout();
        ChatScroll.ChangeView(null, ChatScroll.ScrollableHeight, null, disableAnimation: true);
    }

    /// <summary>A readable name for a tool the agent is using ("get_weather_forecast" → "Weather forecast").</summary>
    private static string ToolLabel(string name)
    {
        var words = name.Replace("get_", "").Replace('_', ' ').Trim();
        return words.Length == 0 ? "Working" : char.ToUpper(words[0]) + words[1..];
    }
}
