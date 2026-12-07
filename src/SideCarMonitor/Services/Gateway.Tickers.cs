using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// Tap-a-ticker for the phone and desk: <c>GET /api/stocks/symbols</c> (the symbols written bare that count as tickers:
/// held, monitored, pitched / watched, the funds SectorMap knows, the market strip) and <c>GET /api/stocks/brief/{symbol}</c>
/// (the info card; see <see cref="TickerBriefs"/>; "Not found" is <c>{ok: false, error}</c> with 200 so the devices'
/// read caches keep it as an answer). Read-only market data; never an account or portfolio total.
/// </summary>
public sealed partial class Gateway
{
    public TickerBriefs? Tickers { get; set; }

    private void MapTickers(WebApplication app)
    {
        app.MapGet("/api/stocks/symbols", () =>
            Tickers is { } t ? Results.Json(new { symbols = t.KnownSymbols() }) : Results.Json(new { symbols = Array.Empty<string>(), off = true }));

        app.MapGet("/api/stocks/brief/{symbol}", async (string symbol, CancellationToken ct) =>
        {
            if (Stocks is null || Tickers is not { } t) return Refuse("Stocks is turned off on the kiosk", 404);
            symbol = StockMath.NormalizeSymbol(Unescape(symbol)).TrimStart('$');
            if (!StockImportReview.IsValidSymbol(symbol)) return Refuse("That symbol isn't valid");
            return Results.Json(await t.BriefAsync(symbol, ct));
        });
    }
}
