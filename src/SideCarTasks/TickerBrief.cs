using System.Globalization;
using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>"You hold it": across every portfolio holding the symbol. Never an account or portfolio total: shares,
/// weight of everything (%), gain % and the number of accounts only.</summary>
public sealed record TickerHeld(int InAccounts, decimal Shares, decimal? WeightPct, decimal? GainPct, bool Monitored, string? PortfolioId);

/// <summary>
/// Pure pieces of the tap-a-ticker info card (unit tested): the type, a one- or two-sentence description, the
/// market-cap text, where the price sits in the 52-week range and the "You hold it" summary.
/// </summary>
public static class TickerBrief
{
    /// <summary>stock / etf / fund / index from Tradier's quote type, the static fund map, and the name.</summary>
    public static string TypeOf(string? tradierType, string symbol, string? name = null)
    {
        var t = (tradierType ?? "").Trim().ToLowerInvariant();
        if (t == "index" || symbol.StartsWith('^')) return "index";
        if (t is "mutual_fund" or "fund" or "closed_end_fund") return "fund";
        if (t == "etf") return "etf";
        if (SectorMap.IsKnownFund(symbol)) return symbol.Length == 5 && symbol.EndsWith('X') ? "fund" : "etf";
        if (t == "stock") return name is { } n && Regex.IsMatch(n, @"\b(ETF|ETN|Trust|Fund|iShares|SPDR|Vanguard|Invesco|Schwab)\b", RegexOptions.IgnoreCase) && !Regex.IsMatch(n, @"\b(Inc|Corp|Co|Ltd|plc|Group|Holdings)\b\.?", RegexOptions.IgnoreCase) ? "etf" : "stock";
        return "stock";
    }

    /// <summary>The first sentence or two of a company description, cut at about <paramref name="maxChars"/>.</summary>
    public static string? ShortDescription(string? text, int maxSentences = 2, int maxChars = 260)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = Regex.Replace(text, @"\s+", " ").Trim();
        // Sentence ends: ". " followed by a capital, not after a one-letter initial or a common abbreviation.
        var ends = new List<int>();
        foreach (Match m in Regex.Matches(t, @"[.!?](?=\s+[A-Z(""])"))
        {
            var before = t[..m.Index];
            var lastWord = Regex.Match(before, @"(\S+)$").Value;
            if (lastWord.Length <= 1 || Regex.IsMatch(lastWord, @"^(Inc|Corp|Co|Ltd|No|St|Mr|Mrs|Dr|U\.S|vs|e\.g|i\.e|etc|approx|Jr|Sr)$", RegexOptions.IgnoreCase)
                || Regex.IsMatch(lastWord, @"^([A-Z]\.)+[A-Z]?$")) continue;
            ends.Add(m.Index + 1);
        }
        var cut = t.Length;
        if (ends.Count >= maxSentences) cut = ends[maxSentences - 1];
        // Two sentences that run long: one is enough.
        if (cut > maxChars && ends.Count > 0 && ends[0] <= maxChars) cut = ends[0];
        var s = t[..cut].Trim();
        if (s.Length > maxChars)
        {
            var space = s.LastIndexOf(' ', maxChars - 1);
            s = s[..(space > maxChars / 2 ? space : maxChars - 1)].TrimEnd(',', ';', ':', ' ') + "…";
        }
        return s;
    }

    /// <summary>A line for a fund the static map knows when there's no company description ("S&P 500 fund · Broad US equity").</summary>
    public static string? FundLine(string symbol)
    {
        if (SectorMap.Known(symbol) is not { } k) return null;
        if (!SectorMap.IsKnownFund(symbol)) return null;
        return k.Theme is { Length: > 0 } theme ? $"{theme} fund · {k.Sector}" : $"{k.Sector} fund";
    }

    /// <summary>"$3.2T", "$845B", "$12.4B", "$950M". Null when unknown.</summary>
    public static string? MarketCapText(decimal? cap)
    {
        if (cap is not { } c || c <= 0) return null;
        var inv = CultureInfo.InvariantCulture;
        return c switch
        {
            >= 1_000_000_000_000m => "$" + (c / 1_000_000_000_000m).ToString(c >= 10_000_000_000_000m ? "0" : "0.0", inv) + "T",
            >= 1_000_000_000m => "$" + (c / 1_000_000_000m).ToString(c >= 100_000_000_000m ? "0" : "0.0", inv) + "B",
            >= 1_000_000m => "$" + (c / 1_000_000m).ToString("0", inv) + "M",
            _ => "$" + c.ToString("N0", inv),
        };
    }

    /// <summary>Where the price sits in its 52-week range, 0 (at the low) to 1 (at the high); null when unknown.</summary>
    public static double? RangePosition(decimal? low, decimal? high, decimal? price)
    {
        if (low is not { } l || high is not { } h || price is not { } p || h <= l) return null;
        return Math.Clamp((double)((p - l) / (h - l)), 0, 1);
    }

    /// <summary>
    /// The "You hold it" line from each portfolio's figures for this symbol and the all-portfolios figure (merged by
    /// symbol, so its weight is the share of everything). Null when no portfolio holds it.
    /// </summary>
    public static TickerHeld? Held(IEnumerable<(string PortfolioId, HoldingFigures Figures)> perAccount, HoldingFigures? total, bool monitored)
    {
        var rows = perAccount.Where(r => r.Figures.Shares > 0).ToList();
        if (rows.Count == 0) return null;
        var shares = rows.Sum(r => r.Figures.Shares);
        var gain = total?.GainPercent;
        if (gain is null)
        {
            // Every account's cost and value where known (the merged figure may lack them).
            var withCost = rows.Where(r => r.Figures.Cost is > 0 && r.Figures.Value is not null).ToList();
            if (withCost.Count == rows.Count)
            {
                var cost = withCost.Sum(r => r.Figures.Cost!.Value);
                var value = withCost.Sum(r => r.Figures.Value!.Value);
                gain = cost > 0 ? (value - cost) / cost * 100m : null;
            }
        }
        var weight = total?.Weight;
        // The first account with the most shares opens in Stocks.
        var open = rows.OrderByDescending(r => r.Figures.Shares).First().PortfolioId;
        return new TickerHeld(rows.Select(r => r.PortfolioId).Distinct().Count(), shares,
            weight is { } w ? Math.Round(w, 1) : null, gain is { } g ? Math.Round(g, 1) : null, monitored, open);
    }
}
