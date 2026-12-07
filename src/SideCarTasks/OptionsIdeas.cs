using System.Globalization;
using SideCarTasks.Retirement;

namespace SideCarTasks;

/// <summary>One leg at expiry: an option (Type call / put) or the stock (Type "stock", Strike = entry price).
/// Quantity is in contracts (stock: shares / 100), positive long, negative short; Premium per share paid (+) or received (−
/// is expressed by a short quantity with a positive premium).</summary>
public sealed record OptionLeg(string Type, decimal Strike, int Quantity, decimal Premium);

/// <summary>An idea's numbers: P/L per the whole position in $, breakevens, probabilities (percent), yields.</summary>
public sealed record OptionMetrics(decimal NetPremium, decimal? MaxProfit, decimal? MaxLoss, IReadOnlyList<decimal> Breakevens, double Pop, double? Assignment,
    decimal Capital, double? YieldPct, double? AnnualizedPct, double NetDelta, double ThetaPerDay, double VegaPerPoint, double Gamma);

/// <summary>What an idea needs to know about the underlying and the account.</summary>
public sealed record OptionIdeaContext(string Symbol, decimal Spot, double Iv, double RiskFree, double DividendYield, DateOnly Today,
    decimal? CostPerShare = null, decimal SharesHeld = 0, decimal AccountCash = 0, decimal AccountValue = 0,
    DateOnly? ExDividend = null, decimal? DividendAmount = null, DateOnly? Earnings = null);

/// <summary>A built idea (pure): strategy, legs with their option quotes, metrics, flags and a score for ranking.</summary>
public sealed record OptionIdea(string Strategy, string Symbol, DateOnly Expiration, int Dte, int Contracts, IReadOnlyList<OptionLeg> Legs,
    IReadOnlyList<OptionQuote> Quotes, OptionMetrics Metrics, double CollateralPctOfAccount, IReadOnlyList<string> Flags, string Fit, string Management, double Score);

/// <summary>An idea's result at expiry from later quotes.</summary>
public sealed record OptionOutcome(string Result, decimal PnL, double ReturnPct, decimal ExpiryPrice);

