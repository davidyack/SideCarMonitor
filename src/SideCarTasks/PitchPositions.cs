namespace SideCarTasks;

/// <summary>One buy or sell of a pitched name in the pitch's account (a tranche).</summary>
public sealed class PitchFill
{
    public string Id { get; set; } = "";
    public DateOnly Date { get; set; }
    /// <summary>"buy" or "sell".</summary>
    public string Side { get; set; } = "buy";
    public decimal Shares { get; set; }
    /// <summary>Price per share.</summary>
    public decimal Price { get; set; }
    /// <summary>SPY's price that day (for "the same money in SPY"); null when unknown.</summary>
    public decimal? SpyPrice { get; set; }
    /// <summary>"auto" (seen in the account's holdings) or "manual" (entered by you).</summary>
    public string Source { get; set; } = "manual";
    /// <summary>Auto fills whose price wasn't in the holdings (the day's price was used) or whose date is the day it was noticed.</summary>
    public bool PriceEstimated { get; set; }
    public bool DateEstimated { get; set; }
    /// <summary>A manual fill already reflected in the holdings (so a later holdings change isn't counted twice). Auto fills are always matched.</summary>
    public bool Matched { get; set; }
    public string? Note { get; set; }
    public string? Device { get; set; }
    public DateTime Recorded { get; set; }

    public bool IsBuy => Side != "sell";
    public decimal Amount => Shares * Price;
}

/// <summary>The account's holding of the pitched name the last time it was looked at.</summary>
public sealed class PitchSeen
{
    public decimal Shares { get; set; }
    /// <summary>Total cost basis, when known.</summary>
    public decimal? Cost { get; set; }
    public DateTime At { get; set; }
}

/// <summary>What the holdings say now, for <see cref="PitchPositions.Reconcile"/>.</summary>
public sealed record PitchHoldingNow(decimal Shares, decimal? CostBasis, DateOnly? Acquired, IReadOnlyList<TaxLot>? Lots);

/// <summary>A pitch's position from its fills: how much is held and bought, how it did vs SPY, and how much of the
/// suggested size is filled. Money is per position (never an account total).</summary>
public sealed record PitchPositionSummary(
    string Status, int Buys, int Sells, decimal Shares, decimal? AvgCost, decimal Invested, decimal Proceeds, decimal? Value, decimal? Pnl,
    double? ReturnPct, double? SpyReturnPct, double? ExcessPct, double? EntryVsPitchPct, double? FilledPct, decimal Realized, DateOnly? First, DateOnly? Last);

/// <summary>Your trades on pitches, dollar-weighted.</summary>
public sealed record PitchTradeScore(int Positions, int Open, int Closed, decimal Invested, decimal Pnl, double? ReturnPct, double? SpyReturnPct, double? ExcessPct, int BeatSpy, int Measured);

/// <summary>
/// Tracking what you actually did with a weekly pitch (pure, unit tested): each buy / sell is a <see cref="PitchFill"/>,
/// either entered by you or found by comparing the pitch account's holding with the last time it was seen
/// (<see cref="Reconcile"/>: a manual fill not yet in the holdings soaks up the change first, so nothing counts twice;
/// the price comes from tax lots or the change in cost basis, else the day's price, flagged estimated). The summary
/// gives shares held, average cost, your return on the money in (realized + open) against putting each buy's dollars
/// into SPY the same day (and selling the same dollars back), your average buy vs the pitch-day price, and how much of
/// the suggested size is filled.
/// </summary>
public static class PitchPositions
{
    /// <summary>At or above this share of the suggested size the position counts as full.</summary>
    public const double FullPct = 90;
    private const decimal Tiny = 0.0001m;

