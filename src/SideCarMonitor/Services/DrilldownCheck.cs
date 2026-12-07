using System.Text.Json.Nodes;
using SideCarMonitor.Models;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// The headless check behind <c>--scenarios-test &lt;out.json&gt; [SYMBOL]</c>: the drill-downs against the real
/// portfolios, READ-ONLY (nothing saved, no agent turn, no Workstream, no reminders). The report holds percentages,
/// per-share prices, years and counts only: no dollar amounts (so no account totals), no portfolio names, no token.
/// </summary>
public static class DrilldownCheck
{
    public static async Task<JsonObject> RunAsync(string? symbol)
    {
        var report = new JsonObject { ["at"] = DateTime.Now.ToString("o") };
        var settings = new StocksSettings();
        var stocks = new StocksService(settings) { ReadOnly = true };
        try { await stocks.RefreshAsync(force: true); } catch (Exception ex) { report["refreshError"] = ex.GetType().Name; }
        var retirement = new RetirementService(null);
        var insights = new StocksInsights(stocks, settings) { ReadOnly = true, Retirement = () => retirement };
        try { await insights.TickAsync(fundamentalsPerTick: 500); } catch (Exception ex) { report["tickError"] = ex.GetType().Name; }
        var drill = new StocksDrilldowns(stocks, insights, settings) { ReadOnly = true, Retirement = () => retirement };
        var v = insights.Build(force: true);

        // Risk.
        if (v.Risk is { } r)
            report["risk"] = new JsonObject
            {
                ["volPct"] = r.Vol, ["beta"] = r.Beta, ["equityEquivalentPct"] = r.EquityEquivalentPct, ["nominalStockPct"] = r.NominalStockPct,
                ["var95Pct"] = r.Var95, ["cvar95Pct"] = r.Cvar95, ["effectiveBets"] = r.EffectiveBets, ["diversification"] = r.Diversification,
                ["target"] = $"{r.Target.Low}-{r.Target.High}% ({r.Target.Source})", ["lens"] = r.Lens, ["observations"] = r.Observations, ["shrinkage"] = r.Shrinkage,
                ["top5"] = new JsonArray(r.Top.Take(5).Select(p => (JsonNode)$"{p.Symbol}: weight {p.Weight:0.0}% → risk {p.RiskShare:0.0}% (vol {p.Vol:0}%, beta {p.Beta:0.00})").ToArray()),
                ["groups"] = new JsonArray(r.Groups.Select(g => (JsonNode)$"{g.Name}: {g.Weight:0.0}% money / {g.RiskShare:0.0}% risk").ToArray()),
                ["excluded"] = r.Excluded.Count, ["proxies"] = r.Proxies.Count,
            };
        if (v.Concerns is { } cs)
            report["concerns"] = new JsonArray(cs.Items.Where(c => c.Category is "risk" or "allocation" or "ladder" or "tax" || c.Drills is { Count: > 0 })
                .Select(c => (JsonNode)$"[{c.Severity}] {c.Category}: {Money(c.Title)} → {string.Join(", ", (c.Drills ?? []).Select(d => d.Label))}").ToArray());

        // Scenarios for one symbol.
        if (symbol is { Length: > 0 })
        {
            var held = stocks.Portfolios.SelectMany(p => p.Holdings).Any(h => h.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase));
            report["scenarioHeld"] = held;
            if (held && await drill.ScenariosForAgentAsync(symbol) is { } agentView)
            {
                var node = System.Text.Json.JsonSerializer.SerializeToNode(agentView, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }) as JsonObject;
                if (node is not null)
                {
                    // Keep only percentages and per-share prices.
                    foreach (var a in node["actions"] as JsonArray ?? [])
                        if (a is JsonObject o)
                            foreach (var k in new[] { "cashMoved", "realizedGain", "estimatedTax", "taxNote", "incomeChangePerYear", "var95", "newShares" }) o.Remove(k);
                    node.Remove("analyst");
                    report["scenarios"] = node;
                }
            }
        }

        // Ladder.
        var ladder = await drill.GetAsync("/api/stocks/ladder");
        if (ladder.Status == 200)
        {
            var doc = ladder.Body;
            var data = doc["blocks"] as JsonArray ?? [];
            var years = data.OfType<JsonObject>().FirstOrDefault(b => b["title"]?.ToString() == "Today's ladder by year");
            var total = (years?["items"] as JsonArray ?? []).Sum(i => i?["a"]?.GetValue<double>() ?? 0);
            report["ladder"] = new JsonObject
            {
                ["years"] = new JsonArray((years?["items"] as JsonArray ?? []).Select(i => (JsonNode)$"{i?["label"]}: {(total > 0 ? (i?["a"]?.GetValue<double>() ?? 0) / total * 100 : 0):0}% {i?["note"]}").ToArray()),
                ["recommendation"] = (data.OfType<JsonObject>().FirstOrDefault(b => b["title"]?.ToString() == "My recommendation")?["items"] as JsonArray)?.FirstOrDefault()?["title"]?.ToString(),
                ["curve"] = data.OfType<JsonObject>().FirstOrDefault(b => b["title"]?.ToString() == "Current rates by rung (estimate)")?["note"]?.ToString(),
                ["rates"] = new JsonArray((data.OfType<JsonObject>().FirstOrDefault(b => b["title"]?.ToString() == "Current rates by rung (estimate)")?["rows"] as JsonArray ?? [])
                    .Select(rw => (JsonNode)string.Join(" ", (rw?["cells"] as JsonArray ?? []).Select(c => c?.ToString()))).ToArray()),
                ["targets"] = new JsonArray((data.OfType<JsonObject>().FirstOrDefault(b => b["type"]?.ToString() == "choices")?["items"] as JsonArray ?? []).Select(i => (JsonNode)(i?["id"]?.ToString() ?? "")).ToArray()),
                ["cds"] = stocks.Portfolios.SelectMany(p => p.Holdings).Count(h => h.KindOrStock == HoldingKinds.Fixed && h.Maturity is not null),
            };
        }
        else report["ladder"] = ladder.Body["error"]?.ToString();

        // Year-end tax.
        var h = drill.Harvest();
        report["taxHarvest"] = new JsonObject
        {
            ["needsTagging"] = h.NeedsTagging, ["taxableAccounts"] = h.TaxableAccounts.Count, ["candidates"] = h.Candidates.Count,
            ["candidateTerms"] = new JsonArray(h.Candidates.Select(c => (JsonNode)$"{c.Symbol} {c.Term}, replace {c.Replacement} ({c.TrackingRisk}), wash flags {c.WashFlags.Count}").ToArray()),
            ["gainCandidates"] = h.Gains.Count, ["recommended"] = h.Recommended, ["headline"] = h.Headline, ["checklist"] = h.Checklist.Count, ["daysLeft"] = h.DaysLeft,
            ["profileAccountsTagged"] = retirement.HasProfile ? retirement.Profile.Accounts.Count : 0,
        };

        // Missing basis and coupon frequencies.
        report["missingBasis"] = stocks.Portfolios.SelectMany(p => p.Holdings).Count(x => x.KindOrStock is HoldingKinds.Stock or HoldingKinds.Other && x.CostPerShare is null && x.Shares > 0);
        report["couponFrequencies"] = new JsonArray(stocks.Portfolios.SelectMany(p => p.Holdings).Where(x => x.KindOrStock == HoldingKinds.Fixed)
            .GroupBy(x => CouponFrequency.Effective(x.CouponFrequency, x.Maturity)).Select(g => (JsonNode)$"{g.Key}: {g.Count()}").ToArray());
        return report;
    }

    private static string Money(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"-?\$\s?[\d.,]+\s?[KMB]?", "$…");
}
