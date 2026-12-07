using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The Activity feed like the kiosk's page: filters (All, Cameras, Doors, House, System, Weather — the same
/// rules as the kiosk), History to include cleared events, the list on the left and the selected event's
/// details and pictures on the right, and Clear. By default only events worth a look show (the kiosk's
/// <c>worth</c> flag); "Show all" adds the routine ones and is remembered on this PC.
/// </summary>
public sealed class ActivityPage(Desk desk) : DeskPage(desk)
{
    private static readonly string[] Filters = ["All", "Cameras", "Doors", "House", "System", "Weather", "Stocks"];
    private readonly StackPanel _list = new() { Spacing = 6 };
    private readonly StackPanel _detail = new() { Spacing = 10 };
    private readonly TextBlock _count = Muted("", 13);
    private readonly CheckBox _history = new() { Content = "History (include cleared)" };
    private readonly CheckBox _showAll = new() { Content = "Show all", IsChecked = LoadShowAll() };

    private static readonly string ViewStatePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarDesk", "activity-view.json");

    private static bool LoadShowAll()
    {
        try { return File.Exists(ViewStatePath) && JsonNode.Parse(File.ReadAllText(ViewStatePath))?["showAll"]?.GetValue<bool>() == true; }
        catch (Exception) { return false; }
    }

