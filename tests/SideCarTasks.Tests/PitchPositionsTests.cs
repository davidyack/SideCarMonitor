using SideCarTasks;

namespace SideCarTasks.Tests;

public class PitchPositionsTests
{
    private static readonly DateOnly Pitch = new(2026, 11, 2);
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0);
    private static int _n;
    private static string Id() => "f" + ++_n;
    private static decimal? Spy(DateOnly d) => 500m;

    [Fact]
    public void Tranches_seen_in_holdings_become_fills()
    {
        var fills = new List<PitchFill>();
        var (seen, _) = PitchPositions.Reconcile(fills, null, new PitchHoldingNow(0, null, null, null), Pitch, Pitch, 50m, Spy, Id, Now);
        Assert.Empty(fills);
        // First tranche: 30 shares, cost basis $1,500 → $50.
        (seen, var changed) = PitchPositions.Reconcile(fills, seen, new PitchHoldingNow(30, 1500, null, null), Pitch, new(2026, 11, 5), 52m, Spy, Id, Now);
        Assert.True(changed);
        var f = Assert.Single(fills);
        Assert.Equal(("buy", 30m, 50m, "auto", false), (f.Side, f.Shares, f.Price, f.Source, f.PriceEstimated));
        // Second tranche: +20 shares, cost basis +$900 → $45 each.
        (seen, _) = PitchPositions.Reconcile(fills, seen, new PitchHoldingNow(50, 2400, null, null), Pitch, new(2026, 11, 20), 46m, Spy, Id, Now);
        Assert.Equal(2, fills.Count);
        Assert.Equal(45m, fills[1].Price);
        // Nothing changed: no new fill.
        PitchPositions.Reconcile(fills, seen, new PitchHoldingNow(50, 2400, null, null), Pitch, new(2026, 11, 21), 46m, Spy, Id, Now);
        Assert.Equal(2, fills.Count);
        // A sale without a price in the holdings: the day's price, estimated.
        (seen, _) = PitchPositions.Reconcile(fills, seen, new PitchHoldingNow(40, 1920, null, null), Pitch, new(2026, 12, 1), 60m, Spy, Id, Now);
        Assert.Equal(("sell", 10m, 60m, true), (fills[2].Side, fills[2].Shares, fills[2].Price, fills[2].PriceEstimated));
    }

    [Fact]
    public void Manual_fill_isnt_counted_twice_when_the_holding_catches_up()
    {
        var fills = new List<PitchFill> { new() { Id = "m1", Date = new(2026, 11, 4), Side = "buy", Shares = 25, Price = 48, Source = "manual", Recorded = Now } };
        var seen = new PitchSeen { Shares = 0 };
        (seen, _) = PitchPositions.Reconcile(fills, seen, new PitchHoldingNow(25, 1200, null, null), Pitch, new(2026, 11, 6), 50m, Spy, Id, Now);
        Assert.Single(fills);
        Assert.True(fills[0].Matched);
        // A later import with 10 more: only those become a new fill.
        PitchPositions.Reconcile(fills, seen, new PitchHoldingNow(35, 1700, null, null), Pitch, new(2026, 11, 9), 50m, Spy, Id, Now);
        Assert.Equal(2, fills.Count);
        Assert.Equal(10m, fills[1].Shares);
        Assert.Equal(50m, fills[1].Price);
    }

    [Fact]
    public void Older_pitch_picks_up_lots_after_the_pitch_only()
    {
        var fills = new List<PitchFill>();
        var lots = new List<TaxLot> { new(new(2026, 10, 1), 10, 400), new(new(2026, 11, 10), 20, 900), new(new(2026, 11, 25), 10, 470) };
        PitchPositions.Reconcile(fills, null, new PitchHoldingNow(40, 1770, null, lots), Pitch, Pitch, 50m, Spy, Id, Now);
        Assert.Equal(2, fills.Count);
        Assert.Equal((new DateOnly(2026, 11, 10), 20m, 45m), (fills[0].Date, fills[0].Shares, fills[0].Price));
        Assert.Equal(47m, fills[1].Price);
        // Held before the pitch, no lots: not the pitch's.
        var none = new List<PitchFill>();
        PitchPositions.Reconcile(none, null, new PitchHoldingNow(40, 1770, new DateOnly(2026, 6, 1), null), Pitch, Pitch, 50m, Spy, Id, Now);
        Assert.Empty(none);
    }

    [Fact]
    public void Summary_compares_with_the_same_dollars_in_spy()
    {
        var fills = new List<PitchFill>
        {
            new() { Date = new(2026, 11, 3), Side = "buy", Shares = 10, Price = 100, SpyPrice = 500 },
            new() { Date = new(2026, 11, 20), Side = "buy", Shares = 10, Price = 90, SpyPrice = 480 },
        };
        var s = PitchPositions.Summarize(fills, pitchPrice: 100, target: 4000, priceNow: 110, spyNow: 520);
        Assert.Equal("building", s.Status);
        Assert.Equal(95m, s.AvgCost);
        Assert.Equal(1900m, s.Invested);
        Assert.Equal(300m, s.Pnl);           // 2,200 − 1,900
        Assert.Equal(15.8, s.ReturnPct);     // 300 / 1,900
        // SPY: 2 + 1.875 shares at 520 = 2,015 → +6.1%.
        Assert.Equal(6.1, s.SpyReturnPct);
        Assert.Equal(9.7, s.ExcessPct);
        Assert.Equal(5.3, s.EntryVsPitchPct); // bought at 95 vs 100
        Assert.Equal(48, s.FilledPct);

        fills.Add(new() { Date = new(2026, 12, 1), Side = "sell", Shares = 20, Price = 120, SpyPrice = 525 });
        var c = PitchPositions.Summarize(fills, 100, 4000, 110, 520);
        Assert.Equal("closed", c.Status);
        Assert.Equal(500m, c.Pnl);
        Assert.Equal(500m, c.Realized);

        var score = PitchPositions.Score([s, c, PitchPositions.Summarize([], 100, 4000, 110, 520)]);
        Assert.Equal(2, score.Positions);
        Assert.Equal(1, score.Open);
        Assert.Equal(800m, score.Pnl);
    }

    [Fact]
    public void Checks_entered_fills()
    {
        Assert.Null(PitchPositions.Check("buy", 10, 50, Pitch, Pitch, Pitch.AddDays(3), 0));
        Assert.NotNull(PitchPositions.Check("sell", 10, 50, Pitch, Pitch, Pitch.AddDays(3), 5));
        Assert.NotNull(PitchPositions.Check("buy", 10, 50, Pitch.AddDays(9), Pitch, Pitch.AddDays(3), 0));
        Assert.NotNull(PitchPositions.Check("buy", 0, 50, Pitch, Pitch, Pitch, 0));
    }
}
