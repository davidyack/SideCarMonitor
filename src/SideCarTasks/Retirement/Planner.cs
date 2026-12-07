using System.Diagnostics;

namespace SideCarTasks.Retirement;

public sealed class PlanOptions
{
    /// <summary>Monte Carlo paths for the headline (the profile's setting when null).</summary>
    public int? Paths { get; set; }
    /// <summary>Paths for each comparison (strategies, stress tests, searches).</summary>
    public int ComparePaths { get; set; } = 1000;
    public ulong Seed { get; set; } = MonteCarlo.DefaultSeed;
    /// <summary>Skip the slower searches (sustainable spending, earliest retirement age).</summary>
    public bool Quick { get; set; }
}

/// <summary>
/// Runs the whole retirement analysis for a profile and its accounts: the base projection, Monte Carlo (parametric and
/// historical), sustainable spending at 80/90% confidence, the earliest retirement age, the Social Security claiming
/// grid, the Roth conversion and withdrawal-order comparisons, guardrails vs fixed spending, the cash bucket, stress
/// tests, and the analyses in <see cref="Advisor"/>. Pure and deterministic for a seed; the kiosk runs it off the UI
/// thread and caches the result.
/// </summary>
public static class Planner
{
    public const string Disclaimer = "Planning analysis from your inputs and stated assumptions — not tax, legal or investment advice. Confirm tax moves with a CPA and estate documents with an attorney; consider a fee-only fiduciary for a second opinion.";
    public const double TargetSuccess = 0.85;

    public static PlanResult Run(RetirementProfile profile, IReadOnlyList<AccountBalance> accounts, DateOnly today, PlanOptions? options = null)
    {
        var sw = Stopwatch.StartNew();
        options ??= new PlanOptions();
        var p = profile.Clone();
        var problems = p.Normalize();
        var res = new PlanResult { ComputedAt = DateTime.Now, ProfileUpdated = p.Updated, Problems = problems };
        res.Ready = p.Primary.BirthDate is not null && (!p.Married || p.Spouse?.BirthDate is not null);
        var paths = options.Paths ?? p.Assumptions.Paths;
        var cmp = options.ComparePaths;
        var historicalHeadline = p.Assumptions.Model == "historical";

        // Roth conversions: when "auto", compare the strategies first and plan with the best.
        var rothCompare = CompareRoth(p, accounts, today, cmp, options.Seed, historicalHeadline);
        res.Roth = rothCompare;
        var planProfile = p.Clone();
        if (p.Strategy.RothConversion == "auto") ApplyRoth(planProfile, rothCompare.Recommended);
        res.Roth.Applied = p.Strategy.RothConversion == "auto" ? rothCompare.Recommended : p.Strategy.RothConversion switch
        {
            "bracket" => $"bracket{(int)Math.Round(p.Strategy.ConversionBracket * 100)}", var s => s,
        };

        var h = Household.Compile(planProfile, accounts, today);
        var basePath = MonteCarlo.Expected(h);
        var baseRun = Projection.Run(h, basePath, record: true);
        var mcPar = MonteCarlo.Run(h, paths, historical: false, options.Seed);
        var mcHist = MonteCarlo.Run(h, Math.Max(1000, paths / 2), historical: true, options.Seed, bands: false);
        var head = historicalHeadline ? mcHist : mcPar;

        res.Household = HouseholdOut(planProfile, h, today);
        res.Years = baseRun.Rows!.Select(YearOutFrom).ToList();
        res.Budget = Budget.Expand(p, h.StartYear, h.Years);
        res.Fan = new Fan
        {
            Years = Enumerable.Range(h.StartYear, h.Years).ToArray(),
            Ages = Enumerable.Range(0, h.Years).Select(t => h.StartYear + t - h.BirthYear[0]).ToArray(),
            P10 = R0(mcPar.P10), P25 = R0(mcPar.P25), P50 = R0(mcPar.P50), P75 = R0(mcPar.P75), P90 = R0(mcPar.P90),
        };
        res.RuinAges = head.RuinAges.OrderBy(kv => kv.Key).Select(kv => new RuinBin { Age = kv.Key, Share = Math.Round(kv.Value, 4) }).ToList();

        // Headline
        var hl = res.Headline;
        hl.ParametricSuccess = Math.Round(mcPar.Success, 4);
        hl.HistoricalSuccess = Math.Round(mcHist.Success, 4);
        hl.Success = Math.Round(head.Success, 4);
        // Sampling error of the headline (binomial, 95%): Monte Carlo noise only. The low-high range is the spread between
        // the two return models widened by that noise — a model-risk range, not a confidence interval.
        var ci = 1.96 * Math.Sqrt(head.Success * (1 - head.Success) / head.Paths);
        hl.SamplingError = Math.Round(ci, 4);
        hl.SuccessLow = Math.Round(Math.Max(0, Math.Min(mcPar.Success, mcHist.Success) - ci), 4);
        hl.SuccessHigh = Math.Round(Math.Min(1, Math.Max(mcPar.Success, mcHist.Success) + ci), 4);
        hl.Warnings = DataWarnings(profile, p, accounts, h, today);
        hl.Paths = head.Paths;
        hl.Model = historicalHeadline ? "historical" : "parametric";
        hl.Verdict = head.Success >= 0.85 ? "On track" : head.Success >= 0.70 ? "Borderline" : "At risk";
        hl.RetireAge = p.Primary.RetireAge;
        hl.CurrentSpending = p.EssentialSpending + p.DiscretionarySpending;
        hl.LifetimeTax = Math.Round(baseRun.LifetimeTaxReal);
        hl.LifetimeIrmaa = Math.Round(baseRun.LifetimeIrmaaReal);
        var lifetimeIncome = baseRun.Rows!.Sum(r => (r.Wages + r.Business + r.SsPrimary + r.SsSpouse + r.Pensions + r.WdPretax + r.Rmd + r.Conversion + r.GainsRealized) / r.Index);
        hl.EffectiveTaxRate = lifetimeIncome > 0 ? Math.Round(baseRun.LifetimeTaxReal / lifetimeIncome, 4) : 0;
        var liquid = h.Taxable + h.Cash + h.PreTax[0] + h.PreTax[1] + h.Roth[0] + h.Roth[1] + h.Hsa;
        hl.Investable = Math.Round(liquid);
        hl.Liabilities = Math.Round(h.Debts.Sum(d => d.Balance));
        hl.NetWorth = Math.Round(liquid + h.Illiquids.Sum(i => i.Value) - hl.Liabilities);
        hl.PropertyEquity = Math.Round(h.IlliquidEquity());
        hl.MedianEndWealth = Math.Round(head.MedianEndReal);
        hl.P10EndWealth = Math.Round(head.P10EndReal);
        hl.MedianLegacy = Math.Round(mcPar.MedianLegacyReal);
        hl.BaseLegacy = Math.Round(baseRun.LegacyAfterTaxReal);
        (hl.GuaranteedIncome, hl.EssentialNeed, hl.GuaranteedYear) = Guaranteed(baseRun.Rows!, h);
        hl.EssentialCoveredPct = hl.EssentialNeed > 0 ? Math.Round(hl.GuaranteedIncome / hl.EssentialNeed, 3) : 0;

        if (!options.Quick)
        {
            hl.SustainableSpending80 = Money.Round(SustainableSpending(planProfile, accounts, today, 0.80, cmp, options.Seed, historicalHeadline), -2);
            hl.SustainableSpending90 = Money.Round(SustainableSpending(planProfile, accounts, today, 0.90, cmp, options.Seed, historicalHeadline), -2);
            hl.EarliestRetireAge = EarliestRetirement(planProfile, accounts, today, cmp, options.Seed, historicalHeadline);
        }
        hl.CanRetireAnswer = CanRetire(hl, p);

        res.Buckets = BucketTotals(h);
        res.SocialSecurity = SocialSecurityGrid(planProfile, accounts, today, h);
        res.SsDecision = Claiming.Analyze(planProfile, accounts, today, h, baseRun, head.Success, cmp, options.Seed, historicalHeadline, res.SocialSecurity);
        (res.Withdrawal, res.WithdrawalRecommended) = CompareWithdrawal(planProfile, accounts, today, cmp, options.Seed, historicalHeadline);
        res.Guardrails = CompareGuardrails(planProfile, accounts, today, cmp * 2, options.Seed, historicalHeadline);
        res.Stress = StressTests(planProfile, accounts, today, h, cmp, options.Seed, head.Success, historicalHeadline);
        // The whole year's RMD (in the first year the projection only carries the rest of the year).
        res.Rmds = baseRun.Rows!.Where(r => r.RmdFull > 0).Take(30).Select(r => new RmdOut
        {
            Year = r.Year, Age = r.Ages[0], Amount = Math.Round((r.RmdFull - r.QcdFull) / r.Index), Qcd = Math.Round(r.QcdFull / r.Index),
        }).ToList();
        res.Rolling = RollingFor(h, head.Success);

        Advisor.Analyze(res, p, planProfile, accounts, today, h, baseRun, cmp, options.Seed);
        res.ThisYear = ThisYearFor(res, h, baseRun.Rows!, today);
        res.Assumptions = AssumptionsOutFrom(p, h);
        res.Accuracy = Accuracy.Compute(p, planProfile, accounts, today, h, head.Success, options.Quick ? 0 : Math.Min(cmp, 600), options.Seed, historicalHeadline);
        if (!options.Quick)
        {
            var swTrack = Stopwatch.StartNew();
            res.OnTrack = OnTrack.Solve(res, p, planProfile, accounts, today, h, Math.Min(cmp, OnTrack.SolverPaths), options.Seed, historicalHeadline);
            res.OnTrackSeconds = Math.Round(swTrack.Elapsed.TotalSeconds, 2);
        }
        res.Seconds = Math.Round(sw.Elapsed.TotalSeconds, 2);
        return res;
    }

