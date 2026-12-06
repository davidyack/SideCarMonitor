using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace SideCarDesk.Services;

/// <summary>
/// Windows notifications while the desk app runs, like the phone's: due reminders (Done / 1 hour / To-do,
/// again every 15 minutes until handled), meeting heads-ups (prep ~30 minutes before, Join at 5), weather
/// alerts from the last 3 hours, and camera "look now" events from the last 10 minutes. What was already
/// shown is kept in %LOCALAPPDATA%\SideCarDesk\notified.json so a restart doesn't repeat it.
/// </summary>
public sealed class Alerts
{
    private static readonly string StatePath = Path.Combine(PairingStore.Folder, "notified.json");
    private readonly Dictionary<string, DateTime> _shown;
    private readonly bool _ready;

    /// <summary>A notification (or one of its buttons) was clicked: the arguments it carried.</summary>
    public event Action<IDictionary<string, string>>? Invoked;

    public Alerts()
    {
        try { _shown = File.Exists(StatePath) ? JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(StatePath)) ?? [] : []; }
        catch (JsonException) { _shown = []; }
        try
        {
            AppNotificationManager.Default.NotificationInvoked += (_, e) => Invoked?.Invoke(e.Arguments);
            AppNotificationManager.Default.Register();
            _ready = true;
        }
        catch (Exception) { _ready = false; } // notifications unavailable: the app still works
    }

    public void Unregister()
    {
        if (_ready) try { AppNotificationManager.Default.Unregister(); } catch (Exception) { }
    }

    public void Check(JsonNode? status, JsonNode? reminders, JsonNode? meetings)
    {
        if (!_ready) return;
        var now = DateTime.Now;

        foreach (var r in (reminders?["due"] as JsonArray ?? []))
        {
            var id = Str(r, "id") ?? "";
            if (id.Length == 0) continue;
            // Again every 15 minutes until handled, like the kiosk.
            var key = $"rem:{id}:{Str(r, "due")}";
            if (_shown.TryGetValue(key, out var last) && now - last < TimeSpan.FromMinutes(15)) continue;
            Show(key, new AppNotificationBuilder()
                .AddArgument("page", "Calendar")
                .AddText("Reminder")
                .AddText(Str(r, "text") ?? "")
                .AddButton(new AppNotificationButton("Done").AddArgument("reminder", id).AddArgument("action", "done"))
                .AddButton(new AppNotificationButton("1 hour").AddArgument("reminder", id).AddArgument("action", "snooze"))
                .AddButton(new AppNotificationButton("To-do").AddArgument("reminder", id).AddArgument("action", "todo")));
        }

        foreach (var m in (meetings?["meetings"] as JsonArray ?? []))
        {
            if (When(m, "start") is not { } start) continue;
            var lead = (start - now).TotalMinutes;
            var mkey = Str(m, "key") ?? $"{Str(m, "subject")}{start:o}";
            var lead0 = Int(meetings, "leadMinutes") is > 0 and var l ? l : 30;
            if (lead > 5 && lead <= lead0 && Flag(m, "worthPrep") && Str(m, "prep") is { Length: > 0 } prep)
                Show($"prep:{mkey}", new AppNotificationBuilder()
                    .AddArgument("page", "Calendar")
                    .AddText($"{Str(m, "subject")} at {start:h:mm tt}")
                    .AddText(prep.Length > 300 ? prep[..300] + "…" : prep));
            if (lead is > -2 and <= 5)
            {
                var b = new AppNotificationBuilder()
                    .AddArgument("page", "Calendar")
                    .AddText(lead > 0 ? $"In {Math.Ceiling(lead)} min: {Str(m, "subject")}" : $"Now: {Str(m, "subject")}")
                    .AddText($"{start:h:mm tt} · {Str(m, "calendar")}");
                if (Str(m, "joinUrl") is { Length: > 0 } join) b.AddButton(new AppNotificationButton("Join").SetInvokeUri(new Uri(join)));
                Show($"join:{mkey}", b);
            }
        }

        foreach (var a in (status?["activity"] as JsonArray ?? []))
        {
            if (!Flag(a, "alert") || Flag(a, "cleared") || When(a, "start") is not { } at) continue;
            var weather = Str(a, "source") == "weather";
            if (now - at > (weather ? TimeSpan.FromHours(3) : TimeSpan.FromMinutes(10))) continue;
            var note = new AppNotificationBuilder()
                .AddArgument("page", weather ? "Weather" : "Activity")
                .AddText(weather ? $"Weather: {Str(a, "kind")}" : $"{Str(a, "attention") ?? "Look now"}: {Str(a, "kind")} at {Str(a, "camera")}")
                .AddText(Str(a, "detail") is { Length: > 0 } d ? d : Str(a, "ai") ?? $"{at:h:mm tt}");
            if (Str(a, "description") is { Length: > 0 } seen) note.AddText(seen); // in words, when it's already written
            Show($"act:{Str(a, "id")}", note);
        }

        // Forget what's old.
        foreach (var k in _shown.Where(kv => now - kv.Value > TimeSpan.FromDays(2)).Select(kv => kv.Key).ToList()) _shown.Remove(k);
        Save();

    }

    private void Show(string key, AppNotificationBuilder builder)
    {
        if (!key.StartsWith("rem:") && _shown.ContainsKey(key)) return;
        _shown[key] = DateTime.Now;
        try { AppNotificationManager.Default.Show(builder.BuildNotification()); }
        catch (Exception) { /* notifications turned off for the app */ }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(PairingStore.Folder);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(_shown));
        }
        catch (IOException) { }
    }

    private static string? Str(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static bool Flag(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    private static int Int(JsonNode? n, string key) => n?[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;
    private static DateTime? When(JsonNode? n, string key) => Str(n, key) is { } s && DateTime.TryParse(s, out var d) ? d : null;
}
