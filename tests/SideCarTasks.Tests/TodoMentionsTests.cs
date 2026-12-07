using SideCarTasks;
using Xunit;

namespace SideCarTasks.Tests;

/// <summary>"@SideCar" notes on to-dos: detection, the instruction, who can trigger it, once per note, tool scope.</summary>
public sealed class TodoMentionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sidecar-mentions-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _clock = new(2026, 12, 7, 9, 0, 0, TimeSpan.FromHours(-7));
    private readonly TaskService _svc;

    public TodoMentionsTests() =>
        _svc = new TaskService(new TaskStore(Path.Combine(_dir, "tasks.json")), () => _clock, "Mountain Standard Time");

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Theory]
    [InlineData("@SideCar find three flights under $400", true)]
    [InlineData("@sidecar draft a reply", true)]
    [InlineData("Hey @SIDECAR, what's the status?", true)]
    [InlineData("can you look (@SideCar)", true)]
    [InlineData("@SideCar: status?", true)]
    [InlineData("mail me at me@sidecar.app", false)]
    [InlineData("@sidecarbot do it", false)]
    [InlineData("SideCar should look at this", false)]
    [InlineData("", false)]
    public void Detects_the_mention_as_a_word_of_its_own(string text, bool expected) =>
        Assert.Equal(expected, TodoMentions.HasMention(text));

    [Theory]
    [InlineData("@SideCar find three flights under $400", "find three flights under $400")]
    [InlineData("@SideCar, draft a reply to this", "draft a reply to this")]
    [InlineData("@sidecar: what's the status of X", "what's the status of X")]
    [InlineData("Please @SideCar check the price", "Please check the price")]
    [InlineData("@SideCar", "Take a look at this to-do and move it forward.")]
    public void The_instruction_is_the_note_without_the_mention(string text, string expected) =>
        Assert.Equal(expected, TodoMentions.Instruction(text));

    [Fact]
    public void Only_your_own_notes_and_answers_trigger()
    {
        Assert.True(TodoMentions.Triggers(Actor.User, EntryKind.Note, "@SideCar go"));
        Assert.True(TodoMentions.Triggers(Actor.User, EntryKind.Answer, "@SideCar go"));
        Assert.False(TodoMentions.Triggers(Actor.Assistant, EntryKind.Note, "@SideCar go"));
        Assert.False(TodoMentions.Triggers(Actor.System, EntryKind.Note, "@SideCar go"));
        Assert.False(TodoMentions.Triggers(Actor.User, EntryKind.Activity, "@SideCar go"));
        Assert.False(TodoMentions.Triggers(Actor.User, EntryKind.Note, "no mention here"));
    }

    [Fact]
    public void Your_note_is_queued_once_and_a_replayed_note_does_not_queue_it_again()
    {
        var t = _svc.Add(Actor.User, "Trip to Austin");
        _svc.AddNote(Actor.User, t.Id, "@SideCar find three flights under $400");
        _svc.AddNote(Actor.User, t.Id, "@SideCar find three flights under $400"); // a replayed request: ignored

        var queued = _svc.QueuedMentions();
        Assert.Single(queued);
        Assert.Equal(t.Id, queued[0].Task.Id);
        Assert.True(TodoMentions.InProgress(_svc.Get(t.Id)!));
        Assert.False(_svc.EligibleForReview(_svc.Get(t.Id)!, explicitRequest: true)); // no review on top of it

        var note = queued[0].Note;
        Assert.True(_svc.SetMentionState(t.Id, note.Id, TodoMentions.Queued, TodoMentions.Working));
        Assert.False(_svc.SetMentionState(t.Id, note.Id, TodoMentions.Queued, TodoMentions.Working)); // taken once
        Assert.Empty(_svc.QueuedMentions());
    }

    [Fact]
    public void Notes_from_the_assistant_or_the_agent_tools_never_queue()
    {
        var t = _svc.Add(Actor.User, "Report");
        _svc.AddNote(Actor.Assistant, t.Id, "@SideCar do it again");
        _svc.AddNote(Actor.User, t.Id, "@SideCar from a chat tool call", mentions: false);
        Assert.Empty(_svc.QueuedMentions());
    }

    [Fact]
    public void A_done_todo_does_not_queue()
    {
        var t = _svc.Add(Actor.User, "Old");
        _svc.MarkDone(Actor.User, t.Id);
        _svc.AddNote(Actor.User, t.Id, "@SideCar anything left?");
        Assert.Empty(_svc.QueuedMentions());
    }

    [Fact]
    public void The_reply_is_a_SideCar_note_that_closes_the_mention_and_does_not_trigger_again()
    {
        var t = _svc.Add(Actor.User, "Reply to Sam");
        var note = _svc.AddNote(Actor.User, t.Id, "@SideCar draft a reply to this").History[^1];
        _svc.SetMentionState(t.Id, note.Id, TodoMentions.Queued, TodoMentions.Working);

        var after = _svc.AddMentionReply(t.Id, note.Id, "Drafted a reply mentioning @SideCar's notes.", failed: false);

        var reply = after.History[^1];
        Assert.Equal(Actor.Assistant, reply.Author);
        Assert.Equal(note.Id, reply.ReplyTo);
        Assert.Null(reply.Mention);
        Assert.Equal(TodoMentions.Done, after.History.First(e => e.Id == note.Id).Mention);
        Assert.False(TodoMentions.InProgress(after));
        Assert.Empty(_svc.QueuedMentions());
    }

    [Fact]
    public void A_failure_is_recorded_on_the_note()
    {
        var t = _svc.Add(Actor.User, "X");
        var note = _svc.AddNote(Actor.User, t.Id, "@SideCar do the thing").History[^1];
        var after = _svc.AddMentionReply(t.Id, note.Id, TodoMentions.FailureNote("No answer within 8 minutes."), failed: true);
        Assert.Equal(TodoMentions.Failed, after.History.First(e => e.Id == note.Id).Mention);
        Assert.Equal("SideCar couldn't do that: No answer within 8 minutes.", after.History[^1].Text);
    }

    [Fact]
    public void Work_interrupted_by_a_restart_is_failed_not_run_again()
    {
        var t = _svc.Add(Actor.User, "X");
        var note = _svc.AddNote(Actor.User, t.Id, "@SideCar status?").History[^1];
        _svc.SetMentionState(t.Id, note.Id, TodoMentions.Queued, TodoMentions.Working);

        var hit = _svc.FailInterruptedMentions();
        Assert.Equal((t.Id, note.Id), Assert.Single(hit));
        Assert.Equal(TodoMentions.Failed, _svc.Get(t.Id)!.History.First(e => e.Id == note.Id).Mention);
        Assert.Empty(_svc.QueuedMentions());
        Assert.Empty(_svc.FailInterruptedMentions());
    }

    [Theory]
    [InlineData("find flights", "task_add_note", true)]
    [InlineData("find flights", "task_save_deliverable", true)]
    [InlineData("find flights", "task_ask", true)]
    [InlineData("find flights", "task_get", true)]
    [InlineData("find flights", "task_mark_done", false)]
    [InlineData("find flights", "task_update", false)]
    [InlineData("find flights", "task_add", false)]
    [InlineData("find flights", "task_take_pass", false)]
    [InlineData("send the email then mark it done", "task_mark_done", true)]
    [InlineData("if that's all, close it out", "task_mark_done", true)]
    [InlineData("reschedule to Friday", "task_update", true)]
    [InlineData("change the priority to high", "task_update", true)]
    [InlineData("what's done so far?", "task_mark_done", false)]
    public void Tool_scope_follows_what_the_note_asks(string instruction, string tool, bool allowed) =>
        Assert.Equal(allowed, TodoMentions.AllowsTool(instruction, tool));

    [Fact]
    public void Turn_ids_and_keys()
    {
        var prefix = TodoMentions.TurnPrefixFor("T5", "e1a2b3c4");
        Assert.Equal("todo-at-T5-e1a2b3c4-", prefix);
        Assert.True(TodoMentions.IsTurn(prefix + "deadbeef"));
        Assert.False(TodoMentions.IsTurn("review-T5-abc"));
        Assert.Equal("T5:e1a2b3c4", TodoMentions.DedupeKey("T5", "e1a2b3c4"));
    }

    [Theory]
    [InlineData("find @", 6, 5)]
    [InlineData("@si", 3, 0)]
    [InlineData("hi (@Side", 9, 4)]
    [InlineData("me@si", 5, -1)]        // an email address
    [InlineData("@SideCar", 8, -1)]     // already complete
    [InlineData("@bob", 4, -1)]         // someone else
    [InlineData("no mention", 10, -1)]
    public void The_chip_shows_while_typing_an_at_word_that_could_become_SideCar(string text, int caret, int start)
    {
        var p = TodoMentions.PartialAt(text, caret);
        if (start < 0) Assert.Null(p); else Assert.Equal(start, p!.Value.Start);
    }

    [Fact]
    public void The_chip_inserts_the_mention()
    {
        Assert.Equal(("find flights @SideCar ", 22), TodoMentions.Insert("find flights @si", 16));
        Assert.Equal(("@SideCar draft a reply", 22), TodoMentions.Insert("draft a reply", 0));
        Assert.Equal(("@SideCar ", 9), TodoMentions.Insert("", 0));
        Assert.Equal(("@SideCar go", 3), TodoMentions.Insert("@SideCar go", 3)); // already there
        Assert.True(TodoMentions.HasMention(TodoMentions.Insert("x @s", 4).Text));
        Assert.Equal((4, 8), Assert.Single(TodoMentions.Spans("Hey @sidecar, go")));
    }

    [Fact]
    public void Reply_notes_are_capped_and_never_empty()
    {
        Assert.Equal("Done: see the deliverable.", TodoMentions.ReplyNote("  ", savedDeliverable: true, asked: false));
        Assert.Equal("I need something from you first: see my question.", TodoMentions.ReplyNote(null, false, true));
        var longReply = new string('x', TodoMentions.MaxReplyChars + 100);
        Assert.True(TodoMentions.ReplyNote(longReply, false, false).Length < TodoMentions.MaxReplyChars + 100);
    }
}
