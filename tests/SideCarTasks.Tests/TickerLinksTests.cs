using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

public class TickerLinksTests
{
    private static readonly string[] Known = ["NVDA", "SPY", "QQQ", "VTI", "AAPL", "BRK.B", "WES", "ET", "IT", "ALL", "O", "VIX", "CD"];

    private static List<string> Syms(string text, IEnumerable<string>? known = null) =>
        TickerLinks.Find(text, known ?? Known).Select(s => s.Symbol).ToList();

    [Fact]
    public void Cashtags_always_count_even_when_unknown()
    {
        var spans = TickerLinks.Find("Watching $TSLA and $pltr today.", []);
        Assert.Equal(["TSLA", "PLTR"], spans.Select(s => s.Symbol));
        Assert.Equal("$TSLA", "Watching $TSLA and $pltr today."[spans[0].Start..(spans[0].Start + spans[0].Length)]);
    }

    [Fact]
    public void Dollar_amounts_are_not_cashtags()
    {
        Assert.Empty(Syms("It cost $5 and $12.50, about $1.2M.", []));
    }

    [Fact]
    public void Bare_known_symbols_count()
    {
        Assert.Equal(["NVDA", "SPY", "WES"], Syms("NVDA beat SPY today; WES is flat."));
    }

    [Fact]
    public void Bare_unknown_caps_are_not_tickers()
    {
        Assert.Empty(Syms("The FOO report and BAR team said ZZZ."));
    }

    [Fact]
    public void Finance_acronyms_never_count_even_when_known()
    {
        Assert.Empty(Syms("Move it to the IRA, ask a CPA about the RMD, QCD and HSA; the CD matures at 9 AM ET. IT said OK."));
        Assert.Empty(Syms("Your MAGI, AGI, IRMAA, LTCG, NIIT, YTD, MTD, FRA, PIA, SSDI, LTC and P/E look fine. AI and US too."));
    }

    [Fact]
    public void Common_words_and_single_letters_are_not_bare_tickers()
    {
        Assert.Empty(Syms("We want ALL of it. O well."));
        // But written as a cashtag or in parentheses they are.
        Assert.Equal(["ALL", "O"], Syms("Allstate (ALL) and Realty Income ($O)."));
    }

    [Fact]
    public void Parenthesized_symbols_count_unless_an_acronym()
    {
        Assert.Equal(["PLTR"], Syms("Palantir (PLTR) rallied.", []));
        Assert.Empty(Syms("Total Addressable Market (TAM) and an Exchange Traded Note (ETN).", []));
        Assert.Empty(Syms("Use Long Term Care Insurance (LTCI) and the Required Minimum Distribution (RMD) wisely.", []));
        Assert.Empty(Syms("Options (A) and (B).", []));
    }

    [Fact]
    public void Exchange_prefixes_count()
    {
        Assert.Equal(["NVDA", "BRK.B"], Syms("NASDAQ: NVDA and NYSE:BRK.B", []));
    }

    [Fact]
    public void Class_suffix_and_dash_form_match_known()
    {
        Assert.Equal(["BRK.B", "BRK.B"], Syms("BRK.B and BRK-B"));
    }

    [Fact]
    public void Urls_code_and_link_text_are_skipped()
    {
        Assert.Empty(Syms("See https://example.com/NVDA/SPY and `SPY` or ```\nQQQ\n``` and [NVDA news](https://x.com/a) mail spy@SPY.com"));
        Assert.Equal(["QQQ"], Syms("[link](https://x.com/SPY) then QQQ"));
    }

    [Fact]
    public void Shouted_lines_skip_bare_matches()
    {
        Assert.Empty(Syms("WHY SPY AND QQQ ARE MOVING TODAY"));
        Assert.Equal(["NVDA"], Syms("WHY $NVDA IS MOVING TODAY"));
    }

    [Fact]
    public void Lowercase_words_and_partial_words_do_not_match()
    {
        Assert.Empty(Syms("spy nvda SPYX xSPY S&P 500 AT&T"));
    }

    [Fact]
    public void Spans_do_not_overlap_and_are_ordered()
    {
        var s = TickerLinks.Find("$NVDA (NVDA) NVDA", Known);
        Assert.Equal(3, s.Count);
        Assert.True(s[0].Start < s[1].Start && s[1].Start < s[2].Start);
        Assert.Equal(5, s[0].Length);
        Assert.Equal(4, s[1].Length);
    }

    [Fact]
    public void Known_market_symbols_like_VIX_work()
    {
        Assert.Equal(["VIX"], Syms("VIX jumped."));
    }

