using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SideCarDesk.Services;
using Windows.System;

namespace SideCarDesk;

public sealed partial class MainWindow : Window
{
    private KioskClient? _client;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _refreshTimer;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _clockTimer;
    private bool _loading;
    private DateTime? _lastGood;

    // The latest of each kiosk read, so a tile's page can draw without waiting.
    private JsonNode? _status, _summary, _week, _reminders, _ideas, _mail, _meetings;

    /// <summary>The page showing: "" for home, "Chat", or a tile's name.</summary>
    private string _page = "";

    // Chat: one assistant bubble per turn, like the phone; "message" replaces the streamed text.
    private ChatConnection? _chat;
    private string? _replyId;
    private TextBlock? _replyText;
    private TextBlock? _replyTools;
    private readonly List<string> _tools = [];

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1400, 860));

        _refreshTimer = DispatcherQueue.CreateTimer();
        _refreshTimer.Interval = TimeSpan.FromSeconds(60);
        _refreshTimer.Tick += async (_, _) => await RefreshAsync();
        _clockTimer = DispatcherQueue.CreateTimer();
        _clockTimer.Interval = TimeSpan.FromSeconds(10);
        _clockTimer.Tick += (_, _) => ShowClock();
        _clockTimer.Start();
        ShowClock();
        Activated += async (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated && _page != "Chat") await RefreshAsync(); };
        Closed += async (_, _) => { if (_chat is not null) await _chat.DisposeAsync(); _client?.Dispose(); };

        if (PairingStore.Load() is { } pairing) StartWith(pairing);
        else ShowPairing();
    }

    // ---- Pairing ----------------------------------------------------------------------------

    private void ShowPairing()
    {
        PairingPage.Visibility = Visibility.Visible;
        HomePage.Visibility = DetailPage.Visibility = ChatPage.Visibility = ChatFab.Visibility = Visibility.Collapsed;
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

    private async void Unpair_Click(object sender, RoutedEventArgs e)
    {
        _refreshTimer.Stop();
        if (_chat is not null) { await _chat.DisposeAsync(); _chat = null; }
        _client?.Dispose();
        _client = null;
        PairingStore.Clear();
        ShowPairing();
    }

    private void StartWith(Pairing pairing)
    {
        _client = new KioskClient(pairing);
        _client.LinkChanged += () => DispatcherQueue.TryEnqueue(ShowLink);
        PairingPage.Visibility = Visibility.Collapsed;
        RefreshButton.Visibility = Visibility.Visible;
        Show("");
        SetLinkLine("Connecting…", "MutedText");
        _refreshTimer.Start();
        _ = RefreshAsync();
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
            case Link.Offline: SetLinkLine(_lastGood is { } at ? $"Kiosk out of reach · showing data from {at:h:mm tt}" : "Kiosk out of reach", "AlertBrush"); break;
        }
    }

    private void SetLinkLine(string text, string brush)
    {
        LinkText.Text = text;
        LinkDot.Fill = Res(brush);
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];

    // ---- Pages ------------------------------------------------------------------------------

    /// <summary>Shows home (""), the chat ("Chat"), or a tile's page.</summary>
    private void Show(string page)
    {
        _page = page;
        HomePage.Visibility = page == "" ? Visibility.Visible : Visibility.Collapsed;
        ChatPage.Visibility = page == "Chat" ? Visibility.Visible : Visibility.Collapsed;
        DetailPage.Visibility = page is not ("" or "Chat") ? Visibility.Visible : Visibility.Collapsed;
        ChatFab.Visibility = page == "Chat" ? Visibility.Collapsed : Visibility.Visible;
        BackButton.Visibility = page == "" ? Visibility.Collapsed : Visibility.Visible;
        PageTitle.Text = page == "" ? "SideCar" : page;
        if (page == "Chat") ChatInput.Focus(FocusState.Programmatic);
        else if (page != "") { DrawDetail(); DetailPage.ChangeView(null, 0, null, disableAnimation: true); }
    }

    private void Tile_Click(object sender, RoutedEventArgs e) => Show((string)((FrameworkElement)sender).Tag);
    private void Back_Click(object sender, RoutedEventArgs e) => Show("");
    private void ChatFab_Click(object sender, RoutedEventArgs e) => Show("Chat");
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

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
            await Task.WhenAll(status, summary, reminders, week, ideas, mail, meetings);
            if (client.Link == Link.Offline) { ShowLink(); return; }
            _status = await status ?? _status;
            _summary = await summary ?? _summary;
            _reminders = await reminders ?? _reminders;
            _week = await week ?? _week;
            _ideas = await ideas ?? _ideas;
            _mail = await mail ?? _mail;
            _meetings = await meetings ?? _meetings;
            _lastGood = DateTime.Now;
            DrawTiles();
            if (_page is not ("" or "Chat")) DrawDetail();
            ShowLink();
        }
        catch (UnauthorizedAccessException ex) { SetLinkLine(ex.Message, "AlertBrush"); }
        finally { _loading = false; }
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

    // ---- Tiles (same values as the kiosk's) -----------------------------------------------------

    private void DrawTiles()
    {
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

    private void ShowClock()
    {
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

    private void DrawDueReminders()
    {
        DueReminders.Children.Clear();
        foreach (var r in Arr(_reminders, "due"))
            DueReminders.Children.Add(new Border
            {
                Background = Res("TileAmber"), Padding = new Thickness(16, 10, 16, 10),
                Child = new TextBlock { Text = $"Reminder · {Str(r, "text")}   ({Str(r, "dueText")})", FontSize = 16, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), TextWrapping = TextWrapping.Wrap },
            });
    }

    // ---- Tile pages (read-only for now) --------------------------------------------------------

    private void DrawDetail()
    {
        DetailContent.Children.Clear();
        switch (_page)
        {
            case "Weather": DrawWeather(); break;
            case "To-do": DrawWeek(); break;
            case "Activity": DrawActivity(); break;
            case "Calendar": DrawCalendar(); break;
            case "Ideas": DrawIdeas(); break;
            case "Mail": DrawMail(); break;
            default: DetailContent.Children.Add(Muted($"The {_page} page comes in the next step. The tile shows the kiosk's live numbers.")); break;
        }
    }

    private void DrawWeather()
    {
        DetailContent.Children.Add(new TextBlock { Text = Str(_status, "weatherSummary") ?? "No live reading", FontSize = 40, FontWeight = FontWeights.Light, TextWrapping = TextWrapping.Wrap });
        if (Str(_summary, "weatherNext") is { Length: > 0 } next)
            DetailContent.Children.Add(new TextBlock { Text = next, FontSize = 18, Foreground = Res("AccentText") });
        DetailContent.Children.Add(Muted("Hourly and 10-day forecast come in the next step."));
    }

    private void DrawWeek()
    {
        var w = _week;
        if (w is null) { DetailContent.Children.Add(Muted("Loading…")); return; }
        DetailContent.Children.Add(Muted(Str(w, "weekLabel") ?? ""));
        void Group(string title, IEnumerable<JsonNode?> tasks, bool highlight = false)
        {
            var list = tasks.ToList();
            var panel = new StackPanel { Spacing = 6 };
            panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 18, Foreground = highlight ? Res("AccentText") : null });
            foreach (var t in list) panel.Children.Add(TaskLine(t));
            if (list.Count == 0) panel.Children.Add(Muted("Nothing left for today."));
            DetailContent.Children.Add(Card(panel));
        }
        if (Arr(w, "earlier").Any()) Group("Earlier, still open", Arr(w, "earlier"));
        foreach (var day in Arr(w, "days"))
        {
            if (Flag(day, "isPast")) continue;
            var tasks = Arr(day, "tasks").ToList();
            if (tasks.Count == 0 && !Flag(day, "isToday")) continue;
            Group(Flag(day, "isToday") ? $"Today · {Str(day, "shortLabel")}" : $"{Str(day, "label")} · {Str(day, "shortLabel")}", tasks, Flag(day, "isToday"));
        }
        if (Arr(w, "noDay").Any()) Group("No day", Arr(w, "noDay"));
    }

    private static UIElement TaskLine(JsonNode? t)
    {
        var flags = new List<string>();
        if (Str(t, "priority") is { } p && p is not ("Medium" or "Normal")) flags.Add(p);
        if (Flag(t, "hard")) flags.Add("deadline");
        if (Str(t, "missedDeadline") is { } missed) flags.Add($"missed {missed}");
        if (Flag(t, "overdue") && Str(t, "date") is not null) flags.Add($"from {Str(t, "dateLabel")}");
        if (Flag(t, "needsMe")) flags.Add("needs you");
        if (Flag(t, "question")) flags.Add("question");
        if (Int(t, "draftVersion") > 0) flags.Add($"draft v{Int(t, "draftVersion")}");
        var line = Line(Str(t, "title") ?? "", flags.Count > 0 ? string.Join(" · ", flags) : null,
            Flag(t, "needsMe") || Str(t, "missedDeadline") is not null ? "WarnBrush" : null);
        var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(4, 0, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(new TextBlock { Text = "•" });
        Grid.SetColumn(line, 1);
        row.Children.Add(line);
        return row;
    }

    private void DrawActivity()
    {
        var events = Arr(_status, "activity").Where(a => !Flag(a, "cleared")).Take(60).ToList();
        if (events.Count == 0) { DetailContent.Children.Add(Muted("No activity yet.")); return; }
        foreach (var a in events)
        {
            var title = Str(a, "source") is "camera" or null ? $"{Str(a, "kind")} · {Str(a, "camera")}" : Str(a, "kind") ?? "";
            var detail = string.Join(" · ", new[] { $"{When(a, "start"):ddd h:mm tt}", Str(a, "duration"), Str(a, "attention"), Str(a, "ai"), Str(a, "detail") }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
            DetailContent.Children.Add(Card(Line(title, detail, Flag(a, "alert") ? "AlertBrush" : null)));
        }
    }

    private void DrawCalendar()
    {
        if (!Flag(_meetings, "available")) { DetailContent.Children.Add(Muted("Calendars aren't set up on the kiosk.")); return; }
        var list = Arr(_meetings, "meetings").ToList();
        if (list.Count == 0) DetailContent.Children.Add(Muted("No meetings in the next 24 hours."));
        foreach (var m in list)
        {
            var panel = Line(Str(m, "subject") ?? "", $"{When(m, "start"):ddd h:mm tt} – {When(m, "end"):h:mm tt} · {Str(m, "calendar")}{(Str(m, "location") is { Length: > 0 } loc ? $" · {loc}" : "")}", null);
            if (Str(m, "prep") is { Length: > 0 } prep)
                panel.Children.Add(new TextBlock { Text = prep, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), IsTextSelectionEnabled = true });
            DetailContent.Children.Add(Card(panel));
        }
        foreach (var r in Arr(_reminders, "upcoming").Take(10))
            DetailContent.Children.Add(Card(Line($"Reminder · {Str(r, "text")}", $"{Str(r, "dueText")}{(Str(r, "repeats") is { Length: > 0 } rep ? $" · {rep}" : "")}", null)));
    }

    private void DrawIdeas()
    {
        if (!Flag(_ideas, "available")) { DetailContent.Children.Add(Muted("The idea radar isn't set up on the kiosk.")); return; }
        foreach (var i in Arr(_ideas, "ideas").Take(40))
        {
            var panel = Line(Str(i, "title") ?? "", $"{Str(i, "kindLabel")} · {Int(i, "sources")} source{(Int(i, "sources") == 1 ? "" : "s")}{(Str(i, "status") == "new" ? " · new" : "")}", null);
            if (Str(i, "pitch") is { Length: > 0 } pitch)
                panel.Children.Add(new TextBlock { Text = pitch, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), IsTextSelectionEnabled = true });
            DetailContent.Children.Add(Card(panel));
        }
    }

    private void DrawMail()
    {
        if (!Flag(_mail, "available")) { DetailContent.Children.Add(Muted("Mail triage isn't set up on the kiosk.")); return; }
        if (Str(_mail, "progress") is { Length: > 0 } progress) DetailContent.Children.Add(Muted(progress));
        var digests = Arr(_mail, "digests").ToList();
        if (digests.Count == 0) DetailContent.Children.Add(Muted("All caught up."));
        foreach (var g in digests)
        {
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(new TextBlock { Text = Str(g, "title") ?? "Digest", FontSize = 18, FontWeight = FontWeights.SemiBold });
            foreach (var item in Arr(g, "items"))
                panel.Children.Add(Line($"{Str(item, "subject")}", $"{Str(item, "folder")} · {Str(item, "from")}{(Str(item, "summary") is { Length: > 0 } s ? $" — {s}" : "")}", null));
            DetailContent.Children.Add(Card(panel));
        }
    }

    // ---- Small building blocks ----------------------------------------------------------------

    private static Border Card(UIElement child) => new()
    {
        Child = child, Background = Res("PanelBackground"), BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(1),
        Padding = new Thickness(16, 12, 16, 12),
    };

    private static StackPanel Line(string text, string? detail, string? detailBrush)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 15 });
        if (!string.IsNullOrWhiteSpace(detail))
            sp.Children.Add(new TextBlock { Text = detail, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Res(detailBrush ?? "MutedText") });
        return sp;
    }

    private static TextBlock Muted(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Res("MutedText") };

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

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        var text = ChatInput.Text.Trim();
        if (text.Length == 0 || _client is null || !SendButton.IsEnabled) return;
        ChatInput.Text = "";
        AddBubble(text, fromUser: true);
        SendButton.IsEnabled = false;
        StartReply();
        try
        {
            if (_chat is not { IsOpen: true })
            {
                if (_chat is not null) await _chat.DisposeAsync();
                _chat = await _client.OpenChatAsync();
                _ = ReadChatAsync(_chat);
            }
            await _chat.SendChatAsync(text);
        }
        catch (Exception ex)
        {
            EndReply($"Couldn't send: {ex.Message}");
        }
    }

    private async void NewChat_Click(object sender, RoutedEventArgs e)
    {
        ChatList.Children.Clear();
        EndReply(null);
        try { if (_chat is { IsOpen: true }) await _chat.EndConversationAsync(); }
        catch (Exception) { /* the next message opens a fresh socket anyway */ }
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
        (_replyText, _replyTools) = AddBubble("", fromUser: false);
        _replyText.Text = "";
        _replyTools!.Text = "Thinking…";
        _replyTools.Visibility = Visibility.Visible;
    }

    private void EndReply(string? error)
    {
        if (_replyText is not null)
        {
            if (error is not null) _replyText.Text = string.IsNullOrEmpty(_replyText.Text) ? error : $"{_replyText.Text}\n\n{error}";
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

    private (TextBlock Text, TextBlock? Tools) AddBubble(string text, bool fromUser)
    {
        var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 15 };
        TextBlock? tools = null;
        var content = new StackPanel { Spacing = 4 };
        if (!fromUser)
        {
            tools = new TextBlock { FontSize = 12, Foreground = (Brush)Application.Current.Resources["MutedText"], Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
            content.Children.Add(tools);
        }
        content.Children.Add(body);
        ChatList.Children.Add(new Border
        {
            Child = content,
            Padding = new Thickness(14, 10, 14, 10),
            CornerRadius = new CornerRadius(10),
            MaxWidth = 760,
            HorizontalAlignment = fromUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = (Brush)Application.Current.Resources[fromUser ? "UserBubble" : "PanelBackground"],
        });
        ScrollChatToEnd();
        return (body, tools);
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
