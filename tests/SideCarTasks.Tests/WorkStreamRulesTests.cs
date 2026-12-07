using System.Text.Json.Nodes;
using SideCarTasks;
using Xunit;
using R = SideCarTasks.WorkStreamRules;

namespace SideCarTasks.Tests;

public class WorkStreamRulesTests
{
    // ---- Guards ----

    [Theory]
    [InlineData(R.ToolList, true)]
    [InlineData(R.ToolList, false)]
    [InlineData(R.ToolCard, true)]
    [InlineData(R.ToolCard, false)]
    public void Anyone_may_list_and_read(string tool, bool background) =>
        Assert.Null(R.Refusal(tool, background));

    [Fact]
    public void Only_user_turns_may_act()
    {
        Assert.Null(R.Refusal(R.ToolAct, background: false));
        Assert.NotNull(R.Refusal(R.ToolAct, background: true));
    }

    [Theory]
    [InlineData("signal", true, true)]
    [InlineData("prepared", true, true)]
    [InlineData("decision", true, false)]
    [InlineData("incident", true, false)]
    [InlineData("draft", true, false)]
    [InlineData("signal", false, true)]
    [InlineData("prepared", false, true)]
    [InlineData("decision", false, true)]
    [InlineData("incident", false, true)]
    [InlineData("draft", false, true)]
    public void Background_turns_publish_only_signal_and_prepared(string kind, bool background, bool allowed) =>
        Assert.Equal(allowed, R.Refusal(R.ToolPublish, background, kind) is null);

    [Fact]
    public void Unknown_tool_is_refused() => Assert.NotNull(R.Refusal("workstream_delete", false));

    [Fact]
    public void Attribution_names_the_turn_kind()
    {
        string[] prefixes = ["review-", "brief-", "sched-"];
        Assert.Equal("SideCar > chat", R.Attribution("a1b2c3d4", false, prefixes));
        Assert.Equal("SideCar > review", R.Attribution("review-T3-ab12", true, prefixes));
        Assert.Equal("SideCar > sched", R.Attribution("sched-x", true, prefixes));
        // A user-less turn without a known prefix (e.g. a kiosk-started send) is still not "chat".
        Assert.Equal("SideCar > background", R.Attribution("p1234567", true, prefixes));
    }

    // ---- Ids, filters, age ----

