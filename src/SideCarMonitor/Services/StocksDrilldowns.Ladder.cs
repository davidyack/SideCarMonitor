using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>Ladder options: today's CD ladder, target ladders and a plan for each using only money that frees up.</summary>
public sealed partial class StocksDrilldowns
{
    private sealed record LadderData(LadderInput Input, LadderResult Result, decimal CashAvailable, decimal CashFloor, string Scope, string? PortfolioId);

    private async Task<LadderData> LadderAsync(string? portfolioId, decimal newCash, bool readOnly)
    {
        var snap = _stocks.Snapshot();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var views = snap.Portfolios.Where(v => portfolioId is null || v.Portfolio.Id == portfolioId).ToList();
        var cds = views.SelectMany(v => v.Portfolio.Holdings.Where(h => h.KindOrStock == HoldingKinds.Fixed && h.Maturity is not null)
                .Select(h => new LadderCd(h.Symbol, h.Name, v.Portfolio.Name, h.Shares, h.Rate, h.Maturity!.Value, v.Portfolio.Id, h.CouponFrequency)))
            .ToList();
        var cash = views.SelectMany(v => v.Portfolio.Holdings.Where(h => h.KindOrStock == HoldingKinds.Cash)).Sum(h => h.Shares);
        var ret = Retirement?.Invoke();
        var floor = ret is { HasProfile: true } ? (decimal)(ret.Profile.EssentialSpending / 2) : 0m;
        var available = Math.Max(0, cash - floor);
        var curve = await Curve.GetAsync(readOnly);
        IReadOnlyDictionary<int, decimal>? gap = null;
        if (ret?.Results is { Ready: true } r && r.Bucket.Ladder.Count > 0)
            gap = r.Bucket.Ladder.Where(l => l.Gap > 0).GroupBy(l => l.Year).ToDictionary(g => g.Key, g => (decimal)Math.Round(g.Sum(l => l.Gap)));
        var input = new LadderInput
        {
            Today = today, Cds = cds, NewCash = Math.Min(newCash, available), Curve = curve?.Points ?? [], CurveSource = curve is { Points.Count: > 0 } ? "treasury" : "holdings",
            CurveAsOf = curve?.Date, IncomeGap = gap is { Count: > 0 } ? gap : null,
        };
        return new LadderData(input, LadderPlanner.Plan(input), available, floor, portfolioId is null ? "all accounts" : views.FirstOrDefault()?.Portfolio.Name ?? "", portfolioId);
    }

    private static string Yr(double y) => y < 1 ? $"{Math.Round(y * 12):0} mo" : $"{y:0.#} yr";

