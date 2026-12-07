using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using SideCarTasks;
using SideCarTasks.Retirement;

namespace SideCarMonitor.Services;

/// <summary>Year-end tax harvest: losses in taxable accounts, 0% gain room, wash-sale checks, plans and a checklist.</summary>
public sealed partial class StocksDrilldowns
{
    public HarvestResult Harvest()
    {
        var snap = _stocks.Snapshot();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var ret = Retirement?.Invoke();
        var profile = ret is { HasProfile: true } ? ret.Profile : null;
        var results = ret?.Results is { Ready: true } rr ? rr : null;
        var positions = new List<HarvestPosition>();
        foreach (var v in snap.Portfolios)
        {
            var tax = profile?.Accounts.FirstOrDefault(a => a.PortfolioId == v.Portfolio.Id) is { } link ? TaxTypes.Normalize(link.TaxType) : null;
            foreach (var h in v.Portfolio.Holdings)
            {
                var sym = StockMath.NormalizeSymbol(h.Symbol);
                var fig = v.Figures.Holdings.FirstOrDefault(x => StockMath.NormalizeSymbol(x.Symbol) == sym);
                var q = snap.Quotes.GetValueOrDefault(sym);
                var fund = h.IsManual ? null : _insights.FundFor(sym);
                var divDates = fund?.Dividends.SelectMany(d => new[] { (DateOnly?)d.ExDate, d.PayDate }).OfType<DateOnly>()
                    .Where(d => d > today.AddDays(-45) && d < today.AddDays(45)).ToList() ?? [];
                if (fund is not null && PortfolioAnalytics.NextExDividend(fund.Dividends.Select(d => new DividendRecord(d.ExDate, d.PayDate, d.Amount, d.Frequency, d.Special)).ToList(), today) is { } nx)
                    divDates.Add(nx.Date);
                positions.Add(new HarvestPosition
                {
                    Symbol = sym, Name = q?.Description ?? h.Name, AccountId = v.Portfolio.Id, Account = v.Portfolio.Name, TaxType = tax, Kind = h.KindOrStock,
                    Class = SectorMap.ConcentrationOf(sym, h.KindOrStock, q?.Type, q?.Description),
                    Sector = SectorMap.SectorFor(sym, h.KindOrStock, fund?.Sector, q?.Description ?? h.Name),
                    Shares = h.Shares, Price = fig?.Price ?? 0, Cost = fig?.Cost, Acquired = h.Acquired, Lots = h.Lots ?? [], DividendDates = divDates,
                });
            }
        }
        decimal rs, rl;
        bool entered;
        lock (_lock)
        {
            var thisYear = _state.RealizedYear == today.Year;
            rs = thisYear ? _state.RealizedShort : 0;
            rl = thisYear ? _state.RealizedLong : 0;
            entered = thisYear && _state.RealizedEntered;
        }
        var ty = results?.ThisYear;
        var facts = results is null ? new YearEndFacts() : new YearEndFacts
        {
            HasPlan = true, Rmd = ty!.Rmd, Qcd = ty.Qcd, RothConversion = ty.RothConversion, ConversionTax = ty.ConversionTax, ConversionRate = ty.ConversionRate,
            BunchingSaved = results.Giving.BunchingTaxSaved, BunchYears = results.Giving.BunchYears,
            HsaEligible = results.Hsa.Eligible, HsaLimit = results.Hsa.Limit, HsaContributing = results.Hsa.Contributing,
            BusinessPlans = results.BusinessPlans.Where(b => b.MaxContribution > 0).Select(b => (b.Name, b.MaxContribution)).ToList(),
            SelfEmployed = profile?.Primary.BusinessIncome > 0 || profile?.Spouse?.BusinessIncome > 0,
        };
        var rates = Rates();
        return TaxHarvest.Evaluate(new HarvestInput
        {
            Today = today, Positions = positions, AnyTagged = profile?.Accounts.Count > 0, RealizedShort = rs, RealizedLong = rl, RealizedEntered = entered,
            Rates = rates, OrdinaryRate = rates.ShortTerm, GainRoom = ty is { GainHarvestRoom: > 0 } ? (decimal)Math.Round(ty.GainHarvestRoom) : null, Facts = facts,
        });
    }

