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
/// Archive all, then one card per open digest (two across when wide) with its folder sections, each point
/// linking to the messages it covers ([M3 M7] tags), Play, Archive (with Undo), and the messages themselves
/// with Open and Back to Inbox.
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
        else if (Flag(m, "busy")) parts.Add("Sorting…");
        if (Str(m, "catchUp") is { Length: > 0 } catchUp && catchUp != Str(m, "progress")) parts.Add(catchUp);
        if (When(m, "lastRun") is { } last) parts.Add($"Last run {last:ddd h:mm tt}" + (Str(m, "lastResult") is { Length: > 0 } r ? $" · {r}" : ""));
        _status.Text = string.Join("  ·  ", parts);

        if (!Flag(m, "busy")) _buttons.Children.Add(Btn("Run now", () => Act("/api/mail/run", null, "Run mail now", "Mail triage started."), ""));
        if (Flag(m, "catchingUp")) _buttons.Children.Add(Btn("Stop catch-up", () => Act("/api/mail/stop", null, "Stop catch-up", "Catch-up stops after this batch."), ""));
        if (!Flag(m, "busy") && Int(m, "smallDigests") > 1)
            _buttons.Children.Add(Btn($"Combine small digests ({Int(m, "smallDigests")})", () => Act("/api/mail/combine", null, "Combine digests", "Combining small digests into sets of about 50…"), "\uE8B3"));
        if (Arr(m, "digests").Any())
            _buttons.Children.Add(Btn("Archive all", ArchiveAllAsync, "", accent: true));
        DrawCards();
    }

    private void DrawCards()
    {
        _cards.Children.Clear();
        _cards.ColumnDefinitions.Clear();
        var digests = Arr(_mail, "digests").ToList();
        if (!Flag(_mail, "available")) return;
        var live = digests.Select(g => Str(g, "id")).OfType<string>().ToHashSet();
        if (_folded.RemoveWhere(i => !live.Contains(i)) + _expanded.RemoveWhere(i => !live.Contains(i)) > 0) SaveFolded(); // forget digests that are gone
        _newestId = digests.Count > 0 ? Str(digests[0], "id") : null;
        if (digests.Count == 0)
        {
            _cards.Children.Add(Muted("All caught up. New mail is sorted every hour."));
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
            Muted($"{When(g, "at"):ddd MMM d, h:mm tt} · {Int(g, "sorted")} sorted, {Int(g, "kept")} kept in the Inbox", 13));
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
        if (folded) return Card(panel);

        if (Str(g, "counts") is { Length: > 0 } counts) panel.Children.Add(Muted(counts, 13));

        var items = Arr(g, "items").Where(n => n is not null).Select(n => n!).ToList();
        var byId = items.Where(i => Str(i, "id") is not null).GroupBy(i => Str(i, "id")!).ToDictionary(x => x.Key, x => x.First());
        var order = Arr(g, "order").Select(n => n?.ToString() ?? "").ToList();
        foreach (var section in Sections(id, Str(g, "text") ?? "", order, byId)) panel.Children.Add(section);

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

    [GeneratedRegex(@"^(Kept for you|Dev|Lists|Newsletters|Updates|Invites|Orders(?: & Receipts| and receipts)?|Notifications|Sales|Suspicious)\s*[.:]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex SectionHead();

    [GeneratedRegex(@"^Newsletter:\s*(.+?)\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex NewsletterHead();

    [GeneratedRegex(@"^\[([^\]]*)\]\s*")]
    private static partial Regex LineTag();

    [GeneratedRegex(@"M?(\d+)")]
    private static partial Regex TagNumber();

    [GeneratedRegex(@"(?<=[.!?])\s+(?=[A-Z0-9""])")]
    private static partial Regex Sentence();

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
        _ => "TileSteel",
    };

    private IEnumerable<UIElement> Sections(string digestId, string text, List<string> order, Dictionary<string, JsonNode> byId)
    {
        var heading = "Kept for you";
        foreach (var block in text.Split("\n\n").Select(b => b.Trim()).Where(b => b.Length > 0))
        {
            var lines = block.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            var nl = NewsletterHead().Match(lines[0]);
            var m = nl.Success ? nl : SectionHead().Match(lines[0]);
            if (nl.Success) { heading = "Newsletter · " + nl.Groups[1].Value; lines[0] = ""; }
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

            var color = SectionColor(heading);
            var body = new StackPanel { Spacing = 6, Padding = new Thickness(12, 8, 8, 8) };
            if (m.Success)
                body.Children.Add(new TextBlock { Text = heading.ToUpperInvariant(), FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Res(color), CharacterSpacing = 60 });
            foreach (var (pointText, linked) in points) body.Children.Add(WithTodo(digestId, pointText, linked, Point(pointText, linked, color)));
            var row = new Grid { Background = Res("DeskBackground") };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new Border { Background = Res(color) });
            Grid.SetColumn(body, 1);
            row.Children.Add(body);
            yield return row;
        }
    }

    /// <summary>
    /// A tagged line gets a small To-do link beside it: POST /api/mail/todo through the outbox (Idempotency-Key), so a
    /// to-do for today is made from the line and its messages, linked to the first one.
    /// </summary>
    private UIElement WithTodo(string digestId, string text, List<JsonNode> items, UIElement point)
    {
        var ids = items.Select(i => Str(i, "id")).Where(x => x is { Length: > 0 }).Select(x => x!).ToList();
        if (ids.Count == 0 || digestId.Length == 0) return point;
        var grid = new Grid { ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(point);
        var todo = new HyperlinkButton { Content = "To-do", FontSize = 12, Padding = new Thickness(6, 2, 6, 2), VerticalAlignment = VerticalAlignment.Top };
        ToolTipService.SetToolTip(todo, "Make a to-do for today from this line");
        todo.Click += async (_, _) =>
        {
            todo.IsEnabled = false;
            var body = new JsonObject { ["digest"] = digestId, ["items"] = new JsonArray(ids.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()), ["text"] = text };
            var r = await Desk.Send("/api/mail/todo", body, "Mail to-do", "Added to today's to-dos.");
            if (r.Accepted) todo.Content = r.Queued ? "Saved" : "Added ✓";
            else todo.IsEnabled = true;
        };
        Grid.SetColumn(todo, 1);
        grid.Children.Add(todo);
        return grid;
    }

    /// <summary>One point; clickable when it covers messages (one opens directly, several offer a list).</summary>
    private static UIElement Point(string text, List<JsonNode> items, string color)
    {
        var links = items.Where(i => Str(i, "link") is { Length: > 0 }).ToList();
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(new TextBlock { Text = "•", Foreground = Res(color) });
        var label = new TextBlock
        {
            Text = text + (links.Count > 1 ? $"  ({links.Count})" : ""), TextWrapping = TextWrapping.Wrap, FontSize = 14,
            Foreground = links.Count > 0 ? Res("AccentText") : Ui.Text,
        };
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        if (links.Count == 0) return grid;

        var button = new Button
        {
            Content = grid, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
            Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
        };
        ToolTipService.SetToolTip(button, string.Join("\n", links.Select(i => $"{Str(i, "from")}: {Str(i, "subject")}")));
        if (links.Count == 1) button.Click += (_, _) => Desk.OpenUrl(Str(links[0], "link"));
        else
        {
            var menu = new MenuFlyout();
            foreach (var item in links)
            {
                var mi = new MenuFlyoutItem { Text = $"{Str(item, "from")}: {Str(item, "subject")}" };
                mi.Click += (_, _) => Desk.OpenUrl(Str(item, "link"));
                menu.Items.Add(mi);
            }
            button.Flyout = menu;
        }
        return button;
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
            actions.Children.Add(Btn("Back to Inbox", async () =>
            {
                if ((await Desk.Send("/api/mail/item/inbox", new JsonObject { ["id"] = id }, "Back to Inbox", "Moved back to the Inbox.")).Accepted)
                    await LoadAsync();
            }, ""));
        if (actions.Children.Count > 0) { actions.Margin = new Thickness(0, 6, 0, 0); panel.Children.Add(actions); }
        return panel;
    }

    // ---- Actions ----

    private async Task Act(string path, JsonNode? body, string label, string done)
    {
        if ((await Desk.Send(path, body, label, done)).Accepted) await LoadAsync();
    }

    private async Task ArchiveAsync(string id, string title)
    {
        if (!(await Desk.Send($"/api/mail/digest/{id}/archive", new JsonObject { ["archived"] = true }, "Archive digest")).Accepted) return;
        ShowUndo($"Archived “{title}”.", async () =>
        {
            if ((await Desk.Send($"/api/mail/digest/{id}/archive", new JsonObject { ["archived"] = false }, "Undo archive")).Accepted) await LoadAsync();
        });
        await LoadAsync();
    }

    private async Task ArchiveAllAsync()
    {
        var count = Arr(_mail, "digests").Count();
        if (!await Desk.ConfirmAsync("Archive all digests?", $"All {count} open digest{(count == 1 ? "" : "s")} will be archived. You can undo right after.", "Archive all")) return;
        var r = await Desk.Send("/api/mail/archive-all", new JsonObject(), "Archive all");
        if (!r.Accepted) return;
        var ids = Arr(r.Body, "ids").Select(n => n?.ToString()).OfType<string>().ToList();
        if (ids.Count > 0)
            ShowUndo($"Archived {ids.Count} digest{(ids.Count == 1 ? "" : "s")}.", async () =>
            {
                var undo = new JsonArray(ids.Select(i => (JsonNode)JsonValue.Create(i)).ToArray());
                if ((await Desk.Send("/api/mail/archive-all", new JsonObject { ["undo"] = undo }, "Undo archive all")).Accepted) await LoadAsync();
            });
        await LoadAsync();
    }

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
