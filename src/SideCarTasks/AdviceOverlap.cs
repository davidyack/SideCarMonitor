namespace SideCarTasks;

/// <summary>A piece of advice already sent to Workstream: its kind, when, and who sent it ("retirement planner" or
/// "portfolio insights").</summary>
public sealed record AdviceSent(string Kind, DateTime At, string By);

/// <summary>
/// Stocks Concerns and the retirement planner give some of the same advice (tax-loss harvesting, allocation drift, the
/// cash bucket). Each may send it to Workstream; whichever comes second within <see cref="WindowDays"/> days is skipped,
/// and the concern shows "Already in Workstream from the retirement planner" (pure, unit tested).
/// </summary>
public static class AdviceOverlap
{
    public const int WindowDays = 30;
    public const string TaxLoss = "tax-loss", Allocation = "allocation", CashBucket = "cash-bucket";
    public const string ByPlanner = "retirement planner", ByInsights = "portfolio insights";

    /// <summary>The shared kind of a Stocks concern id (null = advice only Concerns give).</summary>
    public static string? KindOfConcern(string id) =>
        id.StartsWith("tlh-", StringComparison.Ordinal) ? TaxLoss
        : id == "allocation" ? Allocation
        : id is "cash-bucket" or "cash-excess" ? CashBucket
        : null;

    /// <summary>The shared kind of a retirement card key (tlh-2026, drift-2026-q4, bucket-2026-12).</summary>
    public static string? KindOfCard(string key) =>
        key.StartsWith("tlh-", StringComparison.Ordinal) ? TaxLoss
        : key.StartsWith("drift-", StringComparison.Ordinal) ? Allocation
        : key.StartsWith("bucket-", StringComparison.Ordinal) ? CashBucket
        : null;

    /// <summary>The most recent send of the same kind by the OTHER source within the window (null = nothing covers it).</summary>
    public static AdviceSent? CoveredBy(string? kind, string by, IEnumerable<AdviceSent> sent, DateTime now) =>
        kind is null ? null
        : sent.Where(s => s.Kind == kind && s.By != by && s.At <= now && now - s.At < TimeSpan.FromDays(WindowDays))
              .OrderByDescending(s => s.At).FirstOrDefault();

    /// <summary>The retirement planner's sends (card key → when) as advice.</summary>
    public static IEnumerable<AdviceSent> FromCards(IEnumerable<KeyValuePair<string, DateTime>> cards) =>
        cards.Select(kv => (Kind: KindOfCard(kv.Key), kv.Value)).Where(x => x.Kind is not null).Select(x => new AdviceSent(x.Kind!, x.Value, ByPlanner));

    /// <summary>Concern sends (concern id → when) as advice.</summary>
    public static IEnumerable<AdviceSent> FromConcerns(IEnumerable<KeyValuePair<string, DateTime>> concerns) =>
        concerns.Select(kv => (Kind: KindOfConcern(kv.Key), kv.Value)).Where(x => x.Kind is not null).Select(x => new AdviceSent(x.Kind!, x.Value, ByInsights));
}