    private StocksDrilldowns.Answer HarvestDoc()
    {
        var r = Harvest();
        var doc = Doc("taxharvest", "Year-end tax moves", $"{r.DaysLeft} days left in {DateTime.Today.Year}", "/api/stocks/taxharvest");
        var b = Blocks(doc);
        if (r.NeedsTagging)
        {
            var tag = Text("Tag your accounts first", "SideCar only harvests in accounts tagged taxable in your retirement profile (never IRAs, Roth or HSA). Open Retirement > Profile > Accounts and set each account's tax type.", "warn");
            tag["actions"] = new JsonArray(new JsonObject { ["label"] = "Tag accounts in Retirement", ["kind"] = "retirement" });
            b.Add(tag);
        }
        var all = r.Plans.First(p => p.Id == "all");
        b.Add(Stats(null,
            Stat("Days left", r.DaysLeft.ToString(Us), r.DaysLeft <= 14 ? "warn" : null),
            Stat("Taxable accounts", r.TaxableAccounts.Count == 0 ? (r.NeedsTagging ? "not tagged" : "none") : r.TaxableAccounts.Count.ToString(Us)),
            Stat("Loss candidates", r.Candidates.Count.ToString(Us)),
            Stat("Harvestable losses", M(r.Candidates.Sum(c => c.Loss))),
            Stat("Tax saved (all)", M(all.TaxSaved), all.TaxSaved > 0 ? "up" : null),
            Stat("0% gain room", r.GainRoom is { } gr ? M(gr) : "—")));
        b.Add(Cards("My recommendation", [Card(r.Headline, r.Confidence + " confidence", "accent", [r.Why], star: true)]));
        decimal rs, rl;
        lock (_lock) { rs = _state.RealizedYear == DateTime.Today.Year ? _state.RealizedShort : 0; rl = _state.RealizedYear == DateTime.Today.Year ? _state.RealizedLong : 0; }
        b.Add(Input("Realized gains / losses so far this year (optional)",
            [("short", "Short-term net ($, loss negative)", rs == 0 ? "" : rs.ToString("0", Us), "e.g. 1200 or -500"), ("long", "Long-term net ($)", rl == 0 ? "" : rl.ToString("0", Us), "from your broker's realized gain/loss page")],
            Post("Save", "/api/stocks/taxharvest/realized")));
        if (r.Candidates.Count > 0)
            b.Add(Cards("Loss harvest candidates", r.Candidates.Select(c => Card($"{c.Symbol} · {M(c.Loss)} loss", c.Term == "unknown" ? "term unknown" : c.Term + "-term",
                c.WashFlags.Count > 0 ? "warn" : null,
                [
                    $"{c.Account} · position {M(c.Value)}" + (c.ShortLoss > 0 && c.LongLoss > 0 ? $" · {M(c.ShortLoss)} short + {M(c.LongLoss)} long" : "") + (c.TermFromLots ? " · from your lots" : ""),
                    $"Tax saved ~{M(c.TaxSaved)} at your rates (exact value depends on netting below)",
                    $"Replace with {c.Replacement} ({c.TrackingRisk} tracking risk): {c.ReplacementNote}",
                    .. c.WashFlags.Select(w => "⚠ " + w),
                    $"Earliest buy-back if sold today: {c.BuyBackOn.ToString("MMM d, yyyy", Us)}",
                ], false, Post($"Remind me to buy back on {c.BuyBackOn.ToString("MMM d", Us)}", "/api/stocks/taxharvest/buyback",
                    new JsonObject { ["symbol"] = c.Symbol, ["date"] = c.BuyBackOn.ToString("yyyy-MM-dd", Us) })))));
        else if (!r.NeedsTagging)
            b.Add(Text(null, "No position in a taxable account is down enough to harvest.", "muted"));
        if (r.Gains.Count > 0)
            b.Add(Table($"Gain harvesting at 0% (room {M(r.GainRoom ?? 0)})", ["Symbol", "Account", "Long-term gain", "Realize", "How"],
                r.Gains.Select(g => Row([g.Symbol, g.Account, M(g.Gain), M(g.Realize), g.Note])),
                "The room is from your retirement plan's full tax calculation this year. Selling and buying back resets your basis higher at no federal tax (state tax may apply)."));
        b.Add(Table("Plans compared", ["Plan", "Tax saved this year", "Carryforward", "Next year", "Trades", "Tracking risk"],
            r.Plans.Select(p => Row([p.Label, M(p.TaxSaved), M(p.Carryforward), p.NextYear, p.Trades.ToString(Us), p.TrackingRisk], null, p.Id == r.Recommended)),
            "Netting: short and long net separately, then against each other, then up to $3,000 of ordinary income; the rest carries forward. Realized gains so far: " +
            (rs == 0 && rl == 0 ? "none entered (enter them above for an exact offset plan)." : $"short {MS(rs)}, long {MS(rl)}.")));
        b.Add(Table($"Year-end checklist · {r.DaysLeft} days to Dec 31", ["Item", "What", "Deadline"], r.Checklist.Select(i => Row([i.Title, i.Detail, i.Deadline], i.Kind == "april" ? "muted" : null))));
        b.Add(Text(null, "Rates: " + r.RatesNote + ". " + string.Join(" ", r.Notes) + " Replacement ideas come from a small documented map and are not tax advice; whether two funds are \"substantially identical\" is debated — confirm with your CPA.", "muted"));
        var acts = Actions(doc);
        acts.Add(Post(WasSent($"harvest-{DateTime.Today.Year}-{r.Recommended}", TimeSpan.FromDays(7)) ? "In Workstream" : "Send to Workstream", "/api/stocks/taxharvest/send", primary: true));
        acts.Add(Ask("Ask", $"About my year-end tax moves ({r.DaysLeft} days left): you recommend \"{r.Headline}\". {r.Why} Walk me through exactly what to sell, what to buy instead, the wash-sale traps and what else I should do before Dec 31."));
        if (r.NeedsTagging) acts.Add(new JsonObject { ["label"] = "Tag accounts in Retirement", ["kind"] = "retirement" });
        doc["disclaimer"] = "Planning analysis, not tax advice: confirm lots, wash sales and replacements with your CPA. SideCar never trades.";
        return Ok(doc);
    }