    /// <summary>
    /// A what-if: runs the current plan and the changed one on the same random paths (so the difference is the change,
    /// not noise) and returns the changed plan's key figures with the deltas. About a second on the kiosk.
    /// </summary>
    public static ScenarioResult WhatIf(RetirementProfile profile, IReadOnlyList<AccountBalance> accounts, DateOnly today, ScenarioChanges changes, int paths = 2000, ulong seed = MonteCarlo.DefaultSeed)
    {
        var p = profile.Clone();
        p.Normalize();
        var hist = p.Assumptions.Model == "historical";
        RetirementProfile Plan(RetirementProfile x)
        {
            if (x.Strategy.RothConversion != "auto") return x;
            var y = x.Clone();
            ApplyRoth(y, CompareRothQuick(x, accounts, today));
            return y;
        }
        var basePlan = Plan(p);
        var ov = new Overrides();
        var changed = Plan(changes.Apply(p, ov, today.Year));
        var hb = Household.Compile(basePlan, accounts, today);
        var hc = Household.Compile(changed, accounts, today, ov);
        var rb = Projection.Run(hb, MonteCarlo.Expected(hb), record: true);
        var rc = Projection.Run(hc, MonteCarlo.Expected(hc), record: true);
        var mb = MonteCarlo.Run(hb, paths, hist, seed, bands: false);
        var mc = MonteCarlo.Run(hc, paths, hist, seed, bands: true);
        var sb = SustainableSpending(basePlan, accounts, today, 0.80, Math.Min(paths, 600), seed, hist);
        var sc = SustainableSpending(changed, accounts, today, 0.80, Math.Min(paths, 600), seed, hist, ov);
        double ThisYearTax(PathResult r) => r.Rows!.FirstOrDefault(y => y.Year == today.Year) is { } y ? y.TotalTax : 0;
        var res = new ScenarioResult
        {
            Description = changes.Describe(),
            Success = Math.Round(mc.Success, 3), SuccessDelta = Math.Round(mc.Success - mb.Success, 3),
            SustainableSpending = Money.Round(sc, -2), SustainableDelta = Money.Round(sc - sb, -2),
            LifetimeTax = Math.Round(rc.LifetimeTaxReal), LifetimeTaxDelta = Math.Round(rc.LifetimeTaxReal - rb.LifetimeTaxReal),
            LifetimeIrmaaDelta = Math.Round(rc.LifetimeIrmaaReal - rb.LifetimeIrmaaReal),
            Legacy = Math.Round(rc.LegacyAfterTaxReal), LegacyDelta = Math.Round(rc.LegacyAfterTaxReal - rb.LegacyAfterTaxReal),
            RuinAge = rc.Success ? null : rc.RuinAge,
            ThisYearTaxDelta = Math.Round(ThisYearTax(rc) - ThisYearTax(rb)),
            Years = rc.Rows!.Select(YearOutFrom).ToList(),
            FanP10 = R0(mc.P10), FanP50 = R0(mc.P50), FanP90 = R0(mc.P90),
        };
        if (changes.ConvertThisYear is { } conv && conv > 0) res.Notes.Add($"Converting {Advisor.M(conv)} this year adds about {Advisor.M(res.ThisYearTaxDelta)} to this year's tax.");
        if (changes.RetireAge is { } ra && ra < p.Primary.RetireAge) res.Notes.Add("Retiring earlier also means more years of pre-Medicare health coverage before 65.");
        if (changes.SsAge is { } sa && sa < SocialSecurity.FraMonths(hb.BirthYear[0]) / 12.0 && p.Primary.RetireAge > sa) res.Notes.Add("Claiming before full retirement age while still working triggers the earnings test (benefits withheld above the limit).");
        res.MedianEndWealth = Math.Round(mc.MedianEndReal);
        res.MedianEndDelta = Math.Round(mc.MedianEndReal - mb.MedianEndReal);
        res.Notes.AddRange(ov.Notes);
        if (hc.Disabled(0) || hc.Disabled(1))
        {
            res.Disability = DisabilitySummary(p, changed, hb, hc, rb.Rows!, rc.Rows!, today);
            res.Notes.Add("Disability assumes SSA approves the claim and the work-credit test is met; family maximum and child benefits aren't modeled, and SSDI's offset against any workers' comp isn't either.");
            if (res.SuccessDelta > 0)
                res.Notes.Add("Success goes up here because SSDI starts years before the planned claiming age at the full benefit and Medicare replaces pre-65 cover early. It doesn't count the extra costs a disability usually brings (care, equipment, home changes, a spouse working less): add them as spending, or try Care at home too.");
        }
        if (changes.HomeCare is { } care && hc.Care.Count > 0)
        {
            res.HomeCare = HomeCareSummary(care, hc, rc.Rows!, today);
            res.Notes.Add("Care costs aren't deducted as medical expenses here (the plan doesn't model the medical deduction over 7.5% of AGI), so the tax side is a little pessimistic.");
        }
        return res;
    }