    [Fact]
    public void Acronym_detection()
    {
        Assert.True(TickerLinks.IsAcronymOfPrecedingWords("Required Minimum Distribution (RMD)", 30, "RMD"));
        Assert.True(TickerLinks.IsAcronymOfPrecedingWords("Use PowerShell (PS)", 15, "PS"));
        Assert.False(TickerLinks.IsAcronymOfPrecedingWords("Nvidia (NVDA)", 7, "NVDA"));
    }
}

public class TickerBriefTests
{
    [Fact]
    public void Type_from_tradier_and_map()
    {
        Assert.Equal("etf", TickerBrief.TypeOf("etf", "SPY"));
        Assert.Equal("index", TickerBrief.TypeOf("index", "VIX"));
        Assert.Equal("fund", TickerBrief.TypeOf("mutual_fund", "VTSAX"));
        Assert.Equal("etf", TickerBrief.TypeOf(null, "VTI"));
        Assert.Equal("stock", TickerBrief.TypeOf("stock", "NVDA", "NVIDIA Corp"));
        Assert.Equal("stock", TickerBrief.TypeOf(null, "NVDA"));
    }

    [Fact]
    public void Short_description_takes_two_sentences()
    {
        var d = TickerBrief.ShortDescription("Apple Inc. designs phones. It also sells services. It was founded in 1976.");
        Assert.Equal("Apple Inc. designs phones. It also sells services.", d);
    }

    [Fact]
    public void Short_description_skips_initials_and_abbreviations()
    {
        var d = TickerBrief.ShortDescription("The U.S. Steel Corp. makes steel in Ohio. It is based in Pittsburgh. More text.", 1);
        Assert.Equal("The U.S. Steel Corp. makes steel in Ohio.", d);
    }

    [Fact]
    public void Short_description_cuts_long_text()
    {
        var d = TickerBrief.ShortDescription(string.Join(' ', Enumerable.Repeat("word", 200)), 2, 100)!;
        Assert.True(d.Length <= 101);
        Assert.EndsWith("…", d);
        Assert.Null(TickerBrief.ShortDescription("  "));
    }

    [Fact]
    public void Fund_line_from_map()
    {
        Assert.Equal("S&P 500 fund · Broad US equity", TickerBrief.FundLine("SPY"));
        Assert.Null(TickerBrief.FundLine("NVDA"));
        Assert.Null(TickerBrief.FundLine("ZZZZ"));
    }

    [Fact]
    public void Market_cap_text()
    {
        Assert.Equal("$3.2T", TickerBrief.MarketCapText(3_200_000_000_000m));
        Assert.Equal("$845B", TickerBrief.MarketCapText(845_000_000_000m));
        Assert.Equal("$12.4B", TickerBrief.MarketCapText(12_400_000_000m));
        Assert.Equal("$950M", TickerBrief.MarketCapText(950_000_000m));
        Assert.Null(TickerBrief.MarketCapText(null));
    }

    [Fact]
    public void Range_position()
    {
        Assert.Equal(0.5, TickerBrief.RangePosition(10, 20, 15));
        Assert.Equal(1.0, TickerBrief.RangePosition(10, 20, 25));
        Assert.Null(TickerBrief.RangePosition(10, 10, 10));
    }

    private static HoldingFigures F(string sym, decimal shares, decimal? value, decimal? cost, decimal? gainPct = null, decimal? weight = null) =>
        new(sym, shares, cost / shares, value / shares, null, value, null, null, cost, value - cost, gainPct, weight);

    [Fact]
    public void Held_sums_accounts_and_uses_total_weight()
    {
        var h = TickerBrief.Held([("p1", F("NVDA", 10, 1500, 1000)), ("p2", F("NVDA", 30, 4500, 3000))], F("NVDA", 40, 6000, 4000, 50m, 12.34m), monitored: true)!;
        Assert.Equal(2, h.InAccounts);
        Assert.Equal(40, h.Shares);
        Assert.Equal(12.3m, h.WeightPct);
        Assert.Equal(50m, h.GainPct);
        Assert.True(h.Monitored);
        Assert.Equal("p2", h.PortfolioId);
    }

    [Fact]
    public void Held_gain_falls_back_to_accounts()
    {
        var h = TickerBrief.Held([("p1", F("X", 10, 1500, 1000))], null, false)!;
        Assert.Equal(50m, h.GainPct);
        Assert.Null(h.WeightPct);
        Assert.Null(TickerBrief.Held([], null, false));
    }
}
