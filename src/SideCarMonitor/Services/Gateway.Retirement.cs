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

    /// <summary>Owner and tax type of each Stocks portfolio as the plan sees it (for a badge in Stocks): linked ones from the
    /// profile, unlinked ones guessed from the name. No values.</summary>
    private static JsonArray PortfolioOwners(RetirementService s)
    {
        var profile = s.Profile;
        return new JsonArray(s.Portfolios().Select(p =>
        {
            var taxType = p.Link?.TaxType ?? p.Guess;
            var owner = AccountOwners.Normalize(p.Link?.Owner ?? AccountOwners.Default(taxType, profile.Married), taxType, profile.Married);
            return (JsonNode)new JsonObject
            {
                ["portfolioId"] = p.Id, ["name"] = p.Name, ["taxType"] = taxType, ["taxTypeLabel"] = TaxTypes.Label(taxType),
                ["owner"] = AccountOwners.Id(owner), ["ownerLabel"] = AccountOwners.Label(owner, profile), ["linked"] = p.Link is not null, ["included"] = p.Link?.Include ?? true,
            };
        }).ToArray());
    }

    private void MapRetirement(WebApplication app)
    {
        // Owner and tax type per portfolio only (small; for the Stocks UI's badges).
        app.MapGet("/api/retirement/accounts", () =>
            Retirement is not { } s ? Results.Json(new { available = false }, statusCode: 404)
                : Results.Text(new JsonObject { ["available"] = true, ["accounts"] = PortfolioOwners(s) }.ToJsonString(), "application/json"));

        // Reads a my Social Security statement: {attachments: [ids], person: 0|1} (pictures already uploaded to
        // /api/attachments; a PDF is rendered to page pictures on the device). Live-only; returns the figures for the
        // device's review screen and saves nothing.
        app.MapPost("/api/retirement/ss-import", async (HttpRequest req) =>
        {
            if (Retirement is not { } s) return Results.Json(new { ok = false, error = "The retirement planner isn't available on the kiosk" }, statusCode: 404);
            JsonObject body;
            try { body = await JsonNode.ParseAsync(req.Body) as JsonObject ?? []; }
            catch (JsonException) { return Results.Json(new { ok = false, error = "That isn't JSON" }, statusCode: 400); }
            var ids = (body["attachments"] as JsonArray ?? []).Select(n => n is JsonValue v && v.TryGetValue<string>(out var x) ? x.Trim() : "").Where(Attachments.IsValidId).Take(8).ToList();
            if (ids.Count == 0) return Results.Json(new { ok = false, error = "No pictures sent" }, statusCode: 400);
            if (StocksVision?.Invoke() is not { } vision) return Results.Json(new { ok = false, error = "Reading the statement needs the assistant set up on the kiosk" }, statusCode: 503);
            var person = (body["person"] as JsonValue)?.TryGetValue<int>(out var pi) == true && pi == 1 ? 1 : 0;
            var prof = s.Profile;
            var who = person == 1 ? prof.Spouse : prof.Primary;
            var birthYear = who?.BirthDate?.Year ?? DateTime.Today.Year - 60;
            var replies = new List<string>();
            var warnings = new List<string>();
            foreach (var id in ids)
            {
                if (Attachments.Load(id) is not { } a) { warnings.Add("A picture was missing on the kiosk; send it again."); continue; }
                try { replies.Add(await vision.PromptAsync(a.Data, a.Mime, SsImport.VisionPrompt)); }
                catch (Exception ex) { warnings.Add("A page couldn't be read: " + ex.Message); }
            }
            var res = SsImport.Parse(replies, birthYear);
            res.Warnings.InsertRange(0, warnings);
            return Results.Text(JsonSerializer.Serialize(new { ok = true, person, result = res }, RetJson), "application/json");
        });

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
                // The accuracy score, checklist and assumed values (also inside results; here for a light read).
                ["accuracy"] = s.Results?.Accuracy is { } acc ? JsonSerializer.SerializeToNode(acc, RetJson) : null,
                ["report"] = RetirementReportJson() is { } rep ? JsonSerializer.SerializeToNode(rep) : null,
                ["accounts"] = PortfolioOwners(s),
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
                    ["defaultOwner"] = AccountOwners.Default(p.Guess, s.Profile.Married),
                    ["linked"] = p.Link is null ? null : new JsonObject { ["taxType"] = p.Link.TaxType, ["owner"] = p.Link.Owner, ["include"] = p.Link.Include },
                }).ToArray()),
                ["taxTypes"] = new JsonArray(TaxTypes.All.Select(t => (JsonNode)new JsonObject { ["id"] = t, ["label"] = TaxTypes.Label(t), ["allowsJoint"] = AccountOwners.AllowsJoint(t) }).ToArray()),
                ["owners"] = new JsonArray(new[] { 0, 1, 2 }.Select(o => (JsonNode)new JsonObject { ["id"] = o, ["key"] = AccountOwners.Id(o), ["label"] = AccountOwners.Label(o, s.Profile) }).ToArray()),
                ["jointNotAllowed"] = AccountOwners.JointNotAllowed,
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

        // Quick start: {married, birthYear, birthMonth, spouseBirthYear, spouseBirthMonth, retireAge, spouseRetireAge,
        // spending (null = typical), income, spouseIncome, device}. Through the outbox; input errors are 400 (not retried).
        app.MapPost("/api/retirement/quickstart", async (HttpRequest req) =>
        {
            if (Retirement is not { } s) return Results.Json(new { ok = false, error = "The retirement planner isn't available on the kiosk" }, statusCode: 404);
            JsonObject body;
            try { body = await JsonNode.ParseAsync(req.Body) as JsonObject ?? []; }
            catch (JsonException) { return Results.Json(new { ok = false, error = "That isn't JSON" }, statusCode: 400); }
            var device = ((body["device"] as JsonValue)?.TryGetValue<string>(out var d) == true ? d : req.Headers["X-SideCar-Device"].ToString()).ToLowerInvariant() == "desk" ? "desk" : "phone";
            try
            {
                var (ok, problems) = s.QuickStart(QuickStartInput.FromJson(body), device);
                return ok ? Results.Json(new { ok = true, problems, updated = s.Profile.Updated })
                    : Results.Json(new { ok = false, error = string.Join(" ", problems), problems }, statusCode: 400);
            }
            catch (IOException ex) { return Results.Json(new { ok = false, error = "The kiosk couldn't save it: " + ex.Message }, statusCode: 503); }
        });

        // An "Improve your plan" item: {item, action: skip|unskip|done|undone}. Through the outbox.
        app.MapPost("/api/retirement/improve", async (HttpRequest req) =>
        {
            if (Retirement is not { } s) return Results.Json(new { ok = false, error = "The retirement planner isn't available on the kiosk" }, statusCode: 404);
            if (!s.HasProfile) return Results.Json(new { ok = false, error = "Set up the retirement profile first" }, statusCode: 409);
            JsonObject body;
            try { body = await JsonNode.ParseAsync(req.Body) as JsonObject ?? []; }
            catch (JsonException) { return Results.Json(new { ok = false, error = "That isn't JSON" }, statusCode: 400); }
            var item = (body["item"] as JsonValue)?.TryGetValue<string>(out var it) == true ? it : "";
            var action = (body["action"] as JsonValue)?.TryGetValue<string>(out var ac) == true ? ac : "";
            var device = ((body["device"] as JsonValue)?.TryGetValue<string>(out var d) == true ? d : "").ToLowerInvariant() == "desk" ? "desk" : "phone";
            try
            {
                return s.MarkImprovement(item, action, device) ? Results.Json(new { ok = true })
                    : Results.Json(new { ok = false, error = "Unknown item or action" }, statusCode: 400);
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

        // "Get on track" → Make it my plan: {changes?, targetSuccess?, device}. Writes a lever's (or the balanced plan's)
        // changes into the profile and / or sets the target success rate, then recomputes. Through the outbox; refusals are 400.
        app.MapPost("/api/retirement/adopt", async (HttpRequest req) =>
        {
            if (Retirement is not { } s) return Results.Json(new { ok = false, error = "The retirement planner isn't available on the kiosk" }, statusCode: 404);
            if (!s.HasProfile) return Results.Json(new { ok = false, error = "Set up the retirement profile first" }, statusCode: 409);
            JsonObject body;
            try { body = await JsonNode.ParseAsync(req.Body) as JsonObject ?? []; }
            catch (JsonException) { return Results.Json(new { ok = false, error = "That isn't JSON" }, statusCode: 400); }
            var changes = body["changes"] is JsonObject c ? ScenarioChanges.FromJson(c) : null;
            double? target = (body["targetSuccess"] as JsonValue)?.TryGetValue<double>(out var t) == true && double.IsFinite(t) ? t : null;
            if ((changes is null || changes.IsEmpty) && target is null) return Results.Json(new { ok = false, error = "Nothing to change" }, statusCode: 400);
            var device = ((body["device"] as JsonValue)?.TryGetValue<string>(out var d) == true ? d : req.Headers["X-SideCar-Device"].ToString()).ToLowerInvariant() == "desk" ? "desk" : "phone";
            try
            {
                var error = s.Adopt(changes, target, device);
                return error is null ? Results.Json(new { ok = true, updated = s.Profile.Updated }) : Results.Json(new { ok = false, error }, statusCode: 400);
            }
            catch (IOException ex) { return Results.Json(new { ok = false, error = "The kiosk couldn't save it: " + ex.Message }, statusCode: 503); }
        });

        // The year-by-year budget: {action: seed|simple, replace?, device}. seed starts one from the typical template (its
        // first year equals today's spending numbers); simple goes back to the two numbers. Through the outbox; editing items
        // goes through POST /api/retirement/profile (profile.budget).
        app.MapPost("/api/retirement/budget", async (HttpRequest req) =>
        {
            if (Retirement is not { } s) return Results.Json(new { ok = false, error = "The retirement planner isn't available on the kiosk" }, statusCode: 404);
            if (!s.HasProfile) return Results.Json(new { ok = false, error = "Set up the retirement profile first" }, statusCode: 409);
            JsonObject body;
            try { body = await JsonNode.ParseAsync(req.Body) as JsonObject ?? []; }
            catch (JsonException) { return Results.Json(new { ok = false, error = "That isn't JSON" }, statusCode: 400); }
            var action = (body["action"] as JsonValue)?.TryGetValue<string>(out var a) == true ? a : "";
            var replace = (body["replace"] as JsonValue)?.TryGetValue<bool>(out var rp) == true && rp;
            var device = ((body["device"] as JsonValue)?.TryGetValue<string>(out var d) == true ? d : req.Headers["X-SideCar-Device"].ToString()).ToLowerInvariant() == "desk" ? "desk" : "phone";
            try
            {
                var error = s.SetBudgetMode(action, replace, device);
                return error is null ? Results.Json(new { ok = true, updated = s.Profile.Updated }) : Results.Json(new { ok = false, error }, statusCode: 400);
            }
            catch (IOException ex) { return Results.Json(new { ok = false, error = "The kiosk couldn't save it: " + ex.Message }, statusCode: 503); }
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