    private async Task<StocksDrilldowns.Answer> SendHarvestAsync()
    {
        var r = Harvest();
        if (r.NeedsTagging) return Fail("Tag your accounts' tax types in Retirement first", 409);
        var options = r.Plans.Select(p => (p.Id, p.Label, $"Saves ~{M(p.TaxSaved)} this year; carryforward {M(p.Carryforward)}; {p.Trades} trades; tracking risk {p.TrackingRisk}")).ToList();
        var why = new StringBuilder($"**{r.Headline}.** {r.Why}\n\n");
        foreach (var c in r.Candidates.Take(10))
            why.AppendLine($"- {c.Symbol} ({c.Account}): {M(c.Loss)} {c.Term}-term loss → {c.Replacement}; buy back after {c.BuyBackOn:MMM d}" + (c.WashFlags.Count > 0 ? " ⚠ wash-sale check" : ""));
        if (r.Gains.Count > 0) why.AppendLine().AppendLine($"0% gain room {M(r.GainRoom ?? 0)}: " + string.Join(", ", r.Gains.Select(g => $"{g.Symbol} {M(g.Realize)}")));
        why.AppendLine().AppendLine($"{r.DaysLeft} days left. Not tax advice; confirm with your CPA.");
        return await SendDecisionAsync($"harvest-{DateTime.Today.Year}-{r.Recommended}", $"Year-end tax: {r.Plans.First(p => p.Id == r.Recommended).Label}", options, r.Recommended,
            why.ToString(), r.DaysLeft <= 14 ? "high" : "medium", HarvestAttribution, TimeSpan.FromDays(7));
    }

    private StocksDrilldowns.Answer SetRealized(decimal shortNet, decimal longNet)
    {
        if (Math.Abs(shortNet) > 100_000_000 || Math.Abs(longNet) > 100_000_000) return Fail("That amount looks wrong");
        lock (_lock)
        {
            _state.RealizedYear = DateTime.Today.Year;
            _state.RealizedShort = Math.Round(shortNet, 0);
            _state.RealizedLong = Math.Round(longNet, 0);
            _state.RealizedEntered = shortNet != 0 || longNet != 0;
        }
        Save();
        Changed?.Invoke();
        return Done("Saved realized gains for " + DateTime.Today.Year + ".");
    }

    /// <summary>"Remind me to buy back on …": a one-time scheduled job (only from a tap).</summary>
    private StocksDrilldowns.Answer BuyBack(string? symbol, string? date, string device)
    {
        if (Scheduled?.Invoke() is not { } jobs) return Fail("Scheduled jobs need the assistant on the kiosk", 409);
        if (symbol is null || !SymbolPattern().IsMatch(symbol) || !DateOnly.TryParse(date, CultureInfo.InvariantCulture, out var d)) return Fail("Pick a holding and a date");
        if (d < DateOnly.FromDateTime(DateTime.Today) || d > DateOnly.FromDateTime(DateTime.Today.AddDays(120))) return Fail("That date isn't in the next few months");
        symbol = StockMath.NormalizeSymbol(symbol);
        var (job, err) = jobs.AddUserJob($"Buy back {symbol} (wash-sale window over)", d.ToDateTime(new TimeOnly(9, 30)),
            $"The user sold {symbol} at a loss for tax-loss harvesting and planned to buy it back once the 30-day wash-sale window passed (today, {d:yyyy-MM-dd}). " +
            $"Remind them they can now buy {symbol} back (and sell the replacement fund if they want), check {symbol}'s price vs the replacement since the swap, " +
            "and remind them not to re-trigger a wash sale in any account (IRAs included). Don't state account totals. SideCar never trades.",
            $"Remind me to buy back {symbol} on {d:MMM d}", device);
        return err is not null ? Fail(err, 409) : Done($"Reminder set for {d:MMM d}: buy back {symbol}.");
    }
}