    /// <summary>The disability what-if's figures from the base and changed expected paths (today's dollars).</summary>
    internal static DisabilityOut DisabilitySummary(RetirementProfile p, RetirementProfile changed, Household hb, Household hc, List<YearRow> rb, List<YearRow> rc, DateOnly today)
    {
        var d = new DisabilityOut();
        var people = new[] { p.Primary, p.Married ? p.Spouse : null };
        int? firstOnset = null;
        var lastRetire = 0;
        for (var i = 0; i < 2; i++)
        {
            if (!hc.Disabled(i) || people[i] is not { } x) continue;
            var birthDec = hc.BirthYear[i] + (hc.BirthMonth[i] - 1) / 12.0;
            var da = hc.DisabledAge[i];
            var fra = SocialSecurity.FraMonths(hc.BirthYear[i]);
            var ssdiStart = da + Household.SsdiWaitMonths / 12.0;
            var onsetYear = (int)Math.Floor(birthDec + da);
            firstOnset = Math.Min(firstOnset ?? int.MaxValue, onsetYear);
            lastRetire = Math.Max(lastRetire, hb.RetireYear(i));
            var res = SsInputs.DisabilityPia((i == 0 ? changed.Primary : changed.Spouse) ?? x, today, da);
            d.People.Add(new DisabledPersonOut
            {
                Name = string.IsNullOrWhiteSpace(x.Name) ? (i == 0 ? "You" : "Spouse") : x.Name,
                OnsetAge = Math.Round(da, 2), OnsetYear = onsetYear,
                SsdiStartAge = Math.Round(ssdiStart, 2), SsdiStartYear = (int)Math.Floor(birthDec + ssdiStart),
                SsdiMonthly = Math.Round(hc.Pia[i]), PlannedMonthly = Math.Round(hb.Pia[i] * SocialSecurity.OwnFactor(hb.BirthYear[i], (int)Math.Round(hb.ClaimAge[i] * 12))),
                PlannedClaimAge = hb.ClaimAge[i], FraAge = Math.Round(fra / 12.0, 2),
                MedicareStartAge = Math.Round(hc.MedicareStartAge[i], 2), MedicareStartYear = (int)Math.Floor(birthDec + hc.MedicareStartAge[i]),
                PlannedRetireAge = hb.RetireAge[i], PiaNote = res.Notes.LastOrDefault() ?? "",
            });
        }
        double Sum(List<YearRow> rows, Func<YearRow, double> f, Func<YearRow, bool>? when = null) => rows.Where(r => when is null || when(r)).Sum(r => f(r) / r.Index);
        bool Window(YearRow r) => r.Year >= (firstOnset ?? int.MaxValue) && r.Year <= lastRetire;
        double Income(YearRow r) => r.Wages + r.Business + r.SsPrimary + r.SsSpouse + r.Pensions;
        d.IncomeGap = Math.Round(Sum(rb, Income, Window) - Sum(rc, Income, Window));
        d.PayLost = Math.Round(Sum(rb, r => r.Wages + r.Business) - Sum(rc, r => r.Wages + r.Business));
        d.ContributionsLost = Math.Round(Sum(rb, r => r.Contributions) - Sum(rc, r => r.Contributions));
        d.LifetimeSsDelta = Math.Round(Sum(rc, r => r.SsPrimary + r.SsSpouse) - Sum(rb, r => r.SsPrimary + r.SsSpouse));
        d.HealthcareDelta = Math.Round(Sum(rc, r => r.Healthcare) - Sum(rb, r => r.Healthcare));
        return d;
    }

    /// <summary>The home-care what-if's figures from the changed expected path (today's dollars).</summary>
    internal static HomeCareOut HomeCareSummary(HomeCareChange c, Household hc, List<YearRow> rows, DateOnly today)
    {
        var care = rows.Where(r => r.CareCost > 0).ToList();
        var total = care.Sum(r => r.CareCost / r.Index);
        var policy = care.Sum(r => r.CarePolicy / r.Index);
        // Years of care received, counted per person (a couple both in care counts two); a death ends it.
        var careYears = 0.0;
        foreach (var r in rows)
            for (var p = 0; p < r.Alive.Length; p++)
                if (r.Alive[p] && hc.Care.Any(e => e.Person == p && r.Ages[p] >= e.Age && r.Ages[p] < e.Age + e.Years)) careYears += r.Fraction;
        var worst = care.Count > 0 ? care.MaxBy(r => (r.CareCost - r.CarePolicy) / r.Index) : null;
        return new HomeCareOut
        {
            HourlyRate = Math.Round(c.HourlyCost ?? HomeCareChange.DefaultHourly(today.Year), 2), DefaultRate = c.HourlyCost is null,
            RateSource = c.HourlyCost is null ? HomeCareChange.DefaultSource : "as entered",
            HoursPerWeek = c.Hours, AnnualCost = Money.Round(c.Annual(today.Year), -2),
            TotalCost = Money.Round(total, -2), PolicyPaid = Money.Round(policy, -2), OutOfPocket = Money.Round(total - policy, -2),
            HomeMods = Math.Round(c.HomeMods ?? 0), CareYears = Math.Round(careYears, 1),
            YearsCoveredByPolicy = total > 0 ? Math.Round(careYears * policy / total, 1) : 0, PolicyDaily = Math.Round(hc.LtcPolicyAnnual / 365),
            WorstYear = worst is null ? 0 : Money.Round((worst.CareCost - worst.CarePolicy) / worst.Index, -2), WorstYearYear = worst?.Year ?? 0,
        };
    }

    /// <summary>The best Roth strategy by deterministic after-tax legacy only (fast, for what-ifs).</summary>
    internal static string CompareRothQuick(RetirementProfile p, IReadOnlyList<AccountBalance> accounts, DateOnly today)
    {
        var best = ("none", double.MinValue);
        double none = 0;
        foreach (var (id, _) in RothOptions)
        {
            var x = p.Clone(); ApplyRoth(x, id);
            var hh = Household.Compile(x, accounts, today);
            var legacy = Projection.Run(hh, MonteCarlo.Expected(hh)).LegacyAfterTaxReal;
            if (id == "none") none = legacy;
            if (legacy > best.Item2) best = (id, legacy);
        }
        return best.Item2 - none >= 5000 ? best.Item1 : "none";
    }

    // ---- Pieces ----

