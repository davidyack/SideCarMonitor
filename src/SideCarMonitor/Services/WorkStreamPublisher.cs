using System.Text.Json;
using System.Text.Json.Nodes;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// SideCar's own Workstream cards (coWorkStream.publish, default true):
/// - an incident for every System alert (<see cref="SystemEvents.Report"/> with alert: true), severity error for failures,
///   crashes and "stopped unexpectedly", else warning; the same headline once per 6 hours; CoWorkStream's own problems,
///   refused Workstream calls and budget notes are skipped (<see cref="WorkStreamRules.SkipIncident"/>);
/// - a decision for each question a to-do review leaves in Needs me ("Answer in To-do" / "Later"; task_ask carries no
///   options), once per task and question. The option ids carry the task and question ("todo:T12:e1a2b3c4:answer"), so
///   when the question is settled in To-do (answered, withdrawn, task done or deleted) the card is found in the waiting
///   list and approved with "answer" via <see cref="CoWorkStream.ActAsync"/> (actor "sidecar").
/// Everything runs off the caller's thread and never throws back into SystemEvents or the task store. Publishes are
/// logged to coworkstream-actions.log (tool "publish:incident" / "publish:review" / "resolve:review"); failures are only
/// logged, never System events (that would loop). What was sent is kept in coworkstream-published.json.
/// </summary>
public sealed class WorkStreamPublisher : IDisposable
{
    public const string SystemAttribution = "SideCar > system";
    public const string ReviewAttribution = "SideCar > to-do review";

