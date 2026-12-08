using System.Globalization;
using System.Text.Json.Nodes;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// Research briefs ("brief me on AI chips", "brief me weekly on the Fed"): the agent tool research_brief makes a job of
/// kind "brief" on the scheduled-jobs runner, so the research is a background "sched-" turn (8 min, read-only guards)
/// and repeats come for free. The kiosk, never the agent, saves each brief as a note in Notes › Agent briefs (the master
/// NoteStore, so it syncs to the desk and phone), adds an Activity entry ("Brief ready: ...", worth a look) and, as the
/// job says, a Workstream card (record_prepared), the phone notification (from /api/scheduled) or speech. After its first
/// run a repeating brief is an update: the previous brief goes into the prompt and the reply leads with "Since ...".
/// Every text is passed through <see cref="MonitorPrivacy.Redact"/> (no account or portfolio totals). Rules:
/// <see cref="ResearchBriefRules"/>.
/// </summary>
public sealed partial class ScheduledJobs
{
    /// <summary>The kiosk's notes master copy (null when the notes folder can't be used). Any thread.</summary>
    public Func<NoteStore?>? Notes { get; set; }
    /// <summary>Adds the "Brief ready" Activity item (any thread): (headline, detail). Falls back to <see cref="AddActivity"/>.</summary>
    public Action<string, string>? AddBriefActivity { get; set; }
    /// <summary>Account and portfolio totals to mask in brief text (any thread).</summary>
    public Func<IReadOnlyList<decimal>>? Sensitive { get; set; }

    private object BriefTool(AgentHost.ToolCall call, Func<string, string?> S, string? userText, bool background, DateTime now, string nowText)
    {
        if (background)
        {
            SystemEvents.Report("Refused to start a research brief", "only the user can ask for a brief, not a background task", alert: true, dedupe: TimeSpan.FromMinutes(30));
            return new { error = "Briefs can only be requested when the user asks in a conversation, not from a background task." };
        }
        var topic = S("topic");
        if (topic is null) return new { error = "What should the brief be about? Pass topic." };
        if (topic.Length > 300) topic = topic[..300];
        var focus = S("focus") is { } f ? ScheduledJobRules.Short(f, 1000) : "";
        var repeat = ResearchBriefRules.NormalizeRepeat(S("repeat"));
        if (repeat is null) return new { error = "repeat must be empty, daily, weekdays, weekly (Mondays), weekly:mon,thu or monthly. Nothing more often than hourly." };
        var deliver = ResearchBriefRules.NormalizeDeliver(S("deliver"));
        if (deliver is null) return new { error = "deliver must be note, note+phone (default), note+workstream or note+speak (combinations are fine)." };

        // No time: a one-time brief runs now; a repeating one runs now too (a full first brief), then on its cadence
        // (8 AM; weekly = Mondays) unless the user said a time.
        var whenText = S("when");
        DateTime anchor, first;
        if (whenText is null || whenText.Equals("now", StringComparison.OrdinalIgnoreCase))
        {
            anchor = ResearchBriefRules.DefaultAnchor(repeat, now);
            first = now;
        }
        else
        {
            if (!DateTime.TryParse(whenText, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AllowWhiteSpaces, out var when))
                return new { error = $"Couldn't read the time '{whenText}'. Use local time like 2026-12-14 08:00, or leave it empty for now.", now = nowText };
            anchor = first = when < now ? now : when;
        }
        anchor = DateTime.SpecifyKind(anchor, DateTimeKind.Unspecified);
        first = DateTime.SpecifyKind(first, DateTimeKind.Unspecified);
        var name = ResearchBriefRules.TopicTitle(topic);

        // The same brief asked twice in a few minutes (a repeated tool call): the first one stands.
        lock (_lock)
            if (_all.FirstOrDefault(j => j.Active && j.IsBrief && j.Repeat == repeat && string.Equals(j.Topic, topic, StringComparison.OrdinalIgnoreCase)
                                         && now - j.Created < TimeSpan.FromMinutes(10)) is { } same)
                return new { ok = true, id = same.Id, title = same.Title, topic = same.Topic, folder = ResearchBriefRules.Folder, already = true,
                             note = "This brief was already requested a moment ago; it's on its way." };
        if (ScheduledJobRules.CheckNew(anchor, ActiveCount, now) is { } problem) return new { error = problem, now = nowText };

