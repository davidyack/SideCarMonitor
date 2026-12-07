using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SideCarTasks.Retirement;

namespace SideCarTasks;

/// <summary>Whether an account gets a weekly pitch.</summary>
public enum PitchEligibility { Eligible, EmployerPlan, NeedsTag, Empty }

/// <summary>One holding of the account being pitched to (value only for weights; never shown).</summary>
public sealed record PitchHolding(string Symbol, string Kind, string Sector, decimal Value, double? GainPct = null, double? DividendYield = null, bool Single = false, string? Theme = null);

/// <summary>The account's shape: equity sectors (broad funds looked through) vs the S&amp;P, asset mix, what's under- and
/// overweight, and what the tax location favours.</summary>
public sealed record AccountGaps(IReadOnlyList<SectorGap> Sectors, double CashPct, double BondPct, double EquityPct, double IntlPct,
    IReadOnlyList<string> Underweight, IReadOnlyList<string> Overweight, string TaxLocation);

/// <summary>A sector's share of the equity sleeve vs its S&amp;P weight (percent; gap = bench − weight, positive = underweight).</summary>
public sealed record SectorGap(string Sector, double Weight, double Bench, double Gap);

/// <summary>A proposed name with what the kiosk could check about it.</summary>
public sealed record PitchCandidate(string Symbol, string? Sector, decimal? Price, long? AverageVolume, bool Quoted, double? DividendYield = null,
    string? Type = null, string? Theme = null, string? Why = null);

/// <summary>Everything the rule checks need about the other accounts and past pitches.</summary>
public sealed record PitchCheckContext(string PortfolioId, string? TaxType, IReadOnlyList<PitchHeld> AllHoldings, IReadOnlyList<PitchPast> History,
    DateOnly Today, AccountGaps Gaps);

/// <summary>A holding in any account (for overlap and wash-sale checks).</summary>
public sealed record PitchHeld(string PortfolioId, string Symbol, double? GainPct, string? TaxType);

/// <summary>A past pitch (for "not recently pitched / passed" and the scorecard).</summary>
public sealed record PitchPast(string Symbol, string PortfolioId, DateOnly Date, string Decision, string? Sector = null, string? Note = null);

/// <summary>Risk before and after the buy (percent).</summary>
public sealed record PitchRiskImpact(double VolBefore, double VolAfter, double BetaBefore, double BetaAfter, double EquityEqBefore, double EquityEqAfter,
    double? CandidateRiskShare, double CandidateWeight, int Observations);

/// <summary>The agent's full pitch (masked).</summary>
public sealed record PitchContent(string Thesis, string Fit, string Valuation, IReadOnlyList<AnalystCatalyst> Catalysts, IReadOnlyList<AnalystCase> Cases,
    string Risks, string WrongIf, double? SizePct, string EntryPlan, string Funding, IReadOnlyList<(string Title, string Url)> Sources, string Confidence, string? Name);

/// <summary>The pitch scorecard: how past pitches did vs SPY since the pitch.</summary>
public sealed record PitchScore(int Count, int Measured, double? AvgReturn, double? AvgExcess, double? HitRate, int Bought, int Passed, int Watched, int Open);

