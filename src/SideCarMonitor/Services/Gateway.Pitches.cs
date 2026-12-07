using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using SideCarTasks.Retirement;

namespace SideCarMonitor.Services;

/// <summary>
/// Account settings (options enabled + approval level, with the retirement profile's owner and tax type shown read-only),
/// the weekly stock pitch and the weekly options ideas for the phone and desk. Reads are the same JSON the kiosk's
/// Insights panels draw (masked for account totals); Run now is live; account settings go through the devices' outboxes
/// (Idempotency-Key). Nothing here trades: Workstream cards only record decisions.
/// </summary>
public sealed partial class Gateway
{
    public WeeklyPitch? Pitches { get; set; }
    public OptionsIdeas? OptionIdeas { get; set; }

    /// <summary>An account's settings and tags: optionsEnabled, optionsLevel (1-4), and from the retirement profile the
    /// owner and tax type (read-only here; tagged false = "Set in Retirement").</summary>
    internal static JsonObject AccountSettingsJson(StocksService.Portfolio p, RetirementService? retirement)
    {
        var link = retirement is { HasProfile: true } ? retirement.Profile.Accounts.FirstOrDefault(a => a.PortfolioId == p.Id) : null;
        var tax = link is null ? null : TaxTypes.Normalize(link.TaxType);
        return new JsonObject
        {
            ["optionsEnabled"] = p.Options, ["optionsLevel"] = p.Level,
            ["tagged"] = link is not null, ["taxType"] = tax, ["taxLabel"] = tax is null ? null : TaxTypes.Label(tax),
            ["owner"] = link is null ? null : WeeklyPitch.OwnerLabel(link.Owner),
            ["employerPlan"] = SideCarTasks.PitchRules.IsEmployerPlan(tax, p.Name),
        };
    }

    private void MapPitches(WebApplication app)
    {
        app.MapGet("/api/stocks/pitches", () => Pitches is { } wp ? Results.Json(wp.ToJson()) : Results.Json(new { enabled = false }));
        app.MapPost("/api/stocks/pitches/run", async (HttpRequest req) =>
        {
            if (Pitches is not { } wp) return Refuse("Weekly pitches aren't running on the kiosk", 404);
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            if (Str(b, "portfolio") is not { } id || !StocksService.IsValidPortfolioId(id)) return Refuse("Which portfolio?");
            return wp.RunNow(id) is { } why ? Refuse(why, 409) : Results.Json(new { ok = true, message = "Writing a pitch (a few minutes); it goes to Workstream." });
        });
        app.MapGet("/api/stocks/options-ideas", () => OptionIdeas is { } oi ? Results.Json(oi.ToJson()) : Results.Json(new { enabled = false }));
        app.MapPost("/api/stocks/options-ideas/run", () =>
            OptionIdeas is not { } oi ? Refuse("Options ideas aren't running on the kiosk", 404)
            : oi.RunNow() is { } why ? Refuse(why, 409) : Results.Json(new { ok = true, message = "Building this week's options ideas; they go to Workstream." }));
        app.MapGet("/api/stocks/portfolios/{id}/settings", (string id) =>
            Stocks?.Find(id) is { } p ? Results.Json(AccountSettingsJson(p, Retirement)) : Refuse("That portfolio doesn't exist", 404));
        app.MapPost("/api/stocks/portfolios/{id}/settings", async (string id, HttpRequest req) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            bool? enabled = b["optionsEnabled"] is JsonValue ev && ev.TryGetValue<bool>(out var e) ? e : null;
            int? level = b["optionsLevel"] is JsonValue lv && (lv.TryGetValue<int>(out var l) || (lv.TryGetValue<double>(out var ld) && (l = (int)ld) == ld)) ? l : null;
            if (s.SetAccountSettings(id, enabled, level) is { } why) return Refuse(why, why.Contains("exist") ? 404 : 400);
            return Results.Json(new { ok = true, settings = s.Find(id) is { } p ? AccountSettingsJson(p, Retirement) : null });
        });
    }
}
