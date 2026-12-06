using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

public class StockImportReviewTests
{
    private static readonly ImportedHolding[] Rows =
    [
        new("aapl", "Apple", 10m, 150m, null),
        new("MSFT", "Microsoft", 5m, null, 1500m),       // cost from the total
        new("NOPE", null, 3m, 10m, null),                // doesn't quote
        new("SPAXX", "Money market", 1000m, 1m, null, IsCash: true),
        new("VTI", null, null, null, null),              // no shares
        new("GOOG", null, 2m, null, null),               // no cost
    ];

    [Fact]
    public void Checked_rows_are_ticked_and_flagged_like_the_kiosk()
    {
        var known = new HashSet<string> { "AAPL", "MSFT", "SPAXX", "VTI", "GOOG" };
        var r = StockImportReview.Review(Rows, known, hasToken: true);

        Assert.Equal("AAPL", r[0].Symbol);
        Assert.True(r[0].Include);
        Assert.Null(r[0].Flag);
        Assert.True(r[0].Known);

        Assert.Equal(300m, r[1].CostPerShare);
        Assert.Null(r[1].Flag);

        Assert.False(r[2].Include);
        Assert.False(r[2].Known);
        Assert.Equal("Unknown symbol", r[2].Flag);

        Assert.True(r[3].Include);                    // cash is kept now, as its amount
        Assert.Null(r[3].Flag);
        Assert.Equal(HoldingKinds.Cash, r[3].Kind);
        Assert.Equal(1000m, r[3].Shares);

        Assert.False(r[4].Include);
        Assert.Equal("No shares", r[4].Flag);

        Assert.True(r[5].Include);
        Assert.Equal("No cost basis", r[5].Flag);
    }

    [Fact]
    public void Unchecked_rows_stay_ticked_and_say_why()
    {
        var r = StockImportReview.Review(Rows, known: null, hasToken: false);
        Assert.True(r[2].Include);
        Assert.Null(r[2].Known);
        Assert.Equal("Not checked (no token)", r[2].Flag);
        Assert.Equal("Not checked", StockImportReview.Review(Rows, null, hasToken: true)[0].Flag);
    }

    [Theory]
    [InlineData("AAPL", true)]
    [InlineData("BRK.B", true)]
    [InlineData("BRK/B", true)]
    [InlineData("^SPX", true)]
    [InlineData("", false)]
    [InlineData("A B", false)]
    [InlineData("ABCDEFGHIJKLMNOP", false)]
    [InlineData("../x", true)] // only characters are checked; the gateway never builds paths from symbols
    [InlineData("A&B", false)]
    public void Symbol_validation(string s, bool ok) => Assert.Equal(ok, StockImportReview.IsValidSymbol(s));

    // ---- Several screenshots of one list ----

    private static ReviewedHolding R(string sym, decimal? shares, decimal? cost = null, string? account = null, string? desc = null, bool cash = false) =>
        new(sym, desc, shares, cost, null, cash, account, true, !cash && shares > 0, cost is null ? "No cost basis" : null);

    [Fact]
    public void Overlapping_pictures_drop_repeated_rows_and_keep_first_order()
    {
        var p1 = new[] { R("AAPL", 10, 150), R("MSFT", 5, 300), R("VTI", 20) };
        var p2 = new[] { R("VTI", 20), R("msft", 5, 300.004m), R("GOOG", 2, 100) }; // overlap at the top, out of order
        var p3 = new[] { R("GOOG", 2, 100), R("NVDA", 4, 50) };
        var merged = StockImportReview.Merge([p1, p2, p3]);

        Assert.Equal(["AAPL", "MSFT", "VTI", "GOOG", "NVDA"], merged.Select(r => r.Symbol));
        Assert.Equal([1, 1, 1, 2, 3], merged.Select(r => r.Picture));
        Assert.All(merged, r => Assert.NotEqual(StockImportReview.TwiceFlag, r.Flag));
        Assert.All(merged, r => Assert.True(r.Include));
    }

