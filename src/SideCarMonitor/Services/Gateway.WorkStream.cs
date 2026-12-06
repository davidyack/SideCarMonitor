using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace SideCarMonitor.Services;

/// <summary>
/// Workstream (CoWorkStream Personal) for the phone, tablet and desk. CoWorkStream itself stays on 127.0.0.1; these
/// routes pass through the kiosk's client (<see cref="CoWorkStream"/>). Card actions are answered live: the clients
/// never queue them in their outboxes (a stale approve could act on something that changed meanwhile).
/// </summary>
public sealed partial class Gateway
{
    /// <summary>The kiosk's CoWorkStream client, or null when coWorkStream.enabled is off.</summary>
    public CoWorkStream? WorkStream { get; set; }

    /// <summary>The verbs CoWorkStream accepts on <c>POST /api/inbox/{id}/{action}</c>.</summary>
    private static readonly HashSet<string> WorkStreamActions =
    [
        "approve", "reject", "modify", "ready", "reschedule", "need-more", "acknowledge", "dig-deeper", "open-draft",
        "request-changes", "approve-bundle", "request-review", "investigate", "escalate", "resolve", "advance",
        "request-more", "delegate", "defer", "ignore",
    ];

    // Card and option ids are checked with CoWorkStream.IsValidId: at least one letter or digit, so "." and ".." can't
    // walk up the loopback API's URL path.

    /// <summary>For /api/summary: the count, how many need you, whether a decision or incident waits, and the top title.</summary>
    private object? WorkStreamSummary()
    {
        if (WorkStream is not { } ws) return null;
        var cards = ws.Cards;
        var top = cards.OrderByDescending(c => c.Alert).ThenByDescending(c => c.Group == "needs-you").ThenByDescending(c => c.Created).FirstOrDefault();
        return new
        {
            waiting = cards.Count, needsYou = cards.Count(c => c.Group == "needs-you"), alert = cards.Any(c => c.Alert),
            connected = ws.Connected, problem = ws.Connected ? null : ws.Problem, top = top?.Title,
        };
    }

    private void MapWorkStream(WebApplication app)
    {
        // The waiting cards, newest first (the last good list while CoWorkStream is down; `problem` says why).
        app.MapGet("/api/workstream", () =>
        {
            if (WorkStream is not { } ws)
                return Results.Json(new { available = false, connected = false, problem = "Workstream is turned off on the kiosk", lastRead = (DateTime?)null, dashboard = false, items = new JsonArray() });
            return Results.Json(new
            {
                available = true, connected = ws.Connected, problem = ws.Connected ? null : ws.Problem, lastRead = ws.LastRead,
                dashboard = false, // CoWorkStream's own page is loopback-only, so it can't be opened from another device
                items = new JsonArray(ws.Cards.Select(c => (JsonNode)c.ToJson()).ToArray()),
            });
        });

        // A verb on one card: {action, option?, note?, device?: "phone" | "desk"} (or the X-SideCar-Device header).
        app.MapPost("/api/workstream/{id}/action", async (string id, HttpRequest req) =>
        {
            if (WorkStream is not { } ws) return Results.Json(new { ok = false, error = "Workstream is turned off on the kiosk" }, statusCode: 404);
            JsonObject b;
            try { b = await JsonNode.ParseAsync(req.Body) as JsonObject ?? []; }
            catch (System.Text.Json.JsonException) { return Results.Json(new { ok = false, error = "That request isn't valid JSON" }, statusCode: 400); }
            string? S(string k) => b[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

            if (!CoWorkStream.IsValidId(id)) return Results.Json(new { ok = false, error = "That card id isn't valid" }, statusCode: 400);
            var action = S("action") ?? "";
            if (!WorkStreamActions.Contains(action)) return Results.Json(new { ok = false, error = "That action isn't allowed" }, statusCode: 400);
            var option = S("option");
            if (option is not null && !CoWorkStream.IsValidId(option)) return Results.Json(new { ok = false, error = "That option isn't valid" }, statusCode: 400);
            var note = S("note");
            if (note is { Length: > 4000 }) note = note[..4000];
            var device = (S("device") ?? req.Headers["X-SideCar-Device"].ToString()).ToLowerInvariant() == "desk" ? "desk" : "phone";

            var error = await ws.ActAsync(id, action, option, note, actor: device);
            // A failure is a 502 so the Idempotency-Key cache does not remember it and a later tap can try again.
            return error is null ? Results.Json(new { ok = true }) : Results.Json(new { ok = false, error }, statusCode: 502);
        });
    }
}