    /// <summary>
    /// Brings the fills up to date with the holding. <paramref name="seen"/> null = never looked (older pitches): shares
    /// bought on or after the pitch day become fills (lots dated after it, else the whole holding unless it was acquired
    /// before the pitch). Returns the new seen state and whether anything changed. <paramref name="newId"/> makes fill ids.
    /// </summary>
    public static (PitchSeen Seen, bool Changed) Reconcile(List<PitchFill> fills, PitchSeen? seen, PitchHoldingNow now, DateOnly pitchDate, DateOnly today,
        decimal? priceToday, Func<DateOnly, decimal?> spyOn, Func<string> newId, DateTime nowTime)
    {
        var changed = false;
        if (seen is null)
        {
            if (now.Shares <= Tiny) return (new PitchSeen { Shares = 0, Cost = null, At = nowTime }, true);
            var after = now.Lots?.Where(l => l.Acquired is { } a && a >= pitchDate && l.Shares > 0).OrderBy(l => l.Acquired).ToList();
            if (after is { Count: > 0 })
            {
                foreach (var l in after)
                {
                    var take = Consume(fills, true, l.Shares);
                    if (take > Tiny) { fills.Add(Auto(newId(), l.Acquired!.Value, true, take, l.Cost / l.Shares, false, false, spyOn)); changed = true; }
                }
            }
            else if (now.Lots is not { Count: > 0 } && (now.Acquired is null || now.Acquired >= pitchDate))
            {
                var take = Consume(fills, true, now.Shares);
                if (take > Tiny)
                {
                    var (px, est) = CostPrice(now.CostBasis, now.Shares, priceToday);
                    if (px is > 0)
                    {
                        var date = now.Acquired ?? today;
                        fills.Add(Auto(newId(), date, true, take, px.Value, est, now.Acquired is null, spyOn));
                        changed = true;
                    }
                }
            }
            return (new PitchSeen { Shares = now.Shares, Cost = now.CostBasis, At = nowTime }, true);
        }

        var delta = now.Shares - seen.Shares;
        if (Math.Abs(delta) <= Tiny)
        {
            if (seen.Cost != now.CostBasis) { seen.Cost = now.CostBasis; changed = true; }
            return (seen, changed);
        }
        var buy = delta > 0;
        var left = Consume(fills, buy, Math.Abs(delta));
        if (left > Tiny)
        {
            decimal? price = null;
            var priceEst = false;
            DateOnly date = today;
            var dateEst = true;
            if (buy)
            {
                // A new lot of about this size dated after the last fill gives the date and price.
                var lastDate = fills.Count > 0 ? fills.Max(f => f.Date) : pitchDate;
                var lot = now.Lots?.Where(l => l.Acquired is { } a && a >= lastDate && a >= pitchDate && l.Shares > 0 && Math.Abs(l.Shares - left) <= Math.Max(Tiny, left * 0.01m))
                    .OrderByDescending(l => l.Acquired).FirstOrDefault();
                if (lot is not null) { price = lot.Cost / lot.Shares; date = lot.Acquired!.Value; dateEst = false; }
                else if (now.CostBasis is { } c1 && seen.Cost is { } c0 && c1 > c0)
                {
                    var px = (c1 - c0) / left;
                    if (priceToday is not > 0 || (px >= priceToday * 0.5m && px <= priceToday * 1.5m)) price = px;
                }
                if (price is null && seen.Shares <= Tiny && now.CostBasis is > 0 && now.Shares > 0) price = now.CostBasis / now.Shares;
            }
            if (price is null) { price = priceToday; priceEst = true; }
            if (price is > 0)
            {
                // A sell can't be more than what the fills hold (shares that were there before the pitch aren't the pitch's).
                if (!buy) left = Math.Min(left, Math.Max(0, Held(fills)));
                if (left > Tiny) fills.Add(Auto(newId(), date, buy, left, price.Value, priceEst, dateEst, spyOn));
            }
        }
        return (new PitchSeen { Shares = now.Shares, Cost = now.CostBasis, At = nowTime }, true);
    }

    /// <summary>Marks unmatched manual fills of that side as now in the holdings, oldest first; returns what's left of the change.</summary>
    private static decimal Consume(List<PitchFill> fills, bool buy, decimal shares)
    {
        foreach (var f in fills.Where(f => f.Source == "manual" && !f.Matched && f.IsBuy == buy).OrderBy(f => f.Date).ThenBy(f => f.Recorded))
        {
            if (shares <= Tiny) break;
            f.Matched = true;
            shares -= f.Shares;
        }
        return Math.Max(0, shares);
    }