    private async Task<StocksDrilldowns.Answer> LadderDocAsync(string? portfolioId, string? target, decimal newCash)
    {
        var data = await LadderAsync(portfolioId, newCash, ReadOnly);
        var r = data.Result;
        var input = data.Input;
        var sel = r.Plans.FirstOrDefault(p => p.Id == target) ?? r.Plans.First(p => p.Id == r.Recommended);
        var path = "/api/stocks/ladder" + (portfolioId is null ? "?" : $"?portfolio={Uri.EscapeDataString(portfolioId)}&") + $"target={sel.Id}" + (input.NewCash > 0 ? $"&cash={input.NewCash:0}" : "");
        var doc = Doc("ladder", "CD ladder · options", data.Scope, path);
        var b = Blocks(doc);
        if (input.Cds.Count == 0)
        {
            b.Add(Text(null, "No CDs or bonds with a maturity date here yet. Add them (CD / Bond kind) and this view plans the ladder.", "muted"));
            return Ok(doc);
        }
        var cur = r.Current;
        b.Add(Stats(null,
            Stat("In the ladder", M(input.Cds.Sum(c => c.Face))),
            Stat("Average maturity", Yr(cur.AvgMaturityYears)),
            Stat("Income / year (est.)", M(cur.IncomePerYear)),
            Stat("Matures next 12 months", M(cur.MaturingNext12), cur.MaturingNext12 > 0 ? "warn" : null),
            Stat("Frees up to re-ladder", M(r.FreeMoney))));
        b.Add(Cards("My recommendation", [Card(r.Headline, r.Confidence + " confidence", "accent", [r.Why], star: true)]));

        b.Add(Bars("Today's ladder by year", cur.Years.Select(y => Bar(y.Year.ToString(Us), (double)y.Face, M(y.Face), tone: y.Thin ? "warn" : y.Heavy ? "down" : null,
            note: (y.AvgRate is { } ar ? ar.ToString("0.00", Us) + "%" : "") + (y.Thin ? " · thin" : y.Heavy ? " · heavy" : ""))),
            note: "Thin = under half the average year; heavy = over 1.75×. Rates are the CDs' coupons."));
        b.Add(Bars("Next 12 months by month", cur.NextMonths.Select(m => Bar(m.Month.ToString("MMM yy", Us), (double)m.Face, m.Face > 0 ? M(m.Face) : ""))));
        b.Add(Table("Current rates by rung (estimate)", ["Term", "Yield"],
            new[] { 0.25, 0.5, 1, 2, 3, 5, 7, 10 }.Select(t => Row([Yr(t), LadderPlanner.RateAt(r.Curve, t) is { } y ? y.ToString("0.00", Us) + "%" : "—"])),
            r.CurveNote + (input.CurveSource == "treasury" ? ". Brokered CDs typically pay close to Treasuries of the same term; bank CDs vary." : ".")));

        b.Add(Choices("Target ladder", "target", r.Plans.Select(p => (p.Id, p.Label, p.Id == sel.Id))));
        if (data.CashAvailable > 0)
            b.Add(Slider("Add new money from cash", "cash", 0, (double)Math.Floor(data.CashAvailable / 1000m) * 1000, 1000, (double)input.NewCash,
                data.CashFloor > 0 ? $"Keeps {M(data.CashFloor)} (6 months of essential spending) in cash" : "Your cash holdings; keep an emergency reserve", "$"));

        // The selected plan.
        b.Add(Text(sel.Label, sel.Description + ". " + sel.Note));
        if (sel.Moves.Count > 0)
            b.Add(Table("The plan: what rolls where", ["From", "Available", "Amount", "Into rung", "Term", "Est. rate", ""],
                sel.Moves.Select(m => Row([m.Name is { Length: > 0 } nm && m.Source != "Cash" ? $"{nm}" : m.Source, m.Available.ToString("MMM d, yyyy", Us), M(m.Amount), m.RungYear.ToString(Us), Yr(m.TermYears), m.Rate.ToString("0.00", Us) + "%", ""],
                    null, false, m.Source == "Cash" ? [] : [Post($"Remind me: roll to {m.RungYear}", "/api/stocks/ladder/roll",
                        new JsonObject { ["symbol"] = m.Source, ["year"] = m.RungYear.ToString(Us), ["portfolio"] = portfolioId })])),
                "Only money that frees up naturally: CDs maturing within 12 months" + (input.NewCash > 0 ? " and the new cash" : "") + ". Nothing is sold early. A reminder runs when the CD matures and checks rates then."));
        var beforeYears = cur.Years.Select(y => y.Year).Union(sel.After.Years.Select(y => y.Year)).Order().ToList();
        b.Add(Bars("Before → after, by year", beforeYears.Select(y =>
        {
            var bf = cur.Years.FirstOrDefault(x => x.Year == y)?.Face ?? 0;
            var af = sel.After.Years.FirstOrDefault(x => x.Year == y);
            return Bar(y.ToString(Us), (double)bf, M(bf), (double)(af?.Face ?? 0), M(af?.Face ?? 0), af is { Thin: true } ? "warn" : null, af?.AvgRate is { } rr ? rr.ToString("0.00", Us) + "%" : null);
        }), ["Today", "After the plan"]));
        b.Add(Stats("After the plan",
            Stat("Average maturity", Yr(sel.After.AvgMaturityYears)),
            Stat("Income / year (est.)", M(sel.After.IncomePerYear), sel.After.IncomePerYear >= cur.IncomePerYear ? "up" : "down"),
            Stat("Matures next 12 months", M(sel.After.MaturingNext12)),
            Stat("Reinvestment risk", $"{sel.After.ShareWithin24Months:0}% matures within 2 years · {M(sel.After.IncomeAtRiskPerPoint)}/yr per 1-pt rate drop")));
        if (sel.EarlySales.Count > 0)
            b.Add(Text("Optional: sell early to finish the reshape", "Some years hold more than this target: " + string.Join(", ", sel.EarlySales.Select(e => $"{e.Year} by {M(e.Excess)}")) +
                ". Only as a secondary option: bank CDs usually cost 3–12 months of interest to break; brokered CDs sell at market price (a loss if rates have risen since you bought). Letting them mature is usually cheaper.", "warn"));
        b.Add(Table("All targets compared", ["Plan", "Avg maturity", "Income / yr", "Next 12 mo", "Within 2 yrs", "Moves", "Early sales"],
            r.Plans.Select(p => Row([p.Label, Yr(p.After.AvgMaturityYears), M(p.After.IncomePerYear), M(p.After.MaturingNext12), P(p.After.ShareWithin24Months, "0"), p.Moves.Count.ToString(Us),
                p.EarlySales.Count == 0 ? "none" : string.Join(", ", p.EarlySales.Select(e => e.Year.ToString(Us)))], null, p.Id == r.Recommended))));
        foreach (var n in r.Notes) b.Add(Text(null, n, "muted"));
        var cds = input.Cds.Where(c => c.CouponFrequency is not null && c.CouponFrequency != CouponFrequency.Semiannual).ToList();
        b.Add(Table("Your CDs", ["CD", "Account", "Face", "Rate", "Matures", "Pays"],
            input.Cds.OrderBy(c => c.Maturity).Select(c => Row([c.Name ?? c.Symbol, c.Account, M(c.Face), c.Rate is { } rt ? rt.ToString("0.00", Us) + "%" : "—", c.Maturity.ToString("MMM d, yyyy", Us),
                CouponFrequency.Label(CouponFrequency.Effective(c.CouponFrequency, c.Maturity, today: input.Today))]))));

        var acts = Actions(doc);
        acts.Add(Post(WasSent($"ladder-{portfolioId ?? "all"}-{r.Recommended}", TimeSpan.FromDays(7)) ? "In Workstream" : "Send to Workstream", "/api/stocks/ladder/send",
            new JsonObject { ["portfolio"] = portfolioId, ["target"] = r.Recommended }, primary: true));
        acts.Add(Ask("Ask", $"About my CD ladder: you recommend \"{r.Headline}\". {r.Why} Which ladder fits me and how should I roll the CDs that mature soon?"));
        doc["disclaimer"] = Disclaimer;
        return Ok(doc);
    }