    /// <summary>Inputs the plan had to fill with assumptions, shown with the headline instead of silently defaulting.</summary>
    public static List<string> DataWarnings(RetirementProfile raw, RetirementProfile p, IReadOnlyList<AccountBalance> accounts, Household h, DateOnly today)
    {
        var w = new List<string>();
        var people = new[] { (p.Primary, raw.Primary, 0), (p.Married ? p.Spouse : null, raw.Spouse, 1) };
        foreach (var (x, r, i) in people)
        {
            if (x is null) continue;
            var who = i == 0 ? "Your" : (string.IsNullOrWhiteSpace(x.Name) ? "Your spouse's" : x.Name + "'s");
            if (r?.BirthDate is null) w.Add($"{who} birth date is missing; the plan assumes age {today.Year - h.BirthYear[i]} (born January {h.BirthYear[i]}). Every date in the plan depends on it.");
            var src = SsInputs.Resolve(x, today);
            if (src.Source == PiaSources.Estimate)
                w.Add(x.Wages + x.BusinessIncome > 0
                    ? $"{who} Social Security benefit is a rough estimate (about ${Math.Round(h.Pia[i]):N0}/month at full retirement age from current wages, as if they'd been earned for 35 years). Enter the amounts from the my Social Security statement (ssa.gov/myaccount) or import it."
                    : $"{who} Social Security benefit is assumed to be a typical ${Math.Round(h.Pia[i]):N0}/month at full retirement age (no statement or pay entered). Enter the amounts from the my Social Security statement (ssa.gov/myaccount) or import it.");
            else if (src.Source == PiaSources.None && !x.NoSocialSecurity)
                w.Add($"{who} Social Security benefit isn't entered and there are no earnings to estimate it from, so {(h.Married ? "only a spousal benefit is" : "no benefit is")} counted. Enter the figures from the my Social Security statement, or mark no Social Security.");
            foreach (var n in src.Notes.Where(n => n.Contains("don't quite agree") || n.Contains("earnings record works out"))) w.Add($"{who} Social Security: {n}");
        }
        var noBasis = accounts.Where(a => a.TaxType == TaxTypes.Taxable && a.CostBasis is null && a.Value > 1000).Select(a => a.Name).ToList();
        noBasis.AddRange(p.OutsideAssets.Where(o => o.Type == TaxTypes.Taxable && o.CostBasis is null && o.Value > 1000).Select(o => o.Name));
        if (noBasis.Count > 0)
            w.Add($"No cost basis for {string.Join(", ", noBasis.Take(4))}{(noBasis.Count > 4 ? $" and {noBasis.Count - 4} more" : "")}: the plan assumes no unrealized gains there, which understates capital-gains tax on withdrawals.");
        if (accounts.Count == 0 && p.OutsideAssets.Count == 0) w.Add("No accounts are linked or entered, so the plan has no savings to draw on.");
        var medicareSoon = Enumerable.Range(0, 2).Any(i => h.HasPerson[i] && today.Year + 1 - h.BirthYear[i] >= 65);
        if (medicareSoon && (double.IsNaN(h.PriorMagi[0]) || double.IsNaN(h.PriorMagi[1])))
            w.Add($"Medicare premiums for {today.Year} and {today.Year + 1} depend on your {today.Year - 2} and {today.Year - 1} tax returns (IRMAA); enter those years' MAGI so the surcharge isn't estimated.");
        return w;
    }

    private static RollingOut RollingFor(Household h, double headSuccess)
    {
        var runs = MonteCarlo.Rolling(h);
        var o = new RollingOut();
        if (runs.Count == 0) return o;
        o.Periods = runs.Count;
        o.Survived = runs.Count(r => r.Result.Success);
        o.SuccessRate = Math.Round(o.Survived / (double)o.Periods, 3);
        o.FirstStart = runs[0].Start; o.LastStart = runs[^1].Start;
        var fromT = Math.Max(0, h.PrimaryRetireYear - h.StartYear);
        o.HistoryYears = Math.Min(h.Years - fromT, Tables.History[^1].Year - o.LastStart + 1);
        o.Worst = runs.OrderBy(r => r.Result.Success ? 1 : 0).ThenBy(r => r.Result.Success ? r.Result.EndLiquidReal : r.Result.RuinYear)
            .Take(5).Select(r => new RollingPeriod { StartYear = r.Start, Survives = r.Result.Success, RuinAge = r.Result.Success ? null : r.Result.RuinAge, EndWealth = Math.Round(r.Result.EndLiquidReal) }).ToList();
        var later = h.Years - fromT > o.HistoryYears ? $" Each period uses at least {o.HistoryYears} years of actual history from your retirement; years after 2025 use the base-case returns." : "";
        o.Note = $"Retiring into each actual start year {o.FirstStart}–{o.LastStart}: {o.Survived} of {o.Periods} periods last.{later} These overlapping periods aren't independent, so read this as a stress view beside the {headSuccess:P0} simulated success, not a probability.";
        return o;
    }

    /// <summary>What has to happen by Dec 31, on the whole year's income.</summary>
    private static ThisYearOut ThisYearFor(PlanResult res, Household h, List<YearRow> rows, DateOnly today)
    {
        var o = new ThisYearOut { Year = today.Year, FractionLeft = Math.Round(h.FirstYearFraction, 4) };
        o.DaysLeft = (int)Math.Round(h.FirstYearFraction * (DateTime.IsLeapYear(today.Year) ? 366 : 365));
        var r = rows.FirstOrDefault(y => y.Year == today.Year);
        if (r is null) return o;
        o.RothConversion = Math.Round(r.Conversion / r.Index);
        o.ConversionTax = Math.Round(r.ConversionTax / r.Index);
        o.ConversionRate = r.Conversion > 1 ? Math.Round(r.ConversionTax / r.Conversion, 4) : 0;
        o.Rmd = Math.Round((r.RmdFull - r.QcdFull) / r.Index);
        o.Qcd = Math.Round(r.QcdFull / r.Index);
        o.TaxableIncome = Math.Round(r.TaxableIncome);
        o.Magi = Math.Round(r.Magi);
        o.Bracket = r.Bracket;
        o.GainHarvestRoom = res.GainHarvest.FirstOrDefault(g => g.Year == today.Year)?.Room ?? 0;
        if (r.Fed is { } f)
        {
            o.MarginalRate = Math.Round(Tax.MarginalRateOn(r.TaxIn, f, h.Co[0]), 4);
            // Premiums two years from now look back at this year's return.
            var t2 = Math.Min(h.Years - 1, 2);
            if (Enumerable.Range(0, 2).Any(i => h.HasPerson[i] && today.Year + 2 - h.BirthYear[i] >= 65))
            {
                var head = Tax.IrmaaHeadroom(h.Fed[t2], r.TaxIn.Joint, r.Magi);
                o.IrmaaHeadroom = double.IsInfinity(head) ? null : Math.Round(head);
            }
        }
        if (o.RothConversion > 0) o.Notes.Add($"Convert about ${o.RothConversion:N0} by Dec 31: it adds about ${o.ConversionTax:N0} of federal and state tax ({o.ConversionRate:P0} of the amount, counting Social Security taxation and deduction phase-outs).");
        if (o.Rmd + o.Qcd > 0) o.Notes.Add($"This year's required distribution is about ${o.Rmd + o.Qcd:N0} in all (whatever you've already taken counts); QCDs count toward it.");
        if (o.GainHarvestRoom >= 1000) o.Notes.Add($"About ${o.GainHarvestRoom:N0} of long-term gains can still be realized at no federal tax this year.");
        if (o.IrmaaHeadroom is { } ih && ih < 25000) o.Notes.Add($"Income is ${ih:N0} below the next Medicare IRMAA tier for {today.Year + 2} premiums; keep extra income (conversions, gains) under it.");
        o.Notes.Add("The projection's first year covers only the rest of this year; these figures use the whole year's income as estimated from your profile, so confirm against your actual year-to-date numbers.");
        return o;
    }