/// <summary>
/// Weekly options ideas (pure, unit tested): which strategies an account may use (approval level 1 covered calls /
/// cash-secured puts, 2 + long options (collars), 3 + defined-risk spreads, 4 naked, never proposed; IRAs / Roths / HSAs
/// never naked or on margin), the expiry and strike picks by delta with a liquidity filter, the payoff at expiry of any
/// set of legs (max profit / loss, breakevens, probability of profit from the IV), assignment probability, yields,
/// position greeks, earnings / ex-dividend in the window and early-assignment risk, the management plan, ranking to 3
/// ideas and the outcome at expiry.
/// </summary>
public static class OptionsIdeaRules
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    public const string CoveredCall = "covered_call";
    public const string CashSecuredPut = "cash_secured_put";
    public const string Collar = "collar";
    public const string BullPutSpread = "bull_put_spread";

    public static string Label(string strategy) => strategy switch
    {
        CoveredCall => "Covered call", CashSecuredPut => "Cash-secured put", Collar => "Collar", BullPutSpread => "Bull put spread", _ => strategy,
    };

    /// <summary>Strategies allowed at an approval level in an account of this tax type (unknown level = 1).</summary>
    public static IReadOnlyList<string> Allowed(int? level, string? taxType)
    {
        var l = Math.Clamp(level ?? 1, 1, 4);
        var list = new List<string> { CoveredCall, CashSecuredPut };
        if (l >= 2) list.Add(Collar);
        if (l >= 3) list.Add(BullPutSpread); // defined risk; in an IRA the width is cash-secured (no margin)
        return list;
    }

    // ---- Expiry and strikes ----

    /// <summary>The expiration nearest <paramref name="target"/> days out within [min, max] DTE; null if none.</summary>
    public static DateOnly? PickExpiration(IReadOnlyList<DateOnly> expirations, DateOnly today, int min = 25, int max = 50, int target = 38) =>
        expirations.Where(e => e.DayNumber - today.DayNumber is var d && d >= min && d <= max).OrderBy(e => Math.Abs(e.DayNumber - today.DayNumber - target)).Cast<DateOnly?>().FirstOrDefault();

    /// <summary>Fills in IV and greeks from the mid when the chain didn't carry them (Black-Scholes).</summary>
    public static OptionQuote WithGreeks(OptionQuote q, decimal spot, DateOnly today, double r, double divYield)
    {
        var t = Math.Max(1, q.Expiration.DayNumber - today.DayNumber) / 365.0;
        var iv = q.Iv is > 0.01 and < 5 ? q.Iv : q.Mid is { } m ? OptionsMath.ImpliedVol(q.Type, (double)m, (double)spot, (double)q.Strike, t, r, divYield) : null;
        if (iv is null) return q;
        if (q.Delta is not null && q.Theta is not null && q.Vega is not null && q.Gamma is not null) return q with { Iv = iv };
        var g = OptionsMath.Greeks(q.Type, (double)spot, (double)q.Strike, t, r, iv.Value, divYield);
        return q with { Iv = iv, Delta = q.Delta ?? g.Delta, Gamma = q.Gamma ?? g.Gamma, Theta = q.Theta ?? g.Theta, Vega = q.Vega ?? g.Vega };
    }

    /// <summary>The liquid option of a type whose |delta| is closest to the target within [lo, hi] (OTM side only).</summary>
    public static OptionQuote? ByDelta(IReadOnlyList<OptionQuote> chain, string type, double target, double lo, double hi, decimal spot)
    {
        var call = OptionsMath.IsCall(type);
        return chain.Where(q => OptionsMath.IsCall(q.Type) == call && q.Delta is { } d && Math.Abs(d) >= lo && Math.Abs(d) <= hi
                                && (call ? q.Strike > spot : q.Strike < spot) && OptionsMath.Liquid(q))
            .OrderBy(q => Math.Abs(Math.Abs(q.Delta!.Value) - target)).FirstOrDefault();
    }

    // ---- Payoff at expiry ----

    /// <summary>P/L of the legs at expiry price <paramref name="s"/> ($, whole position: 100 shares per contract).</summary>
    public static decimal PayoffAt(IReadOnlyList<OptionLeg> legs, decimal s)
    {
        decimal pnl = 0;
        foreach (var l in legs)
        {
            var value = l.Type switch { "stock" => s, "call" => Math.Max(0, s - l.Strike), _ => Math.Max(0, l.Strike - s) };
            pnl += l.Quantity * 100m * (value - l.Premium);
        }
        return pnl;
    }

    /// <summary>Max profit / loss (null = unlimited), breakevens and probability of profit (lognormal at the IV).</summary>
    public static (decimal? MaxProfit, decimal? MaxLoss, List<decimal> Breakevens, double Pop) Payoff(IReadOnlyList<OptionLeg> legs, decimal spot, double iv, double t, double r = 0, double q = 0)
    {
        var points = legs.Where(l => l.Type != "stock").Select(l => l.Strike).Append(0m).Distinct().Order().ToList();
        var top = Math.Max(points.Max(), spot) * 3 + 1;
        points.Add(top);
        var values = points.Select(p => PayoffAt(legs, p)).ToList();
        // Slope beyond the last point (shares long net of short calls): unlimited when positive.
        var slope = legs.Sum(l => l.Type == "stock" || l.Type == "call" ? l.Quantity * 100m : 0);
        decimal? maxProfit = slope > 0 ? null : values.Max();
        decimal? maxLoss = values.Min() < 0 ? -values.Min() : 0;
        if (slope < 0) maxLoss = null;
        var be = new List<decimal>();
        for (var i = 0; i + 1 < points.Count; i++)
        {
            var (a, b) = (values[i], values[i + 1]);
            if (a == 0 && i > 0) be.Add(points[i]);
            else if (a < 0 != b < 0 && b != 0)
                be.Add(Math.Round(points[i] + (points[i + 1] - points[i]) * (-a) / (b - a), 2));
        }
        if (values[^1] == 0 && points.Count > 1) be.Add(points[^1]);
        be = be.Where(x => x > 0 && x < top).Distinct().Order().ToList();
        // Probability of profit: the share of the lognormal falling where the payoff is positive (midpoints between breakevens).
        var edges = new List<decimal> { 0 };
        edges.AddRange(be);
        edges.Add(top * 10);
        double pop = 0;
        for (var i = 0; i + 1 < edges.Count; i++)
        {
            var mid = edges[i] == 0 ? edges[i + 1] / 2 : edges[i + 1] >= top * 10 ? edges[i] * 1.5m : (edges[i] + edges[i + 1]) / 2;
            if (PayoffAt(legs, mid) <= 0) continue;
            var pLo = edges[i] <= 0 ? 1 : OptionsMath.ProbAbove((double)spot, (double)edges[i], t, iv, r, q);
            var pHi = edges[i + 1] >= top * 10 ? 0 : OptionsMath.ProbAbove((double)spot, (double)edges[i + 1], t, iv, r, q);
            pop += pLo - pHi;
        }
        return (maxProfit, maxLoss, be, Math.Round(Math.Clamp(pop, 0, 1) * 100, 0));
    }

    // ---- Building ideas ----

    /// <summary>Covered call: short one call per 100 shares held at ~0.25 delta (0.15-0.35).</summary>
    public static OptionIdea? BuildCoveredCall(OptionIdeaContext c, IReadOnlyList<OptionQuote> chain, DateOnly exp)
    {
        var contracts = (int)Math.Floor(c.SharesHeld / 100m);
        if (contracts < 1) return null;
        var call = ByDelta(chain, "call", 0.25, 0.15, 0.35, c.Spot);
        if (call?.Mid is not { } prem) return null;
        var legs = new List<OptionLeg> { new("stock", c.Spot, contracts, c.Spot), new("call", call.Strike, -contracts, prem) };
        return Finish(CoveredCall, c, exp, contracts, legs, [call], capital: c.Spot * 100 * contracts, yieldBase: c.Spot);
    }

    /// <summary>Cash-secured put at ~0.25 delta funded by the account's cash (as many contracts as cash allows, at most
    /// 10% of the account's value, at least one).</summary>
    public static OptionIdea? BuildCashSecuredPut(OptionIdeaContext c, IReadOnlyList<OptionQuote> chain, DateOnly exp)
    {
        var put = ByDelta(chain, "put", 0.25, 0.15, 0.35, c.Spot);
        if (put?.Mid is not { } prem) return null;
        var per = put.Strike * 100;
        var cap = Math.Min(c.AccountCash, c.AccountValue > 0 ? Math.Max(per, c.AccountValue * 0.10m) : c.AccountCash);
        var contracts = (int)Math.Floor(cap / per);
        if (contracts < 1) return null;
        var legs = new List<OptionLeg> { new("put", put.Strike, -contracts, prem) };
        return Finish(CashSecuredPut, c, exp, contracts, legs, [put], capital: per * contracts, yieldBase: put.Strike);
    }

    /// <summary>Collar on a big gain: buy a ~0.25-delta put, sell a call (0.20-0.35 delta) that pays for most of it.</summary>
    public static OptionIdea? BuildCollar(OptionIdeaContext c, IReadOnlyList<OptionQuote> chain, DateOnly exp)
    {
        var contracts = (int)Math.Floor(c.SharesHeld / 100m);
        if (contracts < 1) return null;
        var put = ByDelta(chain, "put", 0.25, 0.15, 0.35, c.Spot);
        if (put?.Mid is not { } pp) return null;
        // The call whose premium comes closest to the put's (a near zero-cost collar), within 0.15-0.40 delta.
        var call = chain.Where(q => OptionsMath.IsCall(q.Type) && q.Strike > c.Spot && q.Delta is { } d && d >= 0.15 && d <= 0.40 && OptionsMath.Liquid(q) && q.Mid is not null)
            .OrderBy(q => Math.Abs(q.Mid!.Value - pp)).FirstOrDefault();
        if (call?.Mid is not { } cp) return null;
        var legs = new List<OptionLeg> { new("stock", c.Spot, contracts, c.Spot), new("put", put.Strike, contracts, pp), new("call", call.Strike, -contracts, cp) };
        return Finish(Collar, c, exp, contracts, legs, [put, call], capital: c.Spot * 100 * contracts, yieldBase: c.Spot);
    }

    /// <summary>Bull put spread: sell a ~0.30-delta put, buy the put about 5% lower (defined risk; the width is the collateral).</summary>
    public static OptionIdea? BuildBullPutSpread(OptionIdeaContext c, IReadOnlyList<OptionQuote> chain, DateOnly exp)
    {
        var shortPut = ByDelta(chain, "put", 0.30, 0.20, 0.40, c.Spot);
        if (shortPut?.Mid is not { } sp) return null;
        var wantLow = shortPut.Strike - Math.Max(1, Math.Round(c.Spot * 0.05m));
        var longPut = chain.Where(q => !OptionsMath.IsCall(q.Type) && q.Strike < shortPut.Strike && OptionsMath.Liquid(q) && q.Mid is not null)
            .OrderBy(q => Math.Abs(q.Strike - wantLow)).FirstOrDefault();
        if (longPut?.Mid is not { } lp || sp - lp <= 0) return null;
        var width = (shortPut.Strike - longPut.Strike) * 100;
        var cap = Math.Min(c.AccountCash, c.AccountValue > 0 ? Math.Max(width, c.AccountValue * 0.05m) : c.AccountCash);
        var contracts = Math.Min(10, (int)Math.Floor(cap / width));
        if (contracts < 1) return null;
        var legs = new List<OptionLeg> { new("put", shortPut.Strike, -contracts, sp), new("put", longPut.Strike, contracts, lp) };
        return Finish(BullPutSpread, c, exp, contracts, legs, [shortPut, longPut], capital: width * contracts, yieldBase: null);
    }

    private static OptionIdea Finish(string strategy, OptionIdeaContext c, DateOnly exp, int contracts, List<OptionLeg> legs, IReadOnlyList<OptionQuote> quotes, decimal capital, decimal? yieldBase)
    {
        var dte = Math.Max(1, exp.DayNumber - c.Today.DayNumber);
        var t = dte / 365.0;
        var iv = quotes.Select(q => q.Iv).OfType<double>().DefaultIfEmpty(c.Iv).Average();
        var (maxP, maxL, be, pop) = Payoff(legs, c.Spot, iv, t, c.RiskFree, c.DividendYield);
        // Net premium per share across the option legs (received > 0).
        var net = -legs.Where(l => l.Type != "stock").Sum(l => l.Quantity * l.Premium) / contracts;
        double? yieldPct = null, annual = null;
        if (strategy == BullPutSpread && maxL is > 0 && maxP is { } mp) yieldPct = (double)(mp / maxL.Value * 100);
        else if (yieldBase is > 0 && strategy != Collar) yieldPct = (double)(net / yieldBase.Value * 100);
        if (yieldPct is { } y) { yieldPct = Math.Round(y, 2); annual = Math.Round(y * 365 / dte, 1); }
        // Assignment: the short leg finishes in the money.
        var shortLeg = legs.FirstOrDefault(l => l.Type != "stock" && l.Quantity < 0);
        double? assign = shortLeg is null ? null : Math.Round((shortLeg.Type == "call"
            ? OptionsMath.ProbAbove((double)c.Spot, (double)shortLeg.Strike, t, iv, c.RiskFree, c.DividendYield)
            : 1 - OptionsMath.ProbAbove((double)c.Spot, (double)shortLeg.Strike, t, iv, c.RiskFree, c.DividendYield)) * 100, 0);
        double delta = 0, theta = 0, vega = 0, gamma = 0;
        foreach (var l in legs)
        {
            if (l.Type == "stock") { delta += l.Quantity * 100; continue; }
            var q = quotes.FirstOrDefault(x => x.Strike == l.Strike && OptionsMath.IsCall(x.Type) == (l.Type == "call"));
            delta += l.Quantity * 100 * (q?.Delta ?? 0);
            theta += l.Quantity * 100 * (q?.Theta ?? 0);
            vega += l.Quantity * 100 * (q?.Vega ?? 0);
            gamma += l.Quantity * 100 * (q?.Gamma ?? 0);
        }
        var metrics = new OptionMetrics(Math.Round(net, 3), maxP is { } p ? Math.Round(p, 0) : null, maxL is { } m ? Math.Round(m, 0) : null, be, pop, assign,
            Math.Round(capital, 0), yieldPct, annual, Math.Round(delta, 0), Math.Round(theta, 2), Math.Round(vega, 2), Math.Round(gamma, 3));
        var flags = Flags(strategy, c, exp, legs, quotes);
        var collPct = c.AccountValue > 0 ? Math.Round((double)(capital / c.AccountValue * 100), 1) : 0;
        var idea = new OptionIdea(strategy, c.Symbol, exp, dte, contracts, legs, quotes, metrics, collPct, flags, FitLine(strategy, c, legs, metrics, dte), Management(strategy, legs), 0);
        return idea with { Score = Score(idea) };
    }

    /// <summary>Earnings and ex-dividend inside the window, early assignment risk on short calls before ex-div, wide quotes.</summary>
    public static List<string> Flags(string strategy, OptionIdeaContext c, DateOnly exp, IReadOnlyList<OptionLeg> legs, IReadOnlyList<OptionQuote> quotes)
    {
        var f = new List<string>();
        if (c.Earnings is { } e && e >= c.Today && e <= exp) f.Add($"Earnings {e:MMM d} inside the window: the move can blow through the strike");
        if (c.ExDividend is { } x && x >= c.Today && x <= exp)
        {
            f.Add($"Ex-dividend {x:MMM d}{(c.DividendAmount is { } d ? $" (${d:0.00})" : "")} inside the window");
            var shortCall = legs.FirstOrDefault(l => l.Type == "call" && l.Quantity < 0);
            if (shortCall is not null && c.DividendAmount is { } div)
            {
                var q = quotes.FirstOrDefault(z => OptionsMath.IsCall(z.Type) && z.Strike == shortCall.Strike);
                var extrinsicAtEx = q?.Mid is { } m ? m - Math.Max(0, c.Spot - shortCall.Strike) : 0;
                if (c.Spot >= shortCall.Strike * 0.97m || extrinsicAtEx < div)
                    f.Add("Early assignment risk before ex-div if the call is in the money and its time value is under the dividend");
            }
        }
        foreach (var q in quotes)
            if (OptionsMath.SpreadPct(q.Bid, q.Ask) is > 0.06) f.Add($"{q.Strike:0.##} {q.Type}: spread {OptionsMath.SpreadPct(q.Bid, q.Ask) * 100:0}% of mid, work a limit near the mid");
        return f;
    }

    private static string FitLine(string strategy, OptionIdeaContext c, IReadOnlyList<OptionLeg> legs, OptionMetrics m, int dte)
    {
        string K(string type, int sign) => legs.FirstOrDefault(l => l.Type == type && Math.Sign(l.Quantity) == sign)?.Strike.ToString("0.##", Us) ?? "?";
        return strategy switch
        {
            CoveredCall => $"Caps {c.Symbol} upside at ${K("call", -1)} for {m.YieldPct:0.0}% in {dte} days ({m.AnnualizedPct:0}% a year){(c.CostPerShare is { } cps && cps > 0 ? $"; called away it's {(decimal.Parse(K("call", -1), Us) / cps - 1) * 100:+0;-0}% vs your cost" : "")}",
            CashSecuredPut => $"Paid {m.YieldPct:0.0}% ({m.AnnualizedPct:0}% a year) to agree to buy {c.Symbol} at ${K("put", -1)}, {(1 - decimal.Parse(K("put", -1), Us) / c.Spot) * 100:0.#}% below today",
            Collar => $"Locks in {c.Symbol} between ${K("put", 1)} and ${K("call", -1)} for {dte} days at a net {(m.NetPremium >= 0 ? "credit" : "cost")} of ${Math.Abs(m.NetPremium):0.00}/share",
            BullPutSpread => $"Collects ${m.NetPremium:0.00}/share betting {c.Symbol} stays above ${K("put", -1)}; risk capped at ${m.MaxLoss:#,0}",
            _ => "",
        };
    }

    /// <summary>The exit / management plan per strategy.</summary>
    public static string Management(string strategy, IReadOnlyList<OptionLeg> legs) => strategy switch
    {
        CoveredCall => "Buy back at 50% of the premium; if the stock runs through the strike with 2+ weeks left, roll up and out for a credit or let the shares go; inside a week, let it expire or be called.",
        CashSecuredPut => "Buy back at 50% of the premium; if it drops through the strike, roll down and out for a credit or take the shares at your price; never roll for a debit.",
        Collar => "Hold to expiry; if the stock rallies to the call, roll the call up and out; if it falls to the put, the floor works: sell the put for its value or exercise.",
        BullPutSpread => "Take profit at 50% of the credit; close if the short strike is breached with 2+ weeks left; never hold through expiry with the short put in the money.",
        _ => "",
    };

    /// <summary>Ranking score: annualized yield weighted by the chance of profit, with a bonus for rich IV and a penalty
    /// for flags; collars by how much downside they protect for the cost.</summary>
    public static double Score(OptionIdea i, double? ivRank = null)
    {
        var m = i.Metrics;
        var spot = i.Legs.FirstOrDefault(l => l.Type == "stock")?.Strike ?? 0;
        double s = i.Strategy switch
        {
            // Protection, not income: worth about a good income idea when it's near zero cost.
            Collar => spot > 0 && m.NetPremium >= -0.005m * spot ? 12 : 6,
            // A spread's return is on the capital at risk (not comparable with a covered position's yield): weighted down.
            BullPutSpread => Math.Min(40, (m.AnnualizedPct ?? 0) * 0.1) * m.Pop / 100,
            _ => Math.Min(40, m.AnnualizedPct ?? 0) * m.Pop / 100,
        };
        if (ivRank is { } r) s += (r - 50) / 5;
        s -= i.Flags.Count(f => f.StartsWith("Earnings", StringComparison.Ordinal)) * 8;
        s -= i.Flags.Count(f => f.Contains("spread", StringComparison.Ordinal)) * 3;
        if (i.CollateralPctOfAccount > 15) s -= (i.CollateralPctOfAccount - 15) / 2;
        return Math.Round(s, 2);
    }

    /// <summary>The best <paramref name="n"/> ideas: one per underlying, at most two per account, different strategies first.</summary>
    public static IReadOnlyList<T> PickTop<T>(IReadOnlyList<T> ideas, Func<T, (string Account, string Symbol, string Strategy, double Score)> key, int n = 3)
    {
        var picked = new List<T>();
        var ordered = ideas.OrderByDescending(i => key(i).Score).ToList();
        foreach (var pass in new[] { true, false })
            foreach (var i in ordered)
            {
                if (picked.Count == n) return picked;
                var k = key(i);
                if (picked.Contains(i) || picked.Any(p => key(p).Symbol == k.Symbol) || picked.Count(p => key(p).Account == k.Account) >= 2) continue;
                if (pass && picked.Any(p => key(p).Strategy == k.Strategy)) continue;
                picked.Add(i);
            }
        return picked;
    }

    /// <summary>The idea's result at expiry from the underlying's closing price then.</summary>
    public static OptionOutcome Outcome(string strategy, IReadOnlyList<OptionLeg> legs, decimal expiryPrice, decimal capital)
    {
        // P/L of the option legs only (shares held anyway are counted for collars and covered calls as "called away" / kept).
        var optionLegs = legs.Where(l => l.Type != "stock").ToList();
        var pnl = PayoffAt(optionLegs, expiryPrice);
        var shortLeg = optionLegs.FirstOrDefault(l => l.Quantity < 0);
        var itm = shortLeg is not null && (shortLeg.Type == "call" ? expiryPrice > shortLeg.Strike : expiryPrice < shortLeg.Strike);
        var result = strategy switch
        {
            CoveredCall => itm ? "Called away" : "Expired, kept the premium",
            CashSecuredPut => itm ? "Assigned the shares" : "Expired, kept the premium",
            Collar => expiryPrice < optionLegs.First(l => l.Type == "put").Strike ? "Floor used" : itm ? "Capped at the call" : "Expired between the strikes",
            BullPutSpread => expiryPrice >= shortLeg!.Strike ? "Expired, kept the credit" : pnl < 0 ? "Loss" : "Partial",
            _ => itm ? "In the money" : "Expired",
        };
        return new OptionOutcome(result, Math.Round(pnl, 0), capital > 0 ? Math.Round((double)(pnl / capital * 100), 2) : 0, expiryPrice);
    }

    /// <summary>The opt- turn's reply: per idea id, the rationale, the recommendation (place / adjust / pass), confidence
    /// and an adjustment (other strikes) when it suggests one. Text masked for account totals.</summary>
    public static Dictionary<string, (string Rationale, string Recommendation, string Confidence, string Adjust)> ParseRationales(string? reply, IEnumerable<decimal> sensitive)
    {
        var amounts = sensitive.ToList();
        string Clean(string? s, int max) => ScheduledJobRules.Short(MonitorPrivacy.Redact(InsightStory.Plain(s ?? ""), amounts), max);
        var result = new Dictionary<string, (string, string, string, string)>(StringComparer.Ordinal);
        var o = PitchRules.Obj(reply);
        foreach (var n in o?["ideas"] as System.Text.Json.Nodes.JsonArray ?? [])
        {
            if (n is not System.Text.Json.Nodes.JsonObject i || PitchRules.S(i, "id") is not { } id) continue;
            var rec = (PitchRules.S(i, "recommendation") ?? "place").ToLowerInvariant();
            var conf = (PitchRules.S(i, "confidence") ?? "medium").ToLowerInvariant();
            result[id] = (Clean(PitchRules.S(i, "rationale"), 1200), rec is "place" or "adjust" or "pass" ? rec : "place",
                conf is "high" or "medium" or "low" ? conf : "medium", Clean(PitchRules.S(i, "adjust"), 300));
        }
        return result;
    }

    /// <summary>Workstream option ids for an idea: "opt:&lt;id&gt;:place|adjust|pass".</summary>
    public static string OptionId(string ideaId, string choice) => $"opt:{ideaId}:{choice}";

    public static (string Id, string Choice)? FromOptionId(string? option)
    {
        if (option is null || !option.StartsWith("opt:", StringComparison.Ordinal)) return null;
        var parts = option.Split(':');
        return parts.Length == 3 && parts[2] is "place" or "adjust" or "pass" && parts[1].Length is > 0 and <= 40 ? (parts[1], parts[2]) : null;
    }

    /// <summary>Whether the account may hold this strategy: allowed by level, and IRAs / Roths / HSAs never naked or on margin
    /// (every strategy here is covered or cash-secured; spreads secure their width in cash).</summary>
    public static bool Permitted(string strategy, int? level, string? taxType) =>
        Allowed(level, taxType).Contains(strategy) && !(TaxTypes.Normalize(taxType) is TaxTypes.PreTax or TaxTypes.Roth or TaxTypes.Hsa && strategy == "naked");
}