    private async Task<StocksDrilldowns.Answer> SendLadderAsync(string? portfolioId, string? target)
    {
        var data = await LadderAsync(portfolioId, 0, ReadOnly);
        var r = data.Result;
        if (data.Input.Cds.Count == 0) return Fail("No CDs to plan", 404);
        var rec = r.Plans.Any(p => p.Id == target) ? target! : r.Recommended;
        var options = r.Plans.Select(p => (p.Id, p.Label, $"Avg maturity {Yr(p.After.AvgMaturityYears)}; income ~{M(p.After.IncomePerYear)}/yr; {p.Moves.Count} moves" + (p.EarlySales.Count > 0 ? "; would need early sales to finish" : ""))).ToList();
        var sel = r.Plans.First(p => p.Id == rec);
        var why = new StringBuilder($"**{r.Headline}.** {r.Why}\n\n");
        why.AppendLine($"**Do this as each one frees up** ({sel.Moves.Count} move{(sel.Moves.Count == 1 ? "" : "s")}; buy new-issue CDs or Treasuries at your broker):");
        var n = 0;
        foreach (var m in sel.Moves.Take(12))
            why.AppendLine($"{++n}. On {m.Available.ToString("MMM d, yyyy", Us)}: {(m.Name ?? m.Source)} frees {M(m.Amount)} → buy a {m.TermYears:0.#}-year CD / Treasury maturing in {m.RungYear} (~{m.Rate:0.00}% today).");
        if (sel.EarlySales.Count > 0) why.AppendLine().AppendLine("Optional, only to finish the shape: " + string.Join("; ", sel.EarlySales.Select(e => $"sell {M(e.Excess)} of {e.Year} CDs early (penalty / market price)")) + ".");
        why.AppendLine().AppendLine("Each move has a \"Remind me: roll to 20XX\" in the ladder view.");
        why.AppendLine().AppendLine(r.CurveNote + ".");
        return await SendDecisionAsync($"ladder-{portfolioId ?? "all"}-{rec}", "CD ladder: " + sel.Label, options, rec, why.ToString(), "low", LadderAttribution, TimeSpan.FromDays(7),
            CardLinks.Drill("/api/stocks/ladder" + (portfolioId is { Length: > 0 } pid ? $"?portfolio={Uri.EscapeDataString(pid)}" : "")));
    }

    /// <summary>"When this matures, roll to 20XX": a one-time scheduled job on the CD's maturity day (only from a tap).</summary>
    private StocksDrilldowns.Answer Roll(string? symbol, string? year, string? portfolioId, string device)
    {
        if (Scheduled?.Invoke() is not { } jobs) return Fail("Scheduled jobs need the assistant on the kiosk", 409);
        if (symbol is null || !int.TryParse(year, out var y) || y < DateTime.Today.Year || y > DateTime.Today.Year + 30) return Fail("Pick a CD and a year");
        var cd = _stocks.Portfolios.Where(p => portfolioId is null || p.Id == portfolioId).SelectMany(p => p.Holdings.Select(h => (p, h)))
            .FirstOrDefault(x => x.h.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase) && x.h.KindOrStock == HoldingKinds.Fixed);
        if (cd.h?.Maturity is not { } mat) return Fail("That CD isn't in your holdings", 404);
        var when = mat.ToDateTime(new TimeOnly(9, 0));
        if (when < DateTime.Now) when = DateTime.Now.AddMinutes(5);
        var name = cd.h.Name ?? cd.h.Symbol;
        var (job, err) = jobs.AddUserJob($"Roll {name} into a {y} rung", when,
            $"The user's CD \"{name}\" ({cd.p.Name}) matures today ({mat:yyyy-MM-dd}). They planned to roll it into a new CD or Treasury maturing in {y}. " +
            $"Check today's rates for that term (Treasury yields and top brokered CD rates by term via web_search), say what the roll would earn vs keeping it in cash, " +
            "and remind them to place it. Don't state account totals. SideCar never trades.",
            $"Remind me: when {name} matures, roll it to {y}", device);
        return err is not null ? Fail(err, 409) : Done($"Reminder set for {when:MMM d, yyyy}: roll into {y}.");
    }
}