    internal static double[] R0(double[] a) => a.Select(x => Math.Round(x)).ToArray();

    internal static YearOut YearOutFrom(YearRow r)
    {
        double D(double v) => Math.Round(v / r.Index);
        return new YearOut
        {
            Year = r.Year, Ages = r.Ages, Alive = r.Alive, Wages = D(r.Wages), Business = D(r.Business), SsPrimary = D(r.SsPrimary), SsSpouse = D(r.SsSpouse),
            Pensions = D(r.Pensions), Rmd = D(r.Rmd - r.Qcd), Qcd = D(r.Qcd), WdTaxable = D(r.WdTaxable), WdPretax = D(r.WdPretax), WdRoth = D(r.WdRoth),
            WdHsa = D(r.WdHsa), WdCash = D(r.WdCash), Conversion = D(r.Conversion), Essential = D(r.Essential), Discretionary = D(r.Discretionary),
            Goals = D(r.Goals), Spending = D(r.Essential + r.Discretionary + r.Goals + r.Giving), Healthcare = D(r.Healthcare), Irmaa = D(r.Irmaa),
            Ltc = D(r.Ltc), Debt = D(r.Debt), Tax = D(r.TotalTax), FederalTax = D(r.FederalTax), StateTax = D(r.StateTax), PayrollTax = D(r.PayrollTax),
            Magi = Math.Round(r.Magi), TaxableIncome = Math.Round(r.TaxableIncome), Bracket = r.Bracket, IrmaaTier = r.IrmaaTier,
            EndTaxable = D(r.EndTaxable), EndPretax = D(r.EndPretax), EndRoth = D(r.EndRoth), EndHsa = D(r.EndHsa), EndCash = D(r.EndCash),
            EndTotal = D(r.EndLiquid), EndProperty = D(r.EndIlliquid), EndDebt = D(r.EndDebt), HomePurchase = D(r.HomePurchase),
            Shortfall = D(r.Shortfall), StockPct = Math.Round(r.StockShare * 100, 1),
        };
    }

    private static HouseholdInfo HouseholdOut(RetirementProfile p, Household h, DateOnly today)
    {
        var info = new HouseholdInfo { Married = h.Married, StartYear = h.StartYear, EndYear = h.StartYear + h.Years - 1, RetireYear = h.PrimaryRetireYear, State = p.State };
        var people = new[] { p.Primary, p.Married ? p.Spouse : null };
        for (var i = 0; i < 2; i++)
        {
            if (people[i] is not { } x) continue;
            info.People.Add(new PersonInfo
            {
                Name = string.IsNullOrWhiteSpace(x.Name) ? (i == 0 ? "You" : "Spouse") : x.Name,
                Age = x.BirthDate is { } bd ? today.Year - bd.Year - (today < bd.AddYears(today.Year - bd.Year) ? 1 : 0) : 0,
                BirthYear = h.BirthYear[i], RetireAge = x.RetireAge, ClaimAge = x.SsClaimAge, LifeExpectancy = x.LifeExpectancy,
                RmdAge = h.RmdAge[i], FraAge = Math.Round(SocialSecurity.FraMonths(h.BirthYear[i]) / 12.0, 2), Pia = Math.Round(h.Pia[i]),
                PiaEstimated = SsInputs.Resolve(x, today).Source == PiaSources.Estimate,
                Working = x.Wages + x.BusinessIncome > 0 && today.Year - h.BirthYear[i] < x.RetireAge,
            });
        }
        return info;
    }

    private static (double Income, double Need, int Year) Guaranteed(List<YearRow> rows, Household h)
    {
        // The first year everyone is retired and every Social Security benefit has started.
        var lastClaim = Enumerable.Range(0, 2).Where(i => h.HasPerson[i] && h.Pia[i] > 0).Select(i => (int)Math.Ceiling(h.BirthYear[i] + h.ClaimAge[i]) + 1).DefaultIfEmpty(h.StartYear).Max();
        var year = Math.Max(h.LastRetireYear + 1, lastClaim);
        var r = rows.FirstOrDefault(x => x.Year >= year && x.Alive.All(a => a)) ?? rows.LastOrDefault(x => x.Wages + x.Business == 0) ?? rows[^1];
        var income = (r.SsPrimary + r.SsSpouse + r.Pensions) / r.Index;
        var need = (r.Essential + r.Healthcare + r.Debt) / r.Index;
        return (Math.Round(income), Math.Round(need), r.Year);
    }

    private static string CanRetire(Headline hl, RetirementProfile p)
    {
        var pct = (int)Math.Round(hl.Success * 100);
        var age = p.Primary.RetireAge.ToString("0.#");
        var earliest = hl.EarliestRetireAge is { } e ? $" The earliest age with at least 85% confidence is {e:0}." : "";
        return hl.Success >= 0.85 ? $"Yes. Retiring at {age} works in {pct}% of simulated futures.{earliest}"
             : hl.Success >= 0.70 ? $"Probably, with adjustments. Retiring at {age} works in {pct}% of futures; small changes (spending, claiming, working a little longer) would firm it up.{earliest}"
             : $"Not yet as planned. Retiring at {age} works in only {pct}% of futures.{earliest}";
    }

    private static List<BucketTotal> BucketTotals(Household h)
    {
        var list = new List<BucketTotal>
        {
            new() { Type = TaxTypes.PreTax, Label = "Pre-tax", Value = h.PreTax[0] + h.PreTax[1] },
            new() { Type = TaxTypes.Roth, Label = "Roth", Value = h.Roth[0] + h.Roth[1] },
            new() { Type = TaxTypes.Taxable, Label = "Taxable", Value = h.Taxable },
            new() { Type = TaxTypes.Hsa, Label = "HSA", Value = h.Hsa },
            new() { Type = TaxTypes.Cash, Label = "Cash", Value = h.Cash },
        };
        var total = list.Sum(b => b.Value);
        foreach (var b in list) { b.Value = Math.Round(b.Value); b.Pct = total > 0 ? Math.Round(b.Value / total * 100, 1) : 0; }
        return list;
    }

