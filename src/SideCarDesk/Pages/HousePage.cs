using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// Home Assistant, like the phone's House screen: the paused banner with Resume, scripts, every device by room
/// as a tile you click to switch (amber when on; locks and covers ask first), and the recent actions log.
/// Your own clicks are logged by the kiosk like the phone's taps.
/// </summary>
public sealed class HousePage(Desk desk) : DeskPage(desk)
{
    private readonly StackPanel _root = new() { Margin = new Thickness(24, 8, 24, 24), Spacing = 12 };
    private string? _busy;

    public override string Title => "House";

    protected override UIElement Build() => new ScrollViewer { Content = _root };

    public override async Task LoadAsync() => Draw(await Client.GetJsonAsync("/api/home"));

    private void Draw(JsonNode? h)
    {
        _root.Children.Clear();
        if (!Flag(h, "available")) { _root.Children.Add(Muted("Home Assistant isn't set up on the kiosk.")); return; }

        _root.Children.Add(Muted($"{Int(h, "lightsOn")} of {Int(h, "lights")} lights on"));

        if (Str(h, "paused") is { Length: > 0 } paused)
        {
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(new TextBlock { Text = $"SideCar's home control is paused: {paused}", Foreground = White, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontSize = 15 });
            var resume = Btn("Resume", async () =>
            {
                if (await Desk.ConfirmAsync("Resume home control?", "SideCar's assistant will be able to control the house again.", "Resume")
                    && (await Desk.Send("/api/home/resume", null, "Resume home control", "Home control resumed.", queue: false)).Accepted)
                    await LoadAsync();
            });
            Grid.SetColumn(resume, 1);
            grid.Children.Add(resume);
            _root.Children.Add(new Border { Background = Res("AlertBrush"), Padding = new Thickness(16, 10, 10, 10), Child = grid });
        }

        var scripts = Arr(h, "scripts").ToList();
        if (scripts.Count > 0)
        {
            _root.Children.Add(Section("Scripts"));
            _root.Children.Add(TileGrid(scripts.Select(s => ScriptTile(s!))));
        }

        foreach (var room in Arr(h, "devices").Where(d => d is not null).GroupBy(d => Str(d, "area") is { Length: > 0 } a ? a : "Other")
                     .OrderBy(g => g.Key == "Other").ThenBy(g => g.Key))
        {
            _root.Children.Add(Section(room.Key));
            _root.Children.Add(TileGrid(room.OrderBy(d => Str(d, "domain")).ThenBy(d => Str(d, "name")).Select(d => DeviceTile(d!))));
        }

        var recent = Arr(h, "recent").Select(n => n?.ToString() ?? "").Where(s => s.Length > 0).ToList();
        if (recent.Count > 0)
        {
            _root.Children.Add(Section("Recent"));
            foreach (var line in recent)
                _root.Children.Add(new TextBlock
                {
                    Text = line, FontSize = 13, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                    Foreground = Res(line.Contains("Paused") || line.Contains("(blocked)") ? "AlertBrush" : "MutedText"),
                });
        }
    }

    private static TextBlock Section(string title) => new()
    {
        Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0),
    };

    private static VariableSizedWrapGrid TileGrid(IEnumerable<UIElement> tiles)
    {
        var g = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 200, ItemHeight = 88 };
        foreach (var t in tiles) g.Children.Add(t);
        return g;
    }

    private Button Tile(string title, string state, string background, bool busy)
    {
        var content = new Grid();
        content.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Top });
        content.Children.Add(new TextBlock { Text = state, FontSize = 13, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Bottom });
        return new Button
        {
            Style = (Style)Application.Current.Resources["MetroTile"], Background = Res(background), Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 8, 8), Content = content, IsEnabled = !busy,
        };
    }

    private UIElement DeviceTile(JsonNode d)
    {
        var name = Str(d, "name") ?? "";
        var domain = Str(d, "domain") ?? "";
        var on = Flag(d, "on");
        var state = domain switch
        {
            "cover" => on ? "Open" : "Closed",
            "lock" => Str(d, "state") is { Length: > 0 } s ? char.ToUpper(s[0]) + s[1..] : on ? "On" : "Off",
            _ => on ? "On" : "Off",
        };
        var key = domain + name;
        var tile = Tile(name, $"{state} · {domain}", on ? "TileAmber" : "PanelBackground", _busy == key);
        tile.Click += async (_, _) =>
        {
            if (domain is "lock" or "cover" or "alarm_control_panel" or "valve")
            {
                var what = domain == "lock" ? (state.Equals("locked", StringComparison.OrdinalIgnoreCase) ? "Unlock" : "Lock")
                    : domain == "cover" ? (on ? "Close" : "Open") : on ? "Turn off" : "Turn on";
                if (!await Desk.ConfirmAsync($"{what} {name}?", "This changes the house right away.", what)) return;
            }
            await Run(key, "/api/home/set", new JsonObject { ["name"] = name, ["domain"] = domain, ["on"] = !on }, name);
        };
        return tile;
    }

    private UIElement ScriptTile(JsonNode s)
    {
        var tool = Str(s, "tool") ?? "";
        var name = Str(s, "name") ?? tool;
        var tile = Tile(name, "Script", "TileTeal", _busy == tool);
        tile.Click += async (_, _) =>
        {
            if (await Desk.ConfirmAsync($"Run “{name}”?", "Runs the Home Assistant script now.", "Run"))
                await Run(tool, "/api/home/script", new JsonObject { ["tool"] = tool }, name);
        };
        return tile;
    }

    private async Task Run(string key, string path, JsonObject body, string label)
    {
        if (_busy is not null) return;
        _busy = key;
        try
        {
            // Writes to the house aren't queued: a light switched hours later would be a surprise.
            await Desk.Send(path, body, label, queue: false);
            await Task.Delay(700); // let Home Assistant report the new state
        }
        finally { _busy = null; }
        await LoadAsync();
    }
}
