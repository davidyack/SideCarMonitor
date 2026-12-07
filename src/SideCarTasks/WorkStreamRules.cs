using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>
/// Rules for the agent's Workstream tools (CoWorkStream Personal, the user's agent triage queue): who may do what, and
/// checking the arguments before anything reaches CoWorkStream. The kiosk's CoWorkStreamTools applies them.
///
/// Background turns (reviews, briefs, ideas, scheduled jobs... or any turn without user text) may list and read cards
/// and publish signal or prepared cards. Acting on a card and publishing a decision, incident or draft need a user turn.
/// </summary>
public static partial class WorkStreamRules
{
    public const string ToolList = "workstream_list";
    public const string ToolCard = "workstream_card";
    public const string ToolAct = "workstream_act";
    public const string ToolPublish = "workstream_publish";

    public static readonly IReadOnlyList<string> Tools = [ToolList, ToolCard, ToolAct, ToolPublish];

    /// <summary>The verbs CoWorkStream's REST action route accepts.</summary>
    public static readonly IReadOnlySet<string> Actions = new HashSet<string>(StringComparer.Ordinal)
    {
        "approve", "reject", "modify", "ready", "reschedule", "need-more", "acknowledge", "dig-deeper", "open-draft",
        "request-changes", "approve-bundle", "request-review", "investigate", "escalate", "resolve", "advance",
        "request-more", "delegate", "defer", "ignore",
    };

