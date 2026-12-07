using System.Globalization;

namespace SideCarTasks;

/// <summary>One tax lot: when bought, how many shares, total cost.</summary>
public sealed record TaxLot(DateOnly? Acquired, decimal Shares, decimal Cost);

/// <summary>One holding in any account (taxable or not: tax-advantaged buys matter for wash sales).</summary>
public sealed record HarvestPosition
{
    public string Symbol { get; init; } = "";
    public string? Name { get; init; }
    public string AccountId { get; init; } = "";
    public string Account { get; init; } = "";
    /// <summary>taxable, pretax, roth, hsa, cash, or null when the account isn't tagged in the retirement profile.</summary>
    public string? TaxType { get; init; }
    public string Kind { get; init; } = HoldingKinds.Stock;
    public ConcentrationClass Class { get; init; } = ConcentrationClass.Single;
    public string Sector { get; init; } = SectorMap.Other;
    public decimal Shares { get; init; }
    public decimal Price { get; init; }
    public decimal? Cost { get; init; }
    public DateOnly? Acquired { get; init; }
    public IReadOnlyList<TaxLot> Lots { get; init; } = [];
    /// <summary>Dividend ex / pay dates near today (for the reinvestment check).</summary>
    public IReadOnlyList<DateOnly> DividendDates { get; init; } = [];
}

/// <summary>The year-end checklist's inputs from the retirement plan (zeros without one).</summary>
public sealed record YearEndFacts
{
    public bool HasPlan { get; init; }
    public double Rmd { get; init; }
    public double Qcd { get; init; }
    public double RothConversion { get; init; }
    public double ConversionTax { get; init; }
    public double ConversionRate { get; init; }
    public double BunchingSaved { get; init; }
    public int BunchYears { get; init; }
    public bool HsaEligible { get; init; }
    public double HsaLimit { get; init; }
    public double HsaContributing { get; init; }
    public IReadOnlyList<(string Name, double Max)> BusinessPlans { get; init; } = [];
    public bool SelfEmployed { get; init; }
    /// <summary>The plan's conversion strategy in words ("Filling the 22% bracket"), for the Workstream card.</summary>
    public string? RothStrategy { get; init; }
    /// <summary>MAGI that still fits under the next IRMAA tier this year (null when no one will be on Medicare then).</summary>
    public double? IrmaaHeadroom { get; init; }
    /// <summary>Accounts tagged pre-tax (traditional IRA / 401(k)) and Roth, by name: where a conversion or RMD comes from and goes.</summary>
    public IReadOnlyList<string> PretaxAccounts { get; init; } = [];
    public IReadOnlyList<string> RothAccounts { get; init; } = [];
}

public sealed record HarvestInput
{
    public DateOnly Today { get; init; }
    public IReadOnlyList<HarvestPosition> Positions { get; init; } = [];
    /// <summary>True when at least one account is tagged with a tax type in the retirement profile.</summary>
    public bool AnyTagged { get; init; }
    public decimal RealizedShort { get; init; }
    public decimal RealizedLong { get; init; }
    public bool RealizedEntered { get; init; }
    public TaxRates Rates { get; init; } = TaxRates.Assumed;
    /// <summary>The true marginal rate on ordinary income (the $3,000 loss deduction's value).</summary>
    public double OrdinaryRate { get; init; } = 0.284;
    /// <summary>Long-term gains that can still be realized this year at 0% federal (the plan's gain-harvest room).</summary>
    public decimal? GainRoom { get; init; }
    public YearEndFacts Facts { get; init; } = new();
    public decimal MinLoss { get; init; } = 100;
}

public sealed record HarvestLot(DateOnly? Acquired, decimal Shares, decimal Loss, string Term);
public sealed record HarvestCandidate(string Symbol, string? Name, string AccountId, string Account, decimal Value, decimal Loss, decimal ShortLoss, decimal LongLoss,
    string Term, decimal TaxSaved, string Replacement, string ReplacementNote, string TrackingRisk, IReadOnlyList<string> WashFlags, DateOnly BuyBackOn,
    IReadOnlyList<HarvestLot> Lots, bool TermFromLots);
