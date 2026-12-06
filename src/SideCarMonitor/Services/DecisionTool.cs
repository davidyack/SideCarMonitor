using System.Text.Json.Nodes;
using SideCarMonitor.Mail;

namespace SideCarMonitor.Services;

/// <summary>
/// The agent's <c>decide</c> tool: one quick, cheap judgement by Microsoft-Decision (System One, the same endpoint,
/// deployment and Entra sign-in as EventJudge and mail triage). Either a yes/no question (the probability of yes is
/// the 0..1 score) or picking one of a few labels. The model returns typed probabilities, never prose, so there is no
/// explanation to pass on. Read-only, so background turns may use it too.
/// Guardrails: input caps (question 500 chars, text 6,000, up to 10 labels), at most 20 calls a minute and 200 an hour,
/// a short timeout. Calls are only counted; errors and hitting the limit are System events (deduped). Never logs text.
/// </summary>
public sealed class DecisionTool(TypeSafeClient client)
{
    public const int MaxQuestion = 500, MaxText = 6000, MaxLabels = 10, MaxLabel = 200, PerMinute = 20, PerHour = 200;
    private const string Catchall = "none_of_these";

    private readonly Queue<DateTime> _recent = new();
    private int _today;
    private DateOnly _day;

    /// <summary>Calls made today (for a glance; not saved).</summary>
    public int CallsToday { get { lock (_recent) return _day == DateOnly.FromDateTime(DateTime.Now) ? _today : 0; } }

    /// <summary>Built from the kiosk's EventJudge (its endpoint, deployment and token), with a short timeout.</summary>
    public static DecisionTool? Create(EventJudge? judge) =>
        judge is null ? null : new DecisionTool(new TypeSafeClient(judge.Endpoint, judge.Deployment, judge.BearerAsync, TimeSpan.FromSeconds(20), 2));

