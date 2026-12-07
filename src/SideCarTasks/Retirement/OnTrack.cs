using System.Globalization;
using System.Text.Json;

namespace SideCarTasks.Retirement;

// ---- Output (PlanResult.OnTrack, serialized camelCase; [Total] fields are masked by the apps) ----

/// <summary>"Get on track": what it takes to reach the target success rate, lever by lever and as one balanced plan.</summary>
public sealed class OnTrackOut
{
    public bool Available { get; set; }
    /// <summary>The success rate aimed for (profile.targetSuccess, 0.80 default).</summary>
    public double Target { get; set; } = OnTrack.DefaultTarget;
    /// <summary>The plan's headline success rate.</summary>
    public double Success { get; set; }
    [System.Text.Json.Serialization.JsonPropertyName("onTrack")] public bool IsOnTrack { get; set; }
    /// <summary>One line: where you stand and the recommended path.</summary>
    public string Headline { get; set; } = "";
    /// <summary>What "success" means, in plain words.</summary>
    public string WhatSuccessMeans { get; set; } = "";
    /// <summary>Why the default target is 80% (guardrail spending makes 75-85% a common professional target).</summary>
    public string TargetNote { get; set; } = "";
    /// <summary>What's driving the number, most important first.</summary>
    public List<OnTrackDiagnosis> Diagnosis { get; set; } = [];
    /// <summary>Estimates that drive the result (from the accuracy checklist's measured swings); null when the plan's inputs are solid.</summary>
    public OnTrackCaveat? Caveat { get; set; }
    /// <summary>Each lever alone: the value that reaches the target, or "not enough on its own".</summary>
    public List<OnTrackLever> Levers { get; set; } = [];
    /// <summary>The recommended combination with the least total pain (null when on track).</summary>
    public OnTrackBalanced? Balanced { get; set; }
    /// <summary>Simulated futures each solve used (the same ones for every lever).</summary>
    public int Paths { get; set; }
    /// <summary>± points of sampling error on the absolute figures (comparisons between levers share the same futures).</summary>
    public double Precision { get; set; }
    public string Note { get; set; } = "";
    /// <summary>Plan evaluations the solver ran.</summary>
    public int Evaluations { get; set; }
    /// <summary>On track: the most you could spend a year at the target (today's dollars), when known.</summary>
    public double? SpendingRoom { get; set; }
}

public sealed class OnTrackDiagnosis
{
    /// <summary>gap, bridge, healthcare, debt, mix, sequence, spending, guardrails.</summary>
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public double Weight { get; set; }
}

public sealed class OnTrackCaveat
{
    /// <summary>The swings are large: "Confirm these first" goes before the levers.</summary>
    public bool ConfirmFirst { get; set; }
    public string Text { get; set; } = "";
    public double Low { get; set; }
    public double High { get; set; }
    public List<OnTrackCaveatItem> Items { get; set; } = [];
}

public sealed class OnTrackCaveatItem
{
    /// <summary>The accuracy item (ss, spending, healthcare).</summary>
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Section { get; set; } = "";
    public double Low { get; set; }
    public double High { get; set; }
}

public sealed class OnTrackLever
{
    /// <summary>spend, retire, retireSpouse, save, parttime, ss, mix, home, guardrails, annuity.</summary>
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>What to do, with the amount ("Spend $9,000 less a year (8%, $750 a month)").</summary>
    public string Summary { get; set; } = "";
    public string Detail { get; set; } = "";
    /// <summary>Reaches the target on its own.</summary>
    public bool Reaches { get; set; }
    /// <summary>Can't reach the target alone (Success is the most it gets to within the range tried).</summary>
    public bool NotEnough { get; set; }
    /// <summary>Success with the change (headline scale).</summary>
    public double Success { get; set; }
    public double SuccessDelta { get; set; }
    /// <summary>The solved value in <see cref="Unit"/> (dollars a year, years, age, percent stocks, a year).</summary>
    public double? Amount { get; set; }
    public string Unit { get; set; } = "";
    /// <summary>How hard the change is (the balanced plan minimizes the total).</summary>
    public double Pain { get; set; }
    /// <summary>The change as a what-if (POST /api/retirement/whatif {changes}); "Make it my plan" adopts it.</summary>
    public ScenarioChanges Changes { get; set; } = new();
    public bool CanAdopt { get; set; }
    /// <summary>What "Make it my plan" changes in the profile, for the confirm.</summary>
    public string AdoptText { get; set; } = "";
    /// <summary>Alternatives (claiming ages, stock shares) with their success.</summary>
    public List<OnTrackOption> Options { get; set; } = [];
}

public sealed class OnTrackOption
{
    public string Label { get; set; } = "";
    public double Success { get; set; }
    public bool Chosen { get; set; }
    public ScenarioChanges Changes { get; set; } = new();
}

public sealed class OnTrackBalanced
{
    /// <summary>Each part of the plan ("Retire 1 year later, at 64").</summary>
    public List<string> Steps { get; set; } = [];
    public string Description { get; set; } = "";
    public bool Reaches { get; set; }
    public double Success { get; set; }
    public double Pain { get; set; }
    [Total] public double MedianEndWealth { get; set; }
    /// <summary>Lifetime federal + state tax with the plan, and the change against the current plan (today's dollars).</summary>
    public double LifetimeTax { get; set; }
    public double LifetimeTaxDelta { get; set; }
    public ScenarioChanges Changes { get; set; } = new();
    public string AdoptText { get; set; } = "";
}

/// <summary>
/// The "Get on track" solver (pure, deterministic for a seed; unit tested in RetirementOnTrackTests). Every evaluation runs
/// the changed plan on the same simulated futures (<see cref="SolverPaths"/>, fewer than the headline, stated with the
/// precision), so levers are compared like for like. The solver's own base success is set against the headline and the
/// difference (pure sampling: the same seeds) is carried over, so its figures read on the headline's scale. Single levers
/// are solved by bisection (spending, savings, part-time pay), integer search (retirement age, sale year) or by trying the
/// sensible choices (Social Security claiming ages from the claiming decision, stock shares, guardrails, an annuity floor).
/// The balanced plan is a lazy greedy search over small steps of the gentler levers, taking the step with the most success
/// per unit of "pain" until the target is reached.
/// </summary>
public static class OnTrack
{
    public const double DefaultTarget = 0.80;
    public const int SolverPaths = 500;

    // Pain per unit (the balanced plan minimizes the sum): 3% less spending = 1, a year later = 2, $5k more saved = 1,
    // $10k of part-time pay = 1.5, guardrails = 1.5, the recommended claiming ages = 0.3 (other ages 1).
    public const double PainSpendPer3Pct = 1, PainRetireYear = 2, PainSave5k = 1, PainPartTime10k = 1.5, PainGuardrails = 1.5, PainSsRecommended = 0.3, PainSsOther = 1;

    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private static string M(double v) => "$" + Math.Round(Math.Abs(v)).ToString("N0", Us);
    private static string P(double v) => Math.Round(v * 100).ToString("0", Us) + "%";