    private static (decimal? Price, bool Estimated) CostPrice(decimal? costBasis, decimal shares, decimal? priceToday) =>
        costBasis is > 0 && shares > 0 ? (costBasis / shares, false) : (priceToday, true);

    private static PitchFill Auto(string id, DateOnly date, bool buy, decimal shares, decimal price, bool priceEst, bool dateEst, Func<DateOnly, decimal?> spyOn) => new()
    {
        Id = id, Date = date, Side = buy ? "buy" : "sell", Shares = Math.Round(shares, 4), Price = Math.Round(price, 4), SpyPrice = spyOn(date),
        Source = "auto", PriceEstimated = priceEst, DateEstimated = dateEst, Matched = true,
    };

    /// <summary>Shares the fills hold now.</summary>
    public static decimal Held(IEnumerable<PitchFill> fills) => fills.Sum(f => f.IsBuy ? f.Shares : -f.Shares);

    /// <summary>The position from its fills. <paramref name="target"/> = the pitch's suggested amount ($ at the pitch).</summary>
    public static PitchPositionSummary Summarize(IReadOnlyList<PitchFill> fills, decimal pitchPrice, decimal target, decimal? priceNow, decimal? spyNow)
    {
        var ordered = fills.OrderBy(f => f.Date).ThenBy(f => f.Recorded).ToList();
        if (ordered.Count == 0)
            return new PitchPositionSummary("none", 0, 0, 0, null, 0, 0, null, null, null, null, null, null, null, 0, null, null);
        var buys = ordered.Where(f => f.IsBuy).ToList();
        var sells = ordered.Where(f => !f.IsBuy).ToList();
        decimal shares = 0, cost = 0, realized = 0, invested = 0, proceeds = 0;
        decimal spyShares = 0;
        var spyKnown = spyNow is > 0;
        foreach (var f in ordered)
        {
            if (f.IsBuy)
            {
                shares += f.Shares; cost += f.Amount; invested += f.Amount;
                if (f.SpyPrice is > 0) spyShares += f.Amount / f.SpyPrice.Value; else spyKnown = false;
            }
            else
            {
                var sold = Math.Min(f.Shares, shares);
                var avg = shares > 0 ? cost / shares : 0;
                realized += sold * (f.Price - avg);
                cost -= sold * avg; shares -= sold; proceeds += sold * f.Price;
                if (f.SpyPrice is > 0) spyShares -= sold * f.Price / f.SpyPrice.Value; else spyKnown = false;
            }
        }
        if (shares < Tiny) { shares = 0; cost = 0; }
        decimal? avgCost = shares > 0 ? cost / shares : null;
        decimal? value = shares == 0 ? 0 : priceNow is > 0 ? shares * priceNow.Value : null;
        decimal? pnl = value is { } v ? v + proceeds - invested : null;
        double? ret = pnl is { } p && invested > 0 ? Math.Round((double)(p / invested * 100), 1) : null;
        double? spyRet = spyKnown && invested > 0 ? Math.Round((double)((spyShares * spyNow!.Value + proceeds - invested) / invested * 100), 1) : null;
        double? excess = ret is { } r && spyRet is { } s ? Math.Round(r - s, 1) : null;
        var buyShares = buys.Sum(b => b.Shares);
        double? entryVs = buyShares > 0 && pitchPrice > 0 ? Math.Round((double)((pitchPrice / (buys.Sum(b => b.Amount) / buyShares) - 1) * 100), 1) : null;
        double? filled = target > 0 ? Math.Round((double)(cost / target * 100), 0) : null;
        var status = shares == 0 ? "closed" : sells.Count > 0 ? "trimmed" : filled is >= FullPct ? "full" : "building";
        return new PitchPositionSummary(status, buys.Count, sells.Count, Math.Round(shares, 4), avgCost is { } a ? Math.Round(a, 4) : null, Math.Round(invested, 2), Math.Round(proceeds, 2),
            value is { } vv ? Math.Round(vv, 2) : null, pnl is { } pp ? Math.Round(pp, 2) : null, ret, spyRet, excess, entryVs, filled, Math.Round(realized, 2),
            ordered[0].Date, ordered[^1].Date);
    }