    /// <summary>Spending (essential + discretionary, scaled together) that succeeds at <paramref name="target"/>.</summary>
    public static double SustainableSpending(RetirementProfile p, IReadOnlyList<AccountBalance> accounts, DateOnly today, double target, int paths, ulong seed, bool historical, Overrides? ov = null)
    {
        var baseSpend = p.EssentialSpending + p.DiscretionarySpending;
        if (baseSpend <= 0) return 0;
        double lo = 0.2, hi = 3.0;
        double Success(double m)
        {
            var x = p.Clone();
            x.EssentialSpending *= m; x.DiscretionarySpending *= m;
            return MonteCarlo.SuccessRate(Household.Compile(x, accounts, today, ov), paths, historical, seed);
        }
        if (Success(hi) >= target) return baseSpend * hi;
        if (Success(lo) < target) return baseSpend * lo;
        for (var i = 0; i < 9; i++)
        {
            var mid = (lo + hi) / 2;
            if (Success(mid) >= target) lo = mid; else hi = mid;
        }
        return baseSpend * lo;
    }

    /// <summary>The primary's earliest whole retirement age (spouse shifted by the same amount) with ≥ 85% success.</summary>
    public static double? EarliestRetirement(RetirementProfile p, IReadOnlyList<AccountBalance> accounts, DateOnly today, int paths, ulong seed, bool historical)
    {
        if (p.Primary.BirthDate is not { } bd) return null;
        var age = today.Year - bd.Year;
        var first = Math.Max(age, 50);
        double Success(int retire)
        {
            var x = p.Clone();
            var delta = retire - x.Primary.RetireAge;
            x.Primary.RetireAge = retire;
            if (x.Spouse is not null) x.Spouse.RetireAge = Math.Clamp(x.Spouse.RetireAge + delta, 40, 80);
            return MonteCarlo.SuccessRate(Household.Compile(x, accounts, today), paths, historical, seed);
        }
        if (first > 75) return null;
        if (Success(first) >= TargetSuccess) return first;
        if (Success(75) < TargetSuccess) return null;
        int lo = first, hi = 75; // lo fails, hi succeeds
        while (hi - lo > 1)
        {
            var mid = (lo + hi) / 2;
            if (Success(mid) >= TargetSuccess) hi = mid; else lo = mid;
        }
        return hi;
    }

    // ---- Social Security grid ----

    private static SsAnalysis SocialSecurityGrid(RetirementProfile p, IReadOnlyList<AccountBalance> accounts, DateOnly today, Household h)
    {
        var a = new SsAnalysis { CurrentPrimary = p.Primary.SsClaimAge, CurrentSpouse = p.Married ? p.Spouse!.SsClaimAge : 0 };
        var ages = Enumerable.Range(62, 9).Select(x => (double)x).ToArray();
        var spouseAges = p.Married ? ages : [0];
        var current = Projection.Run(Household.Compile(p, accounts, today), MonteCarlo.Expected(h));
        foreach (var s1 in ages)
            foreach (var s2 in spouseAges)
            {
                var x = p.Clone();
                x.Primary.SsClaimAge = s1;
                if (x.Spouse is not null && p.Married) x.Spouse.SsClaimAge = s2;
                var hh = Household.Compile(x, accounts, today);
                var r = Projection.Run(hh, MonteCarlo.Expected(hh));
                a.Grid.Add(new SsOption
                {
                    PrimaryAge = s1, SpouseAge = s2, LifetimeBenefits = Math.Round(r.LifetimeSsReal), LifetimeTax = Math.Round(r.LifetimeTaxReal),
                    Legacy = Math.Round(r.LegacyAfterTaxReal), LegacyDelta = Math.Round(r.LegacyAfterTaxReal - current.LegacyAfterTaxReal),
                });
            }
        var best = a.Grid.MaxBy(g => g.Legacy)!;
        a.BestPrimary = best.PrimaryAge; a.BestSpouse = best.SpouseAge; a.BestGain = Math.Max(0, best.LegacyDelta);

        // Cumulative benefit curves for the primary (break-even view), today's dollars, ignoring taxes and growth.
        foreach (var claim in new[] { 62.0, Math.Round(SocialSecurity.FraMonths(h.BirthYear[0]) / 12.0, 2), 70.0 }.Distinct())
        {
            var monthly = h.Pia[0] * SocialSecurity.OwnFactor(h.BirthYear[0], (int)Math.Round(claim * 12));
            var agesC = Enumerable.Range(62, 39).ToArray();
            double cum = 0;
            var cumul = agesC.Select(ag => { if (ag >= claim) cum += monthly * 12 * Math.Clamp(ag + 1 - claim, 0, 1); return Math.Round(cum); }).ToArray();
            a.Curves.Add(new SsCurve { Label = claim >= 70 ? "70" : claim <= 62 ? "62" : $"FRA {claim:0.#}", ClaimAge = claim, Monthly = Math.Round(monthly), Ages = agesC, Cumulative = cumul });
        }
        if (h.Married) a.Notes.Add("The higher earner's claiming age also sets the survivor benefit: delaying it protects whoever lives longer.");
        if (SsInputs.Resolve(p.Primary, today).Source == PiaSources.Estimate) a.Notes.Add("Your benefit is estimated from current earnings; enter the figure at full retirement age from your my Social Security statement for a precise answer.");
        a.Notes.Add("Ranked by what's left after taxes at the end of the plan (today's dollars), so it accounts for taxes, portfolio drawdown and survivor benefits, at your life expectancy.");
        return a;
    }

    // ---- Roth conversions ----

    private static readonly (string Id, string Name)[] RothOptions =
    [
        ("none", "No conversions"), ("bracket12", "Fill the 12% bracket"), ("bracket22", "Fill the 22% bracket"),
        ("bracket24", "Fill the 24% bracket"), ("irmaa0", "22% bracket, stay under IRMAA"), ("irmaa1", "24% bracket, up to IRMAA tier 1"),
        ("bracket22rmd", "Fill the 22% bracket until RMDs"), ("bracket24rmd", "Fill the 24% bracket until RMDs"),
    ];

    internal static void ApplyRoth(RetirementProfile x, string id)
    {
        x.Strategy.ConversionEnd = id.EndsWith("rmd", StringComparison.Ordinal) ? "rmd" : "life";
        switch (id)
        {
            case "none": x.Strategy.RothConversion = "none"; break;
            case "bracket12": x.Strategy.RothConversion = "bracket"; x.Strategy.ConversionBracket = 0.12; break;
            case "bracket22": x.Strategy.RothConversion = "bracket"; x.Strategy.ConversionBracket = 0.22; break;
            case "bracket24": x.Strategy.RothConversion = "bracket"; x.Strategy.ConversionBracket = 0.24; break;
            case "irmaa0": x.Strategy.RothConversion = "irmaa"; x.Strategy.ConversionBracket = 0.22; x.Strategy.IrmaaMaxTier = 0; break;
            case "irmaa1": x.Strategy.RothConversion = "irmaa"; x.Strategy.ConversionBracket = 0.24; x.Strategy.IrmaaMaxTier = 1; break;
            case "bracket22rmd": x.Strategy.RothConversion = "bracket"; x.Strategy.ConversionBracket = 0.22; break;
            case "bracket24rmd": x.Strategy.RothConversion = "bracket"; x.Strategy.ConversionBracket = 0.24; break;
        }
    }

