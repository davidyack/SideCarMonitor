using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>
/// "@SideCar" mentions in to-do notes: a note YOU write that mentions SideCar asks it to work on that to-do
/// ("@SideCar find three flights under $400"). Pure rules: detection, the instruction, eligibility, the per-note
/// state that makes it run once, the turn id, and which task tools such a turn may use.
/// </summary>
public static partial class TodoMentions
{
    /// <summary>The mention as shown and inserted by the apps.</summary>
    public const string Tag = "@SideCar";

    // Per-note state (TaskEntry.Mention), saved with the note so a restart or a replayed request never runs it twice.
    public const string Queued = "queued";
    public const string Working = "working";
    public const string Done = "done";
    public const string Failed = "failed";

    /// <summary>Turn id prefix: a USER turn (deliberately not a background prefix), judged by your note's text.</summary>
    public const string TurnPrefix = "todo-at-";

    /// <summary>How long SideCar may work on one note.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(8);

    /// <summary>Longest reply kept as a note; longer work belongs in the deliverable.</summary>
    public const int MaxReplyChars = 6000;

    // "@SideCar" / "@sidecar" as a word of its own: not inside an email address or a longer handle (@sidecarbot).
    [GeneratedRegex(@"(?<![\w@.])@sidecar(?![\w])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MentionRx();

    [GeneratedRegex(@"\b(mark\s+(it|this|the\s+(task|to-?do))?\s*(as\s+)?(done|complete|completed|finished)|close\s+(it|this)(\s+out)?|complete\s+(it|this|the\s+(task|to-?do)))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MarkDoneRx();

    [GeneratedRegex(@"\b(reschedule|postpone|rename|retitle|push\s+(it|this)\s+(to|back|out)|move\s+(it|this)\s+to|change\s+(the\s+|its\s+)?(title|name|date|day|deadline|priority|details)|set\s+(the\s+|its\s+)?(date|day|deadline|priority|title)|(raise|lower|bump)\s+(the\s+|its\s+)?priority|make\s+(it|this)\s+(high|medium|low)\s+priority|update\s+(the\s+)?(title|details|date|priority))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EditRx();

    public static bool HasMention(string? text) => !string.IsNullOrEmpty(text) && MentionRx().IsMatch(text);

    /// <summary>
    /// The "@…" word being typed just before <paramref name="caret"/> when it could still become "@SideCar" (so the
    /// apps offer the suggestion chip), else null. Not inside an email address.
    /// </summary>
    public static (int Start, int Length)? PartialAt(string? text, int caret)
    {
        if (string.IsNullOrEmpty(text)) return null;
        caret = Math.Clamp(caret, 0, text.Length);
        var start = caret;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1]) && text[start - 1] != '@') start--;
        if (start == 0 || text[start - 1] != '@') return null;
        start--;
        if (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] is '.' or '@' or '_')) return null;
        var end = caret;
        while (end < text.Length && char.IsLetterOrDigit(text[end])) end++; // the whole word, if the caret is inside it
        var word = text[start..end];
        return word.Length < Tag.Length && Tag.StartsWith(word, StringComparison.OrdinalIgnoreCase) ? (start, word.Length) : null;
    }

    /// <summary>
    /// Inserts "@SideCar " for the chip: replacing the partial word at the caret, or at the start of the note when
    /// nothing is being typed (and it isn't there yet). Returns the new text and caret.
    /// </summary>
    public static (string Text, int Caret) Insert(string? text, int caret)
    {
        text ??= "";
        if (PartialAt(text, caret) is { } p)
            return (text[..p.Start] + Tag + " " + text[(p.Start + p.Length)..].TrimStart(), p.Start + Tag.Length + 1);
        if (HasMention(text)) return (text, Math.Clamp(caret, 0, text.Length));
        var rest = text.TrimStart();
        return (Tag + " " + rest, rest.Length == 0 ? Tag.Length + 1 : Tag.Length + 1 + rest.Length);
    }

    /// <summary>Where each mention is in <paramref name="text"/>, for highlighting it.</summary>
    public static IReadOnlyList<(int Index, int Length)> Spans(string? text) =>
        string.IsNullOrEmpty(text) ? [] : MentionRx().Matches(text).Select(m => (m.Index, m.Length)).ToList();

    /// <summary>
    /// What you asked, with the mention taken out ("@SideCar, find flights" → "find flights"). A bare "@SideCar"
    /// asks for a general look.
    /// </summary>
    public static string Instruction(string text)
    {
        var s = MentionRx().Replace(text ?? "", " ");
        s = Regex.Replace(s, @"[ \t]+", " ").Trim();
        s = s.TrimStart(',', ':', ';', '-', '–', '—', ' ').Trim();
        return s.Length == 0 ? "Take a look at this to-do and move it forward." : s;
    }

    /// <summary>
    /// Does this note start SideCar's work? Only a note or answer YOU wrote (any device) that mentions SideCar. Notes
    /// the assistant, a review or SideCar itself writes never do, so a reply can't trigger another.
    /// </summary>
    public static bool Triggers(Actor author, EntryKind kind, string? text) =>
        author == Actor.User && kind is EntryKind.Note or EntryKind.Answer && HasMention(text);

    public static bool IsActive(string? state) => state is Queued or Working;

    /// <summary>SideCar has a note of yours on this to-do waiting or in progress.</summary>
    public static bool InProgress(TaskItem t) => t.History.Any(e => IsActive(e.Mention));

    /// <summary>One key per note, so a note is worked on at most once.</summary>
    public static string DedupeKey(string taskId, string entryId) => $"{taskId}:{entryId}";

    /// <summary>The turn id prefix for one note ("todo-at-T5-e1a2b3c4-"); the agent host adds a random suffix.</summary>
    public static string TurnPrefixFor(string taskId, string entryId) => $"{TurnPrefix}{taskId}-{entryId}-";

    public static bool IsTurn(string? turn) => turn is not null && turn.StartsWith(TurnPrefix, StringComparison.Ordinal);

    /// <summary>
    /// The task tools an @SideCar turn may use, on its own to-do only: reading anything, adding a note, saving the
    /// deliverable and asking you a question always; changing the to-do (title, date, priority) or marking it done
    /// only when your note explicitly asks for that. Creating or touching other to-dos is never allowed here.
    /// </summary>
    public static bool AllowsTool(string instruction, string tool) => tool switch
    {
        "tasks_list" or "task_get" => true,
        "task_add_note" or "task_save_deliverable" or "task_ask" => true,
        "task_mark_done" => MarkDoneRx().IsMatch(instruction ?? ""),
        "task_update" => EditRx().IsMatch(instruction ?? ""),
        _ => false,
    };

    /// <summary>Tools that change the to-do in a way only you may (they run as you, because your note asked).</summary>
    public static bool ActsAsUser(string tool) => tool is "task_mark_done" or "task_update";

    /// <summary>The note SideCar leaves when it couldn't do what you asked.</summary>
    public static string FailureNote(string? why)
    {
        var w = string.IsNullOrWhiteSpace(why) ? "something went wrong" : why.Trim().TrimEnd('.');
        if (w.Length > 200) w = w[..200].TrimEnd() + "…";
        return $"SideCar couldn't do that: {w}.";
    }

    /// <summary>SideCar's reply as a note: trimmed and capped (the full work goes in the deliverable).</summary>
    public static string ReplyNote(string? reply, bool savedDeliverable, bool asked)
    {
        var r = (reply ?? "").Trim();
        if (r.Length == 0)
            r = savedDeliverable ? "Done: see the deliverable." : asked ? "I need something from you first: see my question." : "Done.";
        if (r.Length > MaxReplyChars) r = r[..MaxReplyChars].TrimEnd() + "… (cut; ask me to save it as the deliverable for the full text)";
        return r;
    }
}
