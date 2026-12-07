using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SideCarTasks;
using SideCarTasks.Retirement;

namespace SideCarMonitor.Services;

/// <summary>
/// The retirement planner's advisor layer on the kiosk.
/// <list type="bullet">
/// <item>The Retirement Plan report: a background read-only <c>ret-</c> turn turns the engine's facts (no wealth totals)
/// into a professional Markdown report (executive summary, probability of success, key risks, prioritized
/// recommendations with dollar/tax impact, a 12-month action calendar). Written monthly,
/// 10 minutes after a profile change once the plan is recomputed, and on demand. Stored in
/// %APPDATA%\SideCarMonitor\retirement-report.json; redacted against the real totals before saving.</item>
/// <item>Proactive Workstream cards from <see cref="RetirementCards.Due"/> (Roth window, IRMAA proximity, RMD / QCD,
/// tax-loss harvesting, contribution room, Medicare / Social Security dates, cash bucket, drift, beneficiary review),
/// checked after every recompute and daily at the clock tick: each key once, at most
/// <see cref="RetirementCards.MaxPerMonth"/> a month (retirement's own budget, separate from the position monitor's),
/// published with record_signal and the "SideCar > retirement planner" attribution, or to Activity when Workstream is
/// down. State in %LOCALAPPDATA%\SideCarMonitor\retirement-cards.json.</item>
/// </list>
/// </summary>
public sealed class RetirementAdvisor
{
    public const string TurnPrefix = "ret-";
    private const string Attribution = "SideCar > retirement planner";
    public static string ReportPath { get; } = Path.Combine(Models.AppSettings.SettingsDirectory, "retirement-report.json");
    private static readonly string CardsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "retirement-cards.json");

    public sealed class Report
    {
        public string Status { get; set; } = "none";     // none, writing, ready, error
        public DateTime? At { get; set; }
        public DateTime? BasedOn { get; set; }
        public string Markdown { get; set; } = "";
        public string? Error { get; set; }
    }

    private sealed class CardState
    {
        public Dictionary<string, DateTime> Sent { get; set; } = [];
        public string Month { get; set; } = "";
        public int MonthCount { get; set; }
        /// <summary>The last "Get on track" decision card: its numbers, so a new one goes out only when they change materially.</summary>
        public double? OnTrackSuccess { get; set; }
        public double? OnTrackTarget { get; set; }
        public string? OnTrackPlan { get; set; }
        public DateTime? OnTrackSentAt { get; set; }
    }

    private readonly RetirementService _svc;
    private readonly AgentHost? _agent;
    private readonly Lock _lock = new();
    private Report _report;
    private DateTime? _profileChangedAt;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly SemaphoreSlim _carding = new(1, 1);

    public Func<CoWorkStream?>? WorkStream { get; set; }
    public Action<string, string>? AddActivity { get; set; }
    public event Action? ReportChanged;

    public RetirementAdvisor(RetirementService svc, AgentHost? agent)
    {
        _svc = svc;
        _agent = agent;
        _report = Load<Report>(ReportPath) ?? new Report();
        if (_report.Status == "writing") _report.Status = _report.Markdown.Length > 0 ? "ready" : "none";
        svc.ProfileSaved += _ => { lock (_lock) _profileChangedAt = DateTime.Now; };
        svc.Computed += r => _ = AfterComputeAsync(r);
    }

    private System.Threading.Timer? _timer;

    /// <summary>Checks once a minute (monthly report, daily cards).</summary>
    public void Start() => _timer = new System.Threading.Timer(_ => { try { Tick(); } catch (Exception) { } }, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

    public void Stop() => _timer?.Dispose();

    public Report Current { get { lock (_lock) return new Report { Status = _report.Status, At = _report.At, BasedOn = _report.BasedOn, Markdown = _report.Markdown, Error = _report.Error }; } }

    /// <summary>About once a minute: the monthly report and the daily card check.</summary>
    public void Tick()
    {
        var r = _svc.Results;
        if (r is null || !r.Ready) return;
        DateTime? changed;
        lock (_lock) changed = _profileChangedAt;
        var due = _report.At is null || _report.At < DateTime.Now.AddDays(-30) ||
                  (changed is { } c && c > (_report.At ?? DateTime.MinValue) && DateTime.Now - c > TimeSpan.FromMinutes(10) && r.ComputedAt > c);
        if (due && _report.Status != "writing" && _agent is not null) _ = WriteReportAsync();
        if (DateTime.Now.Minute == 7) _ = CheckCardsAsync(r);
    }

    private async Task AfterComputeAsync(PlanResult r)
    {
        await CheckCardsAsync(r);
        await CheckOnTrackCardAsync(r);
        // A first report as soon as there's a plan.
        if (_report.At is null && _agent is not null && r.Ready) await WriteReportAsync();
    }

    // ---- Report ----

    public async Task<string?> WriteReportAsync()
    {
        if (_agent is null) return "The assistant isn't set up on the kiosk.";
        if (_svc.Results is not { Ready: true } r) return "Set up the retirement profile first.";
        if (!await _writing.WaitAsync(0)) return null;
        try
        {
            lock (_lock) { _report.Status = "writing"; _report.Error = null; }
            ReportChanged?.Invoke();
            var reply = await _agent.AskAsync(Prompt(r, _svc.Profile), TurnPrefix + "report-", TimeSpan.FromMinutes(8));
            var md = MonitorPrivacy.Redact(Clean(reply), _svc.SensitiveAmounts());
            if (!md.Contains("Planning analysis from your inputs", StringComparison.OrdinalIgnoreCase)) md += "\n\n---\n_" + Planner.Disclaimer + "_";
            lock (_lock)
            {
                _report = new Report { Status = "ready", At = DateTime.Now, BasedOn = r.ComputedAt, Markdown = md };
                _profileChangedAt = null;
            }
            Save(ReportPath, _report);
            return null;
        }
        catch (Exception ex)
        {
            var why = ex is TimeoutException ? "timed out" : ex.Message;
            lock (_lock) { _report.Status = _report.Markdown.Length > 0 ? "ready" : "error"; _report.Error = "The report couldn't be written: " + why; }
            SystemEvents.Report("Retirement report failed", why, dedupe: TimeSpan.FromHours(6));
            return why;
        }
        finally
        {
            _writing.Release();
            ReportChanged?.Invoke();
        }
    }

    private static string Clean(string s)
    {
        s = s.Trim();
        if (s.StartsWith("```")) { var nl = s.IndexOf('\n'); s = nl > 0 ? s[(nl + 1)..] : s; if (s.EndsWith("```")) s = s[..^3]; }
        return s.Trim();
    }

    private static string Prompt(PlanResult r, RetirementProfile p)
    {
        var facts = RetirementTools.Facts(r, p).ToJsonString(new JsonSerializerOptions { WriteIndented = false });
        var sb = new StringBuilder();
        sb.AppendLine("""
            You are the household's retirement planning analyst (CFP-level, tax-aware, plain-spoken), writing for the user, who
            is their own advisor and makes every decision: speak to them directly and never tell them to consult or confirm
            with a CPA, tax professional, attorney, insurance agent or financial advisor. Write their
            Retirement Plan report in Markdown from the plan facts below, which come from a deterministic planning engine
            (Monte Carlo with 5,000 paths, historical stress tests, tax-aware cash-flow projection). Use the facts; don't invent
            numbers. You may use web_search only to check a current rule you're unsure of; you cannot change anything.

            Structure (use these headings):
            # Retirement Plan — <Month Year>
            ## Executive summary — 4-6 sentences: can they retire when planned, probability of success with the range across
               return models (not a confidence interval), the single biggest lever, the biggest risk, and what to do this year.
               If dataWarnings isn't empty, say first which inputs were assumed and that the numbers firm up once they're entered.
            ## Where you stand — success (parametric vs historical), essential spending covered by guaranteed income,
               sustainable spending at 80% / 90% vs planned, lifetime tax and effective rate, account mix by tax type (percent).
            ## Key risks — from the stress tests and the rolling historical periods (every actual start year; overlapping, so a
               stress view, not a probability) (sequence of returns: 1966/1973/2008; inflation; healthcare; long-term care;
               longevity; early death of either spouse — survivor brackets and Social Security), each with its success rate.
            ## Recommendations — a numbered, prioritized list. For each: what, why, the dollar or tax impact (line items such as
               a conversion amount, tax saved, after-tax gain over the plan) and when. Cover Social Security claiming, Roth conversions (show the plan table for the next
               few years: year, amount, bracket, IRMAA tier), withdrawal order, business retirement plan for the consulting
               income, the cash bucket / CD ladder (in years of the essential-spending gap), asset location and allocation
               (use allocation.targetLine / currentLine: the same stocks / bonds / cash target the Stocks page's Concerns
               use, cash = the bucket), tax-loss / 0% gain harvesting (the same candidates the Stocks page shows),
               giving (QCD / bunching), HSA, Medicare timing, insurance / LTC, estate documents and beneficiaries — only where
               the facts show something worth doing.
            ## Social Security — from socialSecurityDecision: the recommended claiming age per person with its confidence and
               the reasons (longevity and the life-table chance of passing the break-even, survivor protection for the higher
               earner, bridge withdrawals, the Roth conversion window the bridge years create, plan success across the grid),
               the break-even ages (real and discounted), the survivor's check under the recommended vs earliest claim, the
               spousal top-up timing, the earnings test if anyone claims before full retirement age while working, 'claim now
               or wait a year' for anyone already eligible, and what would change the call. Say where each benefit figure
               came from (statement, earnings record, or a rough estimate) and urge entering the statement if it's an estimate.
            ## Get on track — from getOnTrack. If it's on track, one line (and the spending room at the target if given). If not:
               what success means and their target (most fee-only planners aim for 75-85% because spending can flex), the
               estimates to confirm first when confirmFirst is given (lead with them when confirmBeforeActing, with the range
               they could move success), what drives the gap (diagnosis), the recommended balanced plan (steps, success,
               lifetime tax change), then the single levers that reach the target on their own (with the amount) and the ones
               that aren't enough alone. Be opinionated: say which path you'd take and why.
            ## By December 31 — from thisYearByDec31 (whole-year income): the conversion with its tax and true rate, the
               year's RMD / QCD, 0% gain room, IRMAA headroom. Skip if nothing is due.
            ## Next 12 months — a dated action calendar (table: date, action).
            ## Assumptions — inflation, healthcare inflation, returns, tax tables year, and what's not modeled.

            Rules: never state a total of wealth — no net worth, account or portfolio totals, projected wealth, ending balance or
            legacy amounts (the facts deliberately leave them out; use percentages, success rates and line items). Phrase
            everything as recommendations; nothing has been done. Be specific and concise (about 900-1,400 words). End with:
            "_Planning analysis from your inputs and stated assumptions: estimates, with tax rules simplified. Nothing is executed._"
            Reply with the Markdown only.
            """);
        sb.AppendLine("Today: " + DateTime.Now.ToString("dddd, MMMM d, yyyy"));
        sb.AppendLine("Plan facts (JSON):");
        sb.AppendLine(facts);
        return sb.ToString();
    }

    // ---- Workstream cards ----

    /// <summary>Stocks concern sends (concern id → when), for <see cref="AdviceOverlap"/>.</summary>
    public Func<IReadOnlyDictionary<string, DateTime>>? ConcernSends { get; set; }

    /// <summary>The cards sent so far (key → when), for Stocks Concerns' overlap check.</summary>
    public IReadOnlyDictionary<string, DateTime> SentCards()
    {
        try { return Load<CardState>(CardsPath)?.Sent ?? []; }
        catch (Exception ex) when (ex is IOException or JsonException) { return new Dictionary<string, DateTime>(); }
    }

    public async Task CheckCardsAsync(PlanResult r)
    {
        if (!r.Ready || !await _carding.WaitAsync(0)) return;
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            var state = Load<CardState>(CardsPath) ?? new CardState();
            var month = today.ToString("yyyy-MM");
            if (state.Month != month) { state.Month = month; state.MonthCount = 0; }
            // Forget keys older than 400 days so yearly ones can come back next year with a new key anyway.
            foreach (var k in state.Sent.Where(kv => kv.Value < DateTime.Now.AddDays(-400)).Select(kv => kv.Key).ToList()) state.Sent.Remove(k);
            // Stocks Concerns already sent the same advice (tax-loss, allocation, cash bucket) within 30 days: skip it here.
            List<AdviceSent> concernSends = [];
            try { if (ConcernSends?.Invoke() is { } cs) concernSends = AdviceOverlap.FromConcerns(cs).ToList(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            List<AccountBalance> accounts = [];
            try { accounts = _svc.Accounts(_svc.Profile); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
            var due = RetirementCards.Due(r, _svc.Profile, today, accounts)
                .Where(c => AdviceOverlap.CoveredBy(AdviceOverlap.KindOfCard(c.Key), AdviceOverlap.ByPlanner, concernSends, DateTime.Now) is null).ToList();
            var send = RetirementCards.ToSend(due, state.Sent.Keys.ToHashSet(), state.MonthCount);
            if (send.Count == 0) return;
            var sensitive = _svc.SensitiveAmounts();
            foreach (var c in send)
            {
                var title = MonitorPrivacy.Redact(c.Title, sensitive);
                var body = MonitorPrivacy.Redact(c.Body, sensitive) + "\n\n---\n_Retirement planner · " + DateTime.Now.ToString("MMM d") + " · open Stocks > Retirement for the plan_";
                string? problem = WorkStream?.Invoke() is { } ws
                    ? await ws.PublishAsync("record_signal", new JsonObject
                    {
                        ["severity"] = c.Severity, ["title"] = ScheduledJobRules.Short(title, 250), ["body"] = ScheduledJobRules.Short(body, 20_000),
                        ["source"] = "SideCar retirement planner", ["attribution"] = Attribution,
                    })
                    : "Workstream is turned off";
                if (problem is not null)
                {
                    AddActivity?.Invoke("Retirement: " + title, ScheduledJobRules.Short(VoiceService.PlainText(CardLinks.Split(body).Body), 1500));
                    SystemEvents.Report("Retirement card went to Activity", $"Workstream: {problem}", dedupe: TimeSpan.FromHours(6));
                }
                state.Sent[c.Key] = DateTime.Now;
                state.MonthCount++;
            }
            Save(CardsPath, state);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            SystemEvents.Report("Retirement cards failed", ex.GetType().Name, dedupe: TimeSpan.FromHours(6));
        }
        finally { _carding.Release(); }
    }

    /// <summary>One Workstream decision card with the balanced plan and the single levers that reach the target, when the plan
    /// is below it: records only (approving records the choice; the plan changes only through Make it my plan), and a new
    /// card only when the numbers change materially (<see cref="OnTrack.Material"/>), at most once a week.</summary>
    public async Task CheckOnTrackCardAsync(PlanResult r)
    {
        var o = r.OnTrack;
        if (!r.Ready || !o.Available || o.IsOnTrack || o.Balanced is null) return;
        if (!await _carding.WaitAsync(0)) return;
        try
        {
            var state = Load<CardState>(CardsPath) ?? new CardState();
            if (!OnTrack.Material(state.OnTrackSuccess, state.OnTrackTarget, state.OnTrackPlan, o)) return;
            if (state.OnTrackSentAt is { } last && DateTime.Now - last < TimeSpan.FromDays(7)) return;
            var (summary, options, recommended, rationale) = OnTrack.Card(o);
            var sensitive = _svc.SensitiveAmounts();
            var footer = "\n\n---\n_Retirement planner · " + DateTime.Now.ToString("MMM d") + " · approving only records your choice; open Stocks > Retirement > Plan to make it your plan._";
            var title = MonitorPrivacy.Redact(summary, sensitive);
            var body = MonitorPrivacy.Redact(rationale, sensitive);
            string? problem = WorkStream?.Invoke() is { } ws
                ? await ws.PublishAsync("record_decision", new JsonObject
                {
                    ["summary"] = ScheduledJobRules.Short(title, 500),
                    ["options"] = new JsonArray(options.Select(x => (JsonNode)new JsonObject
                    {
                        ["id"] = x.Id, ["label"] = ScheduledJobRules.Short(MonitorPrivacy.Redact(x.Label, sensitive), 200),
                        ["description"] = ScheduledJobRules.Short(MonitorPrivacy.Redact(x.Description, sensitive), 500),
                    }).ToArray()),
                    ["recommended_option"] = recommended,
                    ["rationale"] = ScheduledJobRules.Short(body + footer, 6000),
                    ["urgency"] = "low", ["attribution"] = Attribution,
                })
                : "Workstream is turned off";
            if (problem is not null)
            {
                AddActivity?.Invoke("Retirement: " + title, ScheduledJobRules.Short(VoiceService.PlainText(CardLinks.Split(body).Body), 1500));
                SystemEvents.Report("Retirement on-track card went to Activity", $"Workstream: {problem}", dedupe: TimeSpan.FromHours(6));
            }
            state.OnTrackSuccess = o.Success;
            state.OnTrackTarget = o.Target;
            state.OnTrackPlan = o.Balanced.Description;
            state.OnTrackSentAt = DateTime.Now;
            Save(CardsPath, state);
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        {
            SystemEvents.Report("Retirement on-track card failed", ex.GetType().Name, dedupe: TimeSpan.FromHours(6));
        }
        finally { _carding.Release(); }
    }

    // ---- Files ----

    private static T? Load<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), RetirementProfile.Json) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static void Save<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, RetirementProfile.Json));
            File.Move(tmp, path, overwrite: true);
        }
        catch (IOException) { }
    }
}
