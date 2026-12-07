using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// Scheduled jobs (Settings menu): work SideCar scheduled for itself on the kiosk (GET /api/scheduled), with the next
/// run, repeat, where the result goes and the last result. Cancel asks first and goes through the outbox.
/// </summary>
public sealed class ScheduledPage(Desk desk) : DeskPage(desk)
{
    private readonly StackPanel _list = new() { Spacing = 8, Margin = new Thickness(24, 4, 24, 16), MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _status = Muted("", 13);

    public override string Title => "Scheduled jobs";

    protected override UIElement Build()
    {
        _status.Margin = new Thickness(24, 4, 24, 4);
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(_status);
        var scroll = new ScrollViewer { Content = _list };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        return root;
    }

    public override async Task LoadAsync()
    {
        var data = await Client.GetJsonAsync("/api/scheduled");
        var jobs = Arr(data, "jobs").Where(j => j is not null).Select(j => j!).ToList();
        var active = jobs.Count(j => Str(j, "status") == "active");
        _status.Text = data?["available"] is JsonValue v && v.TryGetValue<bool>(out var on) && !on ? "Scheduled jobs need the assistant on the kiosk."
            : Client.Link == Services.Link.Offline ? "Kiosk out of reach · showing the saved list"
            : active == 0 ? "Nothing scheduled" : $"{active} scheduled · results go to Workstream";
        _list.Children.Clear();
        if (jobs.Count == 0)
            _list.Children.Add(Muted("Ask SideCar to do something later, e.g. “On Sunday afternoon, check the weather for my drive to Boulder Monday night.”"));
        foreach (var j in jobs) _list.Children.Add(Row(j));
    }

    private UIElement Row(JsonNode j)
    {
        var status = Str(j, "status") ?? "";
        var when = status == "active" ? "Next: " + (Str(j, "nextRunText") ?? "—")
            : status switch { "cancelled" => "Cancelled", "missed" => "Missed (the kiosk was off)", _ => "Done" };
        var meta = string.Join(" · ", new[] { when, Str(j, "repeats"), Str(j, "deliverText") }.Where(s => !string.IsNullOrEmpty(s)));
        var stack = Stack(4, Heading(Str(j, "title") ?? "", 17), Muted(meta, 13));
        if (Str(j, "originalRequest") is { Length: > 0 } asked) stack.Children.Add(Muted($"You asked: “{asked}”", 13));
        if (Str(j, "lastResult") is { Length: > 0 } last)
        {
            var line = TickerText.Tick(Muted($"Last ({Str(j, "lastRunText")}): {last}", 13));
            if (Str(j, "lastStatus") is "error" or "missed") line.Foreground = Res("AlertBrush");
            stack.Children.Add(line);
            if (Str(j, "lastBody") is { Length: > 0 } body) stack.Children.Add(TickerText.Tick(Body(body, 14)));
        }
        if (status == "active")
        {
            var id = Str(j, "id") ?? "";
            var title = Str(j, "title") ?? id;
            stack.Children.Add(Actions(Btn("Cancel", async () =>
            {
                if (!await Desk.ConfirmAsync("Cancel this scheduled job?", title, "Cancel job")) return;
                var r = await Desk.Send($"/api/scheduled/{Uri.EscapeDataString(id)}/cancel", new JsonObject { ["device"] = "desk" }, "Cancel scheduled job", done: $"Cancelled: {title}");
                if (r.Accepted)
                    try { await LoadAsync(); }
                    catch (Exception ex) when (ex is Services.KioskOfflineException or InvalidOperationException or System.Text.Json.JsonException or HttpRequestException) { }
            }, glyph: "")));
        }
        var card = Card(stack);
        card.Opacity = status == "active" ? 1 : 0.7;
        return card;
    }
}