    public static string WhatSuccessMeans(double target, int planToAge) =>
        $"Success means the money lasts to age {planToAge} (the planning age) while paying your planned spending, taxes and healthcare. The plan simulates thousands of possible futures for markets and inflation; {P(target)} success means it works in {P(target)} of them. In the rest you'd have to cut back at some point, not that you'd have nothing.";

    public const string TargetNoteText = "Most fee-only planners aim for about 75-85%, not 100%: you can adjust spending along the way (guardrails), and aiming for near-certainty means spending much less than you could in most futures.";

    public static OnTrackOut Solve(PlanResult res, RetirementProfile p, RetirementProfile planProfile, IReadOnlyList<AccountBalance> accounts, DateOnly today,
        Household h, int paths, ulong seed, bool historical)
    {
        var target = p.TargetSuccess > 0 ? p.TargetSuccess : DefaultTarget;
        var head = res.Headline.Success;
        var o = new OnTrackOut
        {
            Available = true, Target = target, Success = head, IsOnTrack = head >= target, Paths = paths,
            Precision = Math.Round(1.96 * Math.Sqrt(Math.Max(0.01, target * (1 - target)) / Math.Max(1, paths)), 3),
            WhatSuccessMeans = WhatSuccessMeans(target, res.Household.People.Select(x => x.LifeExpectancy).DefaultIfEmpty(95).Max()),
            TargetNote = TargetNoteText,
        };
        o.Caveat = Caveat(res.Accuracy, head);
        o.Diagnosis = Diagnose(res, p, h);
        if (o.IsOnTrack)
        {
            o.SpendingRoom = Math.Abs(target - 0.8) < 0.005 ? res.Headline.SustainableSpending80 : Math.Abs(target - 0.9) < 0.005 ? res.Headline.SustainableSpending90 : null;
            o.Headline = $"You're on track: {P(head)} success against your {P(target)} target." + (o.SpendingRoom is { } room && room > res.Headline.CurrentSpending ? $" At {P(target)} you could spend up to about {M(room)} a year." : "");
            o.Note = "Nothing to fix. Re-check after big changes (retirement date, spending, a market drop).";
            return o;
        }
        var s = new Solver(p, planProfile, accounts, today, h, paths, seed, historical, head, target);
        s.Run(res, o);
        o.Evaluations = s.Evaluations;
        o.Note = $"Each answer re-runs the whole plan on the same {paths:N0} simulated futures, so the levers compare like for like; the absolute figures are about ±{Math.Round(o.Precision * 100):0} points. Try it re-runs on 2,000 futures, so it can differ by a point or two. Planning estimates, not promises.";
        return o;
    }

    /// <summary>Success of the plan with <paramref name="changes"/> on <paramref name="paths"/> futures (the solver's own
    /// measure, before the headline offset). <paramref name="planProfile"/> must have its Roth strategy fixed (not "auto").</summary>
    public static double SuccessWith(RetirementProfile planProfile, IReadOnlyList<AccountBalance> accounts, DateOnly today, ScenarioChanges changes, int paths,
        ulong seed = MonteCarlo.DefaultSeed, bool historical = false)
    {
        var ov = new Overrides();
        var x = changes.IsEmpty ? planProfile : changes.Apply(planProfile, ov, today.Year);
        return MonteCarlo.SuccessRate(Household.Compile(x, accounts, today, ov), paths, historical, seed);
    }

    // ---- Caveat ----

    /// <summary>The estimates that drive the result, from the accuracy checklist's measured swings (null when none matter).</summary>
    public static OnTrackCaveat? Caveat(AccuracyOut acc, double success)
    {
        if (acc.Level == "Detailed") return null;
        var items = acc.Items.Where(i => i.Swing is >= 0.02 && i.Low is not null && i.High is not null).OrderByDescending(i => i.Swing).Take(3).ToList();
        if (items.Count == 0) return null;
        static string Label(ImproveItem i) => i.Id switch
        {
            Accuracy.Ss => i.Title.StartsWith("Add your", StringComparison.Ordinal) ? "your Social Security" : i.Title.Replace("Add ", "").Replace(" statement", ""),
            Accuracy.Spending => "your spending",
            Accuracy.Healthcare => "healthcare before 65",
            _ => i.Title.ToLowerInvariant(),
        };
        var c = new OnTrackCaveat
        {
            Items = items.Select(i => new OnTrackCaveatItem { Id = i.Id, Label = Label(i), Section = i.Section, Low = i.Low!.Value, High = i.High!.Value }).ToList(),
        };
        c.Low = c.Items.Min(i => i.Low);
        c.High = c.Items.Max(i => i.High);
        c.ConfirmFirst = items.Max(i => i.Swing!.Value) >= 0.10;
        var names = c.Items.Select(i => i.Label).ToList();
        var list = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
        list = char.ToUpperInvariant(list[0]) + list[1..];
        c.Text = $"{list} {(names.Count == 1 ? "is an estimate" : "are estimates")}"
            + (c.ConfirmFirst ? (names.Count == 1 ? " — confirm it first" : " — confirm them first") : "")
            + $": on {(names.Count == 1 ? "its own it" : "their own they")} could move success from {P(success)} to anywhere between {P(c.Low)} and {P(c.High)}.";
        return c;
    }

    // ---- Diagnosis ----