    [Theory]
    [InlineData("card_01HZX", true)]
    [InlineData("a.b:c-d_e", true)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("../etc", false)]
    [InlineData("a/b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("has space", false)]
    public void Ids_are_checked(string? id, bool ok) => Assert.Equal(ok, R.IsValidId(id));

    [Fact]
    public void Long_ids_are_refused() => Assert.False(R.IsValidId(new string('a', 257)));

    [Theory]
    [InlineData(null, "all")]
    [InlineData("", "all")]
    [InlineData("Needs you", "needs-you")]
    [InlineData("needs_me", "needs-you")]
    [InlineData("decisions", "decision")]
    [InlineData("incident", "incident")]
    [InlineData("alert", "alert")]
    [InlineData("everything", null)]
    public void Filters_are_normalized(string? raw, string? expected) => Assert.Equal(expected, R.Filter(raw));

    [Fact]
    public void Filter_matches_group_category_or_alert()
    {
        Assert.True(R.InFilter("all", "signal", "watch", false));
        Assert.True(R.InFilter("needs-you", "decision", "needs-you", true));
        Assert.False(R.InFilter("review", "decision", "needs-you", true));
        Assert.True(R.InFilter("incident", "incident", "watch", true));
        Assert.False(R.InFilter("alert", "signal", "watch", false));
    }

    [Fact]
    public void Age_is_short()
    {
        var now = new DateTime(2026, 12, 6, 12, 0, 0);
        Assert.Equal("just now", R.Age(now.AddSeconds(-20), now));
        Assert.Equal("12m", R.Age(now.AddMinutes(-12), now));
        Assert.Equal("3h", R.Age(now.AddHours(-3.5), now));
        Assert.Equal("2d", R.Age(now.AddDays(-2.2), now));
    }

    // ---- workstream_act ----

    [Fact]
    public void Act_checks_id_and_action()
    {
        Assert.NotNull(R.CheckAct("..", "approve", null, null).Error);
        Assert.NotNull(R.CheckAct("c1", "delete", null, null).Error);
        Assert.NotNull(R.CheckAct("c1", "approve/../x", null, null).Error);
        var (req, err) = R.CheckAct(" c1 ", " Acknowledge ", null, "  ok  ");
        Assert.Null(err);
        Assert.Equal(new R.ActRequest("c1", "acknowledge", null, "ok"), req);
    }

    [Fact]
    public void Every_allowed_action_passes()
    {
        foreach (var a in R.Actions) Assert.Null(R.CheckAct("c1", a, null, null).Error);
    }

    [Fact]
    public void Approving_a_decision_needs_one_of_its_options()
    {
        string[] options = ["a", "b"];
        Assert.Contains("ask the user", R.CheckAct("c1", "approve", null, null, "decision", options).Error);
        Assert.NotNull(R.CheckAct("c1", "approve", "z", null, "decision", options).Error);
        Assert.Equal("b", R.CheckAct("c1", "approve", "b", null, "decision", options).Request!.Option);
        // A single option is the one approved.
        Assert.Equal("only", R.CheckAct("c1", "approve", null, null, "decision", ["only"]).Request!.Option);
    }

    [Fact]
    public void Option_is_dropped_for_other_verbs_and_bad_options_refused()
    {
        Assert.Null(R.CheckAct("c1", "reject", "a", null, "decision", ["a", "b"]).Request!.Option);
        Assert.NotNull(R.CheckAct("c1", "approve", "../x", null).Error);
    }

    [Fact]
    public void Long_notes_are_refused() =>
        Assert.NotNull(R.CheckAct("c1", "request-changes", null, new string('x', R.MaxNote + 1)).Error);

    // ---- workstream_publish ----

    private static JsonObject J(string json) => (JsonObject)JsonNode.Parse(json)!;

    [Fact]
    public void Publish_kind_must_be_known()
    {
        Assert.NotNull(R.BuildPublish("memo", J("{}")).Error);
        Assert.NotNull(R.BuildPublish(null, J("{}")).Error);
    }

    [Fact]
    public void Signal_needs_title_and_body_and_a_valid_severity()
    {
        Assert.Contains("title", R.BuildPublish("signal", J("""{"body":"b"}""")).Error);
        Assert.NotNull(R.BuildPublish("signal", J("""{"title":"t","body":"b","severity":"huge"}""")).Error);
        var (tool, args, err) = R.BuildPublish("Signal", J("""{"title":"t","body":"b","extra":"dropped","attribution":"spoofed"}"""));
        Assert.Null(err);
        Assert.Equal("record_signal", tool);
        Assert.Equal("info", (string?)args!["severity"]);
        Assert.Equal("SideCar", (string?)args["source"]);
        Assert.False(args.ContainsKey("extra"));
        Assert.False(args.ContainsKey("attribution")); // the kiosk sets it, never the model
    }

    [Fact]
    public void Prepared_takes_http_sources_only()
    {
        var ok = R.BuildPublish("prepared", J("""{"topic":"T","context_blob":"C","sources":[{"title":"x","url":"https://example.com/a"}]}"""));
        Assert.Null(ok.Error);
        Assert.Equal("record_prepared", ok.Tool);
        Assert.Single((JsonArray)ok.Args!["sources"]!);
        Assert.NotNull(R.BuildPublish("prepared", J("""{"topic":"T","context_blob":"C","sources":[{"url":"javascript:alert(1)"}]}""")).Error);
        Assert.NotNull(R.BuildPublish("prepared", J("""{"topic":"T"}""")).Error);
    }

    [Fact]
    public void Decision_needs_two_to_six_distinct_options_and_a_real_recommendation()
    {
        const string two = """[{"id":"a","label":"A","description":"x"},{"id":"b","label":"B"}]""";
        Assert.NotNull(R.BuildPublish("decision", J("""{"summary":"S","rationale":"R","options":[{"id":"a","label":"A"}]}""")).Error);
        Assert.NotNull(R.BuildPublish("decision", J("""{"summary":"S","rationale":"R","options":[{"id":"a","label":"A"},{"id":"a","label":"B"}]}""")).Error);
        Assert.NotNull(R.BuildPublish("decision", J($$"""{"summary":"S","rationale":"R","options":{{two}},"recommended_option":"c"}""")).Error);
        Assert.NotNull(R.BuildPublish("decision", J($$"""{"summary":"S","rationale":"R","options":{{two}},"urgency":"now"}""")).Error);
        var (tool, args, err) = R.BuildPublish("decision", J($$"""{"summary":"S","rationale":"R","options":{{two}},"recommended_option":"b","urgency":"High"}"""));
        Assert.Null(err);
        Assert.Equal("record_decision", tool);
        Assert.Equal("high", (string?)args!["urgency"]);
        Assert.Equal("b", (string?)args["recommended_option"]);
        Assert.Equal(2, ((JsonArray)args["options"]!).Count);
    }

    [Fact]
    public void Incident_and_draft_need_their_fields()
    {
        Assert.NotNull(R.BuildPublish("incident", J("""{"summary":"S"}""")).Error);
        var inc = R.BuildPublish("incident", J("""{"summary":"S","evidence":"E","suggested_recovery":"R"}"""));
        Assert.Null(inc.Error);
        Assert.Equal("warning", (string?)inc.Args!["severity"]);
        Assert.Equal("R", (string?)inc.Args["suggested_recovery"]);
        Assert.NotNull(R.BuildPublish("draft", J("""{"target":"email to Sam"}""")).Error);
        Assert.Equal("record_draft", R.BuildPublish("draft", J("""{"target":"email to Sam","draft_text":"Hi"}""")).Tool);
    }

    [Fact]
    public void Long_text_is_cut()
    {
        var long_ = new string('x', 500);
        var (_, args, _) = R.BuildPublish("signal", J($$"""{"title":"{{long_}}","body":"b"}"""));
        Assert.Equal(200, ((string?)args!["title"])!.Length);
    }

    // ---- SideCar's own cards ----

    [Theory]
    [InlineData("Refused a Workstream action", true)]
    [InlineData("CoWorkStream not started", true)]
    [InlineData("Workstream publish failed", true)]
    [InlineData("Monthly budget note", true)]
    [InlineData("", true)]
    [InlineData("Agent stopped unexpectedly", false)]
    [InlineData("Paused SideCar's home control", false)]
    [InlineData("LinkedIn read failed", false)]
    public void Noisy_and_loop_prone_alerts_are_skipped(string headline, bool skip) =>
        Assert.Equal(skip, R.SkipIncident(headline));

    [Theory]
    [InlineData("Agent stopped unexpectedly", "error")]
    [InlineData("Local model stopped unexpectedly", "error")]
    [InlineData("Scheduled job failed", "error")]
    [InlineData("Sandbox crashed", "error")]
    [InlineData("LinkedIn needs you", "warning")]
    [InlineData("Paused SideCar's home control", "warning")]
    public void Incident_severity_follows_the_headline(string headline, string severity) =>
        Assert.Equal(severity, R.IncidentSeverity(headline));

    [Fact]
    public void Same_headline_publishes_once_per_window()
    {
        var ledger = new R.PublishLedger();
        var t0 = new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);
        var key = R.IncidentKey(" Agent stopped unexpectedly ");
        Assert.Equal(R.IncidentKey("agent stopped unexpectedly"), key);
        Assert.True(ledger.TryClaim(key, t0, R.IncidentWindow));
        Assert.False(ledger.TryClaim(key, t0.AddHours(5.9), R.IncidentWindow));
        Assert.True(ledger.TryClaim(key, t0.AddHours(6.1), R.IncidentWindow));
        Assert.True(ledger.TryClaim(R.IncidentKey("Other"), t0, R.IncidentWindow));
    }

    [Fact]
    public void A_question_publishes_once_ever_and_a_failed_publish_can_retry()
    {
        var ledger = new R.PublishLedger();
        var t0 = new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);
        var key = R.QuestionKey("T12", "e1a2b3c4");
        Assert.True(ledger.TryClaim(key, t0, null));
        Assert.False(ledger.TryClaim(key, t0.AddDays(20), null));
        Assert.True(ledger.TryClaim(R.QuestionKey("T12", "e9999999"), t0, null)); // a new question on the same task
        ledger.Release(key);
        Assert.True(ledger.TryClaim(key, t0.AddMinutes(1), null));
    }