    private static RothAnalysis CompareRoth(RetirementProfile p, IReadOnlyList<AccountBalance> accounts, DateOnly today, int paths, ulong seed, bool historical)
    {
        var a = new RothAnalysis();
        var runs = new List<(string Id, PathResult Run, Household H)>();
        foreach (var (id, name) in RothOptions)
        {
            var x = p.Clone();
            ApplyRoth(x, id);
            var hh = Household.Compile(x, accounts, today);
            var r = Projection.Run(hh, MonteCarlo.Expected(hh), record: true);
            runs.Add((id, r, hh));
            a.Strategies.Add(new RothStrategyOut
            {
                Id = id, Name = name, TotalConverted = Math.Round(r.Rows!.Sum(y => y.Conversion / y.Index)), LifetimeTax = Math.Round(r.LifetimeTaxReal),
                LifetimeIrmaa = Math.Round(r.LifetimeIrmaaReal), HeirsTax = Math.Round(r.HeirsTaxReal), Legacy = Math.Round(r.LegacyAfterTaxReal),
                Success = Math.Round(MonteCarlo.SuccessRate(hh, paths / 2, historical, seed), 3),
            });
        }
        var none = a.Strategies[0];
        foreach (var s in a.Strategies) s.LegacyDelta = Math.Round(s.Legacy - none.Legacy);
        // Best after-tax legacy, but don't trade away more than 2 points of success for it.
        var maxSuccess = a.Strategies.Max(s => s.Success);
        var best = a.Strategies.Where(s => s.Success >= maxSuccess - 0.02).MaxBy(s => s.Legacy)!;
        // A conversion strategy must beat doing nothing by a meaningful amount.
        if (best.Id != "none" && best.LegacyDelta < 5000) best = none;
        a.Recommended = best.Id;
        var chosen = runs.First(r => r.Id == best.Id);
        a.Plan = chosen.Run.Rows!.Where(y => y.Conversion > 1).Select(y => new RothYear
        {
            Year = y.Year, Age = y.Ages[0], Amount = Math.Round(y.Conversion / y.Index), Bracket = y.Bracket, IrmaaTier = y.IrmaaTier,
            Tax = Math.Round(EstimateConversionTax(y) / y.Index), Rate = y.Conversion > 1 ? Math.Round(y.ConversionTax / y.Conversion, 4) : 0, Magi = Math.Round(y.Magi),
        }).ToList();
        var thisYear = a.Plan.FirstOrDefault(y => y.Year == today.Year);
        a.ThisYearAmount = thisYear?.Amount ?? 0;
        a.ThisYearTax = thisYear?.Tax ?? 0;
        a.ThisYearRate = thisYear?.Rate ?? 0;
        if (a.Plan.Count > 0) a.Window = $"{a.Plan[0].Year}–{a.Plan[^1].Year}";
        return a;
    }

    /// <summary>The tax a year's conversion adds: federal + state tax with it minus without it, from the full calculation
    /// (so Social Security taxation, the senior-deduction phase-out, gains pushed out of the 0% band and NIIT count).</summary>
    internal static double EstimateConversionTax(YearRow y) => Math.Max(0, y.ConversionTax);

    // ---- Withdrawal order ----

    private static (List<StrategyOut>, string) CompareWithdrawal(RetirementProfile p, IReadOnlyList<AccountBalance> accounts, DateOnly today, int paths, ulong seed, bool historical)
    {
        var list = new List<StrategyOut>();
        foreach (var (id, name) in new[] { ("conventional", "Taxable, then pre-tax, then Roth"), ("proportional", "Proportional from every account"), ("bracket", "Fill the low bracket from pre-tax first") })
        {
            var x = p.Clone();
            x.Strategy.Withdrawal = id;
            var hh = Household.Compile(x, accounts, today);
            var r = Projection.Run(hh, MonteCarlo.Expected(hh));
            list.Add(new StrategyOut
            {
                Id = id, Name = name, LifetimeTax = Math.Round(r.LifetimeTaxReal), Legacy = Math.Round(r.LegacyAfterTaxReal),
                Success = Math.Round(MonteCarlo.SuccessRate(hh, paths / 2, historical, seed), 3),
            });
        }
        var baseline = list[0].Legacy;
        foreach (var s in list) s.LegacyDelta = Math.Round(s.Legacy - baseline);
        var maxS = list.Max(s => s.Success);
        return (list, list.Where(s => s.Success >= maxS - 0.02).MaxBy(s => s.Legacy)!.Id);
    }

    private static GuardrailsOut CompareGuardrails(RetirementProfile p, IReadOnlyList<AccountBalance> accounts, DateOnly today, int paths, ulong seed, bool historical)
    {
        var f = p.Clone(); f.Strategy.Guardrails = false;
        var g = p.Clone(); g.Strategy.Guardrails = true;
        var mf = MonteCarlo.Run(Household.Compile(f, accounts, today), paths, historical, seed, bands: false);
        var mg = MonteCarlo.Run(Household.Compile(g, accounts, today), paths, historical, seed, bands: false);
        return new GuardrailsOut
        {
            FixedSuccess = Math.Round(mf.Success, 3), GuardrailsSuccess = Math.Round(mg.Success, 3),
            WorstCutPct = Math.Round((1 - mg.MinSpendingP10) * 100, 1),
            MedianSpendingFixed = Money.Round(mf.MedianAvgSpendingReal, -2), MedianSpendingGuardrails = Money.Round(mg.MedianAvgSpendingReal, -2),
            Rule = "Guyton-Klinger guardrails on discretionary spending: if the withdrawal rate climbs 20% above where it started, cut discretionary spending 10% (not in the last 15 years); if it falls 20% below, raise it 10%; skip the inflation raise after a losing year.",
        };
    }

    // ---- Stress tests ----