    private void SaveShowAll()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ViewStatePath)!);
            File.WriteAllText(ViewStatePath, new JsonObject { ["showAll"] = _showAll.IsChecked == true }.ToJsonString());
        }
        catch (Exception) { }
    }
    private List<JsonNode> _events = [];
    private string _filter = "All";
    private string? _selected;

    public override string Title => "Activity";

    protected override UIElement Build()
    {
        var top = new Grid { ColumnSpacing = 12, Margin = new Thickness(24, 4, 24, 8) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(Tabs(Filters, _filter, f => { _filter = f; DrawList(); }));
        _history.Click += (_, _) => DrawList();
        _showAll.Click += (_, _) => { SaveShowAll(); DrawList(); };
        var right = Row(_count, _showAll, _history, Btn("Clear", ClearAsync, ""));
        right.VerticalAlignment = VerticalAlignment.Center;
        _count.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(right, 2);
        top.Children.Add(right);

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
        var status = await Client.GetJsonAsync("/api/status");
        _events = Arr(status, "activity").Where(e => e is not null).Select(e => e!).ToList();
        DrawList();
    }

    /// <summary>Worth a look (older kiosks don't send the flag: show everything).</summary>
    private static bool Worth(JsonNode e) => e["worth"] is not JsonValue v || !v.TryGetValue<bool>(out var w) || w;

    private bool Matches(JsonNode e) => MatchesFilter(e) && (_showAll.IsChecked == true || Worth(e));

    private bool MatchesFilter(JsonNode e)
    {
        if (Flag(e, "cleared") && _history.IsChecked != true) return false;
        var source = Str(e, "source") ?? "camera";
        return _filter switch
        {
            "Cameras" => source == "camera",
            "Doors" => source == "door",
            "House" => source is "house" or "sidecar",
            "Weather" => source == "weather",
            "Stocks" => source == "stocks",
            "System" => source is "system" or "sidecar",
            _ => true,
        };
    }

    private void DrawList()
    {
        _list.Children.Clear();
        var shown = _events.Where(Matches).ToList();
        var routine = _events.Count(e => MatchesFilter(e) && !Worth(e));
        _showAll.Content = $"Show all ({routine} routine)";
        _count.Text = $"{shown.Count} event{(shown.Count == 1 ? "" : "s")}";
        if (shown.Count == 0) _list.Children.Add(Muted(routine > 0 && _showAll.IsChecked != true ? "Nothing worth a look." : "Nothing here."));
        foreach (var e in shown) _list.Children.Add(EventRow(e));
        var pick = shown.FirstOrDefault(e => Str(e, "id") == _selected) ?? shown.FirstOrDefault();
        _selected = Str(pick, "id");
        _ = DrawDetailAsync(pick);
    }

    /// <summary>How long it lasted ("6s"); the kiosk puts a source label there for events without a length.</summary>
    private static string? Length(JsonNode e) => Str(e, "duration") is { } d && d.Any(char.IsDigit) ? d : null;

    private static string TitleOf(JsonNode e) =>
        (Str(e, "source") ?? "camera") == "camera" ? $"{Str(e, "kind")} · {Str(e, "camera")}" : Str(e, "kind") ?? "";

    private Button EventRow(JsonNode e)
    {
        var id = Str(e, "id");
        var detail = string.Join(" · ", new[]
        {
            When(e, "start")?.ToString("ddd h:mm tt"), Flag(e, "active") ? "now" : Length(e), Str(e, "attention"),
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(new Border { Background = Res(Flag(e, "alert") ? "AlertBrush" : SourceColor(Str(e, "source"))) });
        var line = Line(TitleOf(e), detail, Flag(e, "alert") ? "AlertBrush" : null);
        if (Str(e, "description") is { Length: > 0 } seen) // what's in the picture, in words
            line.Children.Add(new TextBlock { Text = seen, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13, Foreground = Res("MutedText") });
        Grid.SetColumn(line, 1);
        grid.Children.Add(line);
        var b = new Button
        {
            Content = grid, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 8, 8, 8), Background = Res(id == _selected ? "PanelBorder" : "PanelBackground"),
            Opacity = Flag(e, "cleared") ? 0.6 : 1,
        };
        b.Click += (_, _) =>
        {
            _selected = id;
            foreach (var other in _list.Children.OfType<Button>()) other.Background = Res("PanelBackground");
            b.Background = Res("PanelBorder");
            _ = DrawDetailAsync(e);
        };
        return b;
    }

    private static string SourceColor(string? source) => source switch
    {
        "door" => "TileAmber",
        "house" or "sidecar" => "TileTeal",
        "system" => "TileSteel",
        "weather" => "TileSky",
        "stocks" => "TileEmerald",
        _ => "TileCobalt",
    };

    private async Task DrawDetailAsync(JsonNode? e)
    {
        _detail.Children.Clear();
        if (e is null) { _detail.Children.Add(Muted("Pick an event.")); return; }
        var id = Str(e, "id") ?? "";
        _detail.Children.Add(TickerText.Tick(Heading(TitleOf(e), 22)));
        var facts = new List<string?>
        {
            When(e, "start")?.ToString("dddd, MMM d, h:mm:ss tt"),
            Flag(e, "active") ? "Still going" : Length(e) is { } d ? $"Lasted {d}" : null,
            Str(e, "source") is { } s && s != "camera" ? $"Source: {s}" : null,
            Flag(e, "cleared") ? "Cleared" : null,
        };
        _detail.Children.Add(Muted(string.Join(" · ", facts.Where(f => !string.IsNullOrWhiteSpace(f)))));
        if (Str(e, "attention") is { Length: > 0 } attention)
            _detail.Children.Add(new TextBlock { Text = attention, FontWeight = FontWeights.SemiBold, Foreground = Res(Flag(e, "alert") ? "AlertBrush" : "WarnBrush"), FontSize = 16 });
        if (Str(e, "ai") is { Length: > 0 } ai) _detail.Children.Add(new TextBlock { Text = ai, Foreground = Res("AccentText"), TextWrapping = TextWrapping.Wrap, FontSize = 15, IsTextSelectionEnabled = true });
        if (Str(e, "description") is { Length: > 0 } seen) _detail.Children.Add(TickerText.Tick(Body(seen)));
        if (Str(e, "detail") is { Length: > 0 } more && more != Str(e, "ai")) _detail.Children.Add(TickerText.Tick(Body(more)));

        var shots = Arr(e, "snapshots").Select(n => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : -1).Where(i => i >= 0).ToList();
        foreach (var n in shots)
        {
            var image = new Image { Stretch = Stretch.Uniform, MaxHeight = 520, HorizontalAlignment = HorizontalAlignment.Left };
            _detail.Children.Add(image);
            try
            {
                var bytes = await Client.GetBytesAsync($"/api/events/{id}/snapshot/{n}");
                if (_selected != id) return; // another event was picked meanwhile
                image.Source = await ImageFrom(bytes);
            }
            catch (Exception ex) when (ex is Services.KioskOfflineException or InvalidOperationException or HttpRequestException)
            {
                _detail.Children.Remove(image);
                _detail.Children.Add(Muted($"Picture {n + 1}: {ex.Message}", 13));
            }
        }
    }

    private async Task ClearAsync()
    {
        if (!await Desk.ConfirmAsync("Clear activity?", "Clears the Activity feed on the kiosk and here. History keeps everything.", "Clear")) return;
        if ((await Desk.Send("/api/activity/clear", null, "Clear activity", "Activity cleared.")).Accepted) await LoadAsync();
    }

    private static async Task<BitmapImage> ImageFrom(byte[] bytes)
    {
        var bmp = new BitmapImage();
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);
        await bmp.SetSourceAsync(stream);
        return bmp;
    }
}