        var job = new ScheduledJob
        {
            Id = ScheduledJobRules.NewId(), Title = ScheduledJobRules.Short("Brief: " + name, 120), Created = now, CreatedTurn = call.Turn, CreatedDevice = DeviceOf(call.Turn),
            When = anchor, Repeat = repeat, Instructions = ScheduledJobRules.Short($"Research brief on: {topic}" + (focus.Length > 0 ? $"\nFocus: {focus}" : ""), 4000),
            OriginalRequest = ScheduledJobRules.Short((userText ?? topic).Trim(), 2000), Deliver = deliver,
            NextRun = first, NextRunUtc = ScheduledJobRules.ToUtc(first), Kind = ResearchBriefRules.Kind, Topic = topic, Focus = focus,
        };
        lock (_lock) _all.Add(job);
        Save();
        Log(job.Id, "scheduled");
        var cadence = ResearchBriefRules.CadenceText(repeat, anchor);
        SystemEvents.Report("Research brief requested", $"{name} · {(first <= now.AddMinutes(1) ? "now" : first.ToString("ddd MMM d h:mm tt", CultureInfo.CurrentCulture))}" + (repeat.Length > 0 ? $" · {cadence}" : ""));
        // Due now: start soon instead of waiting for the next half-minute check (the turn queues behind this chat turn).
        if (first <= now.AddMinutes(1))
            _ = Task.Run(async () => { await Task.Delay(TimeSpan.FromSeconds(2)); await RunDueAsync(); });
        var startsNow = first <= now.AddMinutes(1);
        return new
        {
            ok = true, id = job.Id, title = job.Title, topic = name, folder = ResearchBriefRules.Folder,
            when = startsNow ? "now" : first.ToString("dddd MMM d, h:mm tt", CultureInfo.CurrentCulture),
            repeats = repeat.Length > 0 ? cadence : "", deliverTo = ResearchBriefRules.DeliverText(deliver),
            note = (startsNow ? "Researching now (a few minutes). " : "")
                   + "Confirm back in one line: the topic, when" + (repeat.Length > 0 ? " and the cadence (updates after the first brief)" : "")
                   + ", and that it lands in Notes › Agent briefs" + (deliver.Contains("phone") ? " with a phone notification" : "")
                   + ". Don't research it yourself in this chat.",
        };
    }