    /// <summary>What's driving a low number, from the base projection (today's dollars): the gap between spending and
    /// guaranteed income, the years before Social Security to bridge, healthcare before 65, debt payments, a defensive
    /// mix, sequence risk, and spending above the sustainable level. Most important first, at most four.</summary>
    public static List<OnTrackDiagnosis> Diagnose(PlanResult res, RetirementProfile p, Household h)
    {
        var list = new List<OnTrackDiagnosis>();
        var years = res.Years;
        if (years.Count == 0) return list;
        var retireYear = Math.Max(h.StartYear, h.LastRetireYear);
        // The first full retired year (the first plan year is only the rest of this year).
        var r1i = years.FindIndex(y => y.Year >= Math.Max(retireYear, h.StartYear + 1) && y.Wages + y.Business == 0);
        if (r1i > 0)
        {
            var r1 = years[r1i];
            var startLiquid = years[r1i - 1].EndTotal;
            var withdraw = r1.WdTaxable + r1.WdPretax + r1.WdRoth + r1.WdHsa + r1.WdCash + r1.Rmd;
            var outgo = r1.Spending + r1.Healthcare + r1.Debt + r1.Tax + r1.Ltc;
            var guaranteed = r1.SsPrimary + r1.SsSpouse + r1.Pensions;
            var rate = startLiquid > 0 ? withdraw / startLiquid : 0;
            if (rate > 0.045)
                list.Add(new OnTrackDiagnosis
                {
                    Id = "gap", Title = "Spending is well above guaranteed income",
                    Detail = $"In {r1.Year} you'd spend about {M(Money.Round(outgo, -2))} (incl. healthcare, debt and taxes) against {M(Money.Round(guaranteed, -2))} of Social Security and pensions, so savings carry about {M(Money.Round(Math.Max(0, outgo - guaranteed), -2))} a year: roughly {rate * 100:0.#}% of savings, against the ~4% a portfolio can usually keep up for 30 years.",
                    Weight = (rate - 0.04) * 100,
                });
        }
        // Years before Social Security starts.
        var lastClaim = Enumerable.Range(0, 2).Where(i => h.HasPerson[i] && h.Pia[i] > 0).Select(i => (int)Math.Floor(h.BirthYear[i] + h.ClaimAge[i])).DefaultIfEmpty(0).Max();
        var firstRetire = Enumerable.Range(0, 2).Where(i => h.HasPerson[i]).Min(i => h.RetireYear(i));
        var bridgeStart = Math.Max(h.StartYear + 1, firstRetire);
        if (lastClaim - bridgeStart >= 2)
        {
            var rows = years.Where(y => y.Year >= bridgeStart && y.Year < lastClaim).ToList();
            var atStart = years.FirstOrDefault(y => y.Year == bridgeStart - 1)?.EndTotal ?? 0;
            var drawn = rows.Sum(y => y.WdTaxable + y.WdPretax + y.WdRoth + y.WdHsa + y.WdCash + y.Rmd);
            var share = atStart > 0 ? drawn / atStart : 0;
            if (share > 0.15)
                list.Add(new OnTrackDiagnosis
                {
                    Id = "bridge", Title = $"{lastClaim - bridgeStart} years to bridge before Social Security",
                    Detail = $"From {bridgeStart} to {lastClaim} there's {(firstRetire < lastClaim ? "little or no" : "no")} Social Security yet, so savings carry most of the spending: about {share * 100:0}% of the portfolio goes in those years, when a bad market hurts most.",
                    Weight = share * 15,
                });
        }
        // Healthcare before Medicare.
        var people = new[] { p.Primary, p.Married ? p.Spouse : null };
        double personYears = 0;
        for (var i = 0; i < 2; i++)
            if (people[i] is { } x && h.HasPerson[i])
            {
                var ageNow = h.StartYear - h.BirthYear[i];
                personYears += Math.Max(0, 65 - Math.Max(x.RetireAge, ageNow));
            }
        if (personYears >= 2 && h.Pre65 > 0)
            list.Add(new OnTrackDiagnosis
            {
                Id = "healthcare", Title = "Healthcare before Medicare",
                Detail = $"{personYears:0.#} person-years of coverage before 65 at about {M(h.Pre65)} each a year (today's dollars, rising faster than inflation): about {M(personYears * h.Pre65)} in all.",
                Weight = personYears * h.Pre65 / 25000,
            });
        // Debt payments in retirement.
        var debtRows = years.Where(y => y.Year >= retireYear && y.Debt > 500).ToList();
        if (debtRows.Count > 0)
            list.Add(new OnTrackDiagnosis
            {
                Id = "debt", Title = "Loan payments in retirement",
                Detail = $"About {M(debtRows[0].Debt)} a year of loan payments continue into retirement, until {debtRows[^1].Year}.",
                Weight = debtRows.Sum(y => y.Debt) / 50000,
            });
        // A defensive mix.
        var atRetire = years.FirstOrDefault(y => y.Year == Math.Max(h.StartYear, h.PrimaryRetireYear));
        if (atRetire is not null && atRetire.StockPct > 0 && atRetire.StockPct < 40)
            list.Add(new OnTrackDiagnosis
            {
                Id = "mix", Title = "A defensive investment mix",
                Detail = $"About {atRetire.StockPct:0}% in stocks at retirement: steadier, but a lower expected return has to carry decades of withdrawals.",
                Weight = (40 - atRetire.StockPct) / 8,
            });
        // Sequence risk.
        if (res.Stress.FirstOrDefault(x => x.Id == "crash") is { SuccessDelta: { } cd } crash && cd <= -0.06)
        {
            var failAge = res.RuinAges.Count > 0 ? MedianAge(res.RuinAges) : (int?)null;
            list.Add(new OnTrackDiagnosis
            {
                Id = "sequence", Title = "Sequence risk in the first years",
                Detail = $"A 35% drop in your first retirement year takes success to {P(crash.Success)}: withdrawals in a down market lock in losses." + (failAge is { } fa ? $" In the futures that fail, the money typically runs out around age {fa}." : ""),
                Weight = -cd * 25,
            });
        }
        // Spending above the sustainable level.
        var hl = res.Headline;
        if (hl.SustainableSpending80 > 0 && hl.CurrentSpending > hl.SustainableSpending80 * 1.02)
            list.Add(new OnTrackDiagnosis
            {
                Id = "spending", Title = "Planned spending is above what the savings support",
                Detail = $"The plan spends {M(hl.CurrentSpending)} a year; at 80% confidence the savings and income support about {M(hl.SustainableSpending80)}.",
                Weight = (hl.CurrentSpending - hl.SustainableSpending80) / hl.CurrentSpending * 30,
            });
        return list.OrderByDescending(d => d.Weight).Take(4).Select(d => { d.Weight = Math.Round(d.Weight, 2); return d; }).ToList();
    }

    private static int MedianAge(List<RuinBin> bins)
    {
        var total = bins.Sum(b => b.Share);
        double acc = 0;
        foreach (var b in bins.OrderBy(b => b.Age)) { acc += b.Share; if (acc >= total / 2) return b.Age; }
        return bins[^1].Age;
    }

    // ---- The Workstream decision card ----

    /// <summary>Publish a new card only when the numbers changed materially: no card yet, success moved 5+ points, the target
    /// changed, or the recommended plan is different.</summary>
    public static bool Material(double? lastSuccess, double? lastTarget, string? lastPlan, OnTrackOut o) =>
        !o.IsOnTrack && o.Balanced is not null &&
        (lastSuccess is null || Math.Abs(o.Success - lastSuccess.Value) >= 0.05 || lastTarget is null || Math.Abs(o.Target - lastTarget.Value) > 0.001 || lastPlan != o.Balanced.Description);

