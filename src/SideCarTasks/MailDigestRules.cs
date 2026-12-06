namespace SideCarTasks;

/// <summary>
/// How mail triage packs sorted messages into digests (kept here so it's unit tested): new mail is added to the latest
/// open digest until it holds about 50 messages, never more than <see cref="Max"/>; the rest goes into new digests.
/// </summary>
public static class MailDigestRules
{
    /// <summary>A digest aims for about this many messages...</summary>
    public const int Target = 50;
    /// <summary>...holds at most this many...</summary>
    public const int Max = 60;
    /// <summary>...and below this it's topped up to <see cref="Target"/> even when the new run won't fit whole.</summary>
    public const int Min = 40;

    /// <param name="openCount">Messages already in the digest new mail may join (open, not played, not being written), or null when there's none.</param>
    /// <param name="newCount">Messages this run sorted.</param>
    /// <returns>How many (oldest first) join the open digest, and the sizes of the new digests for the rest, in order.</returns>
    public static (int ToOpen, IReadOnlyList<int> NewDigests) Plan(int? openCount, int newCount)
    {
        if (newCount <= 0) return (0, []);
        var toOpen = 0;
        if (openCount is int open && open < Max)
            toOpen = open + newCount <= Max ? newCount : open < Min ? Target - open : 0;
        var rest = newCount - toOpen;
        if (rest <= 0) return (toOpen, []);
        // Evenly sized digests of at most Max each (61 → 31 + 30, 300 → 5 × 60).
        var chunks = (rest + Max - 1) / Max;
        var sizes = Enumerable.Range(0, chunks).Select(n => rest / chunks + (n < rest % chunks ? 1 : 0)).ToList();
        return (toOpen, sizes);
    }
}
