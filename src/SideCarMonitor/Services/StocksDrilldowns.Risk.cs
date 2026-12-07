using System.Globalization;
using System.Text.Json.Nodes;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>Risk, position by position (also the Insights panel) and the missing-cost-basis list.</summary>
public sealed partial class StocksDrilldowns
{
    /// <summary>The risk panel's blocks (Insights shows them inline; the drill-down adds actions).</summary>
    public JsonArray RiskBlocks(bool full = false)
    {
        var v = _insights.Build().Risk;
        var b = new JsonArray();
        if (v is null || v.Vol <= 0)
        {
            b.Add(Text(null, "Not enough daily price history yet to measure risk (needs about 3 months).", "muted"));
            return b;
        }
        var t = v.Target;
        var tone = v.Vol < t.Low ? "warn" : v.Vol > t.High ? "down" : "up";
        b.Add(Stats(null,
            Stat("Volatility", $"{v.Vol:0.0}% vs {t.Low:0.#}–{t.High:0.#}%", tone),
            Stat("Beta to S&P", v.Beta.ToString("0.00", Us)),
            Stat("Equity-equivalent", $"{v.EquityEquivalentPct:0}% (stocks {v.NominalStockPct:0}%)"),
            Stat("1-yr 95% VaR · CVaR", $"{v.Var95:0}% · {v.Cvar95:0}%"),
            Stat("Effective bets", v.EffectiveBets.ToString("0.#", Us)),
            Stat("Diversification ratio", v.Diversification.ToString("0.00", Us))));
        b.Add(Text(null, v.Lens + (v.Vol < t.Low ? $" Portfolio volatility {v.Vol:0.0}% is below the {t.Low:0.#}–{t.High:0.#}% target: room to take more risk, efficiently (broad equity)." :
            v.Vol > t.High ? $" Portfolio volatility {v.Vol:0.0}% is above the {t.Low:0.#}–{t.High:0.#}% target." : $" Volatility {v.Vol:0.0}% is inside the {t.Low:0.#}–{t.High:0.#}% target."), null, "Target: " + t.Label));
        var hogs = v.Top.Where(p => p.RiskShare >= 8 && p.RiskShare >= 2 * Math.Max(0.1, p.Weight)).ToList();
        if (hogs.FirstOrDefault() is { } h0)
            b.Add(Text(null, $"{h0.Symbol} is {h0.Weight:0.#}% of the money but {h0.RiskShare:0.#}% of the risk.", "warn"));
        b.Add(Table("Top risk contributors", ["Holding", "Weight", "Share of risk", "× weight", "Volatility", "Beta", "Equity-eq.", "1-yr max DD"],
            v.Top.Take(full ? 12 : 8).Select(p => Row([p.Symbol + (p.ProxyFor is { } px ? $" (via {px})" : ""), P(p.Weight), P(p.RiskShare), p.Weight > 0 ? (p.RiskShare / p.Weight).ToString("0.0", Us) + "×" : "—",
                P(p.Vol, "0"), p.Beta?.ToString("0.00", Us) ?? "—", P(p.EquityEquivalent), P(p.MaxDrawdown, "0")],
                hogs.Contains(p) ? "warn" : null, false, Drill("Scenarios", $"/api/stocks/scenarios/{Uri.EscapeDataString(p.Symbol)}")))));
        b.Add(Bars("By asset class: money vs risk", v.Groups.Select(g => Bar(g.Name, g.Weight, P(g.Weight), g.RiskShare, P(g.RiskShare))), ["Money", "Risk"]));
        if (v.Clusters.Count > 0)
            b.Add(Bars("Correlated clusters: money vs risk", v.Clusters.Take(5).Select(g => Bar(g.Name, g.Weight, P(g.Weight), g.RiskShare, P(g.RiskShare), g.RiskShare >= 1.75 * Math.Max(0.1, g.Weight) ? "warn" : null)), ["Money", "Risk"]));
        if (full || t.Source != "plan")
            b.Add(Choices(t.Source == "plan" ? "Risk tolerance (used only without a retirement plan)" : "Your risk tolerance", "tolerance",
                RiskBudget.Tolerances.Select(x => (x.Id, $"{x.Label} {x.Low:0}–{x.High:0}%", x.Id == v.Tolerance)), post: "/api/stocks/risk/tolerance"));
        b.Add(Text(null, $"From {v.Observations} days of daily returns (1 year), covariance shrunk toward constant correlation (Ledoit-Wolf, intensity {v.Shrinkage:0.00}); cash and CDs count as zero volatility; VaR / CVaR are parametric." +
            (v.Proxies.Count > 0 ? " Measured through a proxy ETF: " + string.Join(", ", v.Proxies) + "." : "") +
            (v.Excluded.Count > 0 ? " Left out (too little history): " + string.Join(", ", v.Excluded) + "." : ""), "muted"));
        return b;
    }

