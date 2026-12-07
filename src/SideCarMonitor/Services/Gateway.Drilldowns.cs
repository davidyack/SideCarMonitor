using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace SideCarMonitor.Services;

/// <summary>
/// The Stocks drill-downs for the phone and desk (<see cref="StocksDrilldowns"/>; the kiosk calls the same code
/// in-process). GETs return a drill-down document (cached by the devices' read caches); POSTs are actions: research,
/// Send to Workstream, the user-tapped reminders, realized gains, risk tolerance, cost basis. Devices send them live
/// (with an Idempotency-Key, so a retried request replays the first answer); refusals are 4xx {ok: false, error}.
/// </summary>
public sealed partial class Gateway
{
    /// <summary>The drill-downs (null when stocks is off).</summary>
    public StocksDrilldowns? Drilldowns { get; set; }

    private static IResult DrillResult(StocksDrilldowns.Answer a) => Results.Json(a.Body, statusCode: a.Status);

    private void MapDrilldowns(WebApplication app)
    {
        async Task<IResult> Get(HttpRequest req) =>
            Drilldowns is not { } d ? Refuse("Stocks is turned off on the kiosk", 404) : DrillResult(await d.GetAsync(req.Path.Value + req.QueryString.Value));

        async Task<IResult> Post(HttpRequest req)
        {
            if (Drilldowns is not { } d) return Refuse("Stocks is turned off on the kiosk", 404);
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            var header = req.Headers["X-SideCar-Device"].ToString();
            var device = Str(b, "device") ?? (header.Length > 0 ? header : "phone");
            return DrillResult(await d.PostAsync(req.Path.Value ?? "", b, device is "desk" or "phone" ? device : "phone"));
        }

        app.MapGet("/api/stocks/scenarios/{symbol}", (string symbol, HttpRequest req) => Get(req));
        app.MapPost("/api/stocks/scenarios/{symbol}/research", (string symbol, HttpRequest req) => Post(req));
        app.MapPost("/api/stocks/scenarios/{symbol}/send", (string symbol, HttpRequest req) => Post(req));
        app.MapGet("/api/stocks/ladder", (HttpRequest req) => Get(req));
        app.MapPost("/api/stocks/ladder/send", (HttpRequest req) => Post(req));
        app.MapPost("/api/stocks/ladder/roll", (HttpRequest req) => Post(req));
        app.MapGet("/api/stocks/taxharvest", (HttpRequest req) => Get(req));
        app.MapPost("/api/stocks/taxharvest/send", (HttpRequest req) => Post(req));
        app.MapPost("/api/stocks/taxharvest/realized", (HttpRequest req) => Post(req));
        app.MapPost("/api/stocks/taxharvest/buyback", (HttpRequest req) => Post(req));
        app.MapGet("/api/stocks/risk", (HttpRequest req) => Get(req));
        app.MapPost("/api/stocks/risk/tolerance", (HttpRequest req) => Post(req));
        app.MapGet("/api/stocks/basis", (HttpRequest req) => Get(req));
        app.MapPost("/api/stocks/basis/set", (HttpRequest req) => Post(req));
        // The weekly pitch's contenders: risk vs reward per name, Research (scn- analyst) and "Pitch this instead".
        app.MapGet("/api/stocks/pitches/{id}/contender/{symbol}", (string id, string symbol, HttpRequest req) => Get(req));
        app.MapPost("/api/stocks/pitches/{id}/contender/{symbol}/research", (string id, string symbol, HttpRequest req) => Post(req));
        app.MapPost("/api/stocks/pitches/{id}/contender/{symbol}/send", (string id, string symbol, HttpRequest req) => Post(req));
    }
}