    [Fact]
    public void Ledger_prunes_old_entries()
    {
        var ledger = new R.PublishLedger();
        var t0 = new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc);
        ledger.TryClaim("old", t0, null);
        ledger.TryClaim("new", t0.AddDays(25), null);
        ledger.Prune(t0.AddDays(31));
        Assert.False(ledger.Sent.ContainsKey("old"));
        Assert.True(ledger.Sent.ContainsKey("new"));
    }

    [Fact]
    public void Review_option_ids_round_trip_and_are_valid_card_ids()
    {
        var id = R.ReviewOptionId("T12", "e1a2b3c4", R.AnswerOption);
        Assert.True(R.IsValidId(id));
        Assert.True(R.TryParseReviewOption(id, out var task, out var q, out var opt));
        Assert.Equal(("T12", "e1a2b3c4", "answer"), (task, q, opt));
        Assert.False(R.TryParseReviewOption("approve", out _, out _, out _));
        Assert.False(R.TryParseReviewOption("todo::e1:answer", out _, out _, out _));
        Assert.False(R.TryParseReviewOption(null, out _, out _, out _));
    }

    [Fact]
    public void Questions_publish_while_open_and_recent_and_settle_when_answered()
    {
        var now = new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
        Assert.True(R.ShouldPublishQuestion("e1", "e1", true, now.AddHours(-1), now));
        Assert.False(R.ShouldPublishQuestion("e1", "e1", true, now.AddDays(-8), now)); // too old (first start)
        Assert.False(R.ShouldPublishQuestion("e1", "e1", false, now, now));           // task done
        Assert.False(R.ShouldPublishQuestion(null, "e1", true, now, now));            // already answered
        Assert.False(R.QuestionSettled("e1", "e1", true));
        Assert.True(R.QuestionSettled(null, "e1", true));
        Assert.True(R.QuestionSettled("e2", "e1", true));
        Assert.True(R.QuestionSettled("e1", "e1", false));
    }
}
