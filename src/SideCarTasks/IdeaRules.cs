namespace SideCarTasks;

/// <summary>
/// The idea radar's pure rules (kept here so they're unit tested): how ideas rank, the week's trend, and when a
/// deferred idea has matured enough to come back on its own.
/// </summary>
public static class IdeaRules
{
    /// <summary>Breadth: points per independent author after the first, capped.</summary>
    public const int PointsPerAuthor = 3, MaxBreadth = 15;
    /// <summary>Extra points when both LinkedIn and X back the idea.</summary>
    public const int BothFeedsBonus = 4;
    /// <summary>After this many days with no new evidence an idea starts to sink, one point a day, up to <see cref="MaxStaleness"/>.</summary>
    public const int FreshDays = 14, MaxStaleness = 20;
    /// <summary>A deferred idea comes back when its score is this much above the score at defer time...</summary>
    public const int MatureScoreGain = 15;
    /// <summary>...or when this many new independent authors have backed it since.</summary>
    public const int MatureNewAuthors = 3;
    /// <summary>The trend window (days) for the "up 12 this week" badge.</summary>
    public const int TrendDays = 7;

    /// <summary>Rank = the agent's current score + breadth (distinct authors, both feeds) - staleness of the newest evidence.</summary>
    public static double Rank(int score, int distinctAuthors, bool bothFeeds, DateTime? newestEvidence, DateTime now)
    {
        var breadth = Math.Min(MaxBreadth, PointsPerAuthor * Math.Max(0, distinctAuthors - 1)) + (bothFeeds ? BothFeedsBonus : 0);
        var staleDays = newestEvidence is { } at ? (now - at).TotalDays - FreshDays : 0;
        var staleness = Math.Clamp(staleDays, 0, MaxStaleness);
        return score + breadth - staleness;
    }

    /// <summary>
    /// The score change over the last <see cref="TrendDays"/> days: the current score minus the score in force at the start
    /// of the window (or the first recorded score, for an idea born inside the window). 0 with no history.
    /// </summary>
    public static int Trend(IEnumerable<(DateTime At, int Score)> history, int currentScore, DateTime now)
    {
        var ordered = history.OrderBy(h => h.At).ToList();
        if (ordered.Count == 0) return 0;
        var windowStart = now.AddDays(-TrendDays);
        var before = ordered.LastOrDefault(h => h.At <= windowStart);
        var baseline = before != default ? before.Score : ordered[0].Score;
        return currentScore - baseline;
    }

    /// <summary>
    /// Why a deferred idea has matured enough to show again (score up <see cref="MatureScoreGain"/>+ since deferring, or
    /// <see cref="MatureNewAuthors"/>+ new independent authors), or null when it hasn't.
    /// </summary>
    public static string? MaturedReason(int scoreAtDefer, int scoreNow, IEnumerable<string> authorsAtDefer, IEnumerable<string> authorsNow)
    {
        var known = new HashSet<string>(authorsAtDefer.Select(Norm));
        var fresh = authorsNow.Select(Norm).Where(a => a.Length > 0 && !known.Contains(a)).Distinct().Count();
        var gain = scoreNow - scoreAtDefer;
        var parts = new List<string>();
        if (gain >= MatureScoreGain) parts.Add($"score {scoreAtDefer} → {scoreNow}");
        if (fresh >= MatureNewAuthors) parts.Add($"{fresh} new voices");
        if (parts.Count == 0) return null;
        // Mention the other measure too when it moved, so the note tells the whole story.
        if (gain < MatureScoreGain && gain > 0) parts.Add($"score +{gain}");
        if (fresh < MatureNewAuthors && fresh > 0) parts.Add($"{fresh} new voice{(fresh == 1 ? "" : "s")}");
        return string.Join(", ", parts);
    }

    private static string Norm(string author) => author.Trim().ToLowerInvariant();
}