/// <summary>
/// The weekly stock pitch's rules (pure, unit tested): which accounts get a pitch (401(k)-style accounts never; untagged
/// accounts are asked about, not guessed), the weekday schedule, the account's gaps (sectors vs the S&amp;P with broad funds
/// looked through, mix, tax location), the checks a proposed name must pass (quotes, liquidity, no overlap, no wash-sale
/// conflict, not recently pitched or passed, not adding to an overweight sector, fits the tax location), a fit score,
/// size and funding, risk before / after through <see cref="RiskBudget"/>, parsing the agent's replies, and the scorecard.
/// </summary>
public static class PitchRules
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Days after a pitch before the same name can be pitched again (any account).</summary>
    public const int RepitchDays = 84;
    /// <summary>Days after a pass before the same name can come back.</summary>
    public const int PassDays = 180;
    /// <summary>Minimum average daily dollar volume for a single stock / for an ETF.</summary>
    public const decimal MinDollarVolumeStock = 20_000_000m;
    public const decimal MinDollarVolumeEtf = 3_000_000m;
    public const decimal MinPrice = 5m;

    // ---- Eligibility ----

    /// <summary>An employer plan (401(k), 403(b), 457, TSP): pre-tax (or Roth) and the name says so. They're skipped:
    /// their menus are fixed and the user can't buy single names there.</summary>
    public static bool IsEmployerPlan(string? taxType, string? name)
    {
        var n = (name ?? "").ToLowerInvariant();
        if (n.Length == 0) return false;
        var plan = n.Contains("401") || n.Contains("403") || n.Contains("457") || n.Contains("tsp") || n.Contains("thrift savings") || n.Contains("employer plan");
        return plan && (taxType is null || TaxTypes.Normalize(taxType) is TaxTypes.PreTax or TaxTypes.Roth);
    }

    /// <param name="tagged">The retirement profile links this portfolio with a tax type.</param>
    public static PitchEligibility Eligibility(bool tagged, string? taxType, string? name, int stockOrCashHoldings)
    {
        if (IsEmployerPlan(tagged ? taxType : null, name)) return PitchEligibility.EmployerPlan;
        if (!tagged) return PitchEligibility.NeedsTag;
        if (TaxTypes.Normalize(taxType) == TaxTypes.Cash) return PitchEligibility.Empty;
        return stockOrCashHoldings == 0 ? PitchEligibility.Empty : PitchEligibility.Eligible;
    }

    // ---- Schedule ----

    /// <summary>ISO week key, e.g. "2026-W49".</summary>
    public static string WeekKey(DateOnly d) => $"{ISOWeek.GetYear(d.ToDateTime(TimeOnly.MinValue))}-W{ISOWeek.GetWeekOfYear(d.ToDateTime(TimeOnly.MinValue)):00}";

    public static IReadOnlyList<DayOfWeek> ParseDays(string? s)
    {
        var map = new Dictionary<string, DayOfWeek> { ["mon"] = DayOfWeek.Monday, ["tue"] = DayOfWeek.Tuesday, ["wed"] = DayOfWeek.Wednesday, ["thu"] = DayOfWeek.Thursday, ["fri"] = DayOfWeek.Friday, ["sat"] = DayOfWeek.Saturday, ["sun"] = DayOfWeek.Sunday };
        var days = (s ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.Length >= 3 && map.TryGetValue(x[..3].ToLowerInvariant(), out var d) ? d : (DayOfWeek?)null).OfType<DayOfWeek>()
            .Distinct().OrderBy(d => ((int)d + 6) % 7).ToList();
        return days.Count > 0 ? days : [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];
    }

    /// <summary>The weekday account <paramref name="index"/> of <paramref name="count"/> gets its pitch on (spread evenly).</summary>
    public static DayOfWeek SlotFor(int index, int count, IReadOnlyList<DayOfWeek> days) =>
        days[Math.Clamp(count <= 1 ? days.Count / 2 : (int)Math.Round(index * (days.Count - 1) / (double)(count - 1)), 0, days.Count - 1)];

    /// <summary>
    /// Accounts due today: their slot day has come this week (Monday-based) and they haven't had a pitch this week. A
    /// slot missed (kiosk off) catches up on a later day of the same week, never the next week.
    /// </summary>
    public static IReadOnlyList<string> DueToday(IReadOnlyList<string> accounts, DateOnly today, IReadOnlyDictionary<string, string> lastWeek, IReadOnlyList<DayOfWeek> days)
    {
        var ordered = accounts.Order(StringComparer.Ordinal).ToList();
        var week = WeekKey(today);
        var todayIdx = ((int)today.DayOfWeek + 6) % 7;
        var due = new List<string>();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (lastWeek.TryGetValue(ordered[i], out var w) && w == week) continue;
            var slot = ((int)SlotFor(i, ordered.Count, days) + 6) % 7;
            if (slot <= todayIdx) due.Add(ordered[i]);
        }
        return due;
    }

    // ---- The account's gaps ----

    public static string TaxLocationFor(string? taxType) => TaxTypes.Normalize(taxType) switch
    {
        TaxTypes.Roth => "Roth: put the highest expected growth here (it's never taxed); income is wasted shelter.",
        TaxTypes.Hsa => "HSA: long-horizon growth, like a Roth.",
        TaxTypes.PreTax => "Pre-tax IRA: income is sheltered here: bonds, REITs, high dividends; growth is taxed as ordinary income later.",
        TaxTypes.Cash => "Cash account.",
        _ => "Taxable: tax-efficient names: low-dividend growth, broad index ETFs, munis; avoid high-yield, REITs and MLPs (K-1s).",
    };

    /// <summary>The account's equity sectors (broad US funds spread by S&amp;P weights), mix, and under / overweight sectors.</summary>
    public static AccountGaps Gaps(IReadOnlyList<PitchHolding> holdings, string? taxType)
    {
        var total = holdings.Sum(h => Math.Max(0, h.Value));
        if (total <= 0) return new AccountGaps([], 0, 0, 0, 0, [], [], TaxLocationFor(taxType));
        double Pct(decimal v) => (double)(v / total * 100m);
        decimal cash = 0, bonds = 0, intl = 0, other = 0;
        var sectors = new Dictionary<string, decimal>();
        foreach (var h in holdings.Where(h => h.Value > 0))
        {
            if (h.Kind == HoldingKinds.Cash || h.Sector == SectorMap.Cash || h.Theme == "T-bills") cash += h.Value;
            else if (h.Kind == HoldingKinds.Fixed || h.Sector is SectorMap.Bonds or SectorMap.FixedIncome) bonds += h.Value;
            else if (h.Sector == SectorMap.International) intl += h.Value;
            else if (h.Sector == SectorMap.BroadUs)
                foreach (var (s, w) in PortfolioConcerns.SpSectors) sectors[s] = sectors.GetValueOrDefault(s) + h.Value * w / PortfolioConcerns.SpSectors.Values.Sum();
            else if (PortfolioConcerns.SpSectors.ContainsKey(h.Sector)) sectors[h.Sector] = sectors.GetValueOrDefault(h.Sector) + h.Value;
            else other += h.Value;
        }
        var usEq = sectors.Values.Sum();
        var gaps = PortfolioConcerns.SpSectors.Select(kv =>
        {
            var w = usEq > 0 ? (double)(sectors.GetValueOrDefault(kv.Key) / usEq * 100m) : 0;
            return new SectorGap(kv.Key, Math.Round(w, 1), (double)kv.Value, Math.Round((double)kv.Value - w, 1));
        }).OrderByDescending(g => g.Gap).ToList();
        var under = usEq > 0 ? gaps.Where(g => g.Gap >= Math.Max(2, g.Bench * 0.5)).Select(g => g.Sector).ToList() : [];
        var over = usEq > 0 ? gaps.Where(g => -g.Gap >= 10 && g.Weight >= g.Bench * 1.75).Select(g => g.Sector).ToList() : [];
        return new AccountGaps(gaps, Math.Round(Pct(cash), 1), Math.Round(Pct(bonds), 1), Math.Round(Pct(usEq + intl + other), 1), Math.Round(Pct(intl), 1),
            under, over, TaxLocationFor(taxType));
    }

    // ---- Candidate checks ----

    /// <summary>Why a proposed name can't be pitched to this account (empty = it passes every check).</summary>
    public static IReadOnlyList<string> Problems(PitchCandidate c, PitchCheckContext ctx)
    {
        var p = new List<string>();
        var sym = StockMath.NormalizeSymbol(c.Symbol);
        if (!c.Quoted || c.Price is not > 0) { p.Add("doesn't quote on Tradier"); return p; }
        if (c.Price < MinPrice) p.Add($"price under ${MinPrice}");
        var etf = c.Type is "etf" or "fund" || SectorMap.Known(sym) is not null && SectorMap.ConcentrationOf(sym, HoldingKinds.Stock, c.Type) == ConcentrationClass.Fund;
        var dollarVol = (c.AverageVolume ?? 0) * c.Price.Value;
        var min = etf ? MinDollarVolumeEtf : MinDollarVolumeStock;
        if (dollarVol < min) p.Add($"thin trading (average ${dollarVol / 1_000_000m:0.#}M a day, needs ${min / 1_000_000m:0}M)");
        var family = TaxHarvest.FamilyOf(sym);
        if (ctx.AllHoldings.Any(h => h.PortfolioId == ctx.PortfolioId && family.Contains(StockMath.NormalizeSymbol(h.Symbol))))
            p.Add("already held in this account (or the same index)");
        var washes = ctx.AllHoldings.Where(h => family.Contains(StockMath.NormalizeSymbol(h.Symbol)) && h.GainPct < 0
                                                && TaxTypes.Normalize(h.TaxType) == TaxTypes.Taxable).ToList();
        if (washes.Count > 0)
            p.Add($"wash-sale conflict: {string.Join(", ", washes.Select(w => StockMath.NormalizeSymbol(w.Symbol)).Distinct())} is held at a loss in a taxable account (buying would block harvesting it)");
        if (ctx.History.Any(h => StockMath.NormalizeSymbol(h.Symbol) == sym && h.Decision == "pass" && h.Date >= ctx.Today.AddDays(-PassDays)))
            p.Add("you passed on it recently");
        else if (ctx.History.Any(h => StockMath.NormalizeSymbol(h.Symbol) == sym && h.Date >= ctx.Today.AddDays(-RepitchDays)))
            p.Add("pitched recently");
        if (c.Sector is { } s && ctx.Gaps.Overweight.Contains(s)) p.Add($"adds to {s}, already overweight here");
        var tax = TaxTypes.Normalize(ctx.TaxType);
        if (c.Theme is { } th && th.Contains("MLP", StringComparison.OrdinalIgnoreCase) && tax is TaxTypes.PreTax or TaxTypes.Roth or TaxTypes.Hsa)
            p.Add("MLP in a tax-advantaged account (UBTI)");
        if (tax == TaxTypes.Taxable && c.DividendYield >= 4.5) p.Add($"high yield ({c.DividendYield:0.#}%) is tax-inefficient in a taxable account");
        return p;
    }

    /// <summary>How well a name fits the account (0-100): fills an underweight sector, matches the tax location, avoids
    /// what's already big. Ranks names that passed every check.</summary>
    public static double FitScore(PitchCandidate c, AccountGaps g, string? taxType)
    {
        var score = 50.0;
        if (c.Sector is { } s)
        {
            var gap = g.Sectors.FirstOrDefault(x => x.Sector == s);
            if (gap is not null) score += Math.Clamp(gap.Gap, -15, 25);
            if (g.Underweight.Contains(s)) score += 10;
            if (s == SectorMap.International && g.IntlPct < 10) score += 15;
            if (s == SectorMap.BroadUs) score += 5;
        }
        var y = c.DividendYield ?? 0;
        switch (TaxTypes.Normalize(taxType))
        {
            case TaxTypes.Taxable: score += y < 1.5 ? 8 : y > 3 ? -10 : 0; break;
            case TaxTypes.PreTax: score += y >= 3 ? 10 : 0; break;
            case TaxTypes.Roth or TaxTypes.Hsa: score += y < 1.5 ? 8 : y > 3 ? -6 : 0; break;
        }
        return Math.Round(Math.Clamp(score, 0, 100), 1);
    }

    // ---- Size and funding ----

    /// <summary>Suggested size in % of the account: single stocks 2-5% (3% at most above 40% volatility), funds 3-8%,
    /// scaled to the gap; the starter is half (at least 1%).</summary>
    public static (double Recommended, double Starter) Size(double gapPct, double? volPct, bool single)
    {
        double rec = single ? Math.Clamp(gapPct, 2, 5) : Math.Clamp(gapPct, 3, 8);
        if (single && volPct > 40) rec = Math.Min(rec, 3);
        rec = Math.Round(rec * 2, MidpointRounding.AwayFromZero) / 2;
        var starter = Math.Max(1, Math.Round(rec, MidpointRounding.AwayFromZero) / 2);
        return (rec, Math.Round(starter * 2, MidpointRounding.AwayFromZero) / 2);
    }

    /// <summary>Where the money comes from: cash when it covers the size and leaves a 2% reserve, else a trim of the
    /// biggest position in an overweight sector (or the biggest single stock); (source symbol or "cash", description).
    /// <paramref name="reservedPct"/> (percent of the account) is cash the retirement plan keeps for its cash bucket
    /// (<see cref="AllocationTargets.SpendableCash"/>): it's never spent on a pitch, and the text says why.</summary>
    public static (string Source, string Text) Funding(IReadOnlyList<PitchHolding> holdings, AccountGaps g, double sizePct, double reservedPct = 0, string? reserveNote = null)
    {
        var reserved = Math.Clamp(reservedPct, 0, g.CashPct);
        var free = g.CashPct - reserved;
        var why0 = reserved >= 0.5 ? $" ({reserved:0.#}% of the account is held back: {(string.IsNullOrWhiteSpace(reserveNote) ? "your plan's cash bucket" : reserveNote)})" : "";
        if (free >= sizePct + 2) return ("cash", $"cash ({free:0.#}% of the account free now, {free - sizePct:0.#}% after){why0}");
        var total = holdings.Sum(h => Math.Max(0, h.Value));
        if (total <= 0) return ("cash", "new money" + why0);
        var trim = holdings.Where(h => h.Kind == HoldingKinds.Stock && h.Value > 0 && g.Overweight.Contains(h.Sector)).OrderByDescending(h => h.Value).FirstOrDefault()
                   ?? holdings.Where(h => h.Kind == HoldingKinds.Stock && h.Single && h.Value > 0).OrderByDescending(h => h.Value).FirstOrDefault();
        if (trim is null) return ("cash", (free > 0 ? $"cash ({free:0.#}%) plus new money" : "new money") + why0);
        var w = (double)(trim.Value / total * 100m);
        var why = g.Overweight.Contains(trim.Sector) ? $"overweight {trim.Sector}" : "the biggest single stock";
        var lossNote = trim.GainPct < 0 ? " (at a loss, so the trim also harvests it in a taxable account)" : "";
        return (trim.Symbol, $"{(free >= 1 ? $"cash ({free:0.#}%) and " : "")}a trim of {trim.Symbol} ({w:0.#}% of the account, {why}){lossNote}{why0}");
    }

    // ---- Risk before / after ----

    /// <summary>Risk of the account before and after buying <paramref name="amount"/> of the candidate, funded from cash
    /// (cash assets shrink pro rata) or from <paramref name="fundFrom"/>. Null when there's too little history.</summary>
    public static PitchRiskImpact? RiskImpact(RiskInput before, RiskAsset candidate, string fundFrom, decimal amount)
    {
        if (amount <= 0) return null;
        var b = RiskBudget.Compute(before);
        var assets = before.Assets.ToList();
        var left = amount;
        if (fundFrom != "cash" && assets.FindIndex(a => a.Symbol.Equals(fundFrom, StringComparison.OrdinalIgnoreCase)) is var ti and >= 0)
        {
            var take = Math.Min(left, assets[ti].Value);
            assets[ti] = assets[ti] with { Value = assets[ti].Value - take };
            left -= take;
        }
        var cashIdx = Enumerable.Range(0, assets.Count).Where(i => RiskBudget.IsZeroVol(assets[i]) && assets[i].Kind == HoldingKinds.Cash).ToList();
        var cashTotal = cashIdx.Sum(i => assets[i].Value);
        if (left > 0 && cashTotal > 0)
        {
            var share = Math.Min(1m, left / cashTotal);
            foreach (var i in cashIdx) assets[i] = assets[i] with { Value = assets[i].Value * (1 - share) };
        }
        var existing = assets.FindIndex(a => a.Symbol.Equals(candidate.Symbol, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0) assets[existing] = assets[existing] with { Value = assets[existing].Value + amount };
        else assets.Add(candidate with { Value = amount });
        assets = assets.Where(a => a.Value > 0).ToList();
        var a2 = RiskBudget.Compute(before with { Assets = assets });
        if (a2.Vol <= 0 && b.Vol <= 0) return null;
        var pos = a2.Positions.FirstOrDefault(p => p.Symbol.Equals(candidate.Symbol, StringComparison.OrdinalIgnoreCase));
        return new PitchRiskImpact(b.Vol, a2.Vol, b.Beta, a2.Beta, b.EquityEquivalentPct, a2.EquityEquivalentPct, pos?.RiskShare, pos?.Weight ?? 0, a2.Observations);
    }

    // ---- The agent's replies ----

    /// <summary>The proposal turn's reply: up to 6 tickers with a one-line why, in the agent's order.</summary>
    public static IReadOnlyList<(string Symbol, string Why)> ParseProposals(string? reply)
    {
        var o = Obj(reply);
        var list = new List<(string, string)>();
        foreach (var n in o?["candidates"] as JsonArray ?? [])
        {
            if (n is not JsonObject c || S(c, "symbol") is not { } s) continue;
            var sym = StockMath.NormalizeSymbol(s);
            if (sym.Length is 0 or > 10 || !sym.All(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-')) continue;
            if (list.Any(x => x.Item1 == sym)) continue;
            list.Add((sym, ScheduledJobRules.Short(InsightStory.Plain(S(c, "why") ?? ""), 240)));
            if (list.Count == 6) break;
        }
        return list;
    }

    /// <summary>The pitch turn's reply (every text masked for account totals); null when unreadable.</summary>
    public static PitchContent? ParsePitch(string? reply, IEnumerable<decimal> sensitive)
    {
        var amounts = sensitive.ToList();
        string Clean(string? s, int max) => ScheduledJobRules.Short(MonitorPrivacy.Redact(InsightStory.Plain(s ?? ""), amounts), max);
        var o = Obj(reply);
        if (o is null) return null;
        var thesis = Clean(S(o, "thesis"), 300);
        if (thesis.Length == 0) return null;
        var cases = new List<AnalystCase>();
        foreach (var name in new[] { "bull", "base", "bear" })
        {
            if (o[name] is not JsonObject c) continue;
            var p = D(c, "probability");
            if (p > 1) p /= 100;
            var t = D(c, "target");
            cases.Add(new AnalystCase(name, t is > 0 and < 1e7 ? Math.Round((decimal)t.Value, 2) : null, p is >= 0 and <= 1 ? Math.Round(p.Value, 2) : null, Clean(S(c, "thesis"), 400)));
        }
        var sum = cases.Sum(c => c.Probability ?? 0);
        if (sum > 0 && Math.Abs(sum - 1) > 0.02 && cases.All(c => c.Probability is not null))
            cases = cases.Select(c => c with { Probability = Math.Round(c.Probability!.Value / sum, 2) }).ToList();
        var cats = new List<AnalystCatalyst>();
        foreach (var n in o["catalysts"] as JsonArray ?? [])
            if (n is JsonObject c && Clean(S(c, "what"), 240) is { Length: > 0 } what && cats.Count < 6)
                cats.Add(new AnalystCatalyst(Clean(S(c, "when"), 40), what));
        var sources = new List<(string, string)>();
        foreach (var n in o["sources"] as JsonArray ?? [])
            if (n is JsonObject so && S(so, "url") is { } url && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
                sources.Add((S(so, "title") is { Length: > 0 } t ? Clean(t, 120) : u.Host, url));
        var size = D(o, "sizePct");
        var conf = (S(o, "confidence") ?? "").Trim().ToLowerInvariant();
        return new PitchContent(thesis, Clean(S(o, "fit"), 900), Clean(S(o, "valuation"), 900), cats, cases, Clean(S(o, "risks"), 700), Clean(S(o, "wrongIf"), 400),
            size is > 0 and <= 25 ? Math.Round(size.Value, 1) : null, Clean(S(o, "entryPlan"), 400), Clean(S(o, "funding"), 300),
            sources.DistinctBy(s => s.Item2).Take(8).ToList(), conf is "high" or "medium" or "low" ? conf : "medium", S(o, "name") is { } nm ? Clean(nm, 80) : null);
    }

    internal static JsonObject? Obj(string? reply)
    {
        reply = (reply ?? "").Trim();
        var start = reply.IndexOf('{');
        var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try { return JsonNode.Parse(reply[start..(end + 1)]) as JsonObject; }
        catch (JsonException) { return null; }
    }

    internal static string? S(JsonObject? x, string k) => x?[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s.Trim() : null;

    internal static double? D(JsonObject? x, string k) => x?[k] is JsonValue v
        ? v.TryGetValue<double>(out var d) ? d : v.TryGetValue<string>(out var s) && double.TryParse(s.Trim().TrimStart('$').TrimEnd('%').Replace(",", ""), NumberStyles.Float, Inv, out var p) ? p : null
        : null;

    // ---- Learning from passes, scorecard ----

    /// <summary>What the next proposal prompt is told about past decisions: passes first (newest), then buys, at most 12 lines.</summary>
    public static IReadOnlyList<string> Lessons(IReadOnlyList<PitchPast> history) =>
        history.Where(h => h.Decision is "pass" or "buy" or "starter" or "watch")
            .OrderBy(h => h.Decision == "pass" ? 0 : 1).ThenByDescending(h => h.Date).Take(12)
            .Select(h => $"{(h.Decision == "pass" ? "Passed on" : h.Decision == "watch" ? "Watchlisted" : "Took")} {h.Symbol}{(h.Sector is { } s ? $" ({s})" : "")} on {h.Date:yyyy-MM-dd}" +
                         (h.Note is { Length: > 0 } n ? $": \"{ScheduledJobRules.Short(n, 160)}\"" : ""))
            .ToList();

    /// <summary>The name's return and SPY's since the pitch (percent), and the difference.</summary>
    public static (double? Return, double? Spy, double? Excess) SincePitch(decimal entry, decimal? now, decimal? spyEntry, decimal? spyNow)
    {
        double? r = entry > 0 && now is > 0 ? Math.Round((double)((now.Value / entry - 1) * 100m), 1) : null;
        double? s = spyEntry is > 0 && spyNow is > 0 ? Math.Round((double)((spyNow.Value / spyEntry.Value - 1) * 100m), 1) : null;
        return (r, s, r is { } a && s is { } b ? Math.Round(a - b, 1) : null);
    }

    public static PitchScore Score(IReadOnlyList<(double? Return, double? Excess, string Decision)> pitches)
    {
        var measured = pitches.Where(p => p.Return is not null).ToList();
        var withSpy = measured.Where(p => p.Excess is not null).ToList();
        return new PitchScore(pitches.Count, measured.Count,
            measured.Count > 0 ? Math.Round(measured.Average(p => p.Return!.Value), 1) : null,
            withSpy.Count > 0 ? Math.Round(withSpy.Average(p => p.Excess!.Value), 1) : null,
            withSpy.Count > 0 ? Math.Round(withSpy.Count(p => p.Excess > 0) * 100.0 / withSpy.Count, 0) : null,
            pitches.Count(p => p.Decision is "buy" or "starter"), pitches.Count(p => p.Decision == "pass"), pitches.Count(p => p.Decision == "watch"),
            pitches.Count(p => p.Decision is "open" or ""));
    }

    /// <summary>Workstream option ids for a pitch: "pitch:&lt;id&gt;:buy|starter|watch|pass" (found again when acted on).</summary>
    public static string OptionId(string pitchId, string choice) => $"pitch:{pitchId}:{choice}";

    /// <summary>(pitch id, choice) from an option id, or null.</summary>
    public static (string Id, string Choice)? FromOptionId(string? option)
    {
        if (option is null || !option.StartsWith("pitch:", StringComparison.Ordinal)) return null;
        var parts = option.Split(':');
        return parts.Length == 3 && parts[2] is "buy" or "starter" or "watch" or "pass" && parts[1].Length is > 0 and <= 40 ? (parts[1], parts[2]) : null;
    }
}
