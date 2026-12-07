using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>
/// What the Activity feed shows by default (kept here so it's unit tested). The kiosk asks
/// <see cref="Worth"/> for every event and sends the answer to the phone and desk as <c>worth</c>, so they
/// never reimplement it. Everything else is routine and sits behind "Show all".
/// </summary>
public static class ActivityRules
{
    /// <summary>Door, lock and garage openings in these hours are worth a look even when scored normal.</summary>
    public const int NightFromHour = 22, NightUntilHour = 6;

    /// <summary>The camera-event reason the decision model gives for animals (see EventVerdict.Reasons).</summary>
    public const string AnimalReason = "Animal in the yard";

    /// <param name="Source">"camera", "door", "house", "sidecar", "system", "weather", "stocks" or "workstream".</param>
    /// <param name="Label">The event's label, e.g. "Person", "Door opened", "Camera offline: Driveway".</param>
    /// <param name="Alert">Already flagged worth a look: the decision model's verdict or odd-house score, a risky
    /// house event, a blocked SideCar action, a System event reported as an alert.</param>
    /// <param name="Reasons">For a judged camera event, why the decision model says look (empty = nothing on the
    /// property); null when it hasn't been judged.</param>
    /// <param name="Person">Camera detections (used only before the picture is judged).</param>
    /// <param name="Watches">What the camera watches, e.g. "the fenced dog yard behind the house".</param>
    public sealed record Facts(
        string Source, string Label, bool Alert, DateTime At,
        IReadOnlyList<string>? Reasons = null,
        bool Person = false, bool Vehicle = false, bool Animal = false,
        string? Watches = null);

    private static readonly Regex PetWords = new(@"\b(dogs?|pets?|puppy|puppies|cats?|chickens?|horses?|livestock)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly string[] AlwaysDoor = ["triggered", "leak", "smoke", "gas", "co detected", "tamper", "problem", "jammed"];
    private static readonly string[] Failure = ["offline", "failed", "stopped unexpectedly", "couldn't", "lost connection", "needs you"];

    /// <summary>True when the camera's own description says animals belong there (the dogs in the dog yard).</summary>
    public static bool AnimalsExpected(string? watches) => !string.IsNullOrWhiteSpace(watches) && PetWords.IsMatch(watches);

    public static bool IsNight(DateTime at) => at.Hour >= NightFromHour || at.Hour < NightUntilHour;

    /// <summary>Should this event show in Activity without "Show all"?</summary>
    public static bool Worth(Facts f)
    {
        var label = f.Label ?? "";
        switch (f.Source)
        {
            case "weather":
                return true;                                   // weather alerts are the only weather events
            case "stocks":
                return true;                                   // big market moves (MarketAlertRules) are the only stocks events
            case "camera":
                var petsOk = AnimalsExpected(f.Watches);
                if (f.Reasons is { } reasons)                 // judged: the decision model decides
                    return reasons.Any(r => !(petsOk && r == AnimalReason));
                return f.Person || f.Vehicle || (f.Animal && !petsOk);
            case "door":
                if (f.Alert || AlwaysDoor.Any(w => label.Contains(w, StringComparison.OrdinalIgnoreCase))) return true;
                // At night an opening or unlock is worth a look; closing and locking up are routine.
                return IsNight(f.At) && (label.Contains("open", StringComparison.OrdinalIgnoreCase)
                                      || label.Contains("unlock", StringComparison.OrdinalIgnoreCase));
            case "sidecar":
                return f.Alert;                                // blocked actions (home control paused)
            case "workstream":
                return f.Alert;                                // CoWorkStream decisions, incidents, error/critical signals
            case "system":
                return f.Alert || Failure.Any(w => label.Contains(w, StringComparison.OrdinalIgnoreCase));
            default:                                           // "house": automations and other devices
                return f.Alert;
        }
    }
}
