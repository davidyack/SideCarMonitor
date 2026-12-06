using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace SideCarMonitor.Services;

/// <summary>
/// Scheduled jobs for the phone and desk: the list (with each job's last result, which the phone turns into a
/// notification when the job delivers to the phone) and Cancel. Cancel goes through the clients' outboxes with an
/// Idempotency-Key; cancelling one that's already cancelled or finished is fine.
/// </summary>
public sealed partial class Gateway
{
    /// <summary>The kiosk's scheduled jobs, or null without the assistant.</summary>
    public ScheduledJobs? Scheduled { get; set; }

    private void MapScheduled(WebApplication app)
    {
        app.MapGet("/api/scheduled", () =>
        {
            if (Scheduled is not { } s) return Results.Json(new { available = false, now = DateTime.Now, jobs = new JsonArray() });
            return Results.Json(new
            {
                available = true, now = DateTime.Now, active = s.ActiveCount, max = SideCarTasks.ScheduledJobRules.MaxActive,
                jobs = new JsonArray(s.List().Select(j => (JsonNode)ScheduledJobs.ToJson(j)).ToArray()),
            });
        });

        // {device?: "phone" | "desk"} (or the X-SideCar-Device header).
        app.MapPost("/api/scheduled/{id}/cancel", async (string id, HttpRequest req) =>
        {
            if (Scheduled is not { } s) return Results.Json(new { ok = false, error = "Scheduled jobs aren't available on the kiosk" }, statusCode: 404);
            JsonObject b;
            try { b = req.ContentLength is 0 ? [] : await JsonNode.ParseAsync(req.Body) as JsonObject ?? []; }
            catch (System.Text.Json.JsonException) { b = []; }
            var device = ((b["device"] is JsonValue v && v.TryGetValue<string>(out var d) ? d : null) ?? req.Headers["X-SideCar-Device"].ToString()).ToLowerInvariant() == "desk" ? "desk" : "phone";
            if (!SideCarTasks.ScheduledJobRules.IsValidId(id)) return Results.Json(new { ok = false, error = "That job id isn't valid" }, statusCode: 400);
            var error = s.Cancel(id, device);
            return error is null ? Results.Json(new { ok = true }) : Results.Json(new { ok = false, error }, statusCode: 404);
        });
    }
}