    private static readonly string LedgerPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "coworkstream-published.json");

    private readonly CoWorkStream _ws;
    private readonly TaskService? _tasks;
    private readonly WorkStreamRules.PublishLedger _ledger;
    private readonly Lock _lock = new();
    /// <summary>Review cards this run already tried to resolve (so a refusal isn't retried on every change).</summary>
    private readonly HashSet<string> _resolveTried = [];
    private int _checkQueued;
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private bool _disposed;

    /// <summary>Decision cards for to-do review questions (off by default: the user answers those in To-do).</summary>
    public bool ReviewQuestions { get; init; }

    public WorkStreamPublisher(CoWorkStream ws, TaskService? tasks)
    {
        _ws = ws;
        _tasks = tasks;
        _ledger = LoadLedger();
        SystemEvents.Reported += OnSystemEvent;
        if (_tasks is not null) _tasks.Store.Changed += OnTasksChanged;
        _ws.Changed += Kick;
        Kick();
    }

    // ---- Incidents from System alerts ----

    private void OnSystemEvent(string what, string detail, bool alert)
    {
        try
        {
            if (!alert || _disposed || WorkStreamRules.SkipIncident(what)) return;
            var key = WorkStreamRules.IncidentKey(what);
            lock (_lock)
            {
                if (!_ledger.TryClaim(key, DateTime.UtcNow, WorkStreamRules.IncidentWindow)) return;
                SaveLedger();
            }
            var args = new JsonObject
            {
                ["severity"] = WorkStreamRules.IncidentSeverity(what),
                ["summary"] = Short(what.Trim(), 200),
                ["evidence"] = Short(string.IsNullOrWhiteSpace(detail) ? what.Trim() : detail.Trim(), 4000)
                               + $"\n\nReported by SideCar at {DateTime.Now:ddd MMM d h:mm tt}. Details in the kiosk's Activity (System).",
                ["attribution"] = SystemAttribution,
            };
            _ = Task.Run(() => PublishAsync("record_incident", args, key, "publish:incident"));
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[workstream] incident: {ex.Message}"); }
    }

    // ---- Decisions for to-do review questions ----

    private void OnTasksChanged(Actor _) => Kick();

    /// <summary>Coalesces task and card changes into one check shortly after.</summary>
    private void Kick()
    {
        if (_disposed || _tasks is null || Interlocked.Exchange(ref _checkQueued, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
                Interlocked.Exchange(ref _checkQueued, 0);
                await _checkGate.WaitAsync();
                try { await CheckQuestionsAsync(); }
                finally { _checkGate.Release(); }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[workstream] review check: {ex.Message}"); }
        });
    }

    private async Task CheckQuestionsAsync()
    {
        if (_tasks is null || _disposed) return;
        if (!ReviewQuestions)
        {
            // Turned off: clear any review cards published earlier (once each), and publish nothing new.
            foreach (var card in _ws.Cards.Where(c => c.Attribution == ReviewAttribution).ToList())
            {
                lock (_lock) { if (!_resolveTried.Add(card.Id)) continue; }
                var failed = await _ws.ActAsync(card.Id, "ignore", null, "To-do questions are answered in To-do, not Workstream.", actor: "sidecar");
                CoWorkStreamTools.Log("clear:review", card.Id, "ignore", failed is null, failed);
            }
            return;
        }
        var now = DateTimeOffset.Now;
        var tasks = _tasks.All();

        // New questions → a decision card each (once per task and question).
        foreach (var t in tasks)
        {
            if (t.PendingQuestionId is not { } qid) continue;
            var q = t.History.FirstOrDefault(e => e.Id == qid && e.Kind == EntryKind.Question);
            if (q is null || !WorkStreamRules.ShouldPublishQuestion(t.PendingQuestionId, qid, t.Status == TodoStatus.Open, q.At, now)) continue;
            if (!WorkStreamRules.IsValidId(WorkStreamRules.ReviewOptionId(t.Id, qid, WorkStreamRules.AnswerOption))) continue;
            var key = WorkStreamRules.QuestionKey(t.Id, qid);
            lock (_lock)
            {
                if (!_ledger.TryClaim(key, DateTime.UtcNow, null)) continue;
                SaveLedger();
            }
            await PublishAsync("record_decision", ReviewDecision(t, q), key, "publish:review", t.Id);
        }

        // Settled questions → approve their waiting card with "answer".
        foreach (var card in _ws.Cards.Where(c => c.Category == "decision" && c.Attribution == ReviewAttribution).ToList())
        {
            (string tid, string qid)? found = null;
            foreach (var o in card.Options)
                if (WorkStreamRules.TryParseReviewOption(o.Id, out var tid, out var qid, out _)) { found = (tid, qid); break; }
            if (found is not { } parsed) continue;
            var task = tasks.FirstOrDefault(x => x.Id == parsed.tid);
            if (!WorkStreamRules.QuestionSettled(task?.PendingQuestionId, parsed.qid, task?.Status == TodoStatus.Open)) continue;
            lock (_lock) if (!_resolveTried.Add(card.Id)) continue;
            var note = task is null ? "The to-do was deleted."
                : task.Status != TodoStatus.Open ? "The to-do was marked done."
                : task.History.Any(e => e.Kind == EntryKind.Answer && e.At >= (task.History.FirstOrDefault(h => h.Id == parsed.qid)?.At ?? DateTimeOffset.MinValue))
                    ? "Answered in To-do." : "The question was withdrawn in To-do.";
            var failed = await _ws.ActAsync(card.Id, "approve",
                WorkStreamRules.ReviewOptionId(parsed.tid, parsed.qid, WorkStreamRules.AnswerOption), note, actor: "sidecar");
            CoWorkStreamTools.Log("resolve:review", card.Id, "approve", failed is null, failed);
        }
    }

    private static JsonObject ReviewDecision(TaskItem t, TaskEntry q)
    {
        var title = Short(t.Title, 150);
        return new JsonObject
        {
            ["summary"] = $"To-do {t.Id} has a question: {title}",
            ["options"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = WorkStreamRules.ReviewOptionId(t.Id, q.Id, WorkStreamRules.AnswerOption), ["label"] = "Answer in To-do",
                    ["description"] = $"Open to-do {t.Id} on the kiosk, phone or desk and reply there; this card clears itself.",
                },
                new JsonObject
                {
                    ["id"] = WorkStreamRules.ReviewOptionId(t.Id, q.Id, WorkStreamRules.LaterOption), ["label"] = "Later",
                    ["description"] = "Leave it; the question stays in Needs me.",
                }),
            ["recommended_option"] = WorkStreamRules.ReviewOptionId(t.Id, q.Id, WorkStreamRules.AnswerOption),
            ["rationale"] = $"SideCar's review of to-do {t.Id} \"{title}\" is waiting on you:\n\n{Short(q.Text, 3000)}\n\n" +
                            $"Task: {t.Id}. Answer it in To-do (Needs me); the review continues from your answer.",
            ["urgency"] = "medium",
            ["attribution"] = ReviewAttribution,
        };
    }

    // ---- Shared ----

    private async Task PublishAsync(string tool, JsonObject args, string key, string logTool, string? id = null)
    {
        try
        {
            if (_disposed) return;
            var outcome = await _ws.PublishCheckedAsync(tool, args);
            var logged = outcome.Error is { } e && e.StartsWith("CoWorkStream refused it", StringComparison.Ordinal) ? "refused by CoWorkStream" : outcome.Error;
            CoWorkStreamTools.Log(logTool, id, tool, outcome.Error is null, outcome.Uncertain ? "uncertain: " + logged : logged);
            // A definite failure gives the claim back so a later alert or check can send it; an uncertain one may exist.
            if (outcome.Error is not null && !outcome.Uncertain)
                lock (_lock) { _ledger.Release(key); SaveLedger(); }
        }
        catch (Exception ex)
        {
            CoWorkStreamTools.Log(logTool, id, tool, false, ex.GetType().Name);
            lock (_lock) { _ledger.Release(key); SaveLedger(); }
        }
    }

    private static WorkStreamRules.PublishLedger LoadLedger()
    {
        try
        {
            if (File.Exists(LedgerPath) && JsonSerializer.Deserialize<WorkStreamRules.PublishLedger>(File.ReadAllText(LedgerPath)) is { } l)
            {
                l.Sent = new Dictionary<string, DateTime>(l.Sent ?? [], StringComparer.Ordinal);
                l.Prune(DateTime.UtcNow);
                return l;
            }
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[workstream] ledger: {ex.Message}"); }
        return new WorkStreamRules.PublishLedger();
    }

    /// <summary>Call under _lock.</summary>
    private void SaveLedger()
    {
        try
        {
            _ledger.Prune(DateTime.UtcNow);
            Directory.CreateDirectory(Path.GetDirectoryName(LedgerPath)!);
            File.WriteAllText(LedgerPath, JsonSerializer.Serialize(_ledger));
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[workstream] ledger save: {ex.Message}"); }
    }

    private static string Short(string s, int max) => s.Length > max ? s[..max] + "…" : s;

    public void Dispose()
    {
        _disposed = true;
        SystemEvents.Reported -= OnSystemEvent;
        if (_tasks is not null) _tasks.Store.Changed -= OnTasksChanged;
        _ws.Changed -= Kick;
    }
}