public sealed record GainCandidate(string Symbol, string AccountId, string Account, decimal Gain, decimal Realize, string Note);
public sealed record HarvestPlan(string Id, string Label, IReadOnlyList<string> Symbols, decimal LossesUsed, decimal TaxSaved, decimal Carryforward, string NextYear,
    int Trades, string TrackingRisk);
public sealed record YearEndItem(string Title, string Detail, string Deadline, string Kind);
public sealed record TaxEffect(decimal Tax, decimal Deduction, decimal Carryforward, decimal NetShort, decimal NetLong);
public sealed record HarvestResult(bool NeedsTagging, IReadOnlyList<string> TaxableAccounts, IReadOnlyList<HarvestCandidate> Candidates, IReadOnlyList<GainCandidate> Gains,
    decimal? GainRoom, IReadOnlyList<HarvestPlan> Plans, string Recommended, string Headline, string Why, string Confidence, IReadOnlyList<YearEndItem> Checklist,
    int DaysLeft, string RatesNote, IReadOnlyList<string> Notes)
{
    /// <summary>The plan's year-end facts the checklist came from (for the Workstream card's "also before Dec 31").</summary>
    public YearEndFacts Facts { get; init; } = new();
}

/// <summary>
/// Year-end tax harvesting (pure, unit tested). Only accounts tagged taxable in the retirement profile count (Roth /
/// IRA / HSA never); losses per position (per lot when lots are known) split short / long term (unknown term counts as
/// long, the conservative choice); a replacement that keeps the exposure without being substantially identical (a
/// small documented map); wash-sale flags for buys of the same or a same-index security within 30 days
/// in ANY account (IRAs and Roths included) and for dividends that may reinvest, with the earliest buy-back date;
/// IRS netting (short and long net separately, then against each other, then up to $3,000 of ordinary income, the rest
/// carried forward); 0% gain harvesting up to the plan's room; four plans compared and a year-end checklist.
/// </summary>
public static class TaxHarvest
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    public const decimal OrdinaryLossLimit = 3000m;

    /// <summary>Same-index families: buying one after selling another is a wash-sale risk (debated, so treated as identical).</summary>
    public static readonly string[][] SameIndex =
    [
        ["VOO", "IVV", "SPY", "SPLG", "SPYM"], ["QQQ", "QQQM"], ["IWM", "VTWO"], ["VTI", "VTSAX"], ["VXUS", "VTIAX"], ["BND", "VBTLX"],
        ["DIA"], ["GLD", "IAU", "GLDM"],
    ];

    /// <summary>Replacements that keep the exposure on a different index (documented, approximate):
    /// symbol → (replacement, note, tracking-error risk).</summary>
    public static readonly Dictionary<string, (string With, string Note, string Risk)> Replacements = new(StringComparer.OrdinalIgnoreCase)
    {
        ["VOO"] = ("VTI", "Total US market (CRSP) vs the S&P 500: a different index, ~0.99 correlated. IVV/SPY track the same index as VOO, so avoid them.", "low"),
        ["IVV"] = ("VTI", "Total US market vs the S&P 500 (VOO/SPY are the same index as IVV: avoid).", "low"),
        ["SPY"] = ("VTI", "Total US market vs the S&P 500 (VOO/IVV are the same index: avoid).", "low"),
        ["SPLG"] = ("VTI", "Total US market vs the S&P 500.", "low"),
        ["VTI"] = ("VOO", "S&P 500 vs total market: different index, ~0.99 correlated (ITOT/SCHB are other total-market indexes; some treat them as too close).", "low"),
        ["ITOT"] = ("VOO", "S&P 500 vs total market.", "low"),
        ["SCHB"] = ("VOO", "S&P 500 vs total market.", "low"),
        ["QQQ"] = ("SCHG", "Large-cap growth (different index, similar mega-cap tech). QQQM tracks the same Nasdaq-100 index as QQQ: debated, so avoid it.", "medium"),
        ["QQQM"] = ("SCHG", "Large-cap growth (different index). QQQ is the same index: avoid.", "medium"),
        ["VXUS"] = ("IXUS", "MSCI vs FTSE all-world ex-US: different index, ~0.99 correlated.", "low"),
        ["IXUS"] = ("VXUS", "FTSE vs MSCI ex-US.", "low"),
        ["VEA"] = ("IEFA", "MSCI EAFE vs FTSE developed.", "low"),
        ["IEFA"] = ("VEA", "FTSE developed vs MSCI EAFE.", "low"),
        ["VWO"] = ("IEMG", "MSCI vs FTSE emerging markets.", "low"),
        ["IEMG"] = ("VWO", "FTSE vs MSCI emerging markets.", "low"),
        ["BND"] = ("AGG", "Bloomberg US Aggregate vs the float-adjusted version: different index.", "low"),
        ["AGG"] = ("BND", "Float-adjusted aggregate vs the Aggregate.", "low"),
        ["VUG"] = ("SCHG", "Different large-growth index.", "low"),
        ["SCHG"] = ("VUG", "Different large-growth index.", "low"),
        ["VTV"] = ("SCHV", "Different large-value index.", "low"),
        ["SCHD"] = ("VYM", "Higher-yield vs dividend-growth screen: similar, not identical; holdings differ.", "medium"),
        ["VYM"] = ("SCHD", "Dividend-growth vs high-yield screen.", "medium"),
        ["IWM"] = ("VB", "CRSP small-cap vs Russell 2000 (VTWO is the same index as IWM: avoid).", "low"),
        ["VGT"] = ("XLK", "S&P tech sector vs MSCI IT: different index, more concentrated in the largest names.", "low"),
        ["XLK"] = ("VGT", "MSCI IT vs S&P tech sector.", "low"),
        ["XLE"] = ("VDE", "MSCI energy vs S&P energy sector.", "low"),
        ["VDE"] = ("XLE", "S&P energy vs MSCI energy.", "low"),
        ["XLF"] = ("VFH", "MSCI financials vs S&P financials.", "low"),
        ["XLV"] = ("VHT", "MSCI health care vs S&P health care.", "low"),
        ["XLU"] = ("VPU", "MSCI utilities vs S&P utilities.", "low"),
        ["AMLP"] = ("MLPX", "Midstream C-corps + MLPs vs MLP-only index.", "medium"),
        ["MLPX"] = ("AMLP", "MLP-only vs midstream index.", "medium"),
        ["GLD"] = ("SGOL", "Another physically-backed gold trust (some see all gold trusts as alike).", "low"),
    };

    public static string SectorEtf(string sector) => sector switch
    {
        "Technology" => "XLK", "Energy" => "XLE", "Financial Services" => "XLF", "Healthcare" => "XLV", "Industrials" => "XLI",
        "Consumer Cyclical" => "XLY", "Consumer Defensive" => "XLP", "Utilities" => "XLU", "Basic Materials" => "XLB", "Real Estate" => "XLRE",
        "Communication Services" => "XLC", _ => "VTI",
    };

    public static (string With, string Note, string Risk) ReplacementFor(HarvestPosition p)
    {
        var s = StockMath.NormalizeSymbol(p.Symbol);
        if (Replacements.TryGetValue(s, out var r)) return r;
        if (p.Class == ConcentrationClass.Single && p.Kind == HoldingKinds.Stock)
        {
            var etf = SectorEtf(p.Sector);
            return (etf, $"Its sector ETF keeps the industry exposure for 31 days (not the company's own story), then switch back if you still want {s}.", "high");
        }
        return ("a fund on a different index in the same category", "Keep the asset class with a fund that tracks a different index.", "medium");
    }

    public static string[] FamilyOf(string symbol)
    {
        var s = StockMath.NormalizeSymbol(symbol);
        return SameIndex.FirstOrDefault(f => f.Contains(s)) ?? [s];
    }

    /// <summary>Short term (held a year or less), long term, or unknown.</summary>
    public static string Term(DateOnly? acquired, DateOnly sale) => acquired is not { } a ? "unknown" : sale > a.AddYears(1) ? "long" : "short";

    /// <summary>
    /// IRS netting for one year: short-term and long-term net separately, a net loss on one side offsets a net gain on
    /// the other, a remaining net loss deducts up to $3,000 of ordinary income and the rest carries forward. Tax =
    /// net short gain × short rate + net long gain × long rate − deduction × ordinary rate.
    /// </summary>
    public static TaxEffect Net(decimal shortNet, decimal longNet, double shortRate, double longRate, double ordinaryRate)
    {
        var st = shortNet;
        var lt = longNet;
        if (st < 0 && lt > 0) { var o = Math.Min(-st, lt); st += o; lt -= o; }
        else if (lt < 0 && st > 0) { var o = Math.Min(-lt, st); lt += o; st -= o; }
        var loss = -(Math.Min(st, 0) + Math.Min(lt, 0));
        var deduct = Math.Min(OrdinaryLossLimit, loss);
        var tax = Math.Max(st, 0) * (decimal)shortRate + Math.Max(lt, 0) * (decimal)longRate - deduct * (decimal)ordinaryRate;
        return new TaxEffect(Math.Round(tax, 0), deduct, loss - deduct, st, lt);
    }

    /// <summary>A loss worth raising outside the year-end view (a Stocks concern, the plan's recommendation and its
    /// Workstream card): at least $1,000 and 10% of what it cost. The year-end view itself lists every candidate.</summary>
    public const decimal WorthLoss = 1_000m;
    public const decimal WorthLossShare = 0.10m;

    public static bool WorthRaising(HarvestCandidate c) => c.Loss >= WorthLoss && c.Loss >= (c.Value + c.Loss) * WorthLossShare;

    /// <summary>
    /// The loss candidates (the one rule the year-end view, Stocks Concerns and the retirement plan all use): positions in
    /// the accounts <paramref name="harvestable"/> picks (default: tagged taxable), losses per lot when lots are known,
    /// short / long term, tax saved at <paramref name="rates"/>, a replacement and the wash-sale flags against every
    /// account in <paramref name="all"/>. Largest loss first.
    /// </summary>
    public static List<HarvestCandidate> Candidates(IReadOnlyList<HarvestPosition> all, DateOnly today, TaxRates rates, decimal minLoss = 100,
        Func<HarvestPosition, bool>? harvestable = null)
    {
        harvestable ??= p => p.TaxType == "taxable";
        var candidates = new List<HarvestCandidate>();
        foreach (var p in all.Where(harvestable).Where(p => p.Kind is HoldingKinds.Stock or HoldingKinds.Other && p.Price > 0 && p.Shares > 0))
        {
            var lots = new List<HarvestLot>();
            decimal st = 0, lt = 0;
            var fromLots = p.Lots.Count > 0 && p.Lots.All(l => l.Shares > 0);
            if (fromLots)
            {
                foreach (var l in p.Lots)
                {
                    var loss = l.Cost - l.Shares * p.Price;
                    var term = Term(l.Acquired, today);
                    if (loss > 0) lots.Add(new HarvestLot(l.Acquired, l.Shares, Math.Round(loss, 0), term));
                    if (loss > 0) { if (term == "short") st += loss; else lt += loss; }
                }
            }
            else if (p.Cost is { } cost)
            {
                var loss = cost - p.Shares * p.Price;
                var term = Term(p.Acquired, today);
                if (loss > 0) { if (term == "short") st += loss; else lt += loss; lots.Add(new HarvestLot(p.Acquired, p.Shares, Math.Round(loss, 0), term)); }
            }
            var total = st + lt;
            if (total < minLoss) continue;
            var terms = lots.Select(l => l.Term).Distinct().ToList();
            var termText = terms.Count == 1 ? terms[0] : terms.Count == 0 ? "unknown" : "mixed";
            var (with, note, risk) = ReplacementFor(p);
            var flags = WashFlags(p, all, today);
            if (FamilyOf(p.Symbol).Contains(StockMath.NormalizeSymbol(with))) flags.Add($"{with} tracks the same index: not a safe replacement.");
            var saved = st * (decimal)rates.ShortTerm + lt * (decimal)rates.LongTerm;
            candidates.Add(new HarvestCandidate(StockMath.NormalizeSymbol(p.Symbol), p.Name, p.AccountId, p.Account, Math.Round(p.Shares * p.Price, 0), Math.Round(total, 0),
                Math.Round(st, 0), Math.Round(lt, 0), termText, Math.Round(saved, 0), with, note, risk, flags, today.AddDays(31), lots, fromLots));
        }
        return candidates.OrderByDescending(c => c.Loss).ToList();
    }

    public static HarvestResult Evaluate(HarvestInput input)
    {
        var today = input.Today;
        var notes = new List<string>();
        var daysLeft = Math.Max(0, new DateOnly(today.Year, 12, 31).DayNumber - today.DayNumber);
        var taxable = input.Positions.Where(p => p.TaxType == "taxable").ToList();
        var taxableNames = taxable.Select(p => p.Account).Distinct().ToList();
        var needsTagging = !input.AnyTagged;
        var candidates = Candidates(input.Positions, today, input.Rates, input.MinLoss);
        if (candidates.Any(c => c.Term is "unknown" or "mixed" && !c.TermFromLots))
            notes.Add("Positions without an acquired date are counted as long-term (the conservative choice); import lots to be exact.");

        // 0% gain harvesting.
        var gains = new List<GainCandidate>();
        if (input.GainRoom is > 0 && !needsTagging)
        {
            var room = input.GainRoom.Value;
            foreach (var p in taxable.Where(p => p.Kind is HoldingKinds.Stock or HoldingKinds.Other && p.Cost is > 0 && p.Price > 0)
                         .Select(p => (p, gain: p.Shares * p.Price - p.Cost!.Value)).Where(x => x.gain > 0 && Term(x.p.Acquired, today) == "long").OrderByDescending(x => x.gain))
            {
                if (room <= 0) break;
                var take = Math.Min(room, p.gain);
                room -= take;
                gains.Add(new GainCandidate(StockMath.NormalizeSymbol(p.p.Symbol), p.p.AccountId, p.p.Account, Math.Round(p.gain, 0), Math.Round(take, 0),
                    take < p.gain ? $"Sell enough shares to realize about {Money(take)} of gain and buy straight back (wash-sale rules don't apply to gains)." : "Sell and buy straight back to reset the basis higher."));
            }
        }

        var plans = Plans(input, candidates);
        var (rec, headline, why, conf) = Recommend(input, candidates, plans, needsTagging, taxableNames.Count, gains);
        var ratesNote = input.Rates.FromPlan ? input.Rates.Note : input.Rates.Note + " (no retirement plan: set it up for your real bracket)";
        return new HarvestResult(needsTagging, taxableNames, candidates, gains, input.GainRoom, plans, rec, headline, why, conf, Checklist(input, daysLeft, gains), daysLeft, ratesNote, notes)
            { Facts = input.Facts };
    }

    /// <summary>Wash-sale flags for selling <paramref name="p"/> today: a buy of the same or a same-index security in
    /// the last 30 days in any account (IRAs and Roths included), and a dividend near today that may reinvest.</summary>
    public static List<string> WashFlags(HarvestPosition p, IReadOnlyList<HarvestPosition> all, DateOnly today)
    {
        var flags = new List<string>();
        var family = FamilyOf(p.Symbol);
        foreach (var o in all.Where(o => family.Contains(StockMath.NormalizeSymbol(o.Symbol))))
        {
            var dates = o.Lots.Select(l => l.Acquired).Append(o.Acquired).OfType<DateOnly>().Distinct();
            foreach (var d in dates.Where(d => d > today.AddDays(-31) && d <= today))
                flags.Add($"Bought {StockMath.NormalizeSymbol(o.Symbol)} on {d.ToString("MMM d", Us)} in {o.Account}{(o.TaxType is "pretax" or "roth" or "hsa" ? " (an IRA/Roth buy counts too)" : "")}: selling at a loss now would be a wash sale.");
        }
        if (p.DividendDates.Any(d => d > today.AddDays(-31) && d < today.AddDays(31)))
            flags.Add($"Pays a dividend around {p.DividendDates.Where(d => d > today.AddDays(-31) && d < today.AddDays(31)).Min().ToString("MMM d", Us)}: turn off dividend reinvestment in every account, or the reinvested shares are a purchase.");
        return flags.Distinct().ToList();
    }

    private static List<HarvestPlan> Plans(HarvestInput input, List<HarvestCandidate> cands)
    {
        var r = input.Rates;
        var baseTax = Net(input.RealizedShort, input.RealizedLong, r.ShortTerm, r.LongTerm, input.OrdinaryRate);
        HarvestPlan Make(string id, string label, List<(HarvestCandidate C, decimal St, decimal Lt)> picks)
        {
            var st = picks.Sum(x => x.St);
            var lt = picks.Sum(x => x.Lt);
            var after = Net(input.RealizedShort - st, input.RealizedLong - lt, r.ShortTerm, r.LongTerm, input.OrdinaryRate);
            var saved = baseTax.Tax - after.Tax;
            var carryNew = after.Carryforward - baseTax.Carryforward;
            var next = carryNew > 0
                ? $"Carries {Money(carryNew)} into {input.Today.Year + 1}: it offsets next year's gains first, else $3,000 a year of income (~{Money(Math.Min(carryNew, OrdinaryLossLimit) * (decimal)input.OrdinaryRate)} a year)."
                : picks.Count == 0 ? "No effect on next year." : "Fully used this year; nothing carries forward.";
            var risk = picks.Count == 0 ? "none" : picks.Any(x => x.C.TrackingRisk == "high") ? "high" : picks.Any(x => x.C.TrackingRisk == "medium") ? "medium" : "low";
            return new HarvestPlan(id, label, picks.Select(x => x.C.Symbol).Distinct().ToList(), Math.Round(st + lt, 0), Math.Round(saved, 0), Math.Round(Math.Max(0, carryNew), 0), next, picks.Count * 2, risk);
        }
        var plans = new List<HarvestPlan>
        {
            Make("all", "Harvest all candidates", cands.Select(c => (c, c.ShortLoss, c.LongLoss)).ToList()),
            Make("short", "Harvest only short-term losses", cands.Where(c => c.ShortLoss > 0).Select(c => (c, c.ShortLoss, 0m)).ToList()),
        };
        var realized = input.RealizedShort + input.RealizedLong;
        var offset = new List<(HarvestCandidate, decimal, decimal)>();
        if (realized > 0)
        {
            decimal covered = 0;
            foreach (var c in cands.OrderBy(c => c.TrackingRisk == "high" ? 1 : 0).ThenByDescending(c => c.Loss))
            {
                if (covered >= realized) break;
                offset.Add((c, c.ShortLoss, c.LongLoss));
                covered += c.Loss;
            }
        }
        plans.Add(Make("offset", "Harvest to offset realized gains only", offset));
        plans.Add(Make("none", "Do nothing", []));
        return plans;
    }

    private static (string, string, string, string) Recommend(HarvestInput input, List<HarvestCandidate> cands, List<HarvestPlan> plans, bool needsTagging, int taxableAccounts, List<GainCandidate> gains)
    {
        if (needsTagging)
            return ("none", "Tag your accounts first", "SideCar doesn't know which accounts are taxable. Losses only count in taxable accounts (never IRAs, Roth or HSA), so set each account's tax type in Retirement > Profile > Accounts and this view fills in.", "low");
        if (taxableAccounts == 0)
            return ("none", "No taxable accounts: nothing to harvest", "Every tagged account is tax-advantaged (IRA, Roth, HSA): gains and losses inside them don't count. If one of them is actually a brokerage account, fix its tax type in Retirement.", "high");
        var all = plans.First(p => p.Id == "all");
        var offset = plans.First(p => p.Id == "offset");
        var shortOnly = plans.First(p => p.Id == "short");
        var conf = input.Rates.FromPlan ? "medium" : "low";
        if (cands.Count == 0)
            return ("none", gains.Count > 0 ? "No losses to harvest, but use your 0% gain room" : "Nothing worth harvesting this year",
                gains.Count > 0 ? $"You can realize about {Money(gains.Sum(g => g.Realize))} of long-term gains at 0% federal tax and buy straight back: it raises your basis for free." : "No taxable position is down enough to be worth the trades.", conf);
        var washed = cands.Count(c => c.WashFlags.Count > 0);
        if (all.TaxSaved < 150)
            return ("none", "Skip it: the saving is too small", $"Harvesting everything saves only about {Money(all.TaxSaved)} this year; the trades, tracking error and wash-sale bookkeeping aren't worth it.", conf);
        if (all.TrackingRisk == "high" && offset.Symbols.Count > 0 && offset.TaxSaved >= all.TaxSaved * 0.7m)
            return ("offset", "Harvest just enough to offset your gains",
                $"That saves {Money(offset.TaxSaved)} of the {Money(all.TaxSaved)} available with {offset.Trades} trades, and avoids swapping single stocks into sector ETFs (high tracking error) for 31 days.", conf);
        if (shortOnly.Symbols.Count > 0 && shortOnly.TaxSaved >= all.TaxSaved * 0.85m && all.TrackingRisk != "low")
            return ("short", "Harvest the short-term losses", $"Short-term losses are worth the most (they offset income-taxed gains): {Money(shortOnly.TaxSaved)} of the {Money(all.TaxSaved)} with fewer trades.", conf);
        return ("all", "Harvest all candidates before Dec 31",
            $"Saves about {Money(all.TaxSaved)} this year{(all.Carryforward > 0 ? $" and banks {Money(all.Carryforward)} for later years" : "")}, and you stay invested through the replacements. " +
            (washed > 0 ? $"Check the wash-sale flags on {washed} first. " : "") + "Trade date counts: sell by Dec 31.", conf);
    }

    private static List<YearEndItem> Checklist(HarvestInput input, int daysLeft, List<GainCandidate> gains)
    {
        var f = input.Facts;
        var y = input.Today.Year;
        var list = new List<YearEndItem>
        {
            new("Harvest losses (trade date)", "Sales must trade by Dec 31 to count this year; settlement can be later.", $"Dec 31 · {daysLeft} days", "deadline"),
        };
        if (gains.Count > 0 || input.GainRoom is > 0)
            list.Add(new("Harvest gains at 0%", $"About {Money(input.GainRoom ?? 0)} of long-term gains fit in the 0% bracket this year (from your plan, on the full tax calculation).", "Dec 31", "deadline"));
        if (f.Rmd > 0)
            list.Add(new("Take your RMD", $"About {Money((decimal)f.Rmd)} for {y}" + (f.Qcd > 0 ? $"; give up to {Money((decimal)f.Qcd)} as a QCD straight from the IRA and it counts toward the RMD tax-free." : "."), "Dec 31", "deadline"));
        else if (f.Qcd > 0)
            list.Add(new("Give via QCD", $"Up to {Money((decimal)f.Qcd)} straight from the IRA (age 70½+), excluded from income.", "Dec 31", "deadline"));
        if (f.RothConversion > 0)
            list.Add(new("Roth conversion", $"Convert about {Money((decimal)f.RothConversion)} by Dec 31 (adds ~{Money((decimal)f.ConversionTax)} of tax, ~{f.ConversionRate * 100:0}% on the conversion).", "Dec 31", "deadline"));
        list.Add(f.BunchingSaved > 0
            ? new("Bunch charitable giving", $"Put {f.BunchYears} years of giving into a donor-advised fund this year and itemize: saves about {Money((decimal)f.BunchingSaved)}. Give appreciated shares, not cash.", "Dec 31", "deadline")
            : new("Charitable giving", "Give appreciated shares (held > 1 year) instead of cash: no gain tax and the full value deducts if you itemize. A donor-advised fund lets you bunch several years.", "Dec 31", "info"));
        if (f.BusinessPlans.Count > 0 || f.SelfEmployed)
            list.Add(new("401(k) / Solo 401(k)", (f.BusinessPlans.Count > 0 ? $"Room: {string.Join(", ", f.BusinessPlans.Select(b => $"{b.Name} up to {Money((decimal)b.Max)}"))}. " : "") +
                "Employee deferrals must be elected by Dec 31 (a Solo 401(k) must exist by then); the employer share can wait until the tax filing deadline.", "Dec 31", "deadline"));
        else
            list.Add(new("401(k) contributions", "Payroll 401(k) deferrals only count through your last paycheck of the year: check you're on track for the limit.", "Dec 31", "deadline"));
        list.Add(new("IRA contribution", $"{y} IRA / Roth IRA contributions can be made until April 15, {y + 1}.", $"Apr 15, {y + 1}", "april"));
        if (f.HsaEligible)
            list.Add(new("HSA contribution", $"Limit about {Money((decimal)f.HsaLimit)}" + (f.HsaContributing > 0 ? $" (you're putting in {Money((decimal)f.HsaContributing)})" : "") + $"; can be made until April 15, {y + 1}.", $"Apr 15, {y + 1}", "april"));
        list.Add(new("Estimated taxes", $"The 4th-quarter estimated payment is due January 15, {y + 1}. Safe harbor: 100% of last year's tax (110% if AGI was over $150k), or 90% of this year's. Big gains or a conversion this year may need a larger payment.", $"Jan 15, {y + 1}", "deadline"));
        return list;
    }

    public static string Money(decimal v) => (v < 0 ? "-" : "") + "$" + Math.Abs(Math.Round(v)).ToString("#,0", Us);
}