    /// <summary>Card kinds the agent can publish, and the CoWorkStream MCP tool for each.</summary>
    public static readonly IReadOnlyDictionary<string, string> PublishKinds = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["signal"] = "record_signal", ["prepared"] = "record_prepared", ["decision"] = "record_decision",
        ["incident"] = "record_incident", ["draft"] = "record_draft",
    };

    /// <summary>Kinds a background turn may publish: information for the user, nothing that asks for a call.</summary>
    public static readonly IReadOnlySet<string> BackgroundPublishKinds = new HashSet<string>(StringComparer.Ordinal) { "signal", "prepared" };

    /// <summary>workstream_list filters: CoWorkStream's groups, a card category, or "alert".</summary>
    public static readonly IReadOnlySet<string> ListFilters = new HashSet<string>(StringComparer.Ordinal)
    {
        "all", "needs-you", "review", "watch", "alert", "decision", "draft", "prepared", "signal", "incident",
    };

    public static readonly IReadOnlySet<string> Urgencies = new HashSet<string>(StringComparer.Ordinal) { "low", "medium", "high", "critical" };
    public static readonly IReadOnlySet<string> Severities = new HashSet<string>(StringComparer.Ordinal) { "info", "warning", "error", "critical" };

    public const int MaxNote = 1000;

    /// <summary>
    /// A CoWorkStream card or option id as the loopback API accepts it: letters, digits and . _ : -, at least one letter
    /// or digit, so "." and ".." (which would walk up the URL path) are refused.
    /// </summary>
    [GeneratedRegex("^(?=[^A-Za-z0-9]*[A-Za-z0-9])[A-Za-z0-9._:\\-]{1,256}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    /// <summary>
    /// Whether this turn may make this call. Null = allowed, else the refusal to hand the agent.
    /// <paramref name="kind"/> is the publish kind (workstream_publish only).
    /// </summary>
    public static string? Refusal(string tool, bool background, string? kind = null) => tool switch
    {
        ToolList or ToolCard => null,
        ToolAct => background
            ? "Background tasks can't act on Workstream cards; only the user can approve, reject or resolve them."
            : null,
        ToolPublish when kind is null || !PublishKinds.ContainsKey(kind) => null, // argument check says what's wrong
        ToolPublish => background && !BackgroundPublishKinds.Contains(kind)
            ? $"Background tasks can only publish signal or prepared cards, not a {kind}."
            : null,
        _ => $"Unknown Workstream tool '{tool}'.",
    };

    /// <summary>The attribution SideCar's own cards carry: "SideCar > chat" for the user's turns, else the turn's kind.</summary>
    public static string Attribution(string turn, bool background, IEnumerable<string> backgroundPrefixes)
    {
        if (background && backgroundPrefixes.FirstOrDefault(p => turn.StartsWith(p, StringComparison.Ordinal)) is { } p)
            return "SideCar > " + p.TrimEnd('-');
        return background ? "SideCar > background" : "SideCar > chat";
    }

    /// <summary>Normalizes a list filter (null/empty = all); null when it isn't one.</summary>
    public static string? Filter(string? filter)
    {
        var f = (filter ?? "").Trim().ToLowerInvariant().Replace(' ', '-').Replace('_', '-');
        if (f.Length == 0) return "all";
        if (f is "needs-me" or "needsyou" or "needs-you") return "needs-you";
        if (f.EndsWith('s') && ListFilters.Contains(f[..^1])) f = f[..^1]; // "decisions"
        return ListFilters.Contains(f) ? f : null;
    }

    /// <summary>Whether a card is in a list filter. <paramref name="group"/> is needs-you / review / watch.</summary>
    public static bool InFilter(string filter, string category, string group, bool alert) => filter switch
    {
        "all" => true,
        "needs-you" or "review" or "watch" => group == filter,
        "alert" => alert,
        _ => category == filter,
    };

    /// <summary>"just now", "12m", "3h", "2d".</summary>
    public static string Age(DateTime created, DateTime now)
    {
        var d = now - created;
        if (d < TimeSpan.FromMinutes(1)) return "just now";
        if (d < TimeSpan.FromHours(1)) return $"{(int)d.TotalMinutes}m";
        if (d < TimeSpan.FromDays(1)) return $"{(int)d.TotalHours}h";
        return $"{(int)d.TotalDays}d";
    }

    /// <summary>A checked workstream_act request.</summary>
    public sealed record ActRequest(string Id, string Action, string? Option, string? Note);

    /// <summary>
    /// Checks workstream_act's arguments against the card when it's known (<paramref name="options"/> = its decision
    /// option ids, null when the card isn't in the list). Approving a decision needs one of its options; with a single
    /// option that one is used. Returns the request or the error to hand back.
    /// </summary>
    public static (ActRequest? Request, string? Error) CheckAct(string? id, string? action, string? option, string? note,
        string? category = null, IReadOnlyList<string>? options = null)
    {
        id = id?.Trim();
        action = action?.Trim().ToLowerInvariant();
        option = string.IsNullOrWhiteSpace(option) ? null : option.Trim();
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (!IsValidId(id)) return (null, "That card id isn't valid. Use the id from workstream_list.");
        if (action is null || !Actions.Contains(action))
            return (null, $"'{action}' isn't a Workstream action. Use one of: {string.Join(", ", Actions)}.");
        if (option is not null && !IsValidId(option)) return (null, "That option id isn't valid. Use an option id from workstream_card.");
        if (note is { Length: > MaxNote }) return (null, $"The note is too long (at most {MaxNote} characters).");
        if (category == "decision" && action == "approve" && options is not null)
        {
            if (option is null)
            {
                if (options.Count == 1) option = options[0];
                else if (options.Count > 1)
                    return (null, $"This decision has {options.Count} options ({string.Join(", ", options)}): ask the user which one to approve and pass it as option.");
            }
            else if (!options.Contains(option))
                return (null, $"'{option}' isn't one of this decision's options ({string.Join(", ", options)}).");
        }
        else if (option is not null && action != "approve")
            option = null; // only a decision's Approve carries an option
        return (new ActRequest(id!, action, option, note), null);
    }

    /// <summary>
    /// Builds a record_* tool's arguments from workstream_publish's fields: only the fields the tool knows, required ones
    /// present, levels checked, text cut to sane lengths. Returns (tool, args) or the error to hand back. The caller adds
    /// the attribution.
    /// </summary>
    public static (string? Tool, JsonObject? Args, string? Error) BuildPublish(string? kind, JsonObject? fields)
    {
        kind = kind?.Trim().ToLowerInvariant();
        if (kind is null || !PublishKinds.TryGetValue(kind, out var tool))
            return (null, null, "kind must be one of: signal, prepared, decision, incident, draft.");
        fields ??= [];
        string? S(string key, int max, params string[] aliases)
        {
            foreach (var k in aliases.Prepend(key))
                if (fields[k] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                    return s.Trim() is var t && t.Length > max ? t[..max] : t;
            return null;
        }
        string? Missing(params (string Name, string? Value)[] req) =>
            req.Where(r => r.Value is null).Select(r => r.Name).ToList() is { Count: > 0 } m
                ? $"A {kind} needs: {string.Join(", ", m)}." : null;
        var args = new JsonObject();
        switch (kind)
        {
            case "signal":
            {
                var severity = S("severity", 16)?.ToLowerInvariant() ?? "info";
                if (!Severities.Contains(severity)) return (null, null, "severity must be info, warning, error or critical.");
                var title = S("title", 200);
                var body = S("body", 8000, "text");
                if (Missing(("title", title), ("body", body)) is { } e) return (null, null, e);
                args["severity"] = severity; args["title"] = title; args["body"] = body;
                args["source"] = S("source", 200) ?? "SideCar";
                break;
            }
            case "prepared":
            {
                var topic = S("topic", 200, "title");
                var context = S("context_blob", 20000, "context", "body");
                if (Missing(("topic", topic), ("context_blob", context)) is { } e) return (null, null, e);
                args["topic"] = topic; args["context_blob"] = context;
                var sources = new JsonArray();
                foreach (var src in (fields["sources"] as JsonArray ?? []).OfType<JsonObject>().Take(20))
                {
                    var url = src["url"] is JsonValue u && u.TryGetValue<string>(out var us) ? us.Trim() : "";
                    var title = src["title"] is JsonValue t && t.TryGetValue<string>(out var ts) ? ts.Trim() : "";
                    if (url.Length == 0 && title.Length == 0) continue;
                    if (url.Length > 0 && !(Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
                        return (null, null, $"Source url '{(url.Length > 80 ? url[..80] : url)}' isn't an http(s) link.");
                    sources.Add(new JsonObject { ["title"] = title.Length > 200 ? title[..200] : title, ["url"] = url });
                }
                args["sources"] = sources;
                break;
            }
            case "decision":
            {
                var summary = S("summary", 200, "title");
                var rationale = S("rationale", 8000, "body");
                var urgency = S("urgency", 16)?.ToLowerInvariant() ?? "medium";
                if (!Urgencies.Contains(urgency)) return (null, null, "urgency must be low, medium, high or critical.");
                if (Missing(("summary", summary), ("rationale", rationale)) is { } e) return (null, null, e);
                var options = new JsonArray();
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var o in (fields["options"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    var id = o["id"] is JsonValue iv && iv.TryGetValue<string>(out var i) ? i.Trim() : "";
                    var label = o["label"] is JsonValue lv && lv.TryGetValue<string>(out var l) ? l.Trim() : "";
                    var desc = o["description"] is JsonValue dv && dv.TryGetValue<string>(out var d) ? d.Trim() : "";
                    if (!IsValidId(id) || id.Length > 64) return (null, null, "Each option needs a short id (letters, digits, - _ . :).");
                    if (label.Length == 0) return (null, null, $"Option '{id}' needs a label.");
                    if (!ids.Add(id)) return (null, null, $"Option id '{id}' is used twice.");
                    options.Add(new JsonObject
                    {
                        ["id"] = id, ["label"] = label.Length > 120 ? label[..120] : label,
                        ["description"] = desc.Length > 1000 ? desc[..1000] : desc,
                    });
                }
                if (options.Count is < 2 or > 6) return (null, null, "A decision needs 2 to 6 options, each {id, label, description}.");
                var recommended = S("recommended_option", 64, "recommended");
                if (recommended is not null && !ids.Contains(recommended))
                    return (null, null, $"recommended_option '{recommended}' isn't one of the option ids.");
                args["summary"] = summary; args["options"] = options; args["rationale"] = rationale; args["urgency"] = urgency;
                if (recommended is not null) args["recommended_option"] = recommended;
                break;
            }
            case "incident":
            {
                var severity = S("severity", 16)?.ToLowerInvariant() ?? "warning";
                if (!Severities.Contains(severity)) return (null, null, "severity must be info, warning, error or critical.");
                var summary = S("summary", 200, "title");
                var evidence = S("evidence", 8000, "body");
                if (Missing(("summary", summary), ("evidence", evidence)) is { } e) return (null, null, e);
                args["severity"] = severity; args["summary"] = summary; args["evidence"] = evidence;
                if (S("suggested_recovery", 2000) is { } rec) args["suggested_recovery"] = rec;
                break;
            }
            case "draft":
            {
                var target = S("target", 200);
                var text = S("draft_text", 20000, "text", "body");
                if (Missing(("target", target), ("draft_text", text)) is { } e) return (null, null, e);
                args["target"] = target; args["draft_text"] = text;
                break;
            }
        }
        return (tool, args, null);
    }
}
