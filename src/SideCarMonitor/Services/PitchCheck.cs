using System.Text.Json;
using System.Text.Json.Nodes;
using SideCarMonitor.Models;

namespace SideCarMonitor.Services;

/// <summary>
/// Headless checks behind <c>--pitch-test &lt;out.json&gt; [SYMBOL]</c> and <c>--options-test &lt;out.json&gt; [SYMBOL]</c>:
/// the weekly pitch's and options ideas' quant against the real portfolios, READ-ONLY (nothing saved, no agent turn, no
/// Workstream). Accounts appear as "account N"; the report has percentages, per-share prices, strikes and symbols only.
/// </summary>
public static class PitchCheck
{
    private static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static async Task<(StocksService Stocks, StocksInsights Insights, RetirementService Retirement, StocksSettings Settings)> SetupAsync(JsonObject report)
    {
        var settings = new StocksSettings();
        var stocks = new StocksService(settings) { ReadOnly = true };
        try { await stocks.RefreshAsync(force: true); } catch (Exception ex) { report["refreshError"] = ex.GetType().Name; }
        var retirement = new RetirementService(null);
        var insights = new StocksInsights(stocks, settings) { ReadOnly = true, Retirement = () => retirement };
        try { await insights.TickAsync(fundamentalsPerTick: 500); } catch (Exception ex) { report["tickError"] = ex.GetType().Name; }
        insights.Build(force: true);
        return (stocks, insights, retirement, settings);
    }

    public static async Task<JsonObject> PitchAsync(string? symbol)
    {
        var report = new JsonObject { ["at"] = DateTime.Now.ToString("o") };
        var (stocks, insights, retirement, settings) = await SetupAsync(report);
        var wp = new WeeklyPitch(stocks, insights, settings) { ReadOnly = true, Retirement = () => retirement };
        var accounts = wp.Accounts();
        var list = new JsonArray();
        var n = 0;
        foreach (var a in accounts)
        {
            n++;
            var o = new JsonObject { ["account"] = $"account {n}", ["eligibility"] = a.Eligibility.ToString(), ["taxType"] = a.TaxType ?? "untagged", ["owner"] = WeeklyPitch.OwnerLabel(a.Owner) };
            if (symbol is { Length: > 0 } && a.Eligibility is SideCarTasks.PitchEligibility.Eligible or SideCarTasks.PitchEligibility.NeedsTag) // untagged: checked as if taxable, never pitched
                o["check"] = JsonSerializer.SerializeToNode(await wp.CheckAsync(a.Id, symbol), Camel);
            list.Add(o);
        }
        report["accounts"] = list;
        return report;
    }

    public static async Task<JsonObject> OptionsAsync(string? symbol)
    {
        var report = new JsonObject { ["at"] = DateTime.Now.ToString("o") };
        var (stocks, insights, retirement, settings) = await SetupAsync(report);
        var oi = new OptionsIdeas(stocks, insights, settings) { ReadOnly = true, Retirement = () => retirement };
        report["enabledAccounts"] = oi.EnabledAccounts().Count;
        if (symbol is { Length: > 0 }) report["probe"] = JsonSerializer.SerializeToNode(await oi.ProbeAsync(symbol), Camel);
        var built = await oi.BuildAllAsync(DateOnly.FromDateTime(DateTime.Today));
        var ids = oi.EnabledAccounts().Select((a, i) => (a.Id, i)).ToDictionary(x => x.Id, x => $"account {x.i + 1}");
        report["candidates"] = new JsonArray(built.OrderByDescending(b => b.Idea.Score).Select(b => (JsonNode)(
            $"{ids.GetValueOrDefault(b.Account.Id)} {b.Idea.Strategy} {b.Idea.Symbol} {b.Idea.Expiration:yyyy-MM-dd} " +
            string.Join(" / ", b.Idea.Legs.Where(l => l.Type != "stock").Select(l => $"{(l.Quantity < 0 ? "S" : "B")} {l.Strike:0.##}{l.Type[0]} @{l.Premium:0.00}")) +
            $" · POP {b.Idea.Metrics.Pop:0}% · ann {b.Idea.Metrics.AnnualizedPct?.ToString("0") ?? "-"}% · collateral {b.Idea.CollateralPctOfAccount:0.#}% · IV rank {b.IvRank?.ToString("0") ?? "building"} · score {b.Idea.Score:0.#}")).ToArray());
        return report;
    }
}
