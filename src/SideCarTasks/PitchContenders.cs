using System.Globalization;

namespace SideCarTasks;

/// <summary>
/// One name the agent proposed for a weekly pitch ("top contenders"): what the kiosk could check about it, its fit
/// score, whether it passed every check (else the problems), the price when it was proposed, and whether it became the
/// pitch. A contender sent with "Pitch this instead" keeps when it was sent and the decision made on that card.
/// </summary>
public sealed class PitchContender
{
    public string Symbol { get; set; } = "";
    public string? Name { get; set; }
    public string? Sector { get; set; }
    /// <summary>The agent's one-line reason for proposing it.</summary>
    public string Why { get; set; } = "";
    public double? FitScore { get; set; }
    /// <summary>1 = the winner (or the best of the rest when nothing passed).</summary>
    public int Rank { get; set; }
    public bool Passed { get; set; }
    public List<string> Problems { get; set; } = [];
    /// <summary>Price per share when it was proposed.</summary>
    public decimal? Price { get; set; }
    public bool Winner { get; set; }
    /// <summary>Sent with "Pitch this instead" (at most once per pitch and symbol).</summary>
    public DateTime? SentAt { get; set; }
    /// <summary>The choice made on that card: buy, starter, watch, pass, rejected, deferred (null while open).</summary>
    public string? Decision { get; set; }
}

/// <summary>A contender's reward and risk for a year in percent of the position (P10 / P50 / P90, chance of a loss) and
/// the account's volatility before and after buying it (null without enough history).</summary>
public sealed record ContenderOdds(double P10Pct, double P50Pct, double P90Pct, double ProbLoss, double? VolBefore = null, double? VolAfter = null)
{
    public double? VolAdded => VolBefore is { } b && VolAfter is { } a ? Math.Round(a - b, 2) : null;

    /// <summary>Median gain per point of the bad case (P10 loss); how much reward each unit of downside buys.</summary>
    public double RewardToRisk => P50Pct / Math.Max(1, Math.Abs(Math.Min(0, P10Pct)));
}

/// <summary>
/// The weekly pitch's contenders (pure, unit tested): ordering (the winner, then names that passed by fit, then the ones
/// that failed a check), turning the old "SYM: why" rejected strings into contenders, the reward-vs-risk summary line, a
/// short rule verdict against the winner, the hint shown on a contender row, and Workstream option ids for "Pitch this
/// instead" cards.
/// </summary>
public static class PitchContenders
{
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");

    /// <summary>The winner first, then names that passed by fit score (best first), then names that failed a check (by
    /// fit, then in the order proposed). Ranks are set 1..n in that order.</summary>
    public static List<PitchContender> Sort(IEnumerable<PitchContender> contenders)
    {
        var list = contenders.Where(c => c.Symbol.Length > 0).DistinctBy(c => c.Symbol.ToUpperInvariant())
            .Select((c, i) => (c, i))
            .OrderBy(x => x.c.Winner ? 0 : x.c.Passed ? 1 : 2)
            .ThenByDescending(x => x.c.FitScore ?? double.MinValue)
            .ThenBy(x => x.i)
            .Select(x => x.c).ToList();
        for (var i = 0; i < list.Count; i++) list[i].Rank = i + 1;
        return list;
    }