    [Fact]
    public void Cost_counts_only_when_both_have_one()
    {
        var merged = StockImportReview.Merge([[R("AAPL", 10)], [R("AAPL", 10, 150)]]);
        Assert.Single(merged);

        // Same shares but a different cost: a second lot, kept without the share-count flag.
        merged = StockImportReview.Merge([[R("AAPL", 10, 150)], [R("AAPL", 10, 120)]]);
        Assert.Equal(2, merged.Count);
        Assert.All(merged, r => Assert.NotEqual(StockImportReview.TwiceFlag, r.Flag));
    }

    [Fact]
    public void Different_shares_keep_both_flagged_and_the_later_unticked()
    {
        var merged = StockImportReview.Merge([[R("AAPL", 10, 150), R("MSFT", 5)], [R("AAPL", 12, 150)]]);
        Assert.Equal(3, merged.Count);
        Assert.Equal(StockImportReview.TwiceFlag, merged[0].Flag);
        Assert.True(merged[0].Include);
        Assert.Equal("No cost basis", merged[1].Flag);
        Assert.Equal("AAPL", merged[2].Symbol);
        Assert.Equal(12m, merged[2].Shares);
        Assert.Equal(StockImportReview.TwiceFlag, merged[2].Flag);
        Assert.False(merged[2].Include);
        Assert.Equal(2, merged[2].Picture);
    }

    [Fact]
    public void Rows_in_one_picture_are_never_merged()
    {
        // Two accounts holding the same thing, both in one picture.
        var merged = StockImportReview.Merge([[R("VTI", 10), R("VTI", 10)]]);
        Assert.Equal(2, merged.Count);

        // The next picture repeats both: each review row absorbs one repeat.
        merged = StockImportReview.Merge([[R("VTI", 10), R("VTI", 10)], [R("VTI", 10), R("VTI", 10), R("VTI", 10)]]);
        Assert.Equal(3, merged.Count);
        Assert.NotEqual(StockImportReview.TwiceFlag, merged[2].Flag); // same shares: another lot, not a conflict
    }

    [Fact]
    public void Different_accounts_are_different_holdings()
    {
        var merged = StockImportReview.Merge([[R("VTI", 10, account: "IRA")], [R("VTI", 10, account: "Brokerage"), R("VTI", 7, account: "Roth")]]);
        Assert.Equal(3, merged.Count);
        Assert.All(merged, r => Assert.NotEqual(StockImportReview.TwiceFlag, r.Flag));
        // An account on one side only still matches.
        Assert.Single(StockImportReview.Merge([[R("VTI", 10, account: "IRA")], [R("VTI", 10)]]));
    }

    [Fact]
    public void Rows_without_a_symbol_match_by_description_and_cash_keeps_its_flag()
    {
        var merged = StockImportReview.Merge([
            [R("", 3, desc: "Some Fund"), R("SPAXX", 100, 1, cash: true) with { Flag = "Cash / money market" }],
            [R("", 3, desc: "some fund "), R("SPAXX", 250, 1, cash: true) with { Flag = "Cash / money market" }, R("", null)],
        ]);
        Assert.Equal(4, merged.Count);
        Assert.Equal("Cash / money market", merged[1].Flag);
        Assert.Equal("Cash / money market", merged[2].Flag);
        Assert.Equal("", merged[3].Symbol); // no symbol, no description: always kept
    }

    [Fact]
    public void Adding_to_an_edited_review_counts_duplicates()
    {
        IReadOnlyList<ReviewedHolding> review = [R("AAPL", 10, 150, desc: "edited by hand") with { Picture = 1 }];
        var after = StockImportReview.MergePicture(review, [R("AAPL", 10, 150), R("TSLA", 1)], 2, out var dups);
        Assert.Equal(1, dups);
        Assert.Equal(["AAPL", "TSLA"], after.Select(r => r.Symbol));
        Assert.Equal("edited by hand", after[0].Description);
        Assert.Equal(2, after[1].Picture);
    }

    [Fact]
    public void Plan_works_on_plain_keys()
    {
        var plan = StockImportReview.PlanPicture(
            [new("AAPL", 10, 150), new("MSFT", 5, null)],
            [new("AAPL", 10, null), new("MSFT", 6, null), new("X", 1, null)]);
        Assert.Equal([1, 2], plan.Add);
        Assert.Equal(1, plan.Duplicates);
        Assert.Contains(1, plan.TwiceIncoming);
        Assert.Contains(1, plan.TwiceExisting);
        Assert.Single(plan.TwiceExisting);
    }
}
