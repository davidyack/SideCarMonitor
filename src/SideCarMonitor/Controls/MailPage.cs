using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Mail;
using SideCarMonitor.Services;

namespace SideCarMonitor.Controls;

/// <summary>
/// The Mail tile's page (built in code): what was kept in the Inbox for you, then each "#  SideCar" folder with a
/// one-line summary per message, Open (Outlook on the web) and Back to Inbox. Play briefing voices the digest.
/// </summary>
public sealed partial class MailPage : UserControl
{
    private static T Res<T>(string key) => (T)Application.Current.Resources[key];
    /// <summary>Size factor: 1 on the kiosk; smaller in the desk window on the main display (resources are sized for the 7" screen).</summary>
    private readonly double _k;
    private double Font(string key) => Res<double>(key) * _k;
    private Thickness Pad(string key) { var p = Res<Thickness>(key); return new Thickness(p.Left * _k, p.Top * _k, p.Right * _k, p.Bottom * _k); }

    private MailTriage? _mail;
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _subtitle = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _bar = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly Dictionary<string, string> _status = [];
    private Windows.Media.Playback.MediaPlayer? _player;
    private DateTime? _playerEpisode;
    private DispatcherTimer? _clock;
    private string _note = "";

    public event Action? HomeRequested;

    public MailPage() : this(1) { }

    /// <summary>Set when the page lives in its own window (Home becomes Close).</summary>
    public bool InWindow { get; set; }