    /// <summary>The decision card: the balanced plan (recommended) and up to three single levers that reach the target, plus
    /// "confirm the estimates first" when they could move the answer a lot. Line items only, never wealth totals.</summary>
    public static (string Summary, List<(string Id, string Label, string Description)> Options, string Recommended, string Rationale) Card(OnTrackOut o)
    {
        var options = new List<(string, string, string)>();
        if (o.Balanced is { } b) options.Add(("balanced", "Balanced plan: " + b.Description, $"Reaches about {P(b.Success)}" + (Math.Abs(b.LifetimeTaxDelta) >= 1000 ? $"; lifetime tax {(b.LifetimeTaxDelta > 0 ? "+" : "-")}{M(b.LifetimeTaxDelta)}" : "") + "."));
        foreach (var l in o.Levers.Where(l => l.Reaches).OrderBy(l => l.Pain).Take(3))
            options.Add((l.Id, l.Summary, $"On its own: about {P(l.Success)}."));
        if (o.Caveat is { ConfirmFirst: true } c) options.Add(("confirm", "Confirm the estimates first", c.Text));
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Your plan works in {P(o.Success)} of simulated futures; your target is {P(o.Target)}.");
        if (o.Caveat is { } cv) sb.AppendLine().AppendLine("**First:** " + cv.Text);
        if (o.Diagnosis.Count > 0)
        {
            sb.AppendLine().AppendLine("**What's driving it**");
            foreach (var d in o.Diagnosis) sb.AppendLine($"- {d.Title}: {d.Detail}");
        }
        sb.AppendLine().AppendLine("**Each lever on its own**");
        foreach (var l in o.Levers) sb.AppendLine($"- {l.Summary}{(l.NotEnough ? " (not enough on its own)" : "")}: {P(l.Success)}");
        sb.AppendLine().AppendLine("Approving records your choice; change the plan in Stocks > Retirement > Get on track (Make it my plan).");
        sb.AppendLine().Append(CardLinks.Retirement("ontrack"));
        var rec = options.Count > 0 ? options[0].Item1 : "balanced";
        return ($"Retirement: {P(o.Success)} vs your {P(o.Target)} target — choose a way to get on track", options, rec, sb.ToString());
    }

    // ---- The solver ----