    private async Task RunBriefAsync(ScheduledJob job, DateTime due, bool late)
    {
        try
        {
            var store = Notes?.Invoke();
            var (previous, previousAt) = PreviousBrief(job, store);
            var prompt = ResearchBriefRules.Prompt(new ResearchBriefRules.PromptInput(
                job.Id, job.Topic, job.Focus.Length > 0 ? job.Focus : null, job.OriginalRequest, job.CreatedDevice, job.Created, DateTime.Now,
                late, due, ScheduledJobRules.RepeatText(job.Repeat, job.When), job.Runs + 1, previous, previousAt));
            var reply = await _agent.AskAsync(prompt, TurnPrefix, TimeSpan.FromMinutes(8));
            var brief = ResearchBriefRules.Parse(reply, job.Topic);
            bool cancelled;
            lock (_lock) cancelled = job.Status == "cancelled";
            if (cancelled)
            {
                lock (_lock)
                {
                    job.LastRun = DateTime.Now;
                    job.LastStatus = "cancelled";
                    job.LastResult = "Cancelled while it ran; the brief wasn't saved";
                    job.LastBody = "";
                    job.LastDeliveredTo = "";
                }
                Save();
                Log(job.Id, "cancelled-during-run");
                return;
            }

            // No account or portfolio totals anywhere a brief goes.
            IReadOnlyList<decimal> sensitive = [];
            try { sensitive = Sensitive?.Invoke() ?? []; } catch (Exception) { }
            var md = MonitorPrivacy.Redact(brief.Markdown, sensitive);
            var bottom = MonitorPrivacy.Redact(brief.BottomLine, sensitive);
            var title = MonitorPrivacy.Redact(brief.Title, sensitive);
            var name = ResearchBriefRules.TopicTitle(job.Topic);
            var at = DateTime.Now;
            var update = previous is not null;

            // The note (the kiosk writes it; the agent never can).
            NoteStore.NoteInfo? note = null;
            string? noteError = null;
            if (store is null) noteError = "Notes aren't available";
            else
                try
                {
                    var folder = store.EnsureFolder(ResearchBriefRules.Folder);
                    var taken = store.List().Notes.Where(n => n.Folder == folder).Select(n => n.Title);
                    var noteTitle = ResearchBriefRules.UniqueTitle(NoteStore.Clean(ResearchBriefRules.NoteTitle(job.Topic, at, update)), taken);
                    note = store.Create(folder, noteTitle, md + ResearchBriefRules.Footer(job.OriginalRequest, job.CreatedDevice, at));
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
                { noteError = ex.Message; }

            var to = note is not null ? "note" : "";
            if (noteError is not null) SystemEvents.Report("Research brief couldn't be saved to Notes", $"{name}: {noteError}", alert: true, dedupe: TimeSpan.FromMinutes(30));

            // Workstream when asked (or as the fallback when the note couldn't be saved).
            if (job.Deliver.Contains("workstream", StringComparison.Ordinal) || note is null)
            {
                CoWorkStream.PublishOutcome outcome;
                if (WorkStream?.Invoke() is not { } ws) outcome = new("Workstream is turned off");
                else
                    outcome = await ws.PublishCheckedAsync("record_prepared", new JsonObject
                    {
                        ["topic"] = ScheduledJobRules.Short(title, 250),
                        ["context_blob"] = ScheduledJobRules.Short(md, 20_000) + (note is not null ? $"\n\n---\n_Saved in Notes › {ResearchBriefRules.Folder} › {note.Title}_" : ""),
                        ["sources"] = new JsonArray(brief.Sources.Select(s => (JsonNode)new JsonObject { ["title"] = MonitorPrivacy.Redact(s.Title, sensitive), ["url"] = s.Url }).ToArray()),
                        ["attribution"] = Attribution,
                    });
                if (outcome.Error is null) to += (to.Length > 0 ? "+" : "") + "workstream";
                else if (job.Deliver.Contains("workstream", StringComparison.Ordinal))
                    SystemEvents.Report("Research brief didn't reach Workstream", $"Workstream: {outcome.Error}", dedupe: TimeSpan.FromHours(6));
            }

            // Activity (worth a look) on the kiosk, phone and desk; with the whole text when there's no note.
            var where = note is not null ? $"\nNotes › {ResearchBriefRules.Folder} › {note.Title}" : "";
            (AddBriefActivity ?? AddActivity)?.Invoke($"Brief ready: {name}" + (brief.NoMaterialChange ? " (no material change)" : ""),
                note is not null ? bottom + where : ScheduledJobRules.Short(VoiceService.PlainText(md), 1500));
            to += (to.Length > 0 ? "+" : "") + "activity";
            if (job.ToPhone) to += "+phone"; // the phone reads /api/scheduled (lastRunId changes) and opens the note
            if (job.Spoken && Speak is { } speak && speak($"Your brief on {name} is ready. {bottom}")) to += "+speak";

            lock (_lock)
            {
                job.LastRun = at;
                job.Runs++;
                job.LastStatus = late ? "late" : "ok";
                job.LastResult = $"Brief ready: {name}" + (brief.NoMaterialChange ? " (no material change)" : "") + (late ? " (ran late)" : "") + (note is null ? " · not saved to Notes" : "");
                job.LastBody = ScheduledJobRules.Short(bottom.Length > 0 ? bottom : VoiceService.PlainText(md), 600);
                job.LastDeliveredTo = to;
                job.LastBriefAt = at;
                if (note is not null) { job.LastNoteId = note.Id; job.LastNotePath = note.Path; }
            }
            Save();
            Log(job.Id, "ok");
        }
        catch (Exception ex)
        {
            var why = ex is TimeoutException ? "timed out" : ex is InvalidOperationException ? "the assistant failed" : ex.GetType().Name;
            lock (_lock)
            {
                job.LastRun = DateTime.Now;
                job.LastStatus = "error";
                job.LastResult = $"Failed: {why}";
                job.LastBody = "";
                job.LastDeliveredTo = "";
            }
            Save();
            Log(job.Id, "error", why);
            SystemEvents.Report("Research brief failed", $"{job.Title}: {why}", alert: true, dedupe: TimeSpan.FromMinutes(30));
        }
    }

    /// <summary>
    /// For an update run: the last brief's text (the saved note by id, else by path, else the job's short last body) and
    /// when it was written. Null for a one-time brief and the first run of a repeating one.
    /// </summary>
    private static (string? Text, DateTime? At) PreviousBrief(ScheduledJob job, NoteStore? store)
    {
        if (!job.Repeats || job.LastBriefAt is not { } at) return (null, null);
        string? text = null;
        try
        {
            if (store is not null)
            {
                if (job.LastNoteId.Length > 0) text = store.Read(job.LastNoteId)?.Body;
                if (text is null && job.LastNotePath.Length > 0 && store.List().Notes.FirstOrDefault(n => n.Path == job.LastNotePath) is { } byPath)
                    text = store.Read(byPath.Id)?.Body;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        if (string.IsNullOrWhiteSpace(text)) text = job.LastBody;
        text = ResearchBriefRules.PreviousForPrompt(text);
        return text.Length > 0 ? (text, at) : (null, null);
    }
}
