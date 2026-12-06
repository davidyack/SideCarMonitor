using System.Text.Json;
using System.Text.Json.Nodes;
using SideCarMonitor.Models;

namespace SideCarMonitor.Services;

/// <summary>
/// The headless check behind <c>--insights-test &lt;out.json&gt;</c>: reads the real portfolios READ-ONLY (nothing is
/// saved: no portfolios, caches or insights file), makes the Insights tab's read-only Tradier calls and computes every
/// panel except the story. The report holds structure and percentages only: no dollar amounts at all (so no account
/// totals), no portfolio names, no token.
/// </summary>
public static class InsightsCheck
{
    /// <summary>Field names (keys only, no values) of Tradier's fundamentals for one symbol, to check what the tables carry.</summary>
    public static async Task<JsonObject> KeysAsync(string symbol)
    {
        var t = new Tradier();
        var report = new JsonObject();
        foreach (var kind in new[] { "company", "ratios", "statistics" })
        {
            try
            {
                var root = await t.FundamentalsAsync(kind, symbol);
                var tables = new JsonObject();
                foreach (var set in Tradier.Items(root))
                    foreach (var r in Tradier.Items(set?["results"]))
                        if (r?["tables"] is JsonObject tb)
                            foreach (var (name, node) in tb)
                            {
                                var keys = new List<string>();
                                void Walk(JsonNode? n, string path, int depth)
                                {
                                    if (depth > 3 || keys.Count > 120) return;
                                    switch (n)
                                    {
                                        case JsonObject o: foreach (var (k, c) in o) Walk(c, path.Length == 0 ? k : path + "." + k, depth + 1); break;
                                        case JsonArray a: if (a.Count > 0) Walk(a[0], path + "[]", depth + 1); break;
                                        default: keys.Add(path + ":" + (n?.GetValueKind().ToString() ?? "null")); break;
                                    }
                                }
                                Walk(node, "", 0);
                                if (keys.Any(k => !k.EndsWith(":null", StringComparison.Ordinal))) tables[name] = string.Join(",", keys.Distinct());
                            }
                report[kind] = tables;
            }
            catch (Exception ex) { report[kind] = ex.GetType().Name; }
        }
        return report;
    }

