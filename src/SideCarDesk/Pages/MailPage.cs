using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// Mail triage (CTC) for a desk monitor, like the kiosk's Mail window: status and Run now / Stop catch-up /
/// Combine, then one card per open digest (two across when wide) with its sections (GitHub PRs folded by default,
/// one per mailing list with ★ highlights, one per newsletter), each tagged line with an Actions menu for the
/// messages it covers ([M3 M7] tags: Open, Unsubscribe, Summarize the whole thread, Back to Inbox, Make a to-do),
/// Play, Archive (with Undo; repeated at the bottom of a long set), and the messages themselves.
/// </summary>
public sealed partial class MailPage(Desk desk) : DeskPage(desk)
{
    private readonly StackPanel _root = new() { Margin = new Thickness(24, 8, 24, 24), Spacing = 14 };
    private readonly TextBlock _status = Muted("");
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly Border _undoBar = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(14, 8, 8, 8) };
    private readonly Grid _cards = new() { ColumnSpacing = 14 };
    private JsonNode? _mail;
    private bool _twoAcross;

    public override string Title => "Mail";

    // ---- Folded digests, remembered on this PC (like the kiosk and phone: the newest open, older ones folded, until you choose) ----

    private static readonly string ViewStatePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarDesk", "mail-view.json");
    private readonly HashSet<string> _folded = LoadSet("folded");
    private readonly HashSet<string> _expanded = LoadSet("expanded");
    /// <summary>Sections folded by default (GitHub PRs) that you opened: "digestId|GitHub PRs".</summary>
    private readonly HashSet<string> _openSections = LoadSet("sections");
    private string? _newestId;

    private static HashSet<string> LoadSet(string key)
    {
        try
        {
            return File.Exists(ViewStatePath) && JsonNode.Parse(File.ReadAllText(ViewStatePath))?[key] is JsonArray a
                ? a.Select(n => n?.ToString() ?? "").Where(s => s.Length > 0).ToHashSet() : [];
        }
        catch (Exception) { return []; }
    }

    private void SaveFolded()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ViewStatePath)!);
            File.WriteAllText(ViewStatePath, new JsonObject
            {
                ["folded"] = new JsonArray(_folded.Select(i => (JsonNode)JsonValue.Create(i)).ToArray()),
                ["expanded"] = new JsonArray(_expanded.Select(i => (JsonNode)JsonValue.Create(i)).ToArray()),
                ["sections"] = new JsonArray(_openSections.Select(i => (JsonNode)JsonValue.Create(i)).ToArray()),
            }.ToJsonString());
        }
        catch (Exception) { }
    }

    private void ToggleFolded(string id)
    {
        if (IsFolded(id)) { _folded.Remove(id); _expanded.Add(id); }
        else { _expanded.Remove(id); _folded.Add(id); }
        SaveFolded();
        DrawCards();
    }

    private bool IsFolded(string id) => _folded.Contains(id) || (!_expanded.Contains(id) && id != _newestId);

    protected override UIElement Build()
    {
        _undoBar.Background = Res("PanelBackground");
        _undoBar.BorderBrush = Res("PanelBorder");
        _undoBar.BorderThickness = new Thickness(1);
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(_status);
        _status.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_buttons, 1);
        header.Children.Add(_buttons);
        _root.Children.Add(header);
        _root.Children.Add(_undoBar);
        _root.Children.Add(_cards);
        var scroll = new ScrollViewer { Content = _root };
        scroll.SizeChanged += (_, e) =>
        {
            var two = e.NewSize.Width >= 1100;
            if (two != _twoAcross) { _twoAcross = two; DrawCards(); }
        };
        return scroll;
    }

    public override async Task LoadAsync()
    {
        _mail = await Client.GetJsonAsync("/api/mail");
        Draw();
    }

    private void Draw()
    {
        var m = _mail;
        _buttons.Children.Clear();
        if (!Flag(m, "available"))
        {
            _status.Text = "Mail triage isn't set up on the kiosk.";
            _cards.Children.Clear();
            return;
        }
        var parts = new List<string>();
        if (Flag(m, "trial")) parts.Add("Trial mode (recording only, nothing is moved)");
        if (Str(m, "progress") is { Length: > 0 } progress) parts.Add(progress);
        else if (Flag(m, "busy")) parts.Add("Triaging…");
        if (Str(m, "catchUp") is { Length: > 0 } catchUp && catchUp != Str(m, "progress")) parts.Add(catchUp);
        if (When(m, "lastRun") is { } last) parts.Add($"Last run {last:ddd h:mm tt}" + (Str(m, "lastResult") is { Length: > 0 } r ? $" · {r}" : ""));
        _status.Text = string.Join("  ·  ", parts);

        if (!Flag(m, "busy")) _buttons.Children.Add(Btn("Run now", () => Act("/api/mail/run", null, "Run mail now", "Mail triage started."), ""));
        if (Flag(m, "catchingUp")) _buttons.Children.Add(Btn("Stop catch-up", () => Act("/api/mail/stop", null, "Stop catch-up", "Catch-up stops after this batch."), ""));
        if (!Flag(m, "busy") && Int(m, "smallDigests") > 1)
            _buttons.Children.Add(Btn($"Combine small digests ({Int(m, "smallDigests")})", () => Act("/api/mail/combine", null, "Combine digests", "Combining small digests into sets of about 50…"), "\uE8B3"));
        DrawCards();
    }

    private void DrawCards()
    {
        _cards.Children.Clear();
        _cards.ColumnDefinitions.Clear();
        var digests = Arr(_mail, "digests").ToList();
        if (!Flag(_mail, "available")) return;
        var live = digests.Select(g => Str(g, "id")).OfType<string>().ToHashSet();
        if (_folded.RemoveWhere(i => !live.Contains(i)) + _expanded.RemoveWhere(i => !live.Contains(i))
            + _openSections.RemoveWhere(k => !live.Contains(k.Split('|')[0])) > 0) SaveFolded(); // forget digests that are gone
        _newestId = digests.Count > 0 ? Str(digests[0], "id") : null;
        if (digests.Count == 0)
        {
            _cards.Children.Add(Muted("All caught up. New mail is triaged every hour."));
            return;
        }
        var columns = _twoAcross ? 2 : 1;
        var stacks = new List<StackPanel>();
        for (var c = 0; c < columns; c++)
        {
            _cards.ColumnDefinitions.Add(new ColumnDefinition());
            var sp = new StackPanel { Spacing = 14 };
            Grid.SetColumn(sp, c);
            _cards.Children.Add(sp);
            stacks.Add(sp);
        }
        for (var i = 0; i < digests.Count; i++) stacks[i % columns].Children.Add(DigestCard(digests[i]!));
    }

    private UIElement DigestCard(JsonNode g)
    {
        var id = Str(g, "id") ?? "";
        var folded = IsFolded(id);
        var panel = new StackPanel { Spacing = 10 };

        var top = new Grid { ColumnSpacing = 8 };
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // Click the title side to fold the digest to this line, or open it again.
        var head = new Grid { ColumnSpacing = 10, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.Children.Add(new FontIcon { Glyph = folded ? "\uE76C" : "\uE70D", FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        var titles = Stack(2,
            Heading(Str(g, "title") ?? "Digest", 19),
            Muted($"{When(g, "at"):ddd MMM d, h:mm tt} · {Int(g, "sorted")} triaged, {Int(g, "kept")} kept in the Inbox", 13));
        Grid.SetColumn(titles, 1);
        head.Children.Add(titles);
        head.Tapped += (_, _) => ToggleFolded(id);
        ToolTipService.SetToolTip(head, folded ? "Open this digest" : "Fold this digest");
        top.Children.Add(head);
        var acts = Row();
        if (Flag(g, "audio"))
            acts.Children.Add(Btn("Play", () => Desk.Player.PlayAsync($"mail:{id}", Str(g, "title") ?? "Mail digest",
                () => Client.GetBytesAsync($"/api/mail/digest/{id}/audio")), ""));
        acts.Children.Add(Btn("Archive", () => ArchiveAsync(id, Str(g, "title") ?? "Digest"), ""));
        Grid.SetColumn(acts, 1);
        top.Children.Add(acts);
        panel.Children.Add(top);
        if (Str(g, "counts") is { Length: > 0 } counts) panel.Children.Add(Muted(counts, 13)); // includes "N highlighted"
        if (folded) return Card(panel);

        var items = Arr(g, "items").Where(n => n is not null).Select(n => n!).ToList();
        var byId = items.Where(i => Str(i, "id") is not null).GroupBy(i => Str(i, "id")!).ToDictionary(x => x.Key, x => x.First());
        var order = Arr(g, "order").Select(n => n?.ToString() ?? "").ToList();
        var (sections, lineCount) = Sections(id, Str(g, "text") ?? "", order, byId);
        foreach (var section in sections) panel.Children.Add(section);
        // A long set gets a second Archive at the bottom, so there's no scrolling back up to its header.
        if (lineCount > 8)
        {
            var bottom = Btn("Archive", () => ArchiveAsync(id, Str(g, "title") ?? "Digest"), "");
            bottom.HorizontalAlignment = HorizontalAlignment.Right;
            panel.Children.Add(bottom);
        }

        if (items.Count > 0)
        {
            var list = new StackPanel { Spacing = 10 };
            foreach (var item in items) list.Children.Add(ItemRow(item));
            panel.Children.Add(new Expander
            {
                Header = $"{items.Count} message{(items.Count == 1 ? "" : "s")}", Content = list,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            });
        }
        return Card(panel);
    }

    // ---- The digest text as folder sections, like the phone ----

    [GeneratedRegex(@"^(Kept for you|Dev|GitHub PRs|GitHub|Lists|Newsletters|Updates|Invites|Orders(?: & Receipts| and receipts)?|Notifications|Sales|Suspicious)\s*[.:]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex SectionHead();

    /// <summary>"Newsletter: The Batch." and "List: MVP Discussion." blocks: each newsletter and each mailing list is its own section.</summary>
    [GeneratedRegex(@"^(Newsletter|List):\s*(.+?)\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex NamedHead();

    [GeneratedRegex(@"^\[([^\]]*)\]\s*")]
    private static partial Regex LineTag();

    [GeneratedRegex(@"M?(\d+)")]
    private static partial Regex TagNumber();

    [GeneratedRegex(@"(?<=[.!?])\s+(?=[A-Z0-9""])")]
    private static partial Regex Sentence();

    private const string Star = "★";
    private const string GitHubPrs = "GitHub PRs";

    private static string SectionColor(string heading) => heading.ToLowerInvariant() switch
    {
        "kept for you" => "TileAmber",
        "dev" => "TileCobalt",
        "lists" => "TileTeal",
        "newsletters" => "TileMauve",
        "invites" => "TileEmerald",
        "notifications" => "TileSky",
        "sales" => "TileCrimson",
        "suspicious" => "AlertBrush",
        var h when h.StartsWith("orders") => "TileEmerald",
        var h when h.StartsWith("newsletter") => "TileMauve",
        var h when h.StartsWith("list") => "TileTeal",
        _ => "TileSteel",
    };

    /// <summary>The digest's sections and how many lines they have (a long set gets a second Archive at the bottom).</summary>
    private (List<UIElement> Sections, int Lines) Sections(string digestId, string text, List<string> order, Dictionary<string, JsonNode> byId)
    {
        var result = new List<UIElement>();
        var lineCount = 0;
        var heading = "Kept for you";
        foreach (var block in text.Split("\n\n").Select(b => b.Trim()).Where(b => b.Length > 0))
        {
            var lines = block.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            var named = NamedHead().Match(lines[0]);
            var m = named.Success ? named : SectionHead().Match(lines[0]);
            if (named.Success) { heading = (named.Groups[1].Value.Equals("List", StringComparison.OrdinalIgnoreCase) ? "List" : "Newsletter") + " · " + named.Groups[2].Value; lines[0] = ""; }
            else if (m.Success) { heading = m.Groups[1].Value; lines[0] = lines[0][m.Length..]; }
            if (heading.Equals("Kept for you", StringComparison.OrdinalIgnoreCase)) continue; // still in the Inbox

            var points = new List<(string Text, List<JsonNode> Items)>();
            foreach (var line in lines.Where(l => l.Length > 0))
            {
                var tag = LineTag().Match(line);
                if (tag.Success)
                {
                    var linked = TagNumber().Matches(tag.Groups[1].Value)
                        .Select(x => int.Parse(x.Groups[1].Value) - 1)
                        .Where(n => n >= 0 && n < order.Count && byId.ContainsKey(order[n]))
                        .Select(n => byId[order[n]]).ToList();
                    points.Add((line[tag.Length..], linked));
                }
                else points.AddRange(Sentence().Split(line).Where(p => p.Trim().Length > 0).Select(p => (p.Trim(), new List<JsonNode>())));
            }
            if (points.Count == 0) continue;
            lineCount += points.Count;

            var color = SectionColor(heading);
            var body = new StackPanel { Spacing = 6, Padding = new Thickness(12, 8, 8, 8) };
            var stars = points.Count(p => p.Text.TrimStart().StartsWith(Star, StringComparison.Ordinal));
            var isPrs = heading.Equals(GitHubPrs, StringComparison.OrdinalIgnoreCase);
            var folded = isPrs && !_openSections.Contains($"{digestId}|{GitHubPrs}");
            if (isPrs)
            {
                // GitHub PRs: folded to its heading by default, click to open (remembered per digest on this PC).
                var count = points.SelectMany(p => p.Items).Select(i => Str(i, "id")).Distinct().Count();
                var head = new Button
                {
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(0, 2, 0, 2),
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                    Content = new TextBlock
                    {
                        Text = (folded ? "▸  " : "▾  ") + $"GITHUB PRS  ·  {(count > 0 ? count : points.Count)} {(count == 1 ? "message" : "messages")}",
                        FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Res(color), CharacterSpacing = 60,
                    },
                };
                ToolTipService.SetToolTip(head, folded ? "Show the pull request lines" : "Fold the pull request lines");
                var key = $"{digestId}|{GitHubPrs}";
                head.Click += (_, _) => { if (!_openSections.Remove(key)) _openSections.Add(key); SaveFolded(); DrawCards(); };
                body.Children.Add(head);
            }
            else if (m.Success)
                body.Children.Add(new TextBlock
                {
                    Text = heading.ToUpperInvariant() + (stars > 0 ? $"  ·  {stars} highlighted" : ""), FontSize = 12, FontWeight = FontWeights.Bold,
                    Foreground = Res(color), CharacterSpacing = 60, TextWrapping = TextWrapping.Wrap,
                });
            if (!folded)
                foreach (var (pointText, linked) in points) body.Children.Add(WithActions(digestId, pointText, linked, Point(pointText, linked, color)));
            var row = new Grid { Background = Res("DeskBackground") };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new Border { Background = Res(color) });
            Grid.SetColumn(body, 1);
            row.Children.Add(body);
            result.Add(row);
        }
        return (result, lineCount);
    }

    /// <summary>
    /// A tagged line gets an Actions button: a menu for the message(s) it covers (grouped "From — Subject" when several):
    /// Open, Unsubscribe (opens the List-Unsubscribe page, where some senders unsubscribe at once, or an email draft for a mailto: one; never sent for
    /// you), Summarize the whole thread (when the conversation has more than one message), Back to Inbox, and once per
    /// line Make a to-do (POST /api/mail/todo through the outbox). Unsubscribe links and thread sizes come from
    /// GET /api/mail/item/{id}/actions on first click.
    /// </summary>
    private UIElement WithActions(string digestId, string text, List<JsonNode> items, UIElement point)
    {
        var ids = items.Select(i => Str(i, "id")).Where(x => x is { Length: > 0 }).Select(x => x!).ToList();
        if (ids.Count == 0 || digestId.Length == 0) return point;
        var grid = new Grid { ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(point);
        var button = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, Padding = new Thickness(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Top };
        ToolTipService.SetToolTip(button, "Actions: open, unsubscribe, summarize the thread, to-do");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Actions");
        var key = digestId + "|" + string.Join(",", ids);
        button.Click += async (_, _) => await Guarded("Actions", async () =>
        {
            button.IsEnabled = false;
            JsonNode?[] actions;
            try
            {
                actions = await Task.WhenAll(items.Select(async i =>
                {
                    try { return await Client.GetJsonAsync($"/api/mail/item/{Uri.EscapeDataString(Str(i, "id") ?? "")}/actions"); }
                    catch (Exception) { return null; }
                }));
            }
            finally { button.IsEnabled = true; }
            var menu = new MenuFlyout();
            MenuFlyoutItem Item(string glyph, string label, Action onClick, bool enabled = true)
            {
                var mi = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
                mi.Click += (_, _) =>
                {
                    try { onClick(); }
                    catch (Exception ex) { Desk.Say($"{label}: {ex.Message}", error: true); }
                };
                return mi;
            }
            // Async menu actions: awaited inside the guard, so a failure is shown instead of ending the desk app.
            MenuFlyoutItem AsyncItem(string glyph, string label, Func<Task> onClick)
            {
                var mi = new MenuFlyoutItem { Text = label, Icon = new FontIcon { Glyph = glyph } };
                mi.Click += async (_, _) => await Guarded(label, onClick);
                return mi;
            }
            for (var n = 0; n < items.Count; n++)
            {
                var item = items[n]; var a = actions[n];
                var id = Str(item, "id") ?? "";
                if (items.Count > 1)
                {
                    if (n > 0) menu.Items.Add(new MenuFlyoutSeparator());
                    menu.Items.Add(new MenuFlyoutItem { Text = $"{Str(item, "from")} — {Str(item, "subject")}", IsEnabled = false });
                }
                var link = Str(a, "link") is { Length: > 0 } l ? l : Str(item, "link");
                if (link is { Length: > 0 }) menu.Items.Add(Item("", "Open", () => Desk.OpenUrl(link)));
                if (Str(a, "unsubscribeUrl") is { Length: > 0 } unsub) menu.Items.Add(Item("", "Opens the unsubscribe page (some unsubscribe immediately)", () => Desk.OpenUrl(unsub)));
                else if (Str(a, "unsubscribeMailto") is { Length: > 0 } mailto) menu.Items.Add(Item("", "Unsubscribe by email (opens a draft)", () => Desk.OpenUrl(mailto)));
                if (Int(a, "threadCount") is var tc && tc > 1)
                    menu.Items.Add(AsyncItem("", $"Summarize the whole thread ({tc})", () => ThreadAsync(digestId, id, Str(item, "subject") ?? "", link)));
                if (Flag(item, "canReturn"))
                    menu.Items.Add(AsyncItem("", "Back to Inbox", async () =>
                    {
                        if ((await Desk.Send("/api/mail/item/inbox", new JsonObject { ["id"] = id }, "Back to Inbox", "Moved back to the Inbox.")).Accepted) await LoadAsync();
                    }));
                if (a is null) menu.Items.Add(new MenuFlyoutItem { Text = "Unsubscribe and thread options need the kiosk", IsEnabled = false });
                else if (Str(a, "error") is { Length: > 0 } err) menu.Items.Add(new MenuFlyoutItem { Text = err, IsEnabled = false });
            }
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(_todoAdded.Contains(key)
                ? Item("", "Added to today's to-dos", () => { }, enabled: false)
                : AsyncItem("", "Make a to-do", async () =>
                {
                    var body = new JsonObject { ["digest"] = digestId, ["items"] = new JsonArray(ids.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()), ["text"] = text };
                    if ((await Desk.Send("/api/mail/todo", body, "Mail to-do", "Added to today's to-dos.")).Accepted) _todoAdded.Add(key);
                }));
            menu.ShowAt(button);
        });
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);
        return grid;
    }

    private readonly HashSet<string> _todoAdded = [];

    /// <summary>
    /// Runs an event handler's work and shows a failure (pairing reset → UnauthorizedAccessException, network, disk, JSON,
    /// timeouts) in the status bar instead of letting it escape an async void handler and end the desk app.
    /// </summary>
    private async Task Guarded(string what, Func<Task> work)
    {
        try { await work(); }
        catch (Exception ex)
        {
            var why = ex switch
            {
                UnauthorizedAccessException => "the kiosk refused the pairing (pair the desk again)",
                TaskCanceledException or TimeoutException => "the kiosk didn't answer in time",
                HttpRequestException => "the kiosk can't be reached right now",
                _ => ex.Message,
            };
            Desk.Say($"{what}: {why}", error: true);
        }
    }

    /// <summary>Summarize the whole thread: POST /api/mail/item/{id}/thread, sent once (the kiosk's agent writes it; cached there until a new reply).</summary>
    private async Task ThreadAsync(string digestId, string id, string subject, string? link)
    {
        var content = new StackPanel { Spacing = 10, MinWidth = 560 };
        content.Children.Add(Muted("Reading the thread and writing the summary… (up to a few minutes the first time)"));
        var todo = Btn("Make a to-do", () => { }, "");
        todo.IsEnabled = false;
        var actions = Row(todo);
        if (link is { Length: > 0 }) actions.Children.Add(Btn("Open", () => Desk.OpenUrl(link), ""));
        var outer = Stack(12, content, actions);
        string? summary = null, title = null;
        todo.Click += async (_, _) => await Guarded("Mail to-do", async () =>
        {
            if (summary is null) return;
            todo.IsEnabled = false;
            var body = new JsonObject { ["digest"] = digestId, ["items"] = new JsonArray(JsonValue.Create(id)), ["text"] = "Thread: " + (title ?? subject), ["details"] = summary };
            var accepted = false;
            try
            {
                var r = await Desk.Send("/api/mail/todo", body, "Mail to-do", "Added to today's to-dos.");
                accepted = r.Accepted;
                todo.Content = r.Accepted ? (r.Queued ? "Saved" : "Added ✓") : "Make a to-do";
            }
            finally { todo.IsEnabled = !accepted; }
        });
        _ = Task.Run(async () =>
        {
            string? error = null; JsonNode? node = null;
            try
            {
                var (status, b) = await Client.PostOnceAsync($"/api/mail/item/{Uri.EscapeDataString(id)}/thread", new JsonObject(), TimeSpan.FromMinutes(5));
                node = b;
                if (status is < 200 or >= 300) error = Str(b, "error") ?? (status == 404 ? "The kiosk needs an update for thread summaries." : $"The kiosk returned HTTP {status}");
            }
            catch (SideCarDesk.Services.KioskOfflineException) { error = "Summarizing a thread needs the kiosk, and it can't be reached right now."; }
            catch (TimeoutException) { error = "No answer yet; it may still be writing. Try again in a minute."; }
            catch (Exception ex) { error = ex.Message; }
            Desk.Ui.TryEnqueue(() =>
            {
                content.Children.Clear();
                if (error is not null) { content.Children.Add(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, Foreground = Res("AlertBrush") }); return; }
                summary = Str(node, "summary"); title = Str(node, "subject");
                content.Children.Add(Muted($"{Int(node, "count")} messages", 13));
                content.Children.Add(IdeasList.Markdown(summary ?? ""));
                todo.IsEnabled = summary is { Length: > 0 };
            });
        });
        await Desk.ShowAsync("Thread · " + subject, outer);
    }

    /// <summary>One point (the line's Actions button opens and acts on its messages); a ★ line is highlighted.</summary>
    private static UIElement Point(string text, List<JsonNode> items, string color)
    {
        var star = text.TrimStart().StartsWith(Star, StringComparison.Ordinal);
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(2), CornerRadius = new CornerRadius(4) };
        if (star) grid.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(36, 255, 196, 0));
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(new TextBlock { Text = star ? Star : "•", Foreground = star ? Res("TileAmber") : Res(color) });
        var shown = star ? text.TrimStart()[Star.Length..].TrimStart() : text;
        var label = new TextBlock
        {
            Text = shown + (items.Count > 1 ? $"  ({items.Count})" : ""), TextWrapping = TextWrapping.Wrap, FontSize = 14, IsTextSelectionEnabled = true,
            Foreground = Ui.Text, FontWeight = star ? FontWeights.SemiBold : FontWeights.Normal,
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        if (items.Count > 0) ToolTipService.SetToolTip(grid, string.Join("\n", items.Select(i => $"{Str(i, "from")}: {Str(i, "subject")}")));
        return grid;
    }

    private UIElement ItemRow(JsonNode item)
    {
        var id = Str(item, "id") ?? "";
        var detail = string.Join(" · ", new[]
        {
            Str(item, "folder"), Str(item, "from"), When(item, "received")?.ToString("ddd h:mm tt"),
            Flag(item, "flag") ? "flagged" : null, Flag(item, "returned") ? "back in the Inbox" : null,
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var panel = Line(Str(item, "subject") ?? "(no subject)", detail);
        if (Str(item, "summary") is { Length: > 0 } summary)
            panel.Children.Add(new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 4, 0, 0), IsTextSelectionEnabled = true });
        if (Str(item, "why") is { Length: > 0 } why) panel.Children.Add(Muted($"Why: {why}", 12));
        var actions = Row();
        if (Str(item, "link") is { Length: > 0 } link) actions.Children.Add(Btn("Open", () => Desk.OpenUrl(link), ""));
        if (Flag(item, "canReturn"))
            actions.Children.Add(Btn("Back to Inbox", () => Guarded("Back to Inbox", async () =>
            {
                if ((await Desk.Send("/api/mail/item/inbox", new JsonObject { ["id"] = id }, "Back to Inbox", "Moved back to the Inbox.")).Accepted)
                    await LoadAsync();
            }), ""));
        if (actions.Children.Count > 0) { actions.Margin = new Thickness(0, 6, 0, 0); panel.Children.Add(actions); }
        return panel;
    }

    // ---- Actions ----

    private Task Act(string path, JsonNode? body, string label, string done) => Guarded(label, async () =>
    {
        if ((await Desk.Send(path, body, label, done)).Accepted) await LoadAsync();
    });

    private Task ArchiveAsync(string id, string title) => Guarded("Archive digest", async () =>
    {
        if (!(await Desk.Send($"/api/mail/digest/{id}/archive", new JsonObject { ["archived"] = true }, "Archive digest")).Accepted) return;
        ShowUndo($"Archived “{title}”.", () => Guarded("Undo archive", async () =>
        {
            if ((await Desk.Send($"/api/mail/digest/{id}/archive", new JsonObject { ["archived"] = false }, "Undo archive")).Accepted) await LoadAsync();
        }));
        await LoadAsync();
    });

    private void ShowUndo(string text, Func<Task> undo)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var undoButton = Btn("Undo", async () => { _undoBar.Visibility = Visibility.Collapsed; await undo(); }, "");
        Grid.SetColumn(undoButton, 1);
        grid.Children.Add(undoButton);
        var close = Btn("", () => { _undoBar.Visibility = Visibility.Collapsed; }, "");
        Grid.SetColumn(close, 2);
        grid.Children.Add(close);
        _undoBar.Child = grid;
        _undoBar.Visibility = Visibility.Visible;
    }
}
