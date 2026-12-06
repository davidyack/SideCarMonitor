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

        Assert.False(r[3].Include);
        Assert.Equal("Cash / money market", r[3].Flag);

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
}