    /// <summary>Your trades across pitches: dollar-weighted return vs the same dollars in SPY.</summary>
    public static PitchTradeScore Score(IReadOnlyList<PitchPositionSummary> positions)
    {
        var traded = positions.Where(p => p.Buys > 0).ToList();
        var measured = traded.Where(p => p.Pnl is not null).ToList();
        var invested = measured.Sum(p => p.Invested);
        var pnl = measured.Sum(p => p.Pnl!.Value);
        var withSpy = measured.Where(p => p.SpyReturnPct is not null).ToList();
        var spyInvested = withSpy.Sum(p => p.Invested);
        var spyPnl = withSpy.Sum(p => p.Invested * (decimal)p.SpyReturnPct!.Value / 100);
        var spyMine = withSpy.Sum(p => p.Pnl!.Value);
        double? ret = invested > 0 ? Math.Round((double)(pnl / invested * 100), 1) : null;
        double? spyRet = spyInvested > 0 ? Math.Round((double)(spyPnl / spyInvested * 100), 1) : null;
        double? excess = spyInvested > 0 ? Math.Round((double)((spyMine - spyPnl) / spyInvested * 100), 1) : null;
        return new PitchTradeScore(traded.Count, traded.Count(p => p.Status != "closed"), traded.Count(p => p.Status == "closed"), Math.Round(invested, 2), Math.Round(pnl, 2),
            ret, spyRet, excess, withSpy.Count(p => p.ExcessPct > 0), measured.Count);
    }

    /// <summary>A short line for the card: "2 buys · 65% of the suggested size · avg $41.20 · you +8.4% vs SPY +3.1%".</summary>
    public static string Line(PitchPositionSummary s)
    {
        if (s.Buys == 0) return "Not bought yet";
        var parts = new List<string>();
        parts.Add(s.Status switch
        {
            "closed" => "Closed out",
            "trimmed" => $"{s.Buys} buy{(s.Buys == 1 ? "" : "s")}, {s.Sells} sell{(s.Sells == 1 ? "" : "s")}",
            _ => $"{s.Buys} buy{(s.Buys == 1 ? "" : "s")}",
        });
        if (s.Status != "closed" && s.FilledPct is { } f) parts.Add($"{f:0}% of the suggested size");
        if (s.AvgCost is { } a) parts.Add($"avg ${a.ToString(a >= 100 ? "#,0.00" : "0.00", System.Globalization.CultureInfo.InvariantCulture)}");
        if (s.ReturnPct is { } r) parts.Add($"you {Signed(r)}" + (s.SpyReturnPct is { } sp ? $" vs SPY {Signed(sp)}" : ""));
        return string.Join(" · ", parts);
    }

    public static string Signed(double v) => (v > 0 ? "+" : v < 0 ? "−" : "") + Math.Abs(v).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "%";

    /// <summary>Checks a fill you enter; null when fine, else why not.</summary>
    public static string? Check(string side, decimal shares, decimal price, DateOnly date, DateOnly pitchDate, DateOnly today, decimal heldBefore)
    {
        if (side is not ("buy" or "sell")) return "Buy or sell?";
        if (shares <= 0 || shares > 10_000_000) return "Shares must be more than 0";
        if (price <= 0 || price > 1_000_000) return "Price per share must be more than 0";
        if (date > today) return "That date is in the future";
        if (date < pitchDate.AddDays(-7)) return "That's before the pitch";
        if (side == "sell" && shares > heldBefore + Tiny) return $"That's more than the {heldBefore:0.####} shares tracked on this pitch";
        return null;
    }
}