    private static List<StressOut> StressTests(RetirementProfile p, IReadOnlyList<AccountBalance> accounts, DateOnly today, Household h, int paths, ulong seed, double baseSuccess, bool historical)
    {
        var list = new List<StressOut>();
        void Det(string id, string name, string desc, int histYear)
        {
            var r = Projection.Run(h, MonteCarlo.HistoricalFromRetirement(h, histYear));
            list.Add(new StressOut { Id = id, Name = name, Description = desc, Success = r.Success ? 1 : 0, RuinAge = r.Success ? null : r.RuinAge, Survives = r.Success, EndWealth = Math.Round(r.EndLiquidReal) });
        }
        Det("hist1929", "Retire into 1929", "The Great Depression sequence from your retirement year.", 1929);
        Det("hist1966", "Retire into 1966", "Stagnant markets and rising inflation (the classic worst case for the 4% rule).", 1966);
        Det("hist1973", "Retire into 1973", "The 1973-74 crash with double-digit inflation.", 1973);
        Det("hist2000", "Retire into 2000", "The dot-com crash followed by 2008.", 2000);
        Det("hist2008", "Retire into 2008", "The financial crisis in year one.", 2008);

        void Mc(string id, string name, string desc, Func<RetirementProfile, RetirementProfile>? change = null, Overrides? ov = null, Action<Household, ReturnPath>? shock = null)
        {
            var x = change?.Invoke(p.Clone()) ?? p;
            var hh = Household.Compile(x, accounts, today, ov);
            var det = MonteCarlo.Expected(hh);
            shock?.Invoke(hh, det);
            var r = Projection.Run(hh, det);
            double success;
            if (shock is null) success = MonteCarlo.SuccessRate(hh, paths, historical, seed);
            else success = ShockedSuccess(hh, paths, seed, shock);
            list.Add(new StressOut
            {
                Id = id, Name = name, Description = desc, Success = Math.Round(success, 3), SuccessDelta = Math.Round(success - baseSuccess, 3),
                RuinAge = r.Success ? null : r.RuinAge, Survives = r.Success, EndWealth = Math.Round(r.EndLiquidReal),
            });
        }
        var retireT = Math.Max(0, h.PrimaryRetireYear - h.StartYear);
        Mc("crash", "Market crash in year one", "Stocks fall 35% in your first year of retirement, then normal markets.",
            shock: (hh, path) => { if (retireT < path.Years) { path.R[retireT * 4] = -0.35; path.R[retireT * 4 + 1] = -0.35; path.R[retireT * 4 + 2] = Math.Min(path.R[retireT * 4 + 2], 0.02); } });
        Mc("inflation", "Inflation shock", "Inflation runs 7% a year for the first five years of retirement.",
            shock: (hh, path) => { for (var t = retireT; t < Math.Min(path.Years, retireT + 5); t++) path.Inflation[t] = 0.07; });
        Mc("healthcare", "Healthcare shock", "Healthcare costs 50% higher than assumed, rising 2 points a year faster.",
            ov: new Overrides { HealthcareFactor = 1.5, HealthcareInflationAdd = 0.02 });
        var ltc = Tables.ColoradoLtc;
        var ltcAnnual = ltc.NursingPrivate * Math.Pow(1.03, Math.Max(0, today.Year - ltc.Year));
        Mc("ltc", "Long-term care at 85", $"Three years of nursing-home care at Colorado's median private-room cost (about ${ltcAnnual / 1000:0}k a year in today's dollars) starting at 85.",
            ov: new Overrides { Ltc = (0, 85, 3, ltcAnnual) });
        var homeCare = new HomeCareChange { Person = 0, StartAge = 82, Years = 4 };
        var homeOv = new Overrides();
        homeCare.Apply(p, homeOv, today.Year);
        if (homeOv.Care.Count > 0)
            Mc("homecare", "Care at home (4 years from 82, 44 h/week)",
                $"A home health aide 44 hours a week for four years from 82 at Colorado's median rate (about ${homeCare.Annual(today.Year) / 1000:0}k a year in today's dollars), less any long-term-care policy.",
                ov: homeOv);
        Mc("longevity", "Live to 100", "Both of you live to 100.", ov: new Overrides { PlanToAge = 100 });
        if (h.Married)
        {
            var early = 75;
            Mc("death1", $"{Name(p.Primary, "You")} die at {early}", "The survivor files single (higher brackets), keeps the larger Social Security benefit, and spends less.",
                ov: new Overrides { DeathAge = [early, null] });
            Mc("death2", $"{Name(p.Spouse!, "Spouse")} dies at {early}", "The survivor files single (higher brackets), keeps the larger Social Security benefit, and spends less.",
                ov: new Overrides { DeathAge = [null, early] });
        }
        Mc("lowreturns", "Returns 2 points lower", "Every asset class returns 2 percentage points less a year than assumed.",
            change: x => { x.Assumptions.ReturnAdjust -= 0.02; return x; });
        return list;
    }

    private static string Name(PersonProfile x, string fallback) => string.IsNullOrWhiteSpace(x.Name) ? fallback : x.Name;

    private static double ShockedSuccess(Household h, int paths, ulong seed, Action<Household, ReturnPath> shock)
    {
        var chol = MonteCarlo.Cholesky(h.Corr);
        var ok = 0;
        var lockObj = new object();
        Parallel.For(0, paths, () => (new ReturnPath(h.Years), 0), (i, _, st) =>
        {
            var rng = new Rng(seed + (ulong)i * 0x9E3779B97F4A7C15UL);
            MonteCarlo.Parametric(h, ref rng, st.Item1, chol);
            shock(h, st.Item1);
            if (Projection.Run(h, st.Item1).Success) st.Item2++;
            return st;
        }, st => { lock (lockObj) ok += st.Item2; });
        return ok / (double)paths;
    }

    private static AssumptionsOut AssumptionsOutFrom(RetirementProfile p, Household h)
    {
        var mkt = Tables.Market;
        var a = new AssumptionsOut
        {
            Inflation = h.InflMean, HealthcareInflation = h.HealthInfl, ReturnAdjust = h.ReturnAdjust, HeirsTaxRate = h.HeirsRate,
            TablesYear = Tables.LatestFederalYear, HomeCareHourly = Math.Round(HomeCareChange.DefaultHourly(h.StartYear), 2),
            Classes = Enumerable.Range(0, 4).Select(k => new ClassOut { Id = mkt.Classes[k].Id, Name = mkt.Classes[k].Name, Mean = Math.Round(h.Mean[k], 4), Vol = h.Vol[k] }).ToList(),
        };
        var fed = Tables.Federal(Tables.LatestFederalYear);
        foreach (var (k, v) in fed.Sources) a.Sources.Add(new SourceOut { Name = k, Url = v.Split(' ')[0] });
        a.Sources.Add(new SourceOut { Name = "colorado", Url = "https://tax.colorado.gov/individual-income-tax-guide" });
        a.Sources.Add(new SourceOut { Name = "rmd", Url = "https://www.irs.gov/publications/p590b" });
        a.Sources.Add(new SourceOut { Name = "history", Url = "https://pages.stern.nyu.edu/~adamodar/New_Home_Page/datafile/histretSP.html" });
        a.Sources.Add(new SourceOut { Name = "ltc", Url = "https://assets.carescout.com/x/8fcb50422f/282102.pdf" });
        a.Notes.Add($"Tax tables through {Tables.LatestFederalYear} are the published figures; later years are indexed at {h.InflMean * 100:0.#}% inflation (NIIT, Social Security taxation thresholds and the top IRMAA tier aren't indexed by law).");
        a.Notes.Add("Colorado's graduated rates from 2027 (Amendment 87) are used as reported; check once the result is certified.");
        a.Notes.Add("Base-case projections use each asset class's median (geometric) return; Monte Carlo varies returns and inflation around these assumptions.");
        a.Notes.Add("Later years' tax brackets, deductions and IRMAA tiers are indexed by each simulated future's own inflation (CPI), not the average.");
        a.Notes.Add("The Social Security earnings test withholds benefits claimed before full retirement age while working ($1 per $2 over the limit, $1 per $3 in the FRA year, family benefits included); the withheld months raise the benefit at FRA.");
        a.Notes.Add("The first projection year is the rest of this calendar year (flows prorated); tax for it is figured on the whole year.");
        a.Notes.Add("The historical model is a stationary block bootstrap of 1928-2025 (blocks of about 7 actual consecutive years, never wrapping 2025 into 1928); the rolling-periods view shows every actual start year separately.");
        a.Notes.Add("At the first death, half of jointly held taxable accounts and property gets a stepped-up basis; the HSA pays only qualified costs (not individual-market premiums before 65 except COBRA, nor Medigap).");
        return a;
    }
}
