using System.Text.Json.Nodes;
using SideCarMonitor.Models;

namespace SideCarMonitor.Services;

/// <summary>
/// The headless check behind <c>--rating-test &lt;out.json&gt; [SYMBOL ...]</c>: the SideCar Rating of the given symbols
/// (default NVDA, MSFT, XOM, KO, SPY) from SEC filings and Tradier prices, READ-ONLY (nothing saved, no agent turn). The
/// report has ratings, scores, grades and each measure vs its peers: market figures only, never portfolios or the token.
/// </summary>
public static class RatingCheck
{
    public static async Task<JsonObject> RunAsync(IReadOnlyList<string> symbols)
    {
        var report = new JsonObject { ["at"] = DateTime.Now.ToString("o") };
        var settings = new StocksSettings();
        var stocks = new StocksService(settings) { ReadOnly = true };
        try { await stocks.RefreshAsync(force: true); } catch (Exception ex) { report["refreshError"] = ex.GetType().Name; }
        var insights = new StocksInsights(stocks, settings) { ReadOnly = true };
        var ratings = new StockRatings(stocks, new SecEdgar(), insights) { ReadOnly = true };
        var list = new JsonArray();
        foreach (var sym in symbols.Count > 0 ? symbols : ["NVDA", "MSFT", "XOM", "KO", "SPY"])
        {
            var started = DateTime.Now;
            var o = new JsonObject { ["symbol"] = sym };
            try
            {
                if (await ratings.RateAsync(sym, force: true) is not { } r) { o["result"] = "doesn't quote"; list.Add(o); continue; }
                o["rating"] = r.Result.Rating;
                o["score"] = r.Result.Score;
                o["why"] = r.Result.Why;
                o["reason"] = r.Result.Reason;
                o["basis"] = r.Result.Basis;
                o["sector"] = r.Result.Sector;
                o["sectorSource"] = r.Extras.SectorSource;
                o["fiscalYear"] = r.Extras.FiscalYear;
                o["factors"] = new JsonArray(r.Result.Factors.Select(f => (JsonNode)($"{f.Name} {f.Grade ?? "--"} ({f.Score?.ToString("0") ?? "-"}): " +
                    string.Join("; ", f.Metrics.Select(m => $"{m.Label} {m.Text} vs {m.PeerText ?? "?"} → {m.Score?.ToString("0") ?? "-"}")))).ToArray());
            }
            catch (Exception ex) { o["error"] = ex.GetType().Name + ": " + ex.Message; }
            try { o["sec"] = await ratings.DiagnoseAsync(sym); } catch (Exception ex) { o["secError"] = ex.GetType().Name; }
            o["seconds"] = Math.Round((DateTime.Now - started).TotalSeconds, 1);
            list.Add(o);
        }
        report["ratings"] = list;
        return report;
    }
}
