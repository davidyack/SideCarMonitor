using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SideCarDesk.Services;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The Workstream tile: the cards waiting in CoWorkStream Personal on the kiosk PC (GET /api/workstream), filtered
/// All / Needs you / Review / Watch as the kiosk groups them; the list on the left and the selected card on the right
/// with its text, a decision's options (one Approve per option, the recommended one starred), sources and verbs.
/// Approve, Reject, Resolved, Escalate and Approve all ask first. Actions are sent once, live (never queued): when the
/// kiosk is out of reach the card stays and it says to try again.
/// </summary>
public sealed class WorkStreamPage(Desk desk) : DeskPage(desk)
{
    private static readonly (string Key, string Label)[] Filters = [("all", "All"), ("needs-you", "Needs you"), ("review", "Review"), ("watch", "Watch")];
    private static readonly HashSet<string> ConfirmActions = ["approve", "reject", "resolve", "escalate", "approve-bundle"];

    private readonly StackPanel _list = new() { Spacing = 6 };
    private readonly StackPanel _detail = new() { Spacing = 10 };
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly TextBlock _status = Muted("", 13);
    private JsonNode? _data;
    private List<JsonNode> _cards = [];
    private string _filter = "all";
    private string? _selected;
    private bool _busy;

    private string? _focus;

    public override string Title => "Workstream";

    /// <summary>Opened from a toast: show this card (All filter) on the next load, or say it's no longer waiting.</summary>
    public void Focus(string id)
    {
        _filter = "all";
        _selected = id;
        _focus = id;
    }

    protected override UIElement Build()
    {
        var top = new Grid { ColumnSpacing = 12, Margin = new Thickness(24, 4, 24, 8) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.Children.Add(_tabs);
        _status.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_status, 1);
        top.Children.Add(_status);

        var body = new Grid { ColumnSpacing = 16, Margin = new Thickness(24, 0, 24, 16) };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 320 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        body.Children.Add(new ScrollViewer { Content = _list });
        var detail = new Border
        {
            Background = Res("PanelBackground"), BorderBrush = Res("PanelBorder"), BorderThickness = new Thickness(1), Padding = new Thickness(16),
            Child = new ScrollViewer { Content = _detail },
        };
        Grid.SetColumn(detail, 1);
        body.Children.Add(detail);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(top);
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        return root;
    }

    public override async Task LoadAsync()
    {
        _data = await Client.GetJsonAsync("/api/workstream");
        _cards = Arr(_data, "items").Where(c => c is not null).Select(c => c!).ToList();
        Draw();
    }

    private bool KioskOffline => Client.Link == Services.Link.Offline;
    /// <summary>The kiosk answers but CoWorkStream itself is down: taps can't work.</summary>
    private bool ServerDown => _data is not null && !Flag(_data, "connected") && !KioskOffline;

    private void Draw()
    {
        _tabs.Children.Clear();
        foreach (var (key, label) in Filters)
        {
            var n = _cards.Count(c => key == "all" || Str(c, "group") == key);
            var t = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = n > 0 ? $"{label} ({n})" : label, IsChecked = key == _filter, MinWidth = 80 };
            t.Click += (_, _) => { _filter = key; _selected = null; Draw(); };
            _tabs.Children.Add(t);
        }

        var why = _data is null ? "Loading…"
            : _data["available"] is JsonValue av && av.TryGetValue<bool>(out var on) && !on ? Str(_data, "problem") ?? "Workstream is turned off on the kiosk"
            : KioskOffline ? "Kiosk out of reach · showing the saved list"
            : ServerDown ? (Str(_data, "problem") ?? "CoWorkStream isn't answering") + (_cards.Count > 0 ? " · showing the last list" : "")
            : null;
        var counts = _cards.Count == 0 ? "Nothing waiting" : $"{_cards.Count} waiting · {_cards.Count(c => Str(c, "group") == "needs-you")} need you";
        if (_focus is not null && _data is not null)
        {
            if (!_cards.Any(c => Str(c, "id") == _focus)) why = why is null ? "That card is no longer waiting" : $"That card is no longer waiting · {why}";
            _focus = null;
        }
        _status.Text = why is null ? counts : $"{why} · {counts}";
        _status.Foreground = Res(why is null ? "MutedText" : "WarnBrush");