    private StocksDrilldowns.Answer RiskDoc()
    {
        var doc = Doc("risk", "Risk, position by position", "Weight vs share of risk, beta-adjusted exposure and the target band", "/api/stocks/risk");
        doc["blocks"] = RiskBlocks(full: true);
        var v = _insights.Build().Risk;
        if (v is { Vol: > 0 })
            Actions(doc).Add(Ask("Ask", $"About my portfolio risk: volatility {v.Vol:0.0}% vs a {v.Target.Low:0.#}–{v.Target.High:0.#}% target, beta {v.Beta:0.00}, equity-equivalent {v.EquityEquivalentPct:0}% vs {v.NominalStockPct:0}% in stocks. Top risk: " +
                string.Join(", ", v.Top.Take(4).Select(p => $"{p.Symbol} {p.Weight:0.#}% of the money, {p.RiskShare:0.#}% of the risk")) + ". What should I change?"));
        doc["disclaimer"] = Disclaimer;
        return Ok(doc);
    }

    private StocksDrilldowns.Answer SetTolerance(string? value)
    {
        var t = RiskBudget.Tolerances.FirstOrDefault(x => x.Id.Equals(value, StringComparison.OrdinalIgnoreCase));
        if (t.Id is null) return Fail("Pick conservative, moderate or growth");
        lock (_lock) _state.Tolerance = t.Id;
        Save();
        _insights.Build(force: true);
        Changed?.Invoke();
        return Done($"Risk tolerance: {t.Label}.");
    }

    // ---- Missing cost basis ----

    private StocksDrilldowns.Answer BasisDoc()
    {
        var snap = _stocks.Snapshot();
        var missing = snap.Portfolios.SelectMany(v => v.Portfolio.Holdings.Where(h => h.KindOrStock is HoldingKinds.Stock or HoldingKinds.Other && h.CostPerShare is null && h.Shares > 0)
            .Select(h => (v, h, f: v.Figures.Holdings.FirstOrDefault(x => x.Symbol == h.Symbol)))).ToList();
        var doc = Doc("basis", "Missing cost basis", $"{missing.Count} holding{(missing.Count == 1 ? "" : "s")} without a cost basis", "/api/stocks/basis");
        var b = Blocks(doc);
        b.Add(Text(null, missing.Count == 0 ? "Every holding has a cost basis." :
            "Gains, tax-loss harvesting and the embedded-gain checks can't see these. Type the total cost (or cost per share) below, or import your broker's cost-basis / unrealized gain-loss export or a screenshot of it: \"Update cost basis only\" never changes shares."));
        foreach (var (v, h, f) in missing.OrderBy(x => x.v.Portfolio.Name).ThenBy(x => x.h.Symbol))
            b.Add(Input($"{h.Symbol} · {v.Portfolio.Name} · {h.Shares.ToString("#,0.####", Us)} sh{(f?.Price is { } pr ? " at " + Px(pr) : "")}",
                [("totalCost", "Total cost ($)", "", "e.g. 12500"), ("costPerShare", "or cost per share", "", "e.g. 41.20"), ("acquired", "Acquired (optional)", h.Acquired?.ToString("yyyy-MM-dd", Us) ?? "", "YYYY-MM-DD")],
                Post("Save", "/api/stocks/basis/set", new JsonObject { ["portfolio"] = v.Portfolio.Id, ["symbol"] = h.Symbol })));
        foreach (var v in missing.Select(x => x.v).DistinctBy(v => v.Portfolio.Id))
            Actions(doc).Add(new JsonObject { ["label"] = $"Import basis for {v.Portfolio.Name}", ["kind"] = "importbasis", ["body"] = new JsonObject { ["portfolio"] = v.Portfolio.Id } });
        return Ok(doc);
    }

    private StocksDrilldowns.Answer SetBasis(string? portfolioId, string? symbol, decimal? total, decimal? perShare, string? acquired)
    {
        if (portfolioId is null || symbol is null) return Fail("Pick a holding");
        var p = _stocks.Find(portfolioId);
        var h = p?.Holdings.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase));
        if (h is null) return Fail("That holding doesn't exist", 404);
        DateOnly? acq = acquired is { Length: > 0 } a ? DateOnly.TryParse(a, CultureInfo.InvariantCulture, out var d) ? d : null : null;
        if (acquired is { Length: > 0 } && acq is null) return Fail("Use a date like 2023-04-15");
        if (total is not > 0 && perShare is not > 0) return Fail("Enter the total cost or the cost per share");
        var outcome = _stocks.UpdateBasis(portfolioId, [new StocksService.BasisRow(h.Symbol, h.Kind, h.Name, h.Shares, h.Maturity, total is > 0 ? total : null, perShare is > 0 ? perShare : null, acq, null)]);
        return outcome.Updated + outcome.Unchanged > 0 ? Done($"Saved {h.Symbol}'s cost basis.") : Fail("Couldn't match that holding");
    }
}
