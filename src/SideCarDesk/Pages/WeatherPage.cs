using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// Weather like the kiosk's page: Now (the Tempest's live readings as tiles, the look-ahead line and today's
/// weather alerts), Hourly (a sideways strip of the next hours) and 10 days, from the kiosk's forecast.
/// </summary>
public sealed class WeatherPage(Desk desk) : DeskPage(desk)
{
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private string _tab = "Now";
    private JsonNode? _status, _summary, _forecast;

    public override string Title => "Weather";

    protected override UIElement Build()
    {
        var root = new Grid { Margin = new Thickness(24, 4, 24, 16), RowSpacing = 12 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(Tabs(["Now", "Hourly", "10 days"], _tab, t => { _tab = t; Draw(); }));
        Grid.SetRow(_body, 1);
        root.Children.Add(_body);
        return root;
    }

    public override async Task LoadAsync()
    {
        var status = Client.GetJsonAsync("/api/status");
        var summary = Client.GetJsonAsync("/api/summary");
        var forecast = Client.GetJsonAsync("/api/weather/forecast");
        await Task.WhenAll(status, summary, forecast);
        (_status, _summary, _forecast) = (await status, await summary, await forecast);
        Draw();
    }

    private void Draw()
    {
        _body.Content = _tab switch
        {
            "Hourly" => Hourly(),
            "10 days" => Days(),
            _ => Now(),
        };
    }

    // ---- Now ----

    private UIElement Now()
    {
        var panel = new StackPanel { Spacing = 14 };
        var w = _status?["weather"];
        panel.Children.Add(new TextBlock { Text = Str(_status, "weatherSummary") is { Length: > 0 } s ? s : "No live reading", FontSize = 40, FontWeight = FontWeights.Light, TextWrapping = TextWrapping.Wrap });
        if (Str(_summary, "weatherNext") is { Length: > 0 } next)
            panel.Children.Add(new TextBlock { Text = next, FontSize = 18, Foreground = Res("AccentText"), TextWrapping = TextWrapping.Wrap });

        if (Str(w, "error") is { Length: > 0 } error) panel.Children.Add(Muted(error));
        else if (w is not null)
        {
            panel.Children.Add(Muted($"Tempest · {Str(w, "observedAt")} ({Int(w, "minutesAgo")} min ago)", 13));
            var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 230, ItemHeight = 130 };
            void Add(string label, string? value, string? detail, string color)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                grid.Children.Add(Tile(label, value, detail, color));
            }
            Add("Temperature", Str(w, "temperature"), Str(w, "feelsLike") is { } f ? $"Feels like {f}" : null, "TileAmber");
            Add("Conditions", Str(w, "condition"), Str(w, "precipitationNow") is { } p && p != "none" ? p : null, "TileCobalt");
            Add("Wind", Str(w, "wind"), Str(w, "windGust") is { } g ? $"Gusts {g}" : null, "TileTeal");
            Add("Humidity", Str(w, "humidity"), Str(w, "dewPoint") is { } dp ? $"Dew point {dp}" : null, "TileSky");
            Add("Rain today", Str(w, "rainToday"), null, "TileEmerald");
            Add("Pressure", Str(w, "pressure"), null, "TileSteel");
            if (w["uvIndex"] is JsonValue uv) Add("UV index", uv.ToString(), null, "TileMauve");
            var strikes = Int(w, "lightningStrikesToday");
            if (strikes > 0 || Str(w, "lastLightning") is not null)
                Add("Lightning", $"{strikes} today", Str(w, "lastLightning") is { } ll ? $"Last {ll}" : null, "TileCrimson");
            panel.Children.Add(grid);
        }

        if (Arr(_forecast, "highlights").Select(n => n?.ToString()).OfType<string>().ToList() is { Count: > 0 } highlights)
        {
            panel.Children.Add(Heading("Next 24 hours", 18));
            foreach (var h in highlights) panel.Children.Add(Body($"•  {h}"));
        }