        _list.Children.Clear();
        var shown = _cards.Where(c => _filter == "all" || Str(c, "group") == _filter).ToList();
        if (shown.Count == 0) _list.Children.Add(Muted(_cards.Count == 0 ? "All clear: no agent is waiting on you." : "Nothing in this filter."));
        foreach (var c in shown) _list.Children.Add(Row(c));
        var pick = shown.FirstOrDefault(c => Str(c, "id") == _selected) ?? shown.FirstOrDefault();
        _selected = Str(pick, "id");
        DrawDetail(pick);
    }

    private static string Meta(JsonNode c)
    {
        var level = Str(c, "level") ?? "";
        return string.Join(" · ", new[]
        {
            (Str(c, "categoryLabel") ?? "Card") + (level.Length > 0 && level != "medium" && level != "info" ? $" ({level})" : ""),
            Ago(When(c, "created")), Str(c, "attribution"),
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    private static string? Ago(DateTime? at)
    {
        if (at is not { } t) return null;
        var d = DateTime.Now - t;
        return d.TotalMinutes < 1 ? "just now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min ago" : d.TotalDays < 1 ? $"{(int)d.TotalHours} h ago"
             : t.Date == DateTime.Today.AddDays(-1) ? $"yesterday {t:h:mm tt}" : $"{t:ddd MMM d}";
    }

    private static string Glyph(string? category) => category switch
    {
        "decision" => "", "prepared" => "", "signal" => "", "draft" => "", "incident" => "", _ => "",
    };

    private Button Row(JsonNode c)
    {
        var id = Str(c, "id");
        var alert = Flag(c, "alert");
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(new FontIcon { Glyph = Glyph(Str(c, "category")), FontSize = 18, VerticalAlignment = VerticalAlignment.Top, Foreground = alert ? Res("AlertBrush") : Text });
        var line = Line(Str(c, "title") ?? id ?? "", Meta(c), alert ? "AlertBrush" : null);
        Grid.SetColumn(line, 1);
        grid.Children.Add(line);
        var b = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8), Background = Res(id == _selected ? "PanelBorder" : "PanelBackground"),
        };
        b.Click += (_, _) =>
        {
            _selected = id;
            foreach (var other in _list.Children.OfType<Button>()) other.Background = Res("PanelBackground");
            b.Background = Res("PanelBorder");
            DrawDetail(c);
        };
        return b;
    }

    private void DrawDetail(JsonNode? c)
    {
        _detail.Children.Clear();
        if (c is null) { _detail.Children.Add(Muted(_cards.Count == 0 ? "Nothing waiting." : "Pick a card.")); return; }
        _detail.Children.Add(TickerText.Tick(Heading(Str(c, "title") ?? "", 22)));
        _detail.Children.Add(Muted(Meta(c) + (Str(c, "target") is { Length: > 0 } t ? $" · to {t}" : "")));
        var enabled = !_busy && !ServerDown;

        // A decision: one Approve per option, the recommended one first and starred.
        var rec = Str(c, "recommended") ?? "";
        if (Str(c, "category") == "decision")
            foreach (var o in Arr(c, "options").Where(o => o is not null).OrderByDescending(o => Str(o, "id") == rec))
            {
                var optionId = Str(o, "id") ?? "";
                var label = (optionId == rec ? "★ " : "") + "Approve: " + (Str(o, "label") is { Length: > 0 } l ? l : optionId);
                _detail.Children.Add(VerbButton(c, "approve", label, optionId == rec ? "TileEmerald" : "TileSteel", true, optionId, enabled));
                if (Str(o, "description") is { Length: > 0 } d) _detail.Children.Add(Muted(d, 13));
            }

        // A card SideCar published: open its source (the year-end tax plan, a concern, the retirement plan, a holding).
        if (c?["sidecarTarget"] is JsonObject target && Str(target, "kind") is { Length: > 0 } kind && Desk.OpenInSideCar is { } open)
        {
            var value = Str(target, "value") ?? "";
            _detail.Children.Add(Btn(Str(target, "label") ?? "Open in SideCar", () => open(kind, value), "\uE8A7", accent: true));
        }
        if (Str(c, "body") is { Length: > 0 } body) _detail.Children.Add(IdeasList.Markdown(body));
        if (Str(c, "suggestedRecovery") is { Length: > 0 } fix)
        {
            _detail.Children.Add(new TextBlock { Text = "Suggested recovery", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Res("MutedText") });
            _detail.Children.Add(IdeasList.Markdown(fix));
        }
        foreach (var s in Arr(c, "sources"))
            if (Str(s, "url") is { } url && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
                _detail.Children.Add(Link(Str(s, "title") is { Length: > 0 } st ? st : u.Host, url));

        var verbs = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var v in Arr(c, "verbs"))
        {
            var action = Str(v, "action") ?? "";
            if (action.Length == 0) continue;
            var brush = action is "reject" or "escalate" ? "AlertBrush" : action is "approve" or "approve-bundle" or "resolve" ? "TileEmerald" : "TileCobalt";
            verbs.Children.Add(VerbButton(c, action, Str(v, "label") ?? action, brush, Flag(v, "confirm"), null, enabled));
        }
        _detail.Children.Add(verbs);
        if (ServerDown) _detail.Children.Add(Muted("CoWorkStream isn't answering on the kiosk, so cards can't be acted on right now.", 13));
    }

    private Button VerbButton(JsonNode c, string action, string label, string brush, bool confirm, string? option, bool enabled)
    {
        var b = Btn(label, () => ActAsync(c, action, label, option, confirm || ConfirmActions.Contains(action)), background: brush);
        b.IsEnabled = enabled;
        b.MinWidth = 120;
        return b;
    }

    private async Task ActAsync(JsonNode c, string action, string label, string? option, bool confirm)
    {
        if (_busy) return;
        var id = Str(c, "id") ?? "";
        var title = Str(c, "title") ?? id;
        var plain = label.Replace("★ ", "");
        if (confirm && !await Desk.ConfirmAsync(plain + "?", title, plain)) return;
        var body = new JsonObject { ["action"] = action, ["device"] = "desk" };
        if (!string.IsNullOrEmpty(option)) body["option"] = option;
        _busy = true;
        try
        {
            var (code, reply) = await Client.PostOnceAsync($"/api/workstream/{Uri.EscapeDataString(id)}/action", body, TimeSpan.FromSeconds(40));
            if (code < 400 && reply?["ok"] is JsonValue ok && ok.TryGetValue<bool>(out var done) && done)
            {
                Desk.Say($"{plain}: {title}");
                _cards.RemoveAll(x => Str(x, "id") == id);
                _selected = null;
            }
            else Desk.Say($"Couldn't do that: {Str(reply, "error") ?? (code == 404 ? "the kiosk doesn't know Workstream yet (update it)" : $"the kiosk returned HTTP {code}")}", error: true);
        }
        catch (KioskOfflineException) { Desk.Say("Kiosk out of reach, try again.", error: true); }
        catch (TimeoutException) { Desk.Say("The kiosk didn't answer in time. Refresh to see whether it went through.", error: true); }
        catch (UnauthorizedAccessException ex) { Desk.Say(ex.Message, error: true); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or TaskCanceledException)
        {
            Desk.Say($"Couldn't do that: {ex.Message}. Refresh to see whether it went through.", error: true);
        }
        finally { _busy = false; }
        Draw();
        try { await LoadAsync(); }
        catch (Exception ex) when (ex is KioskOfflineException or InvalidOperationException or System.Text.Json.JsonException
            or HttpRequestException or UnauthorizedAccessException or IOException or TimeoutException or TaskCanceledException) { }
    }
}