    /// <summary>An old "SYM: problem; problem" rejected line as a contender that failed its checks.</summary>
    public static PitchContender? FromLegacy(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var i = line.IndexOf(':');
        var sym = StockMath.NormalizeSymbol(i > 0 ? line[..i] : line);
        if (sym.Length is 0 or > 15 || sym.Contains(' ')) return null;
        var rest = i > 0 ? line[(i + 1)..].Trim() : "";
        return new PitchContender
        {
            Symbol = sym, Passed = false,
            Problems = rest.Split("; ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        };
    }

    /// <summary>The contenders of a pitch saved before contenders were kept: the winner (when there was one) plus the
    /// rejected lines. A pitch that already has contenders keeps them (re-sorted).</summary>
    public static List<PitchContender> Normalize(IReadOnlyList<PitchContender>? current, IReadOnlyList<string>? rejected, string? winnerSymbol,
        string? winnerName = null, string? winnerSector = null, double? winnerFit = null, decimal? winnerPrice = null)
    {
        if (current is { Count: > 0 }) return Sort(current);
        var list = new List<PitchContender>();
        if (!string.IsNullOrWhiteSpace(winnerSymbol))
            list.Add(new PitchContender
            {
                Symbol = StockMath.NormalizeSymbol(winnerSymbol), Name = winnerName, Sector = winnerSector, FitScore = winnerFit is > 0 ? winnerFit : null,
                Price = winnerPrice is > 0 ? winnerPrice : null, Passed = true, Winner = true,
            });
        foreach (var r in rejected ?? [])
            if (FromLegacy(r) is { } c && list.All(x => x.Symbol != c.Symbol)) list.Add(c);
        return Sort(list);
    }

    /// <summary>"+8%" / "−24%" (a real minus sign).</summary>
    public static string SignedPct(double v) => (v >= 0 ? "+" : "−") + Math.Abs(Math.Round(v)).ToString("0", Us) + "%";

    /// <summary>The account-volatility phrase: "adds 0.6 pts to account volatility", "lowers account volatility by 0.3
    /// pts", "barely changes account volatility"; null without risk numbers.</summary>
    public static string? VolPhrase(double? added) => added switch
    {
        null => null,
        { } a when Math.Abs(a) < 0.05 => "barely changes account volatility",
        { } a when a > 0 => $"adds {a.ToString("0.0", Us)} pts to account volatility",
        { } a => $"lowers account volatility by {Math.Abs(a).ToString("0.0", Us)} pts",
    };

    /// <summary>"Median +8% vs 1-in-10 −24%; adds 0.6 pts to account volatility".</summary>
    public static string Summary(ContenderOdds o)
    {
        var s = $"Median {SignedPct(o.P50Pct)} vs 1-in-10 {SignedPct(o.P10Pct)}";
        return VolPhrase(o.VolAdded) is { } v ? s + "; " + v : s;
    }

    /// <summary>The short hint on a contender row: "+8% / −24%" (median / 1-in-10 bad year).</summary>
    public static string Hint(ContenderOdds o) => $"{SignedPct(o.P50Pct)} / {SignedPct(o.P10Pct)}";

    /// <summary>How a contender compares with the pitch's winner, in one or two plain sentences (rules, not the agent).</summary>
    public static string Verdict(PitchContender c, ContenderOdds? odds, PitchContender? winner, ContenderOdds? winnerOdds)
    {
        if (c.Winner)
            return winner is null || winner.Symbol == c.Symbol
                ? $"This is the pitch: the best fit of the names that passed the checks{(c.FitScore is { } f ? $" (fit {f:0})" : "")}."
                : "This is the pitch.";
        if (!c.Passed)
        {
            var why = c.Problems.Count > 0 ? string.Join("; ", c.Problems) : "it failed a check";
            return $"Can't be pitched to this account: {why}." + (odds is not null ? " Its risk and reward are shown for reference." : "");
        }
        if (winner is null) return "It passed the checks but wasn't picked.";
        var w = winner.Symbol;
        var parts = new List<string>();
        var fitGap = (winner.FitScore ?? 0) - (c.FitScore ?? 0);
        parts.Add(c.FitScore is { } cf && winner.FitScore is { } wf
            ? $"Ranked #{c.Rank} on fit ({cf:0} vs {wf:0} for {w})."
            : $"Ranked #{c.Rank}, behind {w} on fit.");
        if (odds is null || winnerOdds is null)
        {
            parts.Add($"{w} stays the pick on fit.");
            return string.Join(" ", parts);
        }
        var cmp = new List<string>
        {
            $"median {SignedPct(odds.P50Pct)} vs {SignedPct(winnerOdds.P50Pct)}",
            $"1-in-10 {SignedPct(odds.P10Pct)} vs {SignedPct(winnerOdds.P10Pct)}",
        };
        if (odds.VolAdded is { } ca && winnerOdds.VolAdded is { } wa && Math.Abs(ca - wa) >= 0.2)
            cmp.Add(ca > wa ? "adds more to account volatility" : "adds less to account volatility");
        parts.Add(char.ToUpperInvariant(cmp[0][0]) + cmp[0][1..] + "; " + string.Join("; ", cmp.Skip(1)) + ".");
        var ratio = odds.RewardToRisk;
        var wRatio = winnerOdds.RewardToRisk;
        var better = wRatio <= 0 ? ratio > 0 && ratio > wRatio : ratio >= wRatio * 1.2;
        var worse = wRatio > 0 && ratio <= wRatio * 0.8;
        parts.Add(better && fitGap <= 10 ? $"Close call: more reward for its risk than {w}, slightly weaker fit; worth a look if you'd rather own it."
            : better ? $"More reward for its risk, but a weaker fit for this account's gaps; {w} stays the pick."
            : worse ? $"{w} offers more reward for its risk and fits better."
            : $"Similar reward for its risk; {w} wins on fit.");
        return string.Join(" ", parts);
    }

    /// <summary>The analyst's action word on a name the account doesn't own yet (the scn- turn answers with the
    /// position actions: exit = don't buy, trim = a half-size starter, hold = the suggested size, add50 / double = more).</summary>
    public static string ActionLabel(string? action) => action switch
    {
        "exit" => "Pass",
        "trim" => "Smaller starter",
        "add50" or "double" => "Buy more than suggested",
        _ => "Buy the suggested size",
    };

    // ---- "Pitch this instead" cards ----

    /// <summary>Workstream option id for a contender's card: "pitchc:&lt;pitch&gt;:&lt;SYMBOL&gt;:buy|starter|watch|pass".</summary>
    public static string OptionId(string pitchId, string symbol, string choice) => $"pitchc:{pitchId}:{StockMath.NormalizeSymbol(symbol)}:{choice}";

    /// <summary>(pitch id, symbol, choice) from a contender card's option id, or null.</summary>
    public static (string Id, string Symbol, string Choice)? FromOptionId(string? option)
    {
        if (option is null || !option.StartsWith("pitchc:", StringComparison.Ordinal)) return null;
        var parts = option.Split(':');
        return parts.Length == 4 && parts[1].Length is > 0 and <= 40 && parts[2].Length is > 0 and <= 15 && parts[3] is "buy" or "starter" or "watch" or "pass"
            ? (parts[1], parts[2], parts[3]) : null;
    }
}