        var alerts = Arr(_status, "activity").Where(a => Str(a, "source") == "weather" && When(a, "start")?.Date == DateTime.Today).ToList();
        if (alerts.Count > 0)
        {
            panel.Children.Add(Heading("Today's weather alerts", 18));
            foreach (var a in alerts)
                panel.Children.Add(Card(Line(Str(a, "kind") ?? "", string.Join(" · ", new[] { When(a, "start")?.ToString("h:mm tt"), Str(a, "detail") }.Where(s => !string.IsNullOrWhiteSpace(s))),
                    Flag(a, "alert") ? "WarnBrush" : null)));
        }
        return new ScrollViewer { Content = panel };
    }

    private static UIElement Tile(string label, string value, string? detail, string color)
    {
        var grid = new Grid { Background = Res(color), Padding = new Thickness(14), Margin = new Thickness(0, 0, 10, 10) };
        grid.Children.Add(new TextBlock { Text = value, FontSize = value.Length > 18 ? 18 : value.Length > 9 ? 22 : 30, Foreground = White, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Top });
        var bottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        if (detail is not null) bottom.Children.Add(new TextBlock { Text = detail, FontSize = 13, Foreground = White, Opacity = 0.85, TextTrimming = TextTrimming.CharacterEllipsis });
        bottom.Children.Add(new TextBlock { Text = label, FontSize = 15, Foreground = White });
        grid.Children.Add(bottom);
        return grid;
    }

    // ---- Hourly ----

    private UIElement Hourly()
    {
        if (Str(_forecast, "error") is { Length: > 0 } error) return Muted(error);
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Muted($"{Str(_forecast, "station")} · forecast updated {Str(_forecast, "updated")}", 13));
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var h in Arr(_forecast, "hourly"))
        {
            var now = Str(h, "time") == "Now";
            var card = Stack(4,
                new TextBlock { Text = Str(h, "time") ?? "", FontWeight = FontWeights.SemiBold, Foreground = now ? Res("AccentText") : Ui.Text, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = Str(h, "icon") ?? "", FontSize = 30, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = Str(h, "temp") ?? "", FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = Str(h, "rain") is { Length: > 0 } r ? $"\U0001F4A7 {r}" : " ", FontSize = 13, Foreground = Res("AccentText"), HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = Str(h, "wind") ?? "", FontSize = 12, Foreground = Res("MutedText"), HorizontalAlignment = HorizontalAlignment.Center });
            var border = Card(card, now ? "PanelBorder" : null);
            border.Width = 104;
            ToolTipService.SetToolTip(border, Str(h, "conditions"));
            strip.Children.Add(border);
        }
        panel.Children.Add(new ScrollViewer
        {
            Content = strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollMode = ScrollMode.Disabled, Padding = new Thickness(0, 0, 0, 12),
        });
        // Conditions hour by hour as plain lines (the kiosk's agent summary).
        var lines = Arr(_forecast, "hours").Select(n => n?.ToString()).OfType<string>().ToList();
        if (lines.Count > 0)
        {
            panel.Children.Add(Heading("Hour by hour", 18));
            foreach (var l in lines) panel.Children.Add(Body(l, 14));
        }
        return new ScrollViewer { Content = panel };
    }

    // ---- 10 days ----

    private UIElement Days()
    {
        if (Str(_forecast, "error") is { Length: > 0 } error) return Muted(error);
        var panel = new StackPanel { Spacing = 8, MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var d in Arr(_forecast, "daily"))
        {
            var grid = new Grid { ColumnSpacing = 16 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var day = Line(Str(d, "day") ?? "", Str(d, "date"), size: 16);
            grid.Children.Add(day);
            var icon = new TextBlock { Text = Str(d, "icon") ?? "", FontSize = 28, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(icon, 1);
            grid.Children.Add(icon);
            var temps = new TextBlock { FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
            temps.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = Str(d, "high") ?? "" });
            temps.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"  {Str(d, "low")}", Foreground = Res("MutedText") });
            Grid.SetColumn(temps, 2);
            grid.Children.Add(temps);
            var cond = Line(Str(d, "conditions") ?? "", Str(d, "rain") is { Length: > 0 } r ? $"\U0001F4A7 {r} chance" : null, "AccentText");
            cond.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cond, 3);
            grid.Children.Add(cond);
            var sun = Muted($"☀ {Str(d, "sunrise")}  ☾ {Str(d, "sunset")}", 13);
            sun.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(sun, 4);
            grid.Children.Add(sun);
            panel.Children.Add(Card(grid));
        }
        if (panel.Children.Count == 0) panel.Children.Add(Muted("No forecast yet."));
        return new ScrollViewer { Content = panel };
    }
}