    public static async Task<JsonObject> RunAsync()
    {
        var report = new JsonObject { ["at"] = DateTime.Now.ToString("o") };
        var settings = new StocksSettings();
        var stocks = new StocksService(settings) { ReadOnly = true };
        report["hasToken"] = stocks.HasToken;
        report["portfolios"] = stocks.Portfolios.Count;
        report["holdings"] = stocks.Portfolios.Sum(p => p.Holdings.Count);
        var started = DateTime.Now;
        try { await stocks.RefreshAsync(force: true); } catch (Exception ex) { report["refreshError"] = ex.GetType().Name; }
        var insights = new StocksInsights(stocks, settings) { ReadOnly = true };
        try { await insights.TickAsync(fundamentalsPerTick: 500); } catch (Exception ex) { report["tickError"] = ex.GetType().Name + ": " + ex.Message; }
        report["secondsForData"] = Math.Round((DateTime.Now - started).TotalSeconds, 1);
        var v = insights.Build(force: true);

        report["market"] = new JsonObject
        {
            ["asOf"] = v.Market.AsOf?.ToString("o"),
            ["items"] = new JsonArray(v.Market.Items.Select(i => (JsonNode)new JsonObject
            {
                ["symbol"] = i.Symbol, ["label"] = i.Label, ["last"] = i.Last, ["changePct"] = i.ChangePct, ["value"] = i.Value, ["changeBps"] = i.ChangeBps,
            }).ToArray()),
            ["portfolioPct"] = v.Market.PortfolioPct, ["spyPct"] = v.Market.SpyPct, ["vsSpyPts"] = v.Market.VsSpyPts, ["verdict"] = v.Market.Verdict,
        };
        report["attribution"] = new JsonArray(v.Attribution.Select(a => (JsonNode)new JsonObject
        {
            ["period"] = a.Period, ["portfolioPct"] = a.PortfolioPct,
            ["contributors"] = new JsonArray(a.Contributors.Select(c => (JsonNode)$"{c.Symbol} {c.Points:+0.000;-0.000} pts ({c.ChangePct:+0.00;-0.00}%, w {c.Weight:0.0}%)").ToArray()),
            ["detractors"] = new JsonArray(a.Detractors.Select(c => (JsonNode)$"{c.Symbol} {c.Points:+0.000;-0.000} pts ({c.ChangePct:+0.00;-0.00}%, w {c.Weight:0.0}%)").ToArray()),
        }).ToArray());
        var e = v.Exposure;
        report["exposure"] = new JsonObject
        {
            ["sectors"] = new JsonArray(e.Sectors.Select(s => (JsonNode)$"{s.Name} {s.Weight:0.0}%").ToArray()),
            ["top5Weight"] = e.Top5Weight, ["top5"] = new JsonArray(e.Top5.Select(s => (JsonNode)s).ToArray()),
            ["beta"] = e.Beta, ["volatility"] = e.Volatility, ["drawdownPct"] = e.DrawdownPct, ["highDate"] = e.HighDate?.ToString("yyyy-MM-dd"),
            ["clusters"] = new JsonArray(e.Clusters.Select(c => (JsonNode)$"{c.Label}: {string.Join(", ", c.Symbols)} = {c.Weight:0.0}% (corr {c.Correlation:0.00})").ToArray()),
            ["cashPct"] = e.CashPct, ["fixedPct"] = e.FixedPct, ["sectorsKnown"] = e.SectorsKnown, ["stocks"] = e.Stocks,
        };
        report["income"] = new JsonObject
        {
            ["ttmYieldPct"] = v.Income.TtmYieldPct, ["forwardYieldPct"] = v.Income.ForwardYieldPct, ["covered"] = v.Income.Covered, ["stocks"] = v.Income.Stocks,
            ["upcoming"] = new JsonArray(v.Income.Upcoming.Select(i => (JsonNode)$"{i.Date:yyyy-MM-dd} {i.Symbol} {i.Kind}{(i.Estimated ? " (est.)" : "")}").ToArray()),
        };
        report["calendar"] = new JsonArray(v.Calendar.Select(c => (JsonNode)$"{c.Date:yyyy-MM-dd} {c.Kind}: {(c.Kind == "maturity" ? c.Symbol : c.Text)}").ToArray());
        report["performance"] = new JsonArray(v.Performance.Rows.Select((r, i) => (JsonNode)$"{(r.Id is null ? r.Name : $"account {i}")}: today {r.Today} mtd {r.Mtd} ytd {r.Ytd} 1y {r.Y1} dd {r.DrawdownPct}")
            .Append(v.Performance.Spy is { } s ? $"SPY: today {s.Today} mtd {s.Mtd} ytd {s.Ytd} 1y {s.Y1} dd {s.DrawdownPct}" : "SPY: none").ToArray());
        report["story"] = v.Story.Status;
        var accounts = new JsonArray();
        foreach (var p in stocks.Portfolios)
        {
            var a = insights.ForPortfolio(p.Id);
            if (a is null) continue;
            accounts.Add(new JsonObject
            {
                ["assetClasses"] = new JsonArray(a.AssetClasses.Select(x => (JsonNode)$"{x.Name} {x.Weight:0.0}%").ToArray()),
                ["sectors"] = a.Sectors.Count, ["yieldPct"] = a.Income.YieldPct,
                ["withIncome"] = a.Income.Holdings.Count(h => h.Annual is not null), ["withNextEx"] = a.Income.Holdings.Count(h => h.NextExDate is not null),
                ["ladder"] = new JsonArray(a.Ladder.Select(r => (JsonNode)$"{r.Bucket}: {r.Holdings.Count} at {r.AverageRate}%").ToArray()),
                ["vsSpy"] = $"today {a.Performance.Today} vs {a.Spy.Today}; ytd {a.Performance.Ytd} vs {a.Spy.Ytd}", ["beta"] = a.Beta, ["volatility"] = a.Volatility,
            });
        }
        report["accounts"] = accounts;
        var first = stocks.Portfolios.SelectMany(p => p.Holdings).FirstOrDefault(h => !h.IsManual)?.Symbol;
        var stats = new JsonObject();
        foreach (var sym in new[] { first, "SPY", "MSFT" }.OfType<string>().Distinct())
        {
            var st = await insights.StatsAsync(sym);
            stats[sym] = JsonSerializer.SerializeToNode(st with { }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        }
        report["stats"] = stats;
        return report;
    }
}