    private sealed class Solver(RetirementProfile p, RetirementProfile planProfile, IReadOnlyList<AccountBalance> accounts, DateOnly today,
        Household h, int paths, ulong seed, bool historical, double head, double target)
    {
        private readonly Dictionary<string, MonteCarlo.Summary> _cache = [];
        public int Evaluations;
        private double _offset;   // headline − solver base (pure sampling)
        private double _base;

        public MonteCarlo.Summary Summary(ScenarioChanges c)
        {
            var key = JsonSerializer.Serialize(c, RetirementProfile.Json);
            if (_cache.TryGetValue(key, out var hit)) return hit;
            Evaluations++;
            var ov = new Overrides();
            var x = c.IsEmpty ? planProfile : c.Apply(planProfile, ov, today.Year);
            var hh = Household.Compile(x, accounts, today, ov);
            var s = MonteCarlo.Run(hh, paths, historical, seed, bands: false);
            _cache[key] = s;
            return s;
        }

        /// <summary>Success on the headline's scale.</summary>
        public double Eval(ScenarioChanges c) => Math.Clamp(Summary(c).Success + _offset, 0, 1);
        private bool Meets(double s) => s >= target - 1e-9;

        private (double? Value, double Success, double AtMax) Bisect(Func<double, ScenarioChanges> make, double max, double step, int iters = 8)
        {
            var sMax = Eval(make(max));
            if (!Meets(sMax)) return (null, sMax, sMax);
            double lo = 0, hi = max;
            for (var i = 0; i < iters && hi - lo > step; i++)
            {
                var mid = (lo + hi) / 2;
                if (Meets(Eval(make(mid)))) hi = mid; else lo = mid;
            }
            var v = Math.Min(max, Math.Ceiling(hi / step) * step);
            var sv = Eval(make(v));
            if (!Meets(sv)) { v = max; sv = sMax; }
            return (v, sv, sMax);
        }

        private (int? Value, double Success, double AtMax) SearchInt(Func<int, ScenarioChanges> make, int max)
        {
            var sMax = Eval(make(max));
            if (!Meets(sMax)) return (null, sMax, sMax);
            int lo = 0, hi = max; // lo fails (the base), hi meets
            while (hi - lo > 1)
            {
                var mid = (lo + hi) / 2;
                if (Meets(Eval(make(mid)))) hi = mid; else lo = mid;
            }
            return (hi, Eval(make(hi)), sMax);
        }

        private int AgeNow(PersonProfile x) => x.BirthDate is { } bd ? today.Year - bd.Year - (today < bd.AddYears(today.Year - bd.Year) ? 1 : 0) : 55;
        private static string Name(PersonProfile x, string fallback) => string.IsNullOrWhiteSpace(x.Name) || x.Name is "You" or "Spouse" ? fallback : x.Name;

        public void Run(PlanResult res, OnTrackOut o)
        {
            _base = Summary(new ScenarioChanges()).Success;
            _offset = head - _base;
            var baseS = head;
            var levers = new List<OnTrackLever>();
            var total = p.EssentialSpending + p.DiscretionarySpending;
            var married = p.Married && p.Spouse is not null;
            var spouseName = married ? Name(p.Spouse!, "your spouse") : "";

            OnTrackLever L(string id, string title) => new() { Id = id, Title = title };
            void Finish(OnTrackLever l, double success)
            {
                l.Success = Math.Round(success, 3);
                l.SuccessDelta = Math.Round(success - baseS, 3);
                l.Reaches = Meets(success);
                l.NotEnough = !l.Reaches;
                levers.Add(l);
            }

            // (a) Spend less (discretionary first).
            if (total > 0)
            {
                var step = total >= 20000 ? 500 : 100;
                var max = Math.Round(total * 0.4 / step) * step;
                var (v, sv, atMax) = Bisect(x => new ScenarioChanges { SpendingDelta = -x }, max, step);
                var l = L("spend", "Spend less");
                if (v is { } cut)
                {
                    l.Amount = cut; l.Unit = "$/yr";
                    l.Summary = $"Spend {M(cut)} less a year ({cut / total * 100:0}%, {M(cut / 12)} a month)";
                    l.Detail = $"From {M(total)} to {M(total - cut)} a year in today's dollars. Discretionary spending ({M(p.DiscretionarySpending)}) is cut first{(cut > p.DiscretionarySpending ? ", then essentials" : "")}.";
                    l.Changes = new ScenarioChanges { SpendingDelta = -cut };
                    l.Pain = Math.Round(cut / total * 100 / 3 * PainSpendPer3Pct, 2);
                    l.CanAdopt = true;
                    var disc = Math.Max(0, p.DiscretionarySpending - cut);
                    var ess = p.EssentialSpending - Math.Max(0, cut - p.DiscretionarySpending);
                    l.AdoptText = $"Set spending to {M(ess)} essential + {M(disc)} discretionary a year.";
                    if (Budget.On(p) && Budget.DescribeCut(p, cut, today.Year) is { Length: > 0 } items)
                    {
                        // With a budget the cut comes off the discretionary items in proportion (every year, so the life
                        // stages keep their shape); name the biggest.
                        l.Detail = $"From {M(total)} to {M(total - cut)} a year in today's dollars, off your discretionary budget items in proportion{(cut > p.DiscretionarySpending ? ", then the required ones" : "")}: {items}.";
                        l.AdoptText = $"Scale your budget items: {items} (every year, in proportion).";
                    }
                    Finish(l, sv);
                }
                else
                {
                    l.Amount = max; l.Unit = "$/yr";
                    l.Summary = $"Spending less alone isn't enough";
                    l.Detail = $"Even {M(max)} less a year (40%) reaches only {P(atMax)}.";
                    l.Changes = new ScenarioChanges { SpendingDelta = -max };
                    l.Pain = Math.Round(40 / 3.0 * PainSpendPer3Pct, 2);
                    Finish(l, atMax);
                }
            }

            // (b) Retire later, per person still working.
            var people = new[] { (X: p.Primary, I: 0), (X: married ? p.Spouse! : null, I: 1) };
            foreach (var (x, i) in people)
            {
                if (x is null || x.Wages + x.BusinessIncome <= 0 || AgeNow(x) >= x.RetireAge) continue;
                var cur = x.RetireAge;
                var maxK = (int)Math.Min(8, Math.Floor(75 - cur));
                if (maxK < 1) continue;
                ScenarioChanges Make(int k) => i == 0
                    ? new ScenarioChanges { RetireAge = cur + k, SpouseRetireAge = married ? p.Spouse!.RetireAge : null }
                    : new ScenarioChanges { SpouseRetireAge = cur + k };
                var (k, sk, atMax) = SearchInt(Make, maxK);
                var l = L(i == 0 ? "retire" : "retireSpouse", i == 0 ? "Retire later" : $"{char.ToUpperInvariant(spouseName[0])}{spouseName[1..]} retires later");
                l.Unit = "years";
                if (k is { } yrs)
                {
                    l.Amount = yrs;
                    l.Summary = $"{(i == 0 ? "Retire" : char.ToUpperInvariant(spouseName[0]) + spouseName[1..] + " retires")} {yrs} year{(yrs == 1 ? "" : "s")} later, at {cur + yrs:0.#}";
                    l.Detail = "More years of pay and saving, fewer years of withdrawals, and Social Security can start later without a bridge.";
                    l.Changes = Make(yrs);
                    l.Pain = yrs * PainRetireYear;
                    l.CanAdopt = true;
                    l.AdoptText = $"Set {(i == 0 ? "your" : spouseName + "'s")} retirement age to {cur + yrs:0.#}.";
                    Finish(l, sk);
                }
                else
                {
                    l.Amount = maxK;
                    l.Summary = i == 0 ? "Retiring later alone isn't enough" : $"{char.ToUpperInvariant(spouseName[0])}{spouseName[1..]} retiring later isn't enough alone";
                    l.Detail = $"Even {maxK} years later (at {cur + maxK:0.#}) reaches only {P(atMax)}.";
                    l.Changes = Make(maxK);
                    l.Pain = maxK * PainRetireYear;
                    Finish(l, atMax);
                }
            }

            // (c) Save more until retirement (401(k) room first, then taxable).
            var pay = people.Where(t => t.X is not null && AgeNow(t.X) < t.X.RetireAge).Sum(t => t.X!.Wages + t.X.BusinessIncome);
            if (pay > 0)
            {
                var max = Math.Round(Math.Min(60000, pay * 0.5) / 500) * 500;
                var (v, sv, atMax) = max >= 1000 ? Bisect(x => new ScenarioChanges { ExtraSavings = x }, max, 500) : (null, baseS, baseS);
                var l = L("save", "Save more until you retire");
                l.Unit = "$/yr";
                var amount = v ?? max;
                var split = ScenarioChanges.SavingsSplit(p, amount, today.Year);
                var where = string.Join(", ", split.Select(t => $"{M(t.Amount)} to {(t.Account == "401k" ? (t.Who == 0 ? "your" : spouseName + "'s") + " 401(k)" : "taxable savings")}"));
                l.Amount = amount;
                l.Changes = new ScenarioChanges { ExtraSavings = amount };
                l.Pain = Math.Round(amount / 5000 * PainSave5k, 2);
                if (v is not null)
                {
                    l.Summary = $"Save {M(amount)} more a year until you retire ({M(amount / 12)} a month)";
                    l.Detail = $"Where: {where} (401(k) first: pre-tax saves tax now; an IRA or HSA works too).";
                    l.CanAdopt = true;
                    l.AdoptText = $"Add {where} a year until retirement.";
                    Finish(l, sv);
                }
                else
                {
                    l.Summary = "Saving more alone isn't enough";
                    l.Detail = $"Even {M(max)} more a year reaches only {P(atMax)}" + (max < 1000 ? "." : $" ({where}).");
                    Finish(l, atMax);
                }
            }

            // (d) Part-time pay after retiring (a bridge).
            {
                var age = AgeNow(p.Primary);
                var start = Math.Max(age, (int)Math.Ceiling(p.Primary.RetireAge));
                var claim = (int)Math.Ceiling(p.Primary.SsClaimAge);
                var years = claim - start is >= 2 and <= 8 ? claim - start : 5;
                if (start < 75)
                {
                    var (v, sv, atMax) = Bisect(x => new ScenarioChanges { PartTimeIncome = x, PartTimeYears = years }, 60000, 1000);
                    var l = L("parttime", "Part-time work after retiring");
                    l.Unit = "$/yr";
                    l.Amount = v ?? 60000;
                    l.Changes = new ScenarioChanges { PartTimeIncome = l.Amount, PartTimeYears = years };
                    l.Pain = Math.Round(l.Amount.Value / 10000 * PainPartTime10k, 2);
                    if (v is { } amt)
                    {
                        l.Summary = $"Earn {M(amt)} a year part-time for {years} years after retiring (ages {start}-{start + years - 1})";
                        l.Detail = "Consulting or part-time pay bridges the years before Social Security, so savings aren't drawn hard early. Payroll tax is taken off; the earnings test isn't modeled.";
                        l.CanAdopt = true;
                        l.AdoptText = $"Add part-time pay of {M(amt)} a year from age {start} to {start + years - 1} to your income.";
                        Finish(l, sv);
                    }
                    else
                    {
                        l.Summary = "Part-time pay alone isn't enough";
                        l.Detail = $"Even {M(60000)} a year for {years} years reaches only {P(atMax)}.";
                        Finish(l, atMax);
                    }
                }
            }

            // (e) Social Security claiming ages, from the claiming decision.
            OnTrackOption? ssBest = null;
            var ssRecommended = false;
            {
                var d = res.SsDecision;
                double cur0 = p.Primary.SsClaimAge, cur1 = married ? p.Spouse!.SsClaimAge : 0;
                bool claimed0 = d.People.FirstOrDefault(x => x.Index == 0)?.AlreadyClaimed ?? false;
                bool claimed1 = !married || (d.People.FirstOrDefault(x => x.Index == 1)?.AlreadyClaimed ?? false);
                var hasSs0 = h.Pia[0] > 0 && !p.Primary.NoSocialSecurity;
                var hasSs1 = married && h.Pia[1] > 0 && !p.Spouse!.NoSocialSecurity;
                var can0 = hasSs0 && !claimed0 && AgeNow(p.Primary) < 70;
                var can1 = hasSs1 && !claimed1 && AgeNow(p.Spouse!) < 70;
                if (can0 || can1)
                {
                    var rec0 = d.People.FirstOrDefault(x => x.Index == 0)?.Recommendation.Age is { } r0 && r0 > 0 ? r0 : cur0;
                    var rec1 = married && d.People.FirstOrDefault(x => x.Index == 1)?.Recommendation.Age is { } r1 && r1 > 0 ? r1 : cur1;
                    if (!can0) rec0 = cur0;
                    if (!can1) rec1 = cur1;
                    var cands = new List<(double A, double B, bool Rec)> { (rec0, rec1, true) };
                    if (can0) cands.Add((70, rec1, false));
                    if (can1) cands.Add((rec0, 70, false));
                    if (can0 && can1) cands.Add((70, 70, false));
                    cands = cands.Where(c => Math.Abs(c.A - cur0) > 0.01 || Math.Abs(c.B - cur1) > 0.01).GroupBy(c => (c.A, c.B)).Select(g => g.First()).ToList();
                    string Label((double A, double B, bool Rec) c) => married
                        ? $"You at {c.A:0.#}, {spouseName} at {c.B:0.#}" + (c.Rec ? " (recommended)" : "")
                        : $"Claim at {c.A:0.#}" + (c.Rec ? " (recommended)" : "");
                    ScenarioChanges Ch((double A, double B, bool Rec) c) => new() { SsAge = can0 ? c.A : null, SpouseSsAge = can1 ? c.B : null };
                    var opts = cands.Select(c => (C: c, O: new OnTrackOption { Label = Label(c), Success = Math.Round(Eval(Ch(c)), 3), Changes = Ch(c) })).ToList();
                    if (opts.Count > 0)
                    {
                        var delayOf = new Func<(double A, double B, bool Rec), double>(c => Math.Max(0, c.A - cur0) + Math.Max(0, c.B - cur1));
                        var reach = opts.Where(x => Meets(x.O.Success)).OrderBy(x => x.C.Rec ? 0 : 1).ThenBy(x => delayOf(x.C)).FirstOrDefault();
                        // None reaches: the best, but the recommended ages unless another beats them by a point or more (else it's noise).
                        var best = opts.MaxBy(x => x.O.Success);
                        var recOpt = opts.FirstOrDefault(x => x.C.Rec);
                        var pick = reach.O is not null ? reach : recOpt.O is not null && recOpt.O.Success >= best.O.Success - 0.01 ? recOpt : best;
                        pick.O.Chosen = true;
                        ssBest = pick.O.Success > baseS ? pick.O : null;
                        ssRecommended = pick.C.Rec;
                        var l = L("ss", "Claim Social Security at a better age");
                        l.Unit = "age";
                        l.Amount = pick.C.A;
                        l.Options = opts.Select(x => x.O).ToList();
                        l.Changes = pick.O.Changes;
                        l.Pain = pick.C.Rec ? PainSsRecommended : PainSsOther + 0.2 * delayOf(pick.C);
                        var ages = married ? $"you at {pick.C.A:0.#} and {spouseName} at {pick.C.B:0.#}" : $"{pick.C.A:0.#}";
                        l.Summary = $"Claim Social Security at {ages}" + (pick.C.Rec ? " (the claiming analysis's pick)" : "");
                        l.Detail = (d.Headline.Length > 0 ? d.Headline + " " : "") + $"Planned now: {(married ? $"{cur0:0.#} / {cur1:0.#}" : $"{cur0:0.#}")}. A later claim means a bigger check for life (and for the survivor), paid for by drawing more from savings until it starts.";
                        l.CanAdopt = true;
                        l.AdoptText = married ? $"Set claiming ages to {pick.C.A:0.#} (you) and {pick.C.B:0.#} ({spouseName})." : $"Set your claiming age to {pick.C.A:0.#}.";
                        Finish(l, pick.O.Success);
                        if (!l.Reaches) l.Summary = (pick.O.Success > baseS + 0.005 ? $"Claiming {(married ? $"later (you at {pick.C.A:0.#}, {spouseName} at {pick.C.B:0.#})" : $"at {pick.C.A:0.#}")} helps (+{(pick.O.Success - baseS) * 100:0} pts) but" : "A different claiming age") + " isn't enough on its own";
                    }
                }
            }

            // (f) Investment mix at retirement (alternatives, never a promise).
            {
                var curPct = res.Years.FirstOrDefault(y => y.Year == Math.Max(h.StartYear, h.PrimaryRetireYear))?.StockPct ?? 0;
                if (curPct > 0)
                {
                    var cur = Math.Round(curPct / 5) * 5;
                    var alts = new[] { cur - 20, cur - 10, cur + 10, cur + 20 }.Where(a => a is >= 20 and <= 90).Distinct().ToList();
                    var opts = alts.Select(a => new OnTrackOption { Label = $"{a:0}% stocks", Success = Math.Round(Eval(new ScenarioChanges { StockPctAtRetirement = a }), 3), Changes = new ScenarioChanges { StockPctAtRetirement = a } }).ToList();
                    opts.Insert(0, new OnTrackOption { Label = $"{cur:0}% stocks (now)", Success = Math.Round(baseS, 3) });
                    var reach = opts.Skip(1).Where(x => Meets(x.Success)).OrderBy(x => Math.Abs((x.Changes.StockPctAtRetirement ?? cur) - cur)).FirstOrDefault();
                    var best = reach ?? opts.Skip(1).MaxBy(x => x.Success);
                    if (best is not null)
                    {
                        best.Chosen = true;
                        var a = best.Changes.StockPctAtRetirement ?? cur;
                        var l = L("mix", "Change the investment mix");
                        l.Unit = "% stocks";
                        l.Amount = a;
                        l.Options = opts.OrderBy(x => x.Changes.StockPctAtRetirement ?? cur).ToList();
                        l.Changes = best.Changes;
                        l.Pain = Math.Abs(a - cur) / 10;
                        var more = a > cur;
                        l.Summary = best.Success > baseS + 0.005 ? $"Hold about {a:0}% stocks at retirement (now about {cur:0}%)" : "A different mix doesn't help here";
                        l.Detail = more
                            ? "More stocks raise the expected return but make drops deeper and the ride bumpier; it only helps if you can hold through a crash. A model estimate, not a promise; compare with Stocks > Risk (volatility vs your target band) before changing anything."
                            : "Fewer stocks make the ride smoother and protect the early years; the model weighs that against a lower expected return. A model estimate, not a promise.";
                        l.CanAdopt = best.Success > baseS + 0.005;
                        l.AdoptText = $"Set the glide path to {a:0}% stocks at retirement (a planning assumption; nothing is traded).";
                        Finish(l, best.Success);
                        if (!l.Reaches && best.Success > baseS + 0.005) l.Summary += " — helps, not enough alone";
                    }
                }
            }

            // (g) Home equity: sell (and downsize) in year N.
            if (p.OutsideAssets.Where(a => a.Type == "realEstate" && a.Value > 0).OrderByDescending(a => a.Value).FirstOrDefault() is { SaleYear: 0 } home)
            {
                var y0 = Math.Max(today.Year + 1, h.PrimaryRetireYear);
                var yMax = Math.Min(y0 + 20, h.StartYear + h.Years - 2);
                if (yMax > y0)
                {
                    ScenarioChanges Make(int y) => new() { SellHomeYear = y, DownsizePct = 0.5 };
                    var s0 = Eval(Make(y0));
                    var l = L("home", "Use home equity");
                    l.Unit = "year";
                    var name = string.IsNullOrWhiteSpace(home.Name) ? "the home" : home.Name.Trim();
                    var loan = Loans.For(p, home) is not null ? " (the loan on it is paid off from the sale)" : "";
                    if (Meets(s0))
                    {
                        // The latest sale year that still reaches the target (later = less disruption).
                        int lo = y0, hi = yMax;
                        if (Meets(Eval(Make(hi)))) lo = hi;
                        else while (hi - lo > 1) { var mid = (lo + hi) / 2; if (Meets(Eval(Make(mid)))) lo = mid; else hi = mid; }
                        var sv = Eval(Make(lo));
                        l.Amount = lo;
                        l.Summary = $"Sell {name} by {lo} and buy a home for about half the price";
                        l.Detail = $"The equity left after buying the next home goes to savings{loan}; the new home stays in your net worth and estate. Selling later than {lo} doesn't reach {P(target)}.";
                        l.Changes = Make(lo);
                        l.Pain = 4;
                        l.CanAdopt = true;
                        l.AdoptText = $"Set {name}'s sale year to {lo} and buy the next home that year for about half the price, paid from the sale (you can add a mortgage on {name}'s card).";
                        Finish(l, sv);
                    }
                    else
                    {
                        l.Amount = y0;
                        l.Summary = "Downsizing alone isn't enough";
                        l.Detail = $"Selling {name} in {y0} and buying a home for half the price{loan} reaches {P(s0)}.";
                        l.Changes = Make(y0);
                        l.Pain = 4;
                        Finish(l, s0);
                    }
                }
            }

            // (h) Spending guardrails (Guyton-Klinger).
            if (!planProfile.Strategy.Guardrails)
            {
                var g = new ScenarioChanges { Guardrails = true };
                var sum = Summary(g);
                var fixedSum = Summary(new ScenarioChanges());
                var sg = Eval(g);
                var l = L("guardrails", "Flexible spending (guardrails)");
                l.Unit = "";
                var cut = Math.Round((1 - sum.MinSpendingP10) * 100);
                l.Summary = "Adopt spending guardrails" + (Meets(sg) ? "" : " — helps, not enough alone");
                l.Detail = $"Guyton-Klinger rules: when markets fall and the withdrawal rate climbs 20% above where it started, trim discretionary spending 10%; raise it 10% after strong years. In the worst 10% of futures, spending dips by up to about {cut:0}% at some point; typical lifetime spending {M(sum.MedianAvgSpendingReal)} a year vs {M(fixedSum.MedianAvgSpendingReal)} fixed.";
                l.Changes = g;
                l.Pain = PainGuardrails;
                l.CanAdopt = true;
                l.AdoptText = "Turn on spending guardrails.";
                Finish(l, sg);
                if (l.Reaches) l.Summary = "Adopt spending guardrails";
            }

            // (i) An annuity floor for essential spending.
            {
                var gap = res.Headline.EssentialNeed - res.Headline.GuaranteedIncome;
                var liquid = h.Taxable + h.Cash + h.PreTax[0] + h.PreTax[1] + h.Roth[0] + h.Roth[1] + h.Hsa;
                var age = AgeNow(p.Primary);
                var start = Math.Max(age, (int)Math.Ceiling(p.Primary.RetireAge));
                if (gap > 2000 && start >= 55 && liquid > 0)
                {
                    var rate = ScenarioChanges.AnnuityPayout(start, married);
                    var premium = Math.Round(Math.Min(gap / rate, liquid * 0.4) / 1000) * 1000;
                    if (premium >= 10000)
                    {
                        var c = new ScenarioChanges { AnnuityAmount = premium };
                        var sa = Eval(c);
                        var l = L("annuity", "Guaranteed income floor");
                        l.Unit = "$";
                        l.Amount = premium;
                        var helps = sa > baseS + 0.005;
                        l.Summary = helps ? $"Buy an inflation-adjusted income annuity: about {M(premium)} for {M(premium * rate)} a year from {start}" : "An annuity floor doesn't help here";
                        l.Detail = $"Covers {(premium * rate >= gap - 1 ? "the" : "part of the")} {M(gap)} a year gap between essential spending (incl. healthcare) and Social Security / pensions, for life. Payout of about {rate * 100:0.0}% a year is illustrative (real quotes vary); a TIPS ladder for the years before Social Security is the do-it-yourself alternative. Compare quotes from several insurers.";
                        l.Changes = c;
                        l.Pain = 3;
                        l.CanAdopt = false;
                        Finish(l, sa);
                        if (helps && !l.Reaches) l.Summary += " — helps, not enough alone";
                    }
                }
            }

            o.Levers = levers.OrderBy(l => l.Reaches ? 0 : 1).ThenBy(l => l.Reaches ? l.Pain : -l.SuccessDelta).ToList();
            o.Balanced = Balance(o.Levers, ssBest, ssRecommended, baseS, res);
            var reaching = o.Levers.Where(l => l.Reaches).OrderBy(l => l.Pain).Select(l => char.ToLowerInvariant(l.Summary[0]) + l.Summary[1..]).Take(2).ToList();
            o.Headline = $"Your plan works in {P(head)} of futures; your target is {P(target)}."
                + (o.Balanced is { Reaches: true } b ? $" Recommended: {b.Description} (about {P(b.Success)})." : o.Balanced is { } b2 ? $" Even combined, the gentler levers reach about {P(b2.Success)}: confirm the estimates, then look at the bigger moves below." : "")
                + (reaching.Count > 0 ? $" Or on its own: {string.Join("; or ", reaching)}." : "");
        }

        private OnTrackBalanced? Balance(List<OnTrackLever> levers, OnTrackOption? ssBest, bool ssRecommended, double baseS, PlanResult res)
        {
            var total = p.EssentialSpending + p.DiscretionarySpending;
            var married = p.Married && p.Spouse is not null;
            var spouseName = married ? Name(p.Spouse!, "your spouse") : "";
            var steps = new List<(string Id, int Max, double Pain)>();
            if (total > 0) steps.Add(("spend", 8, PainSpendPer3Pct));
            if (levers.Any(l => l.Id == "retire")) steps.Add(("retire", 4, PainRetireYear));
            if (levers.Any(l => l.Id == "retireSpouse")) steps.Add(("retireSpouse", 4, PainRetireYear));
            if (ssBest is not null) steps.Add(("ss", 1, ssRecommended ? PainSsRecommended : PainSsOther));
            if (levers.Any(l => l.Id == "guardrails")) steps.Add(("guardrails", 1, PainGuardrails));
            if (levers.Any(l => l.Id == "save")) steps.Add(("save", 6, PainSave5k));
            if (levers.Any(l => l.Id == "parttime")) steps.Add(("parttime", 4, PainPartTime10k));
            if (steps.Count == 0) return null;
            var partYears = levers.FirstOrDefault(l => l.Id == "parttime")?.Changes.PartTimeYears ?? 5;
            var counts = steps.ToDictionary(s => s.Id, _ => 0);
            double spendCut = 0;

            ScenarioChanges Combine(Dictionary<string, int> k, double? spendOverride = null)
            {
                var c = new ScenarioChanges();
                var cut = spendOverride ?? Math.Round(k.GetValueOrDefault("spend") * 0.03 * total / 500) * 500;
                if (cut > 0) c.SpendingDelta = -cut;
                if (k.GetValueOrDefault("retire") > 0) { c.RetireAge = p.Primary.RetireAge + k["retire"]; if (married) c.SpouseRetireAge = p.Spouse!.RetireAge; }
                if (k.GetValueOrDefault("retireSpouse") > 0) c.SpouseRetireAge = p.Spouse!.RetireAge + k["retireSpouse"];
                if (k.GetValueOrDefault("ss") > 0 && ssBest is not null) { c.SsAge = ssBest.Changes.SsAge; c.SpouseSsAge = ssBest.Changes.SpouseSsAge; }
                if (k.GetValueOrDefault("guardrails") > 0) c.Guardrails = true;
                if (k.GetValueOrDefault("save") > 0) c.ExtraSavings = k["save"] * 5000;
                if (k.GetValueOrDefault("parttime") > 0) { c.PartTimeIncome = k["parttime"] * 10000; c.PartTimeYears = partYears; }
                return c;
            }
            Dictionary<string, int> With(string id) { var d = new Dictionary<string, int>(counts); d[id]++; return d; }

            var cur = baseS;
            var ratio = new Dictionary<string, double>();
            foreach (var s in steps) ratio[s.Id] = (Eval(Combine(With(s.Id))) - cur) / s.Pain;
            var evals = steps.Count;
            while (!Meets(cur) && evals < 40)
            {
                var open = steps.Where(s => counts[s.Id] < s.Max && ratio[s.Id] > 1e-6).OrderByDescending(s => ratio[s.Id]).ToList();
                if (open.Count == 0) break;
                var top = open[0];
                var sNew = Eval(Combine(With(top.Id)));
                evals++;
                var r = (sNew - cur) / top.Pain;
                var next = open.Count > 1 ? ratio[open[1].Id] : double.NegativeInfinity;
                ratio[top.Id] = r;
                if (r + 1e-9 >= next && r > 1e-6)
                {
                    counts[top.Id]++;
                    cur = sNew;
                    if (counts[top.Id] < top.Max) ratio[top.Id] = r; // stale estimate for the next step
                }
            }
            // Trim an overshoot on spending: the smallest cut within the last step that still reaches the target.
            if (Meets(cur) && counts.GetValueOrDefault("spend") > 0)
            {
                var hiCut = Math.Round(counts["spend"] * 0.03 * total / 500) * 500;
                var loCut = Math.Round((counts["spend"] - 1) * 0.03 * total / 500) * 500;
                for (var i = 0; i < 3 && hiCut - loCut > 500; i++)
                {
                    var mid = Math.Round((hiCut + loCut) / 2 / 500) * 500;
                    var sm = Eval(Combine(counts, mid));
                    if (Meets(sm)) { hiCut = mid; cur = sm; } else loCut = mid;
                }
                spendCut = hiCut;
                cur = Eval(Combine(counts, spendCut));
            }
            else spendCut = Math.Round(counts.GetValueOrDefault("spend") * 0.03 * total / 500) * 500;
            if (counts.Values.All(v => v == 0)) return null;

            var changes = Combine(counts, spendCut);
            var b = new OnTrackBalanced { Changes = changes, Success = Math.Round(cur, 3), Reaches = Meets(cur) };
            var adopt = new List<string>();
            if (counts.GetValueOrDefault("retire") > 0) { var k = counts["retire"]; b.Steps.Add($"Retire {k} year{(k == 1 ? "" : "s")} later, at {p.Primary.RetireAge + k:0.#}"); adopt.Add($"your retirement age {p.Primary.RetireAge + k:0.#}"); }
            if (counts.GetValueOrDefault("retireSpouse") > 0) { var k = counts["retireSpouse"]; b.Steps.Add($"{char.ToUpperInvariant(spouseName[0])}{spouseName[1..]} retires {k} year{(k == 1 ? "" : "s")} later, at {p.Spouse!.RetireAge + k:0.#}"); adopt.Add($"{spouseName}'s retirement age {p.Spouse.RetireAge + k:0.#}"); }
            if (spendCut > 0) { b.Steps.Add($"Spend {M(spendCut)} less a year ({spendCut / total * 100:0}%)"); adopt.Add($"spending {M(total - spendCut)} a year"); }
            if (counts.GetValueOrDefault("ss") > 0 && ssBest is not null)
            {
                var label = married ? $"Claim Social Security at {ssBest.Changes.SsAge ?? p.Primary.SsClaimAge:0.#} (you) and {ssBest.Changes.SpouseSsAge ?? p.Spouse!.SsClaimAge:0.#} ({spouseName})" : $"Claim Social Security at {ssBest.Changes.SsAge:0.#}";
                b.Steps.Add(label);
                adopt.Add("the claiming ages");
            }
            if (counts.GetValueOrDefault("guardrails") > 0) { b.Steps.Add("Use spending guardrails"); adopt.Add("guardrails on"); }
            if (counts.GetValueOrDefault("save") > 0) { b.Steps.Add($"Save {M(counts["save"] * 5000)} more a year until you retire"); adopt.Add("the extra savings"); }
            if (counts.GetValueOrDefault("parttime") > 0) { b.Steps.Add($"Earn {M(counts["parttime"] * 10000)} a year part-time for {partYears} years after retiring"); adopt.Add("the part-time pay"); }
            b.Description = string.Join(" + ", b.Steps.Select((s, i) => i == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..]));
            b.Pain = Math.Round(counts.Where(kv => kv.Key != "spend").Sum(kv => kv.Value * steps.First(s => s.Id == kv.Key).Pain)
                + (total > 0 ? spendCut / total * 100 / 3 * PainSpendPer3Pct : 0), 2);
            b.MedianEndWealth = Math.Round(Summary(changes).MedianEndReal);
            // Lifetime tax on the base case (deterministic), against the current plan.
            var ov = new Overrides();
            var hx = Household.Compile(changes.Apply(planProfile, ov, today.Year), accounts, today, ov);
            var tax = Projection.Run(hx, MonteCarlo.Expected(hx)).LifetimeTaxReal;
            b.LifetimeTax = Math.Round(tax);
            b.LifetimeTaxDelta = Math.Round(tax - res.Headline.LifetimeTax);
            b.AdoptText = "Update your plan: " + string.Join(", ", adopt) + ".";
            return b;
        }
    }
}
