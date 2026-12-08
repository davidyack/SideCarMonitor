using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace SideCarDesk.Services;

/// <summary>
/// Windows notifications while the desk app runs, like the phone's: due reminders (Done / 1 hour / To-do,
/// again every 15 minutes until handled), meeting heads-ups (prep ~30 minutes before, Join at 5), weather
/// alerts from the last 3 hours, camera "look now" events from the last 10 minutes, and new Workstream decisions,
/// incidents and error/critical signals (<see cref="CheckWorkStream"/>). What was already shown is kept in
/// %LOCALAPPDATA%\SideCarDesk\notified.json so a restart doesn't repeat it.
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
        KioskClient.PostedOnce += NoteOwnSend;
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
            if (Str(a, "source") == "workstream") continue; // CheckWorkStream notifies those, opening the card
            var weather = Str(a, "source") == "weather";
            // Big market moves (percentages only, never a total): click opens Stocks on Insights.
            var market = Str(a, "source") == "stocks";
            // A research brief the kiosk saved to Notes › Agent briefs: click opens Notes on it.
            if (Str(a, "source") == "sidecar" && Str(a, "camera") == "Research brief")
            {
                if (now - at > TimeSpan.FromHours(3)) continue;
                var lines = (Str(a, "detail") ?? "").Split('\n');
                var brief = new AppNotificationBuilder().AddArgument("page", "Notes").AddText(Str(a, "kind") ?? "Brief ready");
                if (lines[0].Length > 0 && !lines[0].StartsWith("Notes › ", StringComparison.Ordinal)) brief.AddText(lines[0]);
                if (BriefNotePath(lines[^1]) is { } notePath) brief.AddArgument("notePath", notePath);
                Show($"act:{Str(a, "id")}", brief);
                continue;
            }
            if (now - at > (weather || market ? TimeSpan.FromHours(3) : TimeSpan.FromMinutes(10))) continue;
            var note = new AppNotificationBuilder()
                .AddArgument("page", weather ? "Weather" : market ? "Stocks" : "Activity")
                .AddText(weather ? $"Weather: {Str(a, "kind")}" : market ? $"Market move: {Str(a, "kind")}" : $"{Str(a, "attention") ?? "Look now"}: {Str(a, "kind")} at {Str(a, "camera")}")
                .AddText(Str(a, "detail") is { Length: > 0 } d ? d : Str(a, "ai") ?? $"{at:h:mm tt}");
            if (market) note.AddArgument("target", "insights");
            if (Str(a, "description") is { Length: > 0 } seen) note.AddText(seen); // in words, when it's already written
            Show($"act:{Str(a, "id")}", note);
        }

        // Forget what's old (Workstream keeps its own, see CheckWorkStream).
        foreach (var k in _shown.Where(kv => !kv.Key.StartsWith("ws") && now - kv.Value > TimeSpan.FromDays(2)).Select(kv => kv.Key).ToList()) _shown.Remove(k);
        Save();

    }

    /// <summary>"Notes › Agent briefs › AI chips — Dec 8, 2026" (the brief's Activity detail) as the note's path in the
    /// notes folder, "Agent briefs/AI chips — Dec 8, 2026.md"; null when the line isn't one.</summary>
    private static string? BriefNotePath(string line)
    {
        const string prefix = "Notes › ";
        if (!line.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var parts = line[prefix.Length..].Split(" › ");
        return parts.Length >= 2 && parts.All(p => p.Length > 0 && !p.Contains("..")) ? string.Join('/', parts) + ".md" : null;
    }

    // ---- Workstream -----------------------------------------------------------------------------

    private const string ScheduledAttribution = "SideCar > scheduled job";   // ScheduledJobs.Attribution on the kiosk
    private const string InsightsAttribution = "SideCar > portfolio insights"; // StocksInsights.WorkStreamAttribution
    private const string WsGroup = "workstream";
    private const string WsStarted = "ws:*started"; // card ids never contain '*'
    private readonly object _ownLock = new();
    private readonly List<(string Attribution, DateTime At)> _own = [];

    /// <summary>
    /// A live /api/workstream answer: one toast per card not seen before that's a decision, an incident or an
    /// error/critical signal (the kiosk's <c>alert</c>), like the phone. Click (or Open) shows the Workstream page on
    /// that card; there's no Approve on the toast, because decisions need the page's confirm step. Skipped: scheduled job
    /// results (the job announces itself), cards this desk just sent (a Stocks concern), and on the very first check
    /// anything older than 3 hours. A toast is removed once its card is no longer waiting. A stale list (CoWorkStream
    /// down: the kiosk serves its cached one) neither shows nor removes anything; Workstream turned off removes them all.
    /// Seen ids ("ws:id") are forgotten 7 days after they stop waiting; shown toasts are "wsp:id".
    /// </summary>
    public void CheckWorkStream(JsonNode? ws)
    {
        if (!_ready || ws is null) return;
        var now = DateTime.Now;
        var posted = _shown.Keys.Where(k => k.StartsWith("wsp:")).Select(k => k[4..]).ToList();
        if (ws["available"] is JsonValue av && av.TryGetValue<bool>(out var available) && !available)
        {
            foreach (var id in posted) RemoveWorkStreamToast(id);
            Save();
            return;
        }
        if (!Flag(ws, "connected")) return;

        var cards = (ws["items"] as JsonArray ?? []).Where(c => Str(c, "id") is { Length: > 0 }).Select(c => c!).ToList();
        var ids = cards.Select(c => Str(c, "id")!).ToHashSet();
        var firstRun = !_shown.ContainsKey(WsStarted);
        foreach (var c in cards.OrderBy(c => When(c, "created") ?? DateTime.MaxValue))
        {
            var id = Str(c, "id")!;
            if (_shown.ContainsKey($"ws:{id}")) continue;
            _shown[$"ws:{id}"] = now;
            if (!Flag(c, "alert") || Str(c, "attribution") == ScheduledAttribution || IsOwn(c)) continue;
            if (firstRun && (When(c, "created") is not { } created || now - created > TimeSpan.FromHours(3))) continue;
            ShowWorkStreamToast(id, c);
        }
        foreach (var id in posted.Where(id => !ids.Contains(id))) RemoveWorkStreamToast(id);
        foreach (var k in _shown.Where(kv => kv.Key.StartsWith("ws:") && kv.Key != WsStarted && !ids.Contains(kv.Key[3..]) && now - kv.Value > TimeSpan.FromDays(7))
                     .Select(kv => kv.Key).ToList())
            _shown.Remove(k);
        _shown[WsStarted] = now;
        Save();
    }

    private void ShowWorkStreamToast(string id, JsonNode c)
    {
        var category = Str(c, "category") ?? "";
        var label = Str(c, "categoryLabel") is { Length: > 0 } cl ? cl : category;
        if (category == "signal" && Str(c, "level") is { Length: > 0 } level) label += $" ({level})";
        var recommended = Str(c, "recommended");
        var option = (c["options"] as JsonArray ?? []).FirstOrDefault(o => recommended is not null && Str(o, "id") == recommended);
        var line = string.Join(" · ", new[] { label, Str(c, "attribution") ?? "", Str(option, "label") is { Length: > 0 } rec ? $"Recommended: {rec}" : "" }.Where(s => s.Length > 0));
        var b = new AppNotificationBuilder()
            .AddArgument("page", "Workstream")
            .AddArgument("card", id)
            .AddText(Str(c, "title") is { Length: > 0 } t ? t : "Workstream")
            .AddText(line.Length > 0 ? line : "Waiting in Workstream")
            .AddButton(new AppNotificationButton("Open").AddArgument("page", "Workstream").AddArgument("card", id));
        _shown[$"wsp:{id}"] = DateTime.Now;
        try
        {
            var n = b.BuildNotification();
            n.Tag = WsTag(id);
            n.Group = WsGroup;
            AppNotificationManager.Default.Show(n);
        }
        catch (Exception) { /* notifications turned off for the app */ }
    }

    private void RemoveWorkStreamToast(string id)
    {
        _shown.Remove($"wsp:{id}");
        try { _ = AppNotificationManager.Default.RemoveByTagAndGroupAsync(WsTag(id), WsGroup); }
        catch (Exception) { }
    }

    /// <summary>A short stable tag per card (Windows limits toast tags), so its toast can be removed later.</summary>
    private static string WsTag(string id) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id)))[..16];

    /// <summary>This desk sent a Stocks concern to Workstream: the decision card it makes isn't toasted back.</summary>
    private void NoteOwnSend(string path, int status, JsonNode? body)
    {
        if (status is < 200 or > 299 || !path.StartsWith("/api/stocks/insights/concerns/") || !path.EndsWith("/send") || Flag(body, "alreadySent")) return;
        lock (_ownLock)
        {
            _own.RemoveAll(o => DateTime.Now - o.At > TimeSpan.FromDays(1));
            _own.Add((InsightsAttribution, DateTime.Now));
        }
    }

    private bool IsOwn(JsonNode c)
    {
        if (When(c, "created") is not { } created) return false;
        var attribution = Str(c, "attribution");
        lock (_ownLock)
            return _own.Any(o => o.Attribution == attribution && created >= o.At.AddMinutes(-2) && created <= o.At.AddMinutes(10));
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
