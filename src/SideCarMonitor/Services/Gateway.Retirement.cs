using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using SideCarTasks.Retirement;

namespace SideCarMonitor.Services;

/// <summary>
/// The retirement planner for the phone, tablet and desk (see docs/retirement-planner.md for the contract). Reads are
/// plain GETs (the clients' read caches keep them for offline); the profile save is a POST through the clients' outboxes
/// with an Idempotency-Key (refusals are 4xx so they aren't retried); what-ifs, report and recompute are live-only.
/// Results carry wealth totals (net worth, account-type totals, projected wealth, legacy): masking them until the Stocks
/// eye is tapped is the apps' job, as with the Stocks totals. Nothing here needs the UI thread.
/// </summary>
public sealed partial class Gateway
{
    /// <summary>The kiosk's retirement planner (null when stocks are off).</summary>
    public RetirementService? Retirement { get; set; }
    public RetirementAdvisor? RetirementAdvisor { get; set; }

    private static readonly JsonSerializerOptions RetJson = RetirementProfile.Json;

    private object? RetirementReportJson()
    {
        if (RetirementAdvisor?.Current is not { } r) return null;
        return new { status = r.Status, at = r.At, basedOn = r.BasedOn, markdown = r.Markdown, error = r.Error };
    }

    private void MapRetirement(WebApplication app)
    {
        app.MapGet("/api/retirement", () =>
        {
            if (Retirement is not { } s)
                return Results.Json(new { available = false, state = "off", problem = "The retirement planner needs Stocks turned on on the kiosk", disclaimer = Planner.Disclaimer });
            var node = new JsonObject
            {
                ["available"] = true,
                ["state"] = s.State,
                ["problem"] = s.Problem,
                ["computing"] = s.Computing,
                ["computedAt"] = s.Results?.ComputedAt,
                ["profileUpdated"] = s.HasProfile ? s.Profile.Updated : null,
                ["setupDone"] = s.HasProfile && s.Profile.SetupDone,
                ["disclaimer"] = Planner.Disclaimer,
                ["results"] = s.ResultsJson(),
                ["report"] = RetirementReportJson() is { } rep ? JsonSerializer.SerializeToNode(rep) : null,
            };
            return Results.Text(node.ToJsonString(), "application/json");
        });

        app.MapGet("/api/retirement/profile", () =>
        {
            if (Retirement is not { } s) return Results.Json(new { available = false }, statusCode: 404);
            var node = new JsonObject
            {
                ["available"] = true,
                ["exists"] = s.HasProfile,
                ["profile"] = JsonSerializer.SerializeToNode(s.Profile, RetJson),
                ["portfolios"] = new JsonArray(s.Portfolios().Select(p => (JsonNode)new JsonObject
                {
                    ["id"] = p.Id, ["name"] = p.Name, ["holdings"] = p.Holdings, ["guessedTaxType"] = p.Guess,
                    ["linked"] = p.Link is null ? null : new JsonObject { ["taxType"] = p.Link.TaxType, ["owner"] = p.Link.Owner, ["include"] = p.Link.Include },
                }).ToArray()),
                ["taxTypes"] = new JsonArray(TaxTypes.All.Select(t => (JsonNode)new JsonObject { ["id"] = t, ["label"] = TaxTypes.Label(t) }).ToArray()),
                ["disclaimer"] = Planner.Disclaimer,
            };
            return Results.Text(node.ToJsonString(), "application/json");
        });

        // {profile, device} (or the profile itself as the body).
        app.MapPost("/api/retirement/profile", async (HttpRequest req) =>
        {
            if (Retirement is not { } s) return Results.Json(new { ok = false, error = "The retirement planner isn't available on the kiosk" }, statusCode: 404);
            JsonObject body;
            try { body = await JsonNode.ParseAsync(req.Body) as JsonObject ?? []; }
            catch (JsonException) { return Results.Json(new { ok = false, error = "That isn't JSON" }, statusCode: 400); }
            var profileNode = body["profile"] as JsonObject ?? body;
            RetirementProfile? profile;
            try { profile = profileNode.Deserialize<RetirementProfile>(RetJson); }
            catch (JsonException ex) { return Results.Json(new { ok = false, error = "That isn't a retirement profile: " + ex.Message }, statusCode: 400); }
            if (profile is null) return Results.Json(new { ok = false, error = "No profile sent" }, statusCode: 400);
            var device = ((body["device"] as JsonValue)?.TryGetValue<string>(out var d) == true ? d : req.Headers["X-SideCar-Device"].ToString()).ToLowerInvariant() == "desk" ? "desk" : "phone";
            try
            {
                var problems = s.SaveProfile(profile, device);
                return Results.Json(new { ok = true, problems, updated = s.Profile.Updated });
            }
            catch (IOException ex) { return Results.Json(new { ok = false, error = "The kiosk couldn't save it: " + ex.Message }, statusCode: 503); }
        });

        app.MapPost("/api/retirement/whatif", async (HttpRequest req) =>
        {
            if (Retirement is not { } s) return Results.Json(new { ok = false, error = "The retirement planner isn't available on the kiosk" }, statusCode: 404);
            if (!s.HasProfile) return Results.Json(new { ok = false, error = "Set up the retirement profile first" }, statusCode: 409);
            JsonObject body;
            try { body = await JsonNode.ParseAsync(req.Body) as JsonObject ?? []; }
            catch (JsonException) { return Results.Json(new { ok = false, error = "That isn't JSON" }, statusCode: 400); }
            var changes = ScenarioChanges.FromJson(body["changes"] as JsonObject ?? body);
            var res = await s.WhatIfAsync(changes);
            return Results.Text(JsonSerializer.Serialize(res, RetJson), "application/json");
        });

        app.MapGet("/api/retirement/report", () =>
            RetirementReportJson() is { } r ? Results.Json(r) : Results.Json(new { status = "none", markdown = "" }));

        app.MapPost("/api/retirement/report", () =>
        {
            if (RetirementAdvisor is not { } a) return Results.Json(new { ok = false, error = "The advisor needs the assistant on the kiosk" }, statusCode: 404);
            if (Retirement?.Results is not { Ready: true }) return Results.Json(new { ok = false, error = "Set up the retirement profile first" }, statusCode: 409);
            _ = a.WriteReportAsync();
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/retirement/recompute", () =>
        {
            if (Retirement is not { } s) return Results.Json(new { ok = false, error = "The retirement planner isn't available on the kiosk" }, statusCode: 404);
            if (!s.HasProfile) return Results.Json(new { ok = false, error = "Set up the retirement profile first" }, statusCode: 409);
            s.Schedule(TimeSpan.Zero);
            return Results.Json(new { ok = true });
        });
    }
}