    /// <summary>Answers the agent's tool call: args question, text, optional labels (array or comma-separated), yesMeans, noMeans.</summary>
    public async Task<object> HandleAsync(JsonObject? args, CancellationToken ct = default)
    {
        string S(string k) => args?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
        var labels = new List<string>();
        switch (args?["labels"])
        {
            case JsonArray arr:
                labels.AddRange(arr.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : ""));
                break;
            case JsonValue v when v.TryGetValue<string>(out var s):
                // Accept a JSON array passed as a string, or a comma-separated list.
                JsonArray? parsed = null;
                if (s.TrimStart().StartsWith('['))
                    try { parsed = JsonNode.Parse(s) as JsonArray; } catch (System.Text.Json.JsonException) { }
                if (parsed is not null)
                    labels.AddRange(parsed.Select(n => n?.ToString().Trim() ?? ""));
                else
                    labels.AddRange(s.Split(',', StringSplitOptions.TrimEntries));
                break;
        }
        return await DecideAsync(S("question"), S("text"), labels.Where(l => l.Length > 0).ToList(), S("yesMeans"), S("noMeans"), ct);
    }

    public async Task<object> DecideAsync(string question, string text, IReadOnlyList<string> labels, string? yesMeans = null, string? noMeans = null,
        CancellationToken ct = default)
    {
        if (question.Length == 0) return new { error = "Need a question." };
        if (question.Length > MaxQuestion) return new { error = $"Keep the question under {MaxQuestion} characters." };
        if (labels.Count > MaxLabels) return new { error = $"At most {MaxLabels} labels." };
        if (labels.Count == 1) return new { error = "Give two or more labels, or none for a yes/no question." };
        var truncated = text.Length > MaxText;
        if (truncated) text = text[..MaxText];

        // Labels: "name" or "name: description". Names become the answer keys.
        var options = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var l in labels)
        {
            var colon = l.IndexOf(':');
            var name = (colon > 0 ? l[..colon] : l).Trim();
            var desc = colon > 0 ? l[(colon + 1)..].Trim() : null;
            if (name.Length == 0 || name.Length > MaxLabel || (desc?.Length ?? 0) > MaxLabel) return new { error = $"Labels must be 1-{MaxLabel} characters." };
            if (!options.TryAdd(name, string.IsNullOrEmpty(desc) ? null : desc)) return new { error = $"Label '{name}' is listed twice." };
        }
        // The model works best with a catch-all option.
        if (options.Count > 0 && !options.Keys.Any(k => k.Equals("other", StringComparison.OrdinalIgnoreCase) || k.StartsWith("none", StringComparison.OrdinalIgnoreCase)))
            options[Catchall] = "None of the other options fits";

        if (Throttled() is { } wait) return new { error = wait };

        Question q = options.Count > 0
            ? new Choice { Instructions = question, Criteria = options }
            : new Noul
            {
                Instructions = question,
                Criteria = string.IsNullOrEmpty(yesMeans) && string.IsNullOrEmpty(noMeans) ? null
                    : new NoulCriteria { True = string.IsNullOrEmpty(yesMeans) ? "Yes" : yesMeans, False = string.IsNullOrEmpty(noMeans) ? "No" : noMeans },
            };
        object state = text.Length > 0 ? new { text } : new { note = "No text given; answer from the question alone." };
        try
        {
            var res = await client.SystemOneAsync(state, new Dictionary<string, Question> { ["q"] = q }, ct);
            if (res.Choice("q") is { } c)
                return new
                {
                    kind = "label",
                    label = c.Selected,
                    probability = Math.Round(c.ProbabilityOf(c.Selected), 3),
                    confidence = Math.Round(c.Confidence, 3),
                    probabilities = c.Probabilities.OrderByDescending(p => p.Value).ToDictionary(p => p.Key, p => Math.Round(p.Value, 3)),
                    truncated,
                    note = "Microsoft-Decision gives calibrated probabilities, not reasons.",
                };
            if (res.Noul("q") is { } n)
                return new
                {
                    kind = "yes_no",
                    score = Math.Round(n.Value, 3),
                    verdict = n.Value switch { >= 0.8 => "yes", >= 0.6 => "probably yes", > 0.4 => "unsure", > 0.2 => "probably no", _ => "no" },
                    truncated,
                    note = "score is the probability the answer is yes. Microsoft-Decision gives calibrated probabilities, not reasons.",
                };
            return new { error = "The decision model gave no answer." };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Status only: never the request text, and the client never puts the token in messages.
            var status = (ex as TypeSafeApiException)?.Status;
            SystemEvents.Report("Decision tool failed", status is { } s ? $"HTTP {s}" : ex.GetType().Name, dedupe: TimeSpan.FromMinutes(30));
            return new { error = "The decision model couldn't answer right now" + (status is { } st ? $" (HTTP {st})." : ".") };
        }
    }

    /// <summary>Counts the call, or says why it has to wait.</summary>
    private string? Throttled()
    {
        lock (_recent)
        {
            var now = DateTime.Now;
            while (_recent.Count > 0 && now - _recent.Peek() > TimeSpan.FromHours(1)) _recent.Dequeue();
            var lastMinute = _recent.Count(t => now - t < TimeSpan.FromMinutes(1));
            if (lastMinute >= PerMinute || _recent.Count >= PerHour)
            {
                SystemEvents.Report("Decision tool limit reached", lastMinute >= PerMinute ? $"{PerMinute} a minute" : $"{PerHour} an hour",
                    dedupe: TimeSpan.FromHours(1));
                return lastMinute >= PerMinute
                    ? $"Limit reached ({PerMinute} decisions a minute). Wait a minute, or batch fewer checks."
                    : $"Limit reached ({PerHour} decisions an hour). Try again later.";
            }
            _recent.Enqueue(now);
            var today = DateOnly.FromDateTime(now);
            if (_day != today) { _day = today; _today = 0; }
            _today++;
            return null;
        }
    }
}