    public MailPage(double scale)
    {
        _k = scale;
        _subtitle.FontSize = Font("FontCaption");
        _subtitle.Foreground = Res<Brush>("MutedText");
        var root = new Grid { Background = Res<Brush>("KioskBackground"), Padding = Pad("PagePadding"), RowSpacing = Res<double>("Gap") * _k };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { ColumnSpacing = Res<double>("Gap") * _k };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.Children.Add(Btn("", "Home", "PanelBorder", () => { StopPlayer(); HomeRequested?.Invoke(); }));
        Loaded += (_, _) =>
        {
            if (!InWindow) return;
            header.Children[0].Visibility = Visibility.Collapsed; // the window has its own close button
            _list.MaxWidth = 2600; _list.HorizontalAlignment = HorizontalAlignment.Center; // readable line length on a big monitor
            _bar.MaxWidth = 2600; header.MaxWidth = 2600;
        };
        Unloaded += (_, _) => StopPlayer();
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = "Mail", FontSize = Font("FontTitle"), FontWeight = FontWeights.SemiBold });
        titles.Children.Add(_subtitle);
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        root.Children.Add(header);

        Grid.SetRow(_bar, 1);
        root.Children.Add(_bar);

        _scroll = new ScrollViewer { Content = _list };
        Grid.SetRow(_scroll, 2);
        root.Children.Add(_scroll);
        Content = root;
    }

    public void Initialize(MailTriage? mail) => _mail = mail;

    public void Show() => Render(keepScroll: false);

    private string? _playingId;
    private string? _undoId;

    public void Render(bool keepScroll = true)
    {
        var offset = _scroll.VerticalOffset;
        _list.Children.Clear();
        RenderBar();
        if (_mail is null)
        {
            _subtitle.Text = "Mail isn't set up: sign in with SideCarMonitor.exe --mail-login CTC";
            return;
        }
        var d = _mail.Data;
        _subtitle.Text = (d.Trial ? "TRIAL: nothing is moved yet · " : "") +
                         (_mail.Busy ? (_mail.Progress.Length > 0 ? _mail.Progress : "Triaging new mail\u2026") : d.LastRun is { } at ? $"Checked {at:h:mm tt} · {d.LastResult}" : "Not run yet") +
                         " · CTC, hourly · digests of about 50 · " + _mail.CatchUpStatus;
        if (_note.Length > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(Caption(_note, "AccentText"));
            if (_undoId is { } undo)
                row.Children.Add(Btn("\uE7A7", "Undo", "PanelBorder", () => { _mail.Archive(undo, false); _undoId = null; _note = ""; Render(); }));
            _list.Children.Add(row);
        }
        var digests = _mail.OpenDigests();
        if (digests.Count == 0) _list.Children.Add(Caption("All caught up: no digests waiting. A new one is made after each hourly run that triages mail.", "MutedText"));
        // Tap a digest's header to fold or open it, remembered per digest on this PC (mail-view.json). Without a choice the
        // newest is open and the rest are folded to their header line.
        PruneView(digests.Select(g => g.Id));
        var newest = digests.Count > 0 ? digests[0].Id : null;
        foreach (var g in digests) _list.Children.Add(DigestCard(g, IsOpen(g.Id, newest)));
        if (keepScroll) _scroll.ChangeView(null, offset, null, disableAnimation: true);
    }

    // ---- Folded / open digests, remembered on this PC ----

    private static readonly string ViewStatePath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "mail-view.json");
    private readonly HashSet<string> _folded = LoadView("folded");
    private readonly HashSet<string> _expanded = LoadView("expanded");
    /// <summary>Sections that are folded by default (GitHub PRs) but opened here: "digestId|GitHub PRs".</summary>
    private readonly HashSet<string> _openSections = LoadView("sections");

    private void ToggleSection(string key)
    {
        if (!_openSections.Remove(key)) _openSections.Add(key);
        SaveView();
        Render();
    }

    private bool IsOpen(string id, string? newest) => _expanded.Contains(id) || (!_folded.Contains(id) && id == newest);

    private void ToggleDigest(string id, bool open)
    {
        if (open) { _expanded.Remove(id); _folded.Add(id); }
        else { _folded.Remove(id); _expanded.Add(id); }
        SaveView();
        Render();
    }

    /// <summary>Forgets digests that are gone (archived or regrouped).</summary>
    private void PruneView(IEnumerable<string> ids)
    {
        var live = ids.ToHashSet();
        if (_folded.RemoveWhere(i => !live.Contains(i)) + _expanded.RemoveWhere(i => !live.Contains(i))
            + _openSections.RemoveWhere(k => !live.Contains(k.Split('|')[0])) > 0) SaveView();
    }

    private static HashSet<string> LoadView(string key)
    {
        try
        {
            if (!System.IO.File.Exists(ViewStatePath)) return [];
            var root = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(ViewStatePath)).RootElement;
            return root.TryGetProperty(key, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Array
                ? v.EnumerateArray().Select(e => e.GetString() ?? "").Where(s => s.Length > 0).ToHashSet() : [];
        }
        catch (Exception) { return []; }
    }

    private void SaveView()
    {
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ViewStatePath)!);
            System.IO.File.WriteAllText(ViewStatePath, System.Text.Json.JsonSerializer.Serialize(new { folded = _folded, expanded = _expanded, sections = _openSections }));
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[mail] couldn't save the view: {ex.Message}"); }
    }

    private Border DigestCard(MailTriage.Digest g, bool open)
    {
        var body = new StackPanel { Spacing = 6 };
        // Header line: tap the title side (a full touch target) to fold or open the digest; Play / Archive stay on the right.
        var top = new Grid { ColumnSpacing = 8 * _k };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var head = new Grid { ColumnSpacing = 10 * _k, MinHeight = Res<double>("TouchTarget") * _k, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(new FontIcon { Glyph = open ? "\uE70D" : "\uE76C", FontSize = Font("FontIcon"), VerticalAlignment = VerticalAlignment.Center });
        head.Tapped += (_, _) => ToggleDigest(g.Id, open);
        AutomationProperties.SetName(head, open ? "Fold digest" : "Open digest");
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock
        {
            Text = (g.Title.Length > 0 ? g.Title + "  ·  " : "") + $"{g.At.LocalDateTime:ddd h:mm tt}  ·  {g.Sorted} triaged",
            FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        if (!open) titles.Children.Add(Caption(_mail!.FolderCounts(g), "MutedText"));
        Grid.SetColumn(titles, 1);
        head.Children.Add(titles);
        top.Children.Add(head);
        body.Children.Add(top);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var mine = _playingId == g.Id && _player is not null;
        if (g.Status == "writing") buttons.Children.Add(Caption("Writing the digest\u2026", "MutedText"));
        else if (g.Status.StartsWith("failed"))
            buttons.Children.Add(Btn("\uE72C", "Retry digest", "AlertBrush", () => { var m = _mail!; _ = Task.Run(() => m.RetryDigestAsync(g.Id)); }));
        else if (mine)
        {
            buttons.Children.Add(Playing ? Btn("\uE769", "Pause", "TileCobalt", () => { _player!.Pause(); Render(); })
                                         : Btn("\uE768", "Play", "TileCobalt", () => { _player!.Play(); Render(); }));
            var pos = _player!.PlaybackSession.Position; var len = _player.PlaybackSession.NaturalDuration;
            buttons.Children.Add(_timeText = Caption($"{(int)pos.TotalMinutes}:{pos.Seconds:00} / {(int)len.TotalMinutes}:{len.Seconds:00}", "MutedText"));
        }
        else if (_mail!.AudioReady(g)) buttons.Children.Add(Btn("\uE768", "Play", "TileCobalt", () => Play(g)));
        buttons.Children.Add(Btn("\uE7B8", "Archive", "TileEmerald", () => ArchiveDigest(g)));
        Grid.SetColumn(buttons, 1);
        top.Children.Add(buttons);

        // The digest as section cards (a colored stripe and heading per folder, one tappable point per line); two across in
        // the desk window, balanced by length. Kept-for-you parts (older digests) are skipped: that mail is still in the Inbox.
        var cards = new List<(Border Card, int Weight)>();
        var heading = "Kept for you";
        var lineCount = 0;
        foreach (var block in (open ? g.Text : "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var m = System.Text.RegularExpressions.Regex.Match(lines[0], @"^(Kept for you|Dev|GitHub PRs|GitHub|Lists|Newsletters|Updates|Invites|Orders(?: & Receipts| and receipts)?|Notifications|Sales|Suspicious)\s*[.:]\s*", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var nl = System.Text.RegularExpressions.Regex.Match(lines[0], @"^(Newsletter|List):\s*(.+?)\.?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (nl.Success) { heading = (nl.Groups[1].Value.Equals("List", StringComparison.OrdinalIgnoreCase) ? "List" : "Newsletter") + " \u00b7 " + nl.Groups[2].Value; lines[0] = ""; m = nl; } // each newsletter and each list its own card
            else if (m.Success) { heading = m.Groups[1].Value; lines[0] = lines[0][m.Length..]; }
            if (heading.Equals("Kept for you", StringComparison.OrdinalIgnoreCase)) continue;
            var points = new List<(string Text, List<MailTriage.Item> Items)>();
            foreach (var line in lines.Where(l => l.Length > 0))
            {
                if (line.StartsWith('[')) points.Add(_mail!.ParseLine(g, line));
                else points.AddRange(System.Text.RegularExpressions.Regex.Split(line, @"(?<=[.!?])\s+(?=[A-Z0-9""])")
                    .Where(s => s.Trim().Length > 0).Select(s => (s.Trim(), new List<MailTriage.Item>()))); // older digests: untagged sentences
            }
            if (points.Count == 0) continue;
            lineCount += points.Count;
            var folded = heading.Equals(SideCarTasks.MailRules.GitHubPrs, StringComparison.OrdinalIgnoreCase) && !_openSections.Contains($"{g.Id}|{SideCarTasks.MailRules.GitHubPrs}");
            cards.Add((SectionCard(g.Id, heading, !m.Success, points, folded), folded ? 200 : block.Length + 200));
        }
        if (InWindow && cards.Count > 1)
        {
            var grid = new Grid { ColumnSpacing = Res<double>("Gap") * _k };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var cols = new[] { new StackPanel { Spacing = 8 * _k }, new StackPanel { Spacing = 8 * _k } };
            var load = new int[2];
            foreach (var (card, weight) in cards) { var c = load[0] <= load[1] ? 0 : 1; cols[c].Children.Add(card); load[c] += weight; }
            Grid.SetColumn(cols[1], 1);
            grid.Children.Add(cols[0]); grid.Children.Add(cols[1]);
            body.Children.Add(grid);
        }
        else foreach (var (card, _) in cards) body.Children.Add(card);
        // A long set gets a second Archive at the bottom, so there's no scrolling back up to the header.
        if (open && lineCount > 8)
        {
            var bottom = Btn("", "Archive", "TileEmerald", () => ArchiveDigest(g));
            bottom.HorizontalAlignment = HorizontalAlignment.Right;
            body.Children.Add(bottom);
        }

        return new Border { Background = Res<Brush>("PanelBackground"), Padding = Pad("PanelPadding"), CornerRadius = Res<CornerRadius>("SmallCorner"), Child = body };
    }

    private static readonly Dictionary<string, string> SectionBrush = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Kept for you"] = "TileAmber", ["Dev"] = "TileCobalt", ["GitHub PRs"] = "TileSteel", ["GitHub"] = "TileSteel", ["Lists"] = "TileTeal",
        ["Newsletters"] = "TileMauve", ["Updates"] = "TileSteel", ["Invites"] = "TileEmerald", ["Notifications"] = "TileSky", ["Sales"] = "TileCrimson",
        ["Suspicious"] = "AlertBrush",
    };

    private void ArchiveDigest(MailTriage.Digest g)
    {
        if (_playingId == g.Id) StopPlayer();
        _mail!.Archive(g.Id);
        _undoId = g.Id; _note = $"Archived the {g.At.LocalDateTime:h:mm tt} digest.";
        Render();
    }

    /// <summary>Lines already made into to-dos (digest + message ids), so the menu says "Added" across redraws.</summary>
    private readonly HashSet<string> _todoAdded = [];

    private StackPanel SmallContent(string glyph, string text)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 * _k };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = Font("FontCaption") });
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return content;
    }

    /// <summary>A compact button for a digest line, still touch-sized on the kiosk.</summary>
    private Button SmallBtn(string glyph, string text)
    {
        var b = new Button
        {
            Content = SmallContent(glyph, text), FontSize = Font("FontCaption"), MinHeight = Res<double>("TouchTarget") * 0.8 * _k,
            MinWidth = Res<double>("TouchTarget") * _k, Padding = new Thickness(10 * _k, 2 * _k, 10 * _k, 2 * _k), VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = Res<CornerRadius>("SmallCorner"), Background = Res<Brush>("PanelBorder"),
        };
        AutomationProperties.SetName(b, text);
        return b;
    }

    /// <summary>
    /// A tagged line's Actions button: a menu for the message(s) it covers (grouped "From — Subject" when several): Open,
    /// Unsubscribe (opens the List-Unsubscribe page, where some senders unsubscribe at once, or an email draft for a mailto: one; never sent for you),
    /// Summarize the whole thread (when the conversation has more than one message), Back to Inbox, and Make a to-do.
    /// Unsubscribe links and thread sizes are read from Graph on the first tap, then cached.
    /// </summary>
    private Button ActionsButton(string digestId, string text, List<MailTriage.Item> items)
    {
        var b = SmallBtn("", "Actions");
        ToolTipService.SetToolTip(b, "Open, unsubscribe, summarize the thread, to-do");
        b.Click += async (_, _) =>
        {
            var mail = _mail;
            if (mail is null) return;
            b.IsEnabled = false;
            b.Content = SmallContent("", "…");
            async Task<MailTriage.ItemActions?> Get(string id)
            {
                try { return await Task.Run(() => mail.ItemActionsAsync(id)).WaitAsync(TimeSpan.FromSeconds(10)); }
                catch (Exception) { return null; }
            }
            var results = await Task.WhenAll(items.Select(i => Get(i.Id)));
            b.IsEnabled = true;
            b.Content = SmallContent("", "Actions");

            var size = Font("FontBody");
            var itemHeight = Res<double>("TouchTarget") * 0.8 * _k;
            MenuFlyoutItem Item(string glyph, string label, Action onClick, bool enabled = true)
            {
                var mi = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = glyph }, FontSize = size, MinHeight = itemHeight, IsEnabled = enabled };
                mi.Click += (_, _) => onClick();
                return mi;
            }
            static void Launch(string url) { if (Uri.TryCreate(url, UriKind.Absolute, out var u)) _ = Windows.System.Launcher.LaunchUriAsync(u); }
            var menu = new MenuFlyout();
            for (var n = 0; n < items.Count; n++)
            {
                var i = items[n]; var a = results[n];
                if (items.Count > 1)
                {
                    if (n > 0) menu.Items.Add(new MenuFlyoutSeparator());
                    menu.Items.Add(new MenuFlyoutItem { Text = $"{i.From} — {i.Subject}", FontSize = Font("FontCaption"), IsEnabled = false });
                }
                if (i.WebLink.Length > 0) menu.Items.Add(Item("", "Open", () => Launch(i.WebLink)));
                if (a is { UnsubscribeUrl.Length: > 0 }) menu.Items.Add(Item("", "Opens the unsubscribe page (some unsubscribe immediately)", () => Launch(a.UnsubscribeUrl)));
                else if (a is { UnsubscribeMailto.Length: > 0 }) menu.Items.Add(Item("", "Unsubscribe by email (opens a draft)", () => Launch(a.UnsubscribeMailto)));
                if (a is { ThreadCount: > 1 }) menu.Items.Add(Item("", $"Summarize the whole thread ({a.ThreadCount})", () => _ = ShowThreadAsync(digestId, i)));
                if (i.Outcome != "Inbox" && !i.ReturnedToInbox && !mail.Data.Trial)
                    menu.Items.Add(Item("", "Back to Inbox", () => ReturnToInbox(i.Id)));
                if (a?.Error is { } err) menu.Items.Add(new MenuFlyoutItem { Text = err, FontSize = Font("FontCaption"), IsEnabled = false });
            }
            if (mail.Tasks is not null)
            {
                var key = digestId + "|" + string.Join(",", items.Select(i => i.Id));
                menu.Items.Add(new MenuFlyoutSeparator());
                menu.Items.Add(_todoAdded.Contains(key)
                    ? Item("", "Added to today's to-dos", () => { }, enabled: false)
                    : Item("", "Make a to-do", () =>
                    {
                        try { mail.AddTodo(digestId, items.Select(i => i.Id), text); _todoAdded.Add(key); _note = "Added to today's to-dos."; }
                        catch (Exception ex) { _note = "Couldn't add the to-do: " + ex.Message; }
                        _undoId = null; Render();
                    }));
            }
            menu.ShowAt(b);
        };
        return b;
    }

    private void ReturnToInbox(string id)
    {
        var mail = _mail;
        if (mail is null) return;
        _note = "Moving it back to the Inbox…"; _undoId = null; Render();
        _ = Task.Run(async () =>
        {
            var error = await mail.ReturnToInboxAsync(id);
            DispatcherQueue.TryEnqueue(() => { _note = error is null ? "Moved back to the Inbox." : "Couldn't move it back: " + error; Render(); });
        });
    }

    /// <summary>Summarize the whole thread: a touch-sized dialog that fills in when the summary is written (cached on the kiosk until a new reply).</summary>
    private async Task ShowThreadAsync(string digestId, MailTriage.Item item)
    {
        var mail = _mail;
        if (mail is null || XamlRoot is null) return;
        var size = Font("FontBody");
        var content = new StackPanel { Spacing = 10 * _k };
        content.Children.Add(new TextBlock { Text = "Reading the thread and writing the summary… (up to a few minutes the first time)", FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = Res<Brush>("MutedText") });
        var touch = Res<double>("TouchTarget") * _k;
        var dialog = new ContentDialog
        {
            Title = new TextBlock { Text = "Thread · " + item.Subject, FontSize = Font("FontTitle") * 0.8, TextWrapping = TextWrapping.Wrap },
            Content = new ScrollViewer { Content = content, MaxHeight = XamlRoot.Size.Height * 0.6 },
            PrimaryButtonText = "Make a to-do", SecondaryButtonText = "Open", CloseButtonText = "Close",
            IsPrimaryButtonEnabled = false, IsSecondaryButtonEnabled = item.WebLink.Length > 0, DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot, FontSize = size,
        };
        dialog.Resources["ContentDialogMaxWidth"] = touch * 18;
        dialog.Resources["ContentDialogMaxHeight"] = XamlRoot.Size.Height;
        MailTriage.ThreadResult? result = null;
        dialog.PrimaryButtonClick += (s, e) =>
        {
            e.Cancel = true;
            if (result is null) return;
            try
            {
                mail.AddTodo(digestId, [item.Id], "Thread: " + result.Subject, result.Summary);
                dialog.PrimaryButtonText = "Added to today's to-dos"; dialog.IsPrimaryButtonEnabled = false;
            }
            catch (Exception ex) { dialog.PrimaryButtonText = "Couldn't add: " + ex.Message; }
        };
        dialog.SecondaryButtonClick += (s, e) =>
        {
            e.Cancel = true;
            if (Uri.TryCreate(item.WebLink, UriKind.Absolute, out var u)) _ = Windows.System.Launcher.LaunchUriAsync(u);
        };
        var work = Task.Run(() => mail.ThreadSummaryAsync(item.Id));
        _ = work.ContinueWith(t => DispatcherQueue.TryEnqueue(() =>
        {
            content.Children.Clear();
            if (t.IsCompletedSuccessfully)
            {
                result = t.Result;
                content.Children.Add(new TextBlock { Text = $"{result.Count} messages", FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText") });
                content.Children.Add(IdeaCards.Markdown(result.Summary, size));
                dialog.IsPrimaryButtonEnabled = true;
            }
            else content.Children.Add(new TextBlock
            {
                Text = "Couldn't summarize the thread: " + (t.Exception?.GetBaseException().Message ?? "unknown error"),
                FontSize = size, TextWrapping = TextWrapping.Wrap, Foreground = Res<Brush>("AlertBrush"),
            });
        }), TaskScheduler.Default);
        try { await dialog.ShowAsync(); }
        catch (Exception) { /* another dialog is open */ }
    }

    private Border SectionCard(string digestId, string heading, bool continued, List<(string Text, List<MailTriage.Item> Items)> points, bool folded = false)
    {
        var brush = Res<Brush>(SectionBrush.GetValueOrDefault(heading, heading.StartsWith("Orders", StringComparison.OrdinalIgnoreCase) ? "TileEmerald"
            : heading.StartsWith("Newsletter", StringComparison.OrdinalIgnoreCase) ? "TileMauve"
            : heading.StartsWith("List", StringComparison.OrdinalIgnoreCase) ? "TileTeal" : "TileSteel"));
        var size = Font("FontCaption");
        var stack = new StackPanel { Spacing = size * 0.5 }; // with 1.5 line height: items sit 1.5 lines apart
        var stars = points.Count(p => p.Text.TrimStart().StartsWith(SideCarTasks.MailRules.Star, StringComparison.Ordinal));
        if (heading.Equals(SideCarTasks.MailRules.GitHubPrs, StringComparison.OrdinalIgnoreCase))
        {
            // GitHub PRs: folded to its heading by default (tap to open), remembered per digest on this PC.
            var count = points.SelectMany(p => p.Items).Select(i => i.Id).Distinct().Count();
            var head = new Grid { ColumnSpacing = 10 * _k, MinHeight = Res<double>("TouchTarget") * 0.8 * _k, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.Children.Add(new FontIcon { Glyph = folded ? "" : "", FontSize = size, Foreground = brush, VerticalAlignment = VerticalAlignment.Center });
            var label = new TextBlock
            {
                Text = "GITHUB PRS" + $"  ·  {(count > 0 ? count : points.Count)} {(count == 1 ? "message" : "messages")}" + (folded ? "  ·  tap to show" : ""),
                FontSize = size, FontWeight = FontWeights.Bold, Foreground = brush, CharacterSpacing = 60, VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(label, 1);
            head.Children.Add(label);
            head.Tapped += (_, _) => ToggleSection($"{digestId}|{SideCarTasks.MailRules.GitHubPrs}");
            AutomationProperties.SetName(head, folded ? "Show GitHub PRs" : "Fold GitHub PRs");
            stack.Children.Add(head);
            if (folded) return SectionBorder(brush, stack);
        }
        else if (!continued)
            stack.Children.Add(new TextBlock
            {
                Text = heading.ToUpperInvariant() + (stars > 0 ? $"  ·  {stars} highlighted" : ""),
                FontSize = size, FontWeight = FontWeights.Bold, Foreground = brush, CharacterSpacing = 60, TextWrapping = TextWrapping.Wrap,
            });
        foreach (var (text, items) in points)
        {
            var star = text.TrimStart().StartsWith(SideCarTasks.MailRules.Star, StringComparison.Ordinal);
            var row = new Grid
            {
                ColumnSpacing = 10 * _k, Padding = new Thickness(4 * _k, 2 * _k, 4 * _k, 2 * _k), CornerRadius = new CornerRadius(4),
                Background = star ? new SolidColorBrush(Windows.UI.Color.FromArgb(36, 255, 196, 0)) : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = star ? SideCarTasks.MailRules.Star : "•", FontSize = size, Foreground = star ? Res<Brush>("TileAmber") : brush });
            if (items.Count > 0)
            {
                var actions = ActionsButton(digestId, text, items);
                Grid.SetColumn(actions, 2);
                row.Children.Add(actions);
                ToolTipService.SetToolTip(row, string.Join("\n", items.Select(i => $"{i.From}: {i.Subject}")));
            }
            var tb = new TextBlock
            {
                Text = star ? SideCarTasks.MailRules.WithoutStar(text) : text, FontSize = size, TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.5,
                Opacity = star ? 1 : 0.92, FontWeight = star ? FontWeights.SemiBold : FontWeights.Normal, IsTextSelectionEnabled = true,
            };
            if (items.Count > 1) tb.Text += $"  ({items.Count})";
            Grid.SetColumn(tb, 1);
            row.Children.Add(tb);
            stack.Children.Add(row);
        }
        return SectionBorder(brush, stack);
    }

    private Border SectionBorder(Brush brush, UIElement child) => new()
    {
        Background = Res<Brush>("KioskBackground"), BorderBrush = brush, BorderThickness = new Thickness(5 * _k + 2, 0, 0, 0),
        CornerRadius = Res<CornerRadius>("SmallCorner"), Padding = Pad("PanelPadding"), Child = child,
    };

    private Border Card(MailTriage.Item i)
    {
        var body = new StackPanel { Spacing = 3 };
        body.Children.Add(new TextBlock
        {
            Text = $"{i.From}  ·  {i.Received.LocalDateTime:ddd h:mm tt}" + (i.Flag ? "  ·  flagged" : "") + (i.ReturnedToInbox ? "  ·  back in Inbox" : "") +
                   (i.Outcome == "Inbox" ? $"  ·  {i.Why}" : ""),
            FontSize = Font("FontCaption"), Foreground = Res<Brush>(i.Flag ? "TileAmber" : "MutedText"), TextTrimming = TextTrimming.CharacterEllipsis,
        });
        body.Children.Add(new TextBlock { Text = i.Subject, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        body.Children.Add(new TextBlock { Text = i.Summary.Length > 0 ? i.Summary : i.Why, FontSize = Font("FontCaption"), TextWrapping = TextWrapping.Wrap });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        if (i.WebLink.Length > 0)
            buttons.Children.Add(Btn("\uE8A7", "Open", "TileCobalt", () => _ = Windows.System.Launcher.LaunchUriAsync(new Uri(i.WebLink))));
        if (i.Outcome != "Inbox" && !i.ReturnedToInbox && _mail is { Data.Trial: false })
            buttons.Children.Add(Btn("\uE72B", "Back to Inbox", "TileEmerald", () =>
            {
                var mail = _mail; var id = i.Id;
                _status[id] = "Moving\u2026"; Render();
                _ = Task.Run(async () =>
                {
                    var error = await mail.ReturnToInboxAsync(id);
                    DispatcherQueue.TryEnqueue(() => { _status.Remove(id); if (error is not null) _note = "Couldn't move it back: " + error; Render(); });
                });
            }));
        if (_status.TryGetValue(i.Id, out var s)) buttons.Children.Add(Caption(s, "MutedText"));
        if (buttons.Children.Count > 0) body.Children.Add(buttons);
        return new Border { Background = Res<Brush>("KioskBackground"), Padding = Pad("PanelPadding"), CornerRadius = Res<CornerRadius>("SmallCorner"), Child = body };
    }

    // ---- Header: Run now, Go live ----

    private bool Playing => _player?.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing;

    private void RenderBar()
    {
        _bar.Children.Clear();
        if (_mail is null) return;
        _bar.Children.Add(Btn("\uE72C", _mail.Busy ? (_mail.Progress.Length > 0 ? _mail.Progress : "Triaging\u2026") : "Run now", "PanelBorder", () =>
        {
            if (_mail.Busy) return;
            var mail = _mail;
            _ = Task.Run(() => mail.RunAsync(onDemand: true));
            Render();
        }));
        if (_mail.CatchingUp)
            _bar.Children.Add(Btn("\uE71A", "Stop catch-up", "AlertBrush", () => { _mail.StopCatchUp(); Render(); }));
        // Combine: regroup small digests nobody has listened to into digests of about 50 messages.
        var small = _mail.SmallUnheardDigests().Count;
        if (small > 1 && !_mail.Busy)
            _bar.Children.Add(Btn("\uE8B3", $"Combine small digests ({small})", "PanelBorder", () =>
            {
                StopPlayer();
                var mail = _mail;
                _ = Task.Run(async () => { _note = await mail.CombineSmallDigestsAsync(); DispatcherQueue.TryEnqueue(() => Render()); });
                Render();
            }));
        if (_mail.Data.Trial)
            _bar.Children.Add(Btn("\uE73E", "Go live: start moving mail", "TileEmerald", () =>
            {
                _mail.GoLive();
                _undoId = null;
                _note = "Live: new mail is moved into #  SideCar from now on (the next pass runs within a couple of minutes).";
                Render();
            }));
    }

    private void Play(MailTriage.Digest g)
    {
        if (_mail is null || !_mail.AudioReady(g)) return;
        StopPlayer();
        _mail.MarkPlayed(g.Id);
        var key = $"mail:{g.Id}";
        _player = new Windows.Media.Playback.MediaPlayer { Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(_mail.AudioPath(g))) };
        _player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() => { StopPlayer(); Render(); });
        _playingId = g.Id;
        PlaybackMemory.Track(_player, key);
        if (PlaybackMemory.Get(key) is { } at) { _note = $"Picking up where you left off ({(int)at.TotalMinutes}:{at.Seconds:00})"; _undoId = null; }
        _player.Play();
        _clock ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick -= Tick; _clock.Tick += Tick; _clock.Start();
        Render();
    }

    private TextBlock? _timeText;

    /// <summary>Once a second while playing: just the time (re-rendering the page would jump the list).</summary>
    private void Tick(object? sender, object e)
    {
        if (_player is null) { _clock?.Stop(); return; }
        var pos = _player.PlaybackSession.Position; var len = _player.PlaybackSession.NaturalDuration;
        if (_timeText is not null) _timeText.Text = $"{(int)pos.TotalMinutes}:{pos.Seconds:00} / {(int)len.TotalMinutes}:{len.Seconds:00}";
    }

    private void StopPlayer()
    {
        _player?.Pause();
        _player?.Dispose();
        _player = null;
        _playingId = null;
        _clock?.Stop();
    }

    // ---- Small builders ----

    private TextBlock Section(string text) => new()
    {
        Text = text, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0), Foreground = Res<Brush>("AccentText"),
    };

    private TextBlock Caption(string text, string brush) => new()
    {
        Text = text, FontSize = Font("FontCaption"), Foreground = Res<Brush>(brush), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
    };

    private Button Btn(string glyph, string text, string brush, Action onClick)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = Font("FontIcon") });
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button
        {
            Content = content, FontSize = Font("FontBody"), Height = Res<double>("TouchTarget") * _k, Padding = Pad("PanelPadding"),
            CornerRadius = Res<CornerRadius>("SmallCorner"), Background = Res<Brush>(brush), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        AutomationProperties.SetName(b, text);
        b.Click += (_, _) => onClick();
        return b;
    }
}
