using System.Text.Json;
using System.Text.Json.Nodes;
using SideCarMonitor.Models;
using SideCarTasks;
using SideCarTasks.Retirement;

namespace SideCarMonitor.Services;

/// <summary>
/// The retirement planner on the kiosk: keeps the household profile (%APPDATA%\SideCarMonitor\retirement-profile.json,
/// never committed), turns the Stocks portfolios into plan accounts (tax type and owner from the profile's links, or
/// guessed from the portfolio name), runs <see cref="Planner"/> off the UI thread and caches the result
/// (%LOCALAPPDATA%\SideCarMonitor\retirement-results.json). It recomputes when the profile changes (2 s after the last
/// save), when the portfolios change materially (investable moved 2%+, at most every 30 minutes) and otherwise once a
/// day. Lock-based and raises <see cref="Changed"/>; the advisor report and Workstream cards live in
/// <see cref="RetirementAdvisor"/>.
/// </summary>
public sealed class RetirementService
{
    public static string ProfilePath { get; } = Path.Combine(AppSettings.SettingsDirectory, "retirement-profile.json");
    public static string ResultsPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "retirement-results.json");

    private readonly StocksService? _stocks;
    private readonly Lock _lock = new();
    private RetirementProfile? _profile;
    private PlanResult? _results;
    private string? _problem;
    private bool _computing;
    private int _generation;
    private double _lastInvestable;
    private DateTime _lastCompute = DateTime.MinValue;
    private CancellationTokenSource? _debounce;
    private System.Threading.Timer? _daily;

    /// <summary>Raised (on a worker thread) after a recompute starts or finishes, or the profile changes.</summary>
    public event Action? Changed;
    /// <summary>Raised after the profile is saved (who saved it: kiosk, phone, desk).</summary>
    public event Action<string>? ProfileSaved;
    /// <summary>Raised after a successful recompute.</summary>
    public event Action<PlanResult>? Computed;

    public RetirementService(StocksService? stocks)
    {
        _stocks = stocks;
        _profile = LoadProfile();
        _results = LoadResults();
        if (_stocks is not null) _stocks.Changed += OnStocksChanged;
    }

    public void Start()
    {
        // First compute shortly after start (or when the cache is older than a day), then a daily check.
        var stale = _results is null || _results.ComputedAt < DateTime.Now.AddDays(-1) || _results.ProfileUpdated != _profile?.Updated;
        if (_profile is not null && stale) Schedule(TimeSpan.FromSeconds(20));
        _daily = new System.Threading.Timer(_ =>
        {
            if (_profile is not null && (DateTime.Now - _lastCompute).TotalHours >= 23) Schedule(TimeSpan.Zero);
        }, null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
    }

    public void Stop() { _daily?.Dispose(); _debounce?.Cancel(); }

    // ---- State ----

    public bool HasProfile { get { lock (_lock) return _profile is not null; } }
    public RetirementProfile Profile { get { lock (_lock) return (_profile ?? RetirementProfile.Default()).Clone(); } }
    public PlanResult? Results { get { lock (_lock) return _results; } }
    public bool Computing { get { lock (_lock) return _computing; } }
    public string? Problem { get { lock (_lock) return _problem; } }

    /// <summary>needsSetup, computing, ready or error.</summary>
    public string State
    {
        get
        {
            lock (_lock)
            {
                if (_profile?.Primary.BirthDate is null) return "needsSetup";
                if (_results is null) return _problem is not null ? "error" : "computing";
                if (_results.Ready) return "ready";
                // Results from an older profile (e.g. before Quick start added the birth dates): a recompute is coming.
                return _results.ProfileUpdated != _profile.Updated ? (_problem is not null ? "error" : "computing") : "needsSetup";
            }
        }
    }

    // ---- Profile ----

    private static RetirementProfile? LoadProfile()
    {
        try
        {
            return File.Exists(ProfilePath) ? JsonSerializer.Deserialize<RetirementProfile>(File.ReadAllText(ProfilePath), RetirementProfile.Json) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            SystemEvents.Report("Retirement profile couldn't be read", ex.GetType().Name, dedupe: TimeSpan.FromHours(6));
            return null;
        }
    }

    /// <summary>Saves a new profile (from the kiosk editor, phone or desk) and recomputes. Returns the problems found.</summary>
    public List<string> SaveProfile(RetirementProfile profile, string by) => SaveProfile(profile, by, fromEditor: true);

    /// <param name="fromEditor">A whole profile sent by an app's editor. Its "skip / use the estimate" list can be stale
    /// (skips go through <see cref="MarkImprovement"/>), so the stored skips are kept and confirmations are merged; an
    /// editor save used to wipe a skip made moments before.</param>
    private List<string> SaveProfile(RetirementProfile profile, string by, bool fromEditor)
    {
        var p = profile.Clone();
        if (fromEditor)
        {
            RetirementProfile? stored;
            lock (_lock) stored = _profile;
            if (stored is not null)
            {
                p.Skipped = [.. stored.Skipped];
                p.Confirmed = [.. stored.Confirmed.Union(p.Confirmed ?? [])];
            }
        }
        var problems = p.Normalize();
        // A change to the spending numbers over a budget (Make it my plan, Quick start) is written into its items.
        Budget.Bake(p, DateTime.Now.Year);
        p.Updated = DateTime.Now;
        p.UpdatedBy = by;
        Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath)!);
        var tmp = ProfilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(p, RetirementProfile.Json));
        File.Move(tmp, ProfilePath, overwrite: true);
        lock (_lock) _profile = p;
        ProfileSaved?.Invoke(by);
        Changed?.Invoke();
        Schedule(TimeSpan.FromSeconds(2));
        return problems;
    }

    /// <summary>Quick start: fills the profile from a few answers (keeping anything already entered) and saves it. Returns
    /// the input errors (nothing saved) or the save's problems.</summary>
    public (bool Ok, List<string> Problems) QuickStart(QuickStartInput input, string by)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var errors = SideCarTasks.Retirement.QuickStart.Validate(input, today);
        if (errors.Count > 0) return (false, errors);
        RetirementProfile? existing;
        lock (_lock) existing = _profile?.Clone();
        return (true, SaveProfile(SideCarTasks.Retirement.QuickStart.Apply(existing, input, today), by, fromEditor: false));
    }

    /// <summary>Spending as a year-by-year budget: "seed" starts one from the typical template (first year = today's
    /// numbers; replaces an existing budget only when <paramref name="replace"/>), "simple" goes back to the two numbers
    /// (they keep the budget's first-year totals). Returns an error, or null.</summary>
    public string? SetBudgetMode(string action, bool replace, string by)
    {
        RetirementProfile p;
        lock (_lock)
        {
            if (_profile is null) return "Set up the retirement profile first.";
            p = _profile.Clone();
        }
        var today = DateOnly.FromDateTime(DateTime.Now);
        switch (action)
        {
            case "seed":
                if (p.Budget is not null && !replace) return null;
                if (p.Budget is not null) Budget.StopBudget(p, today.Year);
                Budget.StartBudget(p, today);
                break;
            case "simple":
                if (p.Budget is null) return null;
                Budget.StopBudget(p, today.Year);
                break;
            default: return "Unknown budget action (seed or simple).";
        }
        SaveProfile(p, by, fromEditor: false);
        return null;
    }

    /// <summary>Marks an "Improve your plan" item: skip (use the estimate), unskip, done or undone. False when unknown.</summary>
    public bool MarkImprovement(string item, string action, string by)
    {
        RetirementProfile p;
        lock (_lock)
        {
            if (_profile is null) return false;
            p = _profile.Clone();
        }
        if (!SideCarTasks.Retirement.QuickStart.Mark(p, item, action)) return false;
        SaveProfile(p, by, fromEditor: false);
        return true;
    }

    /// <summary>The what-if fields "Make it my plan" may write into the profile (a lever's or the balanced plan's changes).</summary>
    private static readonly string[] AdoptableFields =
    [
        nameof(ScenarioChanges.RetireAge), nameof(ScenarioChanges.SpouseRetireAge), nameof(ScenarioChanges.SpendingDelta), nameof(ScenarioChanges.Essential),
        nameof(ScenarioChanges.Discretionary), nameof(ScenarioChanges.SsAge), nameof(ScenarioChanges.SpouseSsAge), nameof(ScenarioChanges.ExtraSavings),
        nameof(ScenarioChanges.PartTimeIncome), nameof(ScenarioChanges.PartTimeYears), nameof(ScenarioChanges.SellHomeYear), nameof(ScenarioChanges.DownsizePct),
        nameof(ScenarioChanges.Guardrails), nameof(ScenarioChanges.StockPctAtRetirement),
    ];

    /// <summary>"Get on track": makes a lever (or the balanced plan) part of the profile, and / or sets the target success
    /// rate, then saves and recomputes as any profile save does. Returns an error to show, or null.</summary>
    public string? Adopt(ScenarioChanges? changes, double? targetSuccess, string by)
    {
        RetirementProfile p;
        lock (_lock)
        {
            if (_profile is null) return "Set up the retirement profile first.";
            p = _profile.Clone();
        }
        if (changes is not null && !changes.IsEmpty)
        {
            var other = typeof(ScenarioChanges).GetProperties().Where(x => x.CanWrite && x.GetValue(changes) is not null && !AdoptableFields.Contains(x.Name)).Select(x => x.Name).ToList();
            if (other.Count > 0) return "That change can only be tried as a what-if, not saved to the plan (" + string.Join(", ", other) + ").";
            var today = DateOnly.FromDateTime(DateTime.Now);
            // Apply works on a copy; replacing the same ids keeps a re-adopt from stacking part-time pay or goals.
            p.Income.RemoveAll(i => changes.PartTimeIncome is not null && i.Id == "in_parttime");
            p.Goals.RemoveAll(g => changes.SellHomeYear is not null && g.Id == "g_downsize");
            p = changes.Apply(p, new Overrides(), today.Year);
            // A chosen spending level isn't the typical estimate any more (the essential / discretionary split stays on the checklist).
            if (changes.SpendingDelta is not null || changes.Essential is not null || changes.Discretionary is not null) p.SpendingTypical = false;
        }
        if (targetSuccess is { } t) p.TargetSuccess = t > 1 ? t / 100 : t;
        SaveProfile(p, by);
        return null;
    }

    // ---- Accounts from Stocks ----

    /// <summary>The Stocks portfolios with how they're linked (for the editors). No values: those are account totals.</summary>
    public List<(string Id, string Name, int Holdings, string Guess, AccountLink? Link)> Portfolios()
    {
        var profile = Profile;
        if (_stocks is null) return [];
        return _stocks.Portfolios.Select(p => (p.Id, p.Name, p.Holdings.Count, TaxTypes.Guess(p.Name) ?? TaxTypes.Taxable,
            profile.Accounts.FirstOrDefault(a => a.PortfolioId == p.Id))).ToList();
    }

    /// <summary>Plan accounts from the Stocks portfolios: tax type and owner from the profile, else guessed from the name.</summary>
    public List<AccountBalance> Accounts(RetirementProfile profile)
    {
        var list = new List<AccountBalance>();
        if (_stocks is null) return list;
        var snap = _stocks.Snapshot();
        foreach (var view in snap.Portfolios)
        {
            var link = profile.Accounts.FirstOrDefault(a => a.PortfolioId == view.Portfolio.Id);
            if (link is { Include: false }) continue;
            var taxType = link?.TaxType ?? TaxTypes.Guess(view.Portfolio.Name) ?? TaxTypes.Taxable;
            var byKey = view.Portfolio.Holdings.ToDictionary(h => h.Symbol, StringComparer.OrdinalIgnoreCase);
            var lots = new List<HoldingLot>();
            double cost = 0, value = 0;
            var costKnown = true;
            DateOnly? earliest = null;
            foreach (var hf in view.Figures.Holdings)
            {
                if (hf.Value is not { } v) continue;
                var h = byKey.GetValueOrDefault(hf.Symbol);
                var name = h?.Name ?? snap.Quotes.GetValueOrDefault(hf.Symbol)?.Description;
                var cls = AssetClassifier.Classify(hf.Symbol, name, hf.Kind);
                lots.Add(new HoldingLot(hf.Symbol, name, hf.Kind, (double)v, hf.Cost is { } c ? (double)c : null, cls,
                    h is null ? null : (double)h.Shares, h?.Acquired, h?.Lots, h?.Maturity));
                value += (double)v;
                if (hf.Cost is { } cc) cost += (double)cc; else { costKnown = false; cost += (double)v; }
                if (h?.Maturity is { } m && (earliest is null || m < earliest)) earliest = m;
            }
            var mix = AssetClassifier.Mix(lots);
            list.Add(new AccountBalance(view.Portfolio.Id, view.Portfolio.Name, taxType, link?.Owner ?? AccountOwners.Default(taxType, profile.Married), value,
                taxType == TaxTypes.Taxable ? cost : null, mix.Us, mix.Intl, mix.Bonds, mix.Cash, lots, true, earliest));
            _ = costKnown;
        }
        return list;
    }

    /// <summary>Account totals that must never reach a card, the report or the agent: net worth, investable, each
    /// tax bucket, projected wealth and legacy, and the Stocks totals.</summary>
    public List<decimal> SensitiveAmounts()
    {
        var list = new List<decimal>();
        if (_stocks is not null)
        {
            var snap = _stocks.Snapshot();
            list.Add(snap.Total.Value);
            list.AddRange(snap.Portfolios.Select(v => v.Figures.Value));
        }
        if (Results is { } r)
        {
            var h = r.Headline;
            list.AddRange(new[] { h.NetWorth, h.Investable, h.MedianEndWealth, h.MedianLegacy, h.BaseLegacy, h.P10EndWealth, r.Estate.Estate }.Select(x => (decimal)x));
            list.AddRange(r.Buckets.Select(b => (decimal)b.Value));
            list.AddRange(r.Roth.Strategies.Select(s => (decimal)s.Legacy));
            list.AddRange(r.SsDecision.PlanGrid.Select(o => (decimal)o.MedianEndWealth));
        }
        return list.Where(x => x >= 1000).ToList();
    }

    // ---- Computing ----

    private void OnStocksChanged()
    {
        if (_profile is null || Computing) return;
        if ((DateTime.Now - _lastCompute).TotalMinutes < 30) return;
        var investable = (double)(_stocks?.Snapshot().Total.Value ?? 0);
        if (_lastInvestable > 0 && Math.Abs(investable - _lastInvestable) / _lastInvestable < 0.02) return;
        Schedule(TimeSpan.FromSeconds(5));
    }

    /// <summary>Recompute after <paramref name="delay"/> (a newer request replaces a waiting one).</summary>
    public void Schedule(TimeSpan delay)
    {
        _debounce?.Cancel();
        var cts = _debounce = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try { if (delay > TimeSpan.Zero) await Task.Delay(delay, cts.Token); }
            catch (TaskCanceledException) { return; }
            await ComputeAsync();
        });
    }

    public Task ComputeAsync() => Task.Run(() =>
    {
        RetirementProfile profile;
        int gen;
        lock (_lock)
        {
            if (_profile is null) return;
            profile = _profile.Clone();
            _computing = true;
            gen = ++_generation;
        }
        Changed?.Invoke();
        try
        {
            var accounts = Accounts(profile);
            var res = Planner.Run(profile, accounts, DateOnly.FromDateTime(DateTime.Now));
            lock (_lock)
            {
                if (gen != _generation) return;
                _results = res;
                _problem = null;
                _lastCompute = DateTime.Now;
                _lastInvestable = (double)(_stocks?.Snapshot().Total.Value ?? 0);
            }
            SaveResults(res);
            Computed?.Invoke(res);
        }
        catch (Exception ex)
        {
            lock (_lock) _problem = "The plan couldn't be computed: " + ex.Message;
            SystemEvents.Report("Retirement plan failed", ex.GetType().Name + ": " + ex.Message, dedupe: TimeSpan.FromHours(6));
        }
        finally
        {
            lock (_lock) if (gen == _generation) _computing = false;
            Changed?.Invoke();
        }
    });

    /// <summary>A what-if against the current profile and accounts (about a second; run off the UI thread).</summary>
    public Task<ScenarioResult> WhatIfAsync(ScenarioChanges changes) => Task.Run(() =>
    {
        var profile = Profile;
        return Planner.WhatIf(profile, Accounts(profile), DateOnly.FromDateTime(DateTime.Now), changes);
    });

    /// <summary>One Social Security claiming choice through the full plan (the agent's tool; off the UI thread).</summary>
    public Task<(SsPlanOption Option, SsPlanOption Planned)> SsEvaluateAsync(double primaryAge, double? spouseAge) => Task.Run(() =>
    {
        var profile = Profile;
        return Claiming.Evaluate(profile, Accounts(profile), DateOnly.FromDateTime(DateTime.Now), primaryAge, spouseAge);
    });

    private static PlanResult? LoadResults()
    {
        try { return File.Exists(ResultsPath) ? JsonSerializer.Deserialize<PlanResult>(File.ReadAllText(ResultsPath), RetirementProfile.Json) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static void SaveResults(PlanResult r)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ResultsPath)!);
            var tmp = ResultsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(r, RetirementProfile.Json));
            File.Move(tmp, ResultsPath, overwrite: true);
        }
        catch (IOException) { }
    }

    /// <summary>The results as JSON for the gateway and the kiosk view.</summary>
    public JsonNode? ResultsJson() => Results is { } r ? JsonSerializer.SerializeToNode(r, RetirementProfile.Json) : null;
}
