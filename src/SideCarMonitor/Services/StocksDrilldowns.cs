using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SideCarMonitor.Models;
using SideCarTasks;
using SideCarTasks.Retirement;

namespace SideCarMonitor.Services;

/// <summary>
/// The Stocks drill-downs ("See options" on a concern): position Scenarios, Ladder options, Year-end tax harvest, Risk
/// position by position, and Missing cost basis. Each is a <b>drill-down document</b> (JSON: title, blocks of stats,
/// text, tables, bar / range charts, cards, choices, sliders, inputs and sources, and actions) built here from the pure
/// engines (<see cref="PositionScenarios"/>, <see cref="LadderPlanner"/>, <see cref="TaxHarvest"/>,
/// <see cref="RiskBudget"/>), so the kiosk, desk and phone render the same thing with one generic renderer each. The
/// gateway serves the same paths (<see cref="GetAsync"/> / <see cref="PostAsync"/>) and the kiosk calls them in-process.
/// The Scenarios analyst is a background read-only <c>scn-</c> turn (own budget <c>stocks.scenariosDailyTurns</c>,
/// cached per symbol <c>stocks.scenariosCacheHours</c>), started when Scenarios opens. Sends are one CoWorkStream
/// record_decision each (records only; SideCar never trades); reminders ("roll to 20XX", "buy back on …") are one-time
/// scheduled jobs created only on a tap. Privacy: per-holding amounts show; account / portfolio totals never appear,
/// and agent text is masked with <see cref="MonitorPrivacy"/>. State in %LOCALAPPDATA%\SideCarMonitor\stocks-drilldowns.json.
/// </summary>
public sealed partial class StocksDrilldowns
{
    public const string TurnPrefix = "scn-";
    public const string ScenarioAttribution = "SideCar > position scenarios";
    public const string LadderAttribution = "SideCar > CD ladder";
    public const string HarvestAttribution = "SideCar > year-end tax";
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private static readonly string StatePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "stocks-drilldowns.json");
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly StocksService _stocks;
    private readonly StocksInsights _insights;
    private readonly StocksSettings _settings;
    private readonly Lock _lock = new();
    private readonly State _state;
    private readonly HashSet<string> _writing = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _sending = [];

    public Func<AgentHost?>? Agent { get; set; }
    public Func<RetirementService?>? Retirement { get; set; }
    public Func<CoWorkStream?>? WorkStream { get; set; }
    public Func<ScheduledJobs?>? Scheduled { get; set; }
    /// <summary>The weekly pitch (its contenders' risk vs reward views).</summary>
    public Func<WeeklyPitch?>? Pitches { get; set; }
    public TreasuryCurve Curve { get; } = new();
    /// <summary>Headless checks: nothing saved, no agent turns.</summary>
    public bool ReadOnly { get; init; }
    public event Action? Changed;

    public StocksDrilldowns(StocksService stocks, StocksInsights insights, StocksSettings settings)
    {
        _stocks = stocks;
        _insights = insights;
        _settings = settings;
        _state = LoadState();
        insights.ToleranceOverride = () => { lock (_lock) return _state.Tolerance; };
    }

    // ---- State ----

    private sealed class Analyst
    {
        public string Status { get; set; } = "none";
        public DateTime? AsOf { get; set; }
        public DateTime? Started { get; set; }
        public string? Error { get; set; }
        public string? Why { get; set; }
        public List<SourceView> Sources { get; set; } = [];
        public List<AnalystCase> Cases { get; set; } = [];
        public List<AnalystCatalyst> Catalysts { get; set; } = [];
        public string? QuantView { get; set; }
        public string? ChangeMyMind { get; set; }
        public string? Recommendation { get; set; }
        public string? Action { get; set; }
        public string? Confidence { get; set; }
    }

    private sealed class State
    {
        public Dictionary<string, Analyst> Analyses { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> Turns { get; set; } = [];
        public Dictionary<string, DateTime> Sent { get; set; } = [];
        public int RealizedYear { get; set; }
        public decimal RealizedShort { get; set; }
        public decimal RealizedLong { get; set; }
        public bool RealizedEntered { get; set; }
        public string? Tolerance { get; set; }
    }

    private static State LoadState()
    {
        try
        {
            if (File.Exists(StatePath) && JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath), Json) is { } s)
            {
                s.Analyses = new Dictionary<string, Analyst>(s.Analyses ?? [], StringComparer.OrdinalIgnoreCase);
                s.Turns ??= [];
                s.Sent ??= [];
                foreach (var a in s.Analyses.Values.Where(a => a.Status == "writing")) a.Status = a.Why is null ? "none" : "ready";
                return s;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException) { }
        return new State();
    }

    private void Save()
    {
        if (ReadOnly) return;
        string text;
        lock (_lock)
        {
            var weekAgo = DateTime.Today.AddDays(-7).ToString("yyyy-MM-dd", Us);
            foreach (var k in _state.Turns.Keys.Where(k => string.CompareOrdinal(k, weekAgo) < 0).ToList()) _state.Turns.Remove(k);
            foreach (var k in _state.Sent.Where(kv => kv.Value < DateTime.Now.AddDays(-90)).Select(kv => kv.Key).ToList()) _state.Sent.Remove(k);
            foreach (var k in _state.Analyses.Where(kv => kv.Value.AsOf < DateTime.Now.AddDays(-14)).Select(kv => kv.Key).ToList()) _state.Analyses.Remove(k);
            text = JsonSerializer.Serialize(_state, Json);
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
            File.WriteAllText(StatePath + ".tmp", text);
            File.Move(StatePath + ".tmp", StatePath, overwrite: true);
        }
        catch (IOException) { }
    }

    private static string Today() => DateTime.Today.ToString("yyyy-MM-dd", Us);

    // ---- Routing (gateway and kiosk share it) ----

    public sealed record Answer(int Status, JsonObject Body);
    private static Answer Ok(JsonObject o) { o["ok"] = true; return new(200, o); }
    private static Answer Fail(string why, int status = 400) => new(status, new JsonObject { ["ok"] = false, ["error"] = why });
    private static Answer Done(string message) => new(200, new JsonObject { ["ok"] = true, ["message"] = message });

    [GeneratedRegex(@"^[A-Za-z0-9.\-/^]{1,15}$")]
    private static partial Regex SymbolPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_\-]{1,40}$")]
    private static partial Regex PitchIdPattern();

    private static Dictionary<string, string> Query(string pathAndQuery)
    {
        var q = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = pathAndQuery.IndexOf('?');
        if (i < 0) return q;
        foreach (var part in pathAndQuery[(i + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=', 2);
            q[Uri.UnescapeDataString(kv[0])] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
        }
        return q;
    }

    private static string PathOnly(string pathAndQuery) => pathAndQuery.Split('?')[0].TrimEnd('/');

    /// <summary>A drill-down document (GET). Paths: /api/stocks/scenarios/{symbol}?portfolio=&amp;custom=,
    /// /api/stocks/ladder?portfolio=&amp;target=&amp;cash=, /api/stocks/taxharvest, /api/stocks/risk, /api/stocks/basis.
    /// Every text in it is masked for account totals (a sum of CDs or a position that happens to equal an account's or a
    /// portfolio's total value shows as $•••, like everywhere else on Stocks).</summary>
    public async Task<Answer> GetAsync(string pathAndQuery)
    {
        var a = await BuildAsync(pathAndQuery);
        if (a.Status == 200) Mask(a.Body, Sensitive());
        return a;
    }

    private static readonly HashSet<string> Structural = ["path", "url", "kind", "type", "id", "param", "post", "tone", "state", "status", "key", "unit", "asOf"];

    /// <summary>Masks account totals in every string of a document (not in paths, ids or other structural fields).</summary>
    public static void Mask(JsonNode? node, IReadOnlyList<decimal> sensitive)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(kv => kv.Key).ToList())
                {
                    if (Structural.Contains(key)) continue;
                    if (o[key] is JsonValue v && v.TryGetValue<string>(out var s)) o[key] = MonitorPrivacy.Redact(s, sensitive);
                    else Mask(o[key], sensitive);
                }
                break;
            case JsonArray arr:
                for (var i = 0; i < arr.Count; i++)
                {
                    if (arr[i] is JsonValue v && v.TryGetValue<string>(out var s)) arr[i] = MonitorPrivacy.Redact(s, sensitive);
                    else Mask(arr[i], sensitive);
                }
                break;
        }
    }

    private async Task<Answer> BuildAsync(string pathAndQuery)
    {
        var path = PathOnly(pathAndQuery);
        var q = Query(pathAndQuery);
        try
        {
            if (path.StartsWith("/api/stocks/scenarios/", StringComparison.OrdinalIgnoreCase))
            {
                var sym = StockMath.NormalizeSymbol(Uri.UnescapeDataString(path["/api/stocks/scenarios/".Length..]));
                if (!SymbolPattern().IsMatch(sym)) return Fail("That symbol isn't valid");
                double? custom = q.TryGetValue("custom", out var c) && double.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out var cv) ? Math.Clamp(cv, 0, 4) : null;
                return await ScenariosDocAsync(sym, q.GetValueOrDefault("portfolio"), custom, autoResearch: q.GetValueOrDefault("research") != "0");
            }
            if (path.StartsWith("/api/stocks/discover/", StringComparison.OrdinalIgnoreCase))
            {
                var sym = StockMath.NormalizeSymbol(Uri.UnescapeDataString(path["/api/stocks/discover/".Length..]));
                if (!SymbolPattern().IsMatch(sym)) return Fail("That symbol isn't valid");
                return await DiscoverDocAsync(sym);
            }
            if (path.StartsWith("/api/stocks/pitches/", StringComparison.OrdinalIgnoreCase))
            {
                var parts = path.Split('/');
                if (parts.Length != 7 || !parts[5].Equals("contender", StringComparison.OrdinalIgnoreCase)) return Fail("Unknown drill-down", 404);
                var pid = Uri.UnescapeDataString(parts[4]);
                var sym = StockMath.NormalizeSymbol(Uri.UnescapeDataString(parts[6]));
                if (!PitchIdPattern().IsMatch(pid) || !SymbolPattern().IsMatch(sym)) return Fail("That pitch or symbol isn't valid");
                return await ContenderDocAsync(pid, sym);
            }
            return path.ToLowerInvariant() switch
            {
                "/api/stocks/ladder" => await LadderDocAsync(q.GetValueOrDefault("portfolio"), q.GetValueOrDefault("target"),
                    q.TryGetValue("cash", out var cash) && decimal.TryParse(cash, NumberStyles.Float, CultureInfo.InvariantCulture, out var cd) ? Math.Max(0, cd) : 0),
                "/api/stocks/taxharvest" => HarvestDoc(),
                "/api/stocks/risk" => RiskDoc(),
                "/api/stocks/basis" => BasisDoc(),
                _ => Fail("Unknown drill-down", 404),
            };
        }
        catch (Tradier.TradierException ex) { return Fail(ex.Message, 502); }
    }

    /// <summary>A drill-down action (POST): research / send / roll / buyback / realized / tolerance / basis / monitor.</summary>
    public async Task<Answer> PostAsync(string path, JsonObject body, string device)
    {
        path = PathOnly(path);
        string? S(string k) => body[k] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : body[k] is JsonValue n && n.TryGetValue<double>(out var d) ? d.ToString(CultureInfo.InvariantCulture) : null;
        decimal? D(string k) => S(k) is { } t && decimal.TryParse(t.Replace("$", "").Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
        var lower = path.ToLowerInvariant();
        if (lower.StartsWith("/api/stocks/scenarios/"))
        {
            var rest = path["/api/stocks/scenarios/".Length..].Split('/');
            if (rest.Length != 2) return Fail("Unknown action", 404);
            var sym = StockMath.NormalizeSymbol(Uri.UnescapeDataString(rest[0]));
            if (!SymbolPattern().IsMatch(sym)) return Fail("That symbol isn't valid");
            return rest[1].ToLowerInvariant() switch
            {
                "research" => StartResearch(sym, S("portfolio"), force: true) is { } why ? Fail(why, 409) : Done("Researching…"),
                "send" => await SendScenarioAsync(sym, S("portfolio"), S("action")),
                _ => Fail("Unknown action", 404),
            };
        }
        if (lower.StartsWith("/api/stocks/discover/"))
        {
            var rest = path["/api/stocks/discover/".Length..].Split('/');
            if (rest.Length != 2) return Fail("Unknown action", 404);
            var sym = StockMath.NormalizeSymbol(Uri.UnescapeDataString(rest[0]));
            if (!SymbolPattern().IsMatch(sym)) return Fail("That symbol isn't valid");
            return await DiscoverPostAsync(sym, rest[1].ToLowerInvariant(), body);
        }
        if (lower.StartsWith("/api/stocks/pitches/"))
        {
            var parts = path.Split('/');
            if (parts.Length != 8 || !parts[5].Equals("contender", StringComparison.OrdinalIgnoreCase)) return Fail("Unknown action", 404);
            var pid = Uri.UnescapeDataString(parts[4]);
            var sym = StockMath.NormalizeSymbol(Uri.UnescapeDataString(parts[6]));
            if (!PitchIdPattern().IsMatch(pid) || !SymbolPattern().IsMatch(sym)) return Fail("That pitch or symbol isn't valid");
            return parts[7].ToLowerInvariant() switch
            {
                "research" => await ResearchContenderAsync(pid, sym),
                "send" => await SendContenderAsync(pid, sym),
                _ => Fail("Unknown action", 404),
            };
        }
        if (lower.StartsWith("/api/stocks/portfolios/") && lower.EndsWith("/monitor"))
        {
            var parts = path.Split('/');
            if (parts.Length != 8) return Fail("Unknown action", 404);
            var on = body["monitor"] is JsonValue mv && mv.TryGetValue<bool>(out var m) ? m : true;
            return _stocks.SetMonitor(parts[4], StockMath.NormalizeSymbol(Uri.UnescapeDataString(parts[6])), on) is { } why ? Fail(why) : Done(on ? "Monitor is on" : "Monitor is off");
        }
        return lower switch
        {
            "/api/stocks/ladder/send" => await SendLadderAsync(S("portfolio"), S("target")),
            "/api/stocks/ladder/roll" => Roll(S("symbol"), S("year"), S("portfolio"), device),
            "/api/stocks/taxharvest/send" => await SendHarvestAsync(),
            "/api/stocks/taxharvest/realized" => SetRealized(D("short") ?? 0, D("long") ?? 0),
            "/api/stocks/taxharvest/buyback" => BuyBack(S("symbol"), S("date"), device),
            "/api/stocks/risk/tolerance" => SetTolerance(S("value") ?? S("tolerance")),
            "/api/stocks/basis/set" => SetBasis(S("portfolio"), S("symbol"), D("totalCost"), D("costPerShare"), S("acquired")),
            _ => Fail("Unknown action", 404),
        };
    }

    // ---- Document builders (small JSON helpers) ----

    private static JsonObject Doc(string kind, string title, string? subtitle, string path) => new()
    {
        ["kind"] = kind, ["title"] = title, ["subtitle"] = subtitle, ["path"] = path, ["asOf"] = DateTime.Now.ToString("o"),
        ["blocks"] = new JsonArray(), ["actions"] = new JsonArray(),
    };

    private static JsonArray Blocks(JsonObject doc) => (JsonArray)doc["blocks"]!;
    private static JsonArray Actions(JsonObject doc) => (JsonArray)doc["actions"]!;

    private static JsonObject Stat(string label, string value, string? tone = null) => new() { ["label"] = label, ["value"] = value, ["tone"] = tone };
    private static JsonObject Stats(string? title, params JsonObject[] items) => new() { ["type"] = "stats", ["title"] = title, ["items"] = new JsonArray(items) };
    private static JsonObject Text(string? title, string body, string? tone = null, string? note = null) => new() { ["type"] = "text", ["title"] = title, ["body"] = body, ["tone"] = tone, ["note"] = note };
    private static JsonObject Row(IEnumerable<string> cells, string? tone = null, bool star = false, params JsonObject[] actions)
    {
        var o = new JsonObject { ["cells"] = new JsonArray(cells.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()) };
        if (tone is not null) o["tone"] = tone;
        if (star) o["star"] = true;
        if (actions.Length > 0) o["actions"] = new JsonArray(actions);
        return o;
    }
    private static JsonObject Table(string? title, string[] columns, IEnumerable<JsonObject> rows, string? note = null) => new()
    {
        ["type"] = "table", ["title"] = title, ["columns"] = new JsonArray(columns.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
        ["rows"] = new JsonArray(rows.ToArray<JsonNode>()), ["note"] = note,
    };
    private static JsonObject Bar(string label, double a, string aText, double? b = null, string? bText = null, string? tone = null, string? note = null) => new()
    {
        ["label"] = label, ["a"] = a, ["aText"] = aText, ["b"] = b, ["bText"] = bText, ["tone"] = tone, ["note"] = note,
    };
    private static JsonObject Bars(string? title, IEnumerable<JsonObject> items, string[]? legend = null, string? note = null) => new()
    {
        ["type"] = "bars", ["title"] = title, ["items"] = new JsonArray(items.ToArray<JsonNode>()),
        ["legend"] = legend is null ? null : new JsonArray(legend.Select(l => (JsonNode)JsonValue.Create(l)!).ToArray()), ["note"] = note,
    };
    private static JsonObject Range(string label, double lo, double mid, double hi, double? now, string text, string? tone = null) => new()
    {
        ["label"] = label, ["lo"] = lo, ["mid"] = mid, ["hi"] = hi, ["now"] = now, ["text"] = text, ["tone"] = tone,
    };
    private static JsonObject Ranges(string? title, IEnumerable<JsonObject> items, string? note = null) => new()
    {
        ["type"] = "ranges", ["title"] = title, ["items"] = new JsonArray(items.ToArray<JsonNode>()), ["note"] = note,
    };
    private static JsonObject Card(string title, string? badge, string? tone, IEnumerable<string> lines, bool star = false, params JsonObject[] actions)
    {
        var o = new JsonObject { ["title"] = title, ["badge"] = badge, ["tone"] = tone, ["lines"] = new JsonArray(lines.Where(l => l.Length > 0).Select(l => (JsonNode)JsonValue.Create(l)!).ToArray()) };
        if (star) o["star"] = true;
        if (actions.Length > 0) o["actions"] = new JsonArray(actions);
        return o;
    }
    private static JsonObject Cards(string? title, IEnumerable<JsonObject> items) => new() { ["type"] = "cards", ["title"] = title, ["items"] = new JsonArray(items.ToArray<JsonNode>()) };
    private static JsonObject Sources(string? title, IEnumerable<SourceView> items) => new()
    {
        ["type"] = "sources", ["title"] = title, ["items"] = new JsonArray(items.Select(s => (JsonNode)new JsonObject { ["title"] = s.Title, ["url"] = s.Url }).ToArray()),
    };
    private static JsonObject Choices(string? title, string param, IEnumerable<(string Id, string Label, bool Selected)> items, string? post = null) => new()
    {
        ["type"] = "choices", ["title"] = title, ["param"] = param, ["post"] = post,
        ["items"] = new JsonArray(items.Select(i => (JsonNode)new JsonObject { ["id"] = i.Id, ["label"] = i.Label, ["selected"] = i.Selected }).ToArray()),
    };
    private static JsonObject Slider(string? title, string param, double min, double max, double step, double value, string label, string unit) => new()
    {
        ["type"] = "slider", ["title"] = title, ["param"] = param, ["min"] = min, ["max"] = max, ["step"] = step, ["value"] = value, ["label"] = label, ["unit"] = unit,
    };
    private static JsonObject Input(string? title, IEnumerable<(string Key, string Label, string Value, string Hint)> fields, JsonObject action) => new()
    {
        ["type"] = "input", ["title"] = title, ["action"] = action,
        ["fields"] = new JsonArray(fields.Select(f => (JsonNode)new JsonObject { ["key"] = f.Key, ["label"] = f.Label, ["value"] = f.Value, ["hint"] = f.Hint }).ToArray()),
    };
    private static JsonObject Status(string state, string text) => new() { ["type"] = "status", ["state"] = state, ["text"] = text };

    private static JsonObject Post(string label, string path, JsonObject? body = null, string? confirm = null, bool primary = false) => new()
    {
        ["label"] = label, ["kind"] = "post", ["path"] = path, ["body"] = body ?? new JsonObject(), ["confirm"] = confirm, ["primary"] = primary,
    };
    private static JsonObject Ask(string label, string text) => new() { ["label"] = label, ["kind"] = "ask", ["text"] = text };
    private static JsonObject Drill(string label, string path) => new() { ["label"] = label, ["kind"] = "drill", ["path"] = path };

    private static string M(decimal v) => (v < 0 ? "−" : "") + "$" + Math.Abs(Math.Round(v)).ToString("#,0", Us);
    private static string MS(decimal v) => (v > 0 ? "+" : v < 0 ? "−" : "") + "$" + Math.Abs(Math.Round(v)).ToString("#,0", Us);
    private static string P(double v, string f = "0.#") => v.ToString(f, Us) + "%";
    private static string Px(decimal v) => "$" + v.ToString(v >= 100 ? "#,0.00" : "0.00", Us);

    private const string Disclaimer = "Estimates from rules, SideCar's models and research; tax rules simplified. SideCar never trades: Workstream only records your decision.";

    private List<decimal> Sensitive() => _insights.SensitiveAmounts();
    private string Clean(string s) => MonitorPrivacy.Redact(s, Sensitive());

    private string? TaxTypeOf(string portfolioId)
    {
        var ret = Retirement?.Invoke();
        if (ret is not { HasProfile: true }) return null;
        return ret.Profile.Accounts.FirstOrDefault(a => a.PortfolioId == portfolioId) is { } link ? TaxTypes.Normalize(link.TaxType) : null;
    }

    private TaxRates Rates()
    {
        var r = Retirement?.Invoke()?.Results;
        return r is { Ready: true } && r.ThisYear.MarginalRate > 0 ? TaxRates.FromMarginal(r.ThisYear.MarginalRate, r.ThisYear.Bracket) : TaxRates.Assumed;
    }

    private async Task<Answer> SendDecisionAsync(string key, string summary, IReadOnlyList<(string Id, string Label, string Description)> options, string recommended,
        string rationale, string urgency, string attribution, TimeSpan resendAfter, string? link = null)
    {
        if (WorkStream?.Invoke() is not { } ws) return Fail("Workstream is turned off on the kiosk", 409);
        lock (_lock)
        {
            if (_state.Sent.TryGetValue(key, out var at) && DateTime.Now - at < resendAfter)
                return new(200, new JsonObject { ["ok"] = true, ["alreadySent"] = true, ["sentAt"] = at.ToString("o"), ["message"] = "Already in Workstream." });
            if (!_sending.Add(key)) return Fail("Already sending", 409);
        }
        try
        {
            var footer = $"\n\n---\n_{attribution}_\n_Approving only records your decision: SideCar never trades or touches your accounts._";
            var outcome = await ws.PublishCheckedAsync("record_decision", new JsonObject
            {
                ["summary"] = ScheduledJobRules.Short(Clean(summary), 500),
                ["options"] = new JsonArray(options.Select(o =>
                {
                    var n = new JsonObject { ["id"] = o.Id, ["label"] = ScheduledJobRules.Short(Clean(o.Label), 200) };
                    if (o.Description.Length > 0) n["description"] = ScheduledJobRules.Short(Clean(o.Description), 300);
                    return (JsonNode)n;
                }).ToArray()),
                ["recommended_option"] = recommended,
                ["rationale"] = ScheduledJobRules.Short(Clean(rationale) + (link is null ? "" : "\n\n" + link) + footer, 6000),
                ["urgency"] = urgency,
                ["attribution"] = attribution,
            });
            if (outcome.Error is not null && !outcome.Uncertain) return Fail("Workstream: " + outcome.Error, 502);
            lock (_lock) _state.Sent[key] = DateTime.Now;
            Save();
            Changed?.Invoke();
            return new(200, new JsonObject
            {
                ["ok"] = true, ["uncertain"] = outcome.Uncertain, ["sentAt"] = DateTime.Now.ToString("o"),
                ["message"] = outcome.Uncertain ? "Workstream was slow to answer; check it there (it won't be sent again)." : "Sent to Workstream as a decision.",
            });
        }
        finally { lock (_lock) _sending.Remove(key); }
    }

    private bool WasSent(string key, TimeSpan within) { lock (_lock) return _state.Sent.TryGetValue(key, out var at) && DateTime.Now - at < within; }
}
