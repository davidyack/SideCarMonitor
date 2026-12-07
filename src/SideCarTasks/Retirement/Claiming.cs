namespace SideCarTasks.Retirement;

// ---- Output (serialized camelCase in PlanResult.SsDecision; [Total] fields are masked by the apps) ----

/// <summary>The Social Security claiming decision: benefits by age, break-evens, the longevity lens, the plan impact of
/// each claiming choice, spousal and survivor outcomes, the earnings test, and an opinionated recommendation.</summary>
public sealed class SsDecision
{
    public bool Available { get; set; }
    /// <summary>One line: the call for the household.</summary>
    public string Headline { get; set; } = "";
    public List<SsPersonDecision> People { get; set; } = [];
    public SsCoupleOut? Couple { get; set; }
    /// <summary>Full projection + Monte Carlo per claiming choice (both spouses' grid when married).</summary>
    public List<SsPlanOption> PlanGrid { get; set; } = [];
    public int PlanPaths { get; set; }
    public string PlanNote { get; set; } = "";
    public SsAssumptionsOut Assumptions { get; set; } = new();
    public List<string> Notes { get; set; } = [];
}

public sealed class SsAssumptionsOut
{
    public double DiscountRate { get; set; }
    public double InvestReturn { get; set; }
    public double Inflation { get; set; }
    public string Mortality { get; set; } = Retirement.Mortality.Source;
    public string AfterTax { get; set; } = "";
}

public sealed class SsPersonDecision
{
    public int Index { get; set; }
    public string Name { get; set; } = "";
    public double Age { get; set; }
    public double FraAge { get; set; }
    public double Pia { get; set; }
    /// <summary>earnings, statement, entered, estimate, none (<see cref="PiaSources"/>).</summary>
    public string PiaSource { get; set; } = "";
    public string PiaSourceLabel { get; set; } = "";
    public List<string> PiaNotes { get; set; } = [];
    public double? StatementPia { get; set; }
    public double? EarningsPia { get; set; }
    /// <summary>No own work record: the benefit is the spousal one.</summary>
    public bool SpousalOnly { get; set; }
    public string Health { get; set; } = "average";
    public string Sex { get; set; } = "";
    /// <summary>Half of people this age, sex and health live past this age (the life table, not the plan's horizon).</summary>
    public double MedianLifespan { get; set; }
    public bool AlreadyClaimed { get; set; }
    public double PlannedAge { get; set; }
    public double EarliestAge { get; set; }
    public List<SsAgeRow> Table { get; set; } = [];
    public List<SsCumCurve> Curves { get; set; } = [];
    public List<SsBreakeven> Breakevens { get; set; } = [];
    public int[] DeathAges { get; set; } = [80, 85, 90, 95, 100];
    public List<SsLongevityRow> Longevity { get; set; } = [];
    /// <summary>Waiting for the recommended age beats the earliest claim if you live past this age (real dollars).</summary>
    public double? WaitWinsPast { get; set; }
    public double ChanceLivePastWaitWins { get; set; }
    /// <summary>Delaying to the recommended age beats claiming earliest unless real yields exceed this.</summary>
    public double? BreakevenRealYield { get; set; }
    public SsEarningsTestOut? EarningsTest { get; set; }
    public SsInvestOut? ClaimAndInvest { get; set; }
    public SsRecommendation Recommendation { get; set; } = new();
    public SsNowVsWait? NowVsWait { get; set; }
    /// <summary>The next decision dates (62, FRA, recommended) while not yet claimed.</summary>
    public List<SsDecisionDate> Dates { get; set; } = [];
}

public sealed class SsDecisionDate { public string Label { get; set; } = ""; public string Date { get; set; } = ""; public double Age { get; set; } }

public sealed class SsAgeRow
{
    public double Age { get; set; }
    public string Label { get; set; } = "";
    public double Factor { get; set; }
    /// <summary>Monthly benefit in today's dollars.</summary>
    public double MonthlyToday { get; set; }
    /// <summary>The first check in that year's dollars (COLAs at the plan's inflation).</summary>
    public double MonthlyNominal { get; set; }
    public int StartYear { get; set; }
    public bool Past { get; set; }
    public bool Recommended { get; set; }
    public bool Planned { get; set; }
}

public sealed class SsCumCurve
{
    public string Label { get; set; } = "";
    public double ClaimAge { get; set; }
    public double Monthly { get; set; }
    public int[] Ages { get; set; } = [];
    public double[] Real { get; set; } = [];
    public double[] Nominal { get; set; } = [];
    public double[] AfterTax { get; set; } = [];
    public double[] Discounted { get; set; } = [];
}

public sealed class SsBreakeven
{
    public string Early { get; set; } = "";
    public string Late { get; set; } = "";
    public double EarlyAge { get; set; }
    public double LateAge { get; set; }
    public double? Nominal { get; set; }
    public double? Real { get; set; }
    public double? AfterTax { get; set; }
    public double? Discounted { get; set; }
    /// <summary>Chance of living past the real break-even (life table with health).</summary>
    public double ChancePastReal { get; set; }
}

public sealed class SsLongevityRow
{
    public string Label { get; set; } = "";
    public double ClaimAge { get; set; }
    /// <summary>Lifetime benefits (today's dollars, discounted at the real rate) if death comes at each of DeathAges.</summary>
    public double[] ValueAtDeath { get; set; } = [];
    /// <summary>Probability-weighted lifetime value (life table with health).</summary>
    public double Expected { get; set; }
    public bool Best { get; set; }
}

public sealed class SsEarningsTestOut
{
    public double Earnings { get; set; }
    public double Limit { get; set; }
    public string Note { get; set; } = "";
    public List<SsEarningsTestRow> Rows { get; set; } = [];
}

public sealed class SsEarningsTestRow
{
    public double ClaimAge { get; set; }
    public double WithheldPerYear { get; set; }
    public int MonthsWithheld { get; set; }
    public double FactorBefore { get; set; }
    public double FactorAfterRecompute { get; set; }
    public double MonthlyAfterRecompute { get; set; }
}

public sealed class SsInvestOut
{
    public double Return { get; set; }
    public double? CatchUpAge62To70 { get; set; }
    public double? CatchUpEarlyToRecommended { get; set; }
    public string Note { get; set; } = "";
}

public sealed class SsRecommendation
{
    public double Age { get; set; }
    public string Confidence { get; set; } = "";      // high, medium, low
    public string Summary { get; set; } = "";
    public List<string> Reasons { get; set; } = [];
    public List<string> ChangeMyMind { get; set; } = [];
    public List<SsAlternative> Alternatives { get; set; } = [];
}

public sealed class SsAlternative
{
    public double Age { get; set; }
    public string Label { get; set; } = "";
    public double Monthly { get; set; }
    public double? Success { get; set; }
    public double? SuccessDelta { get; set; }
    public double ExpectedDelta { get; set; }
    public bool Recommended { get; set; }
}

public sealed class SsNowVsWait
{
    public double NowAge { get; set; }
    public double WaitAge { get; set; }
    public double MonthlyNow { get; set; }
    public double MonthlyWait { get; set; }
    public double IncreasePct { get; set; }
    public double CostOfWaiting { get; set; }
    public double? Breakeven { get; set; }
    public double ExpectedDelta { get; set; }
    public double? SuccessNow { get; set; }
    public double? SuccessWait { get; set; }
    public string Verdict { get; set; } = "";         // wait, claim
    public string Answer { get; set; } = "";
}

public sealed class SsCoupleOut
{
    public int HigherEarner { get; set; }
    public List<SsSurvivorRow> Survivor { get; set; } = [];
    public SsSpousalOut? Spousal { get; set; }
    public List<SsComboValue> Combos { get; set; } = [];
    public List<string> Notes { get; set; } = [];
}

public sealed class SsSurvivorRow
{
    public double HigherClaimAge { get; set; }
    public string Label { get; set; } = "";
    /// <summary>The widow(er)'s monthly benefit (today's $) if the higher earner dies at 80.</summary>
    public double WidowMonthly { get; set; }
    public double HigherMonthly { get; set; }
    public bool Recommended { get; set; }
}

public sealed class SsSpousalOut
{
    public int Person { get; set; }
    public double ExcessAtFra { get; set; }
    public double MonthlyAtPlan { get; set; }
    public double StartAge { get; set; }
    public string Note { get; set; } = "";
}

public sealed class SsComboValue { public double PrimaryAge { get; set; } public double SpouseAge { get; set; } public double Expected { get; set; } }

public sealed class SsPlanOption
{
    public double PrimaryAge { get; set; }
    public double SpouseAge { get; set; }
    public string Label { get; set; } = "";
    public double Success { get; set; }
    public double SuccessDelta { get; set; }
    [Total] public double MedianEndWealth { get; set; }
    public double LifetimeTax { get; set; }
    public double LifetimeIrmaa { get; set; }
    public int IrmaaYears { get; set; }
    public double LifetimeBenefits { get; set; }
    /// <summary>Portfolio withdrawals (today's $) between retirement and the last claim.</summary>
    public double BridgeWithdrawals { get; set; }
    /// <summary>Those withdrawals as a share of the portfolio at retirement.</summary>
    public double BridgePct { get; set; }
    public int BridgeYears { get; set; }
    /// <summary>Roth conversions planned in the bridge years, and the room up to the top of each year's bracket.</summary>
    public double BridgeConversions { get; set; }
    public double BridgeRoom { get; set; }
    /// <summary>Retiring into the 2000s sequence (2000-2009 first): does it last, and if not, the age it runs out.</summary>
    public bool Survives2000 { get; set; }
    public int? RuinAge2000 { get; set; }
    /// <summary>Household lifetime benefits weighted by the life table (today's $, discounted).</summary>
    public double ExpectedBenefits { get; set; }
    public double LegacyDelta { get; set; }
    public bool Recommended { get; set; }
    public bool Planned { get; set; }
}

/// <summary>
/// The Social Security claiming decision (pure, deterministic for a seed; unit tested). Pure benefit math (tables,
/// break-evens, longevity lens, survivor and spousal outcomes, earnings test) uses <see cref="SocialSecurity"/>'s SSA rules
/// month by month in today's dollars; the plan impact runs the full projection and Monte Carlo per claiming choice on the
/// same random paths (fewer paths than the headline; said in <see cref="SsDecision.PlanNote"/>).
/// </summary>
public static class Claiming
{
    public const int GridPathsMax = 1000;
    private const double CoRate = 0.044;

    /// <summary>A person's fixed inputs for the month-by-month math.</summary>
    public sealed record Person(double Pia, int BirthYear, int AgeNowMonths, bool Male, double HealthFactor)
    {
        public double Own(int claimMonths) => Pia > 0 ? Pia * SocialSecurity.OwnFactor(BirthYear, claimMonths) : 0;
        public int FraMonths => SocialSecurity.FraMonths(BirthYear);
    }

    // ---- Pure math (public for tests) ----

    /// <summary>Cumulative benefits by whole age (end of each age year) for a claim at <paramref name="claimMonths"/>.
    /// <paramref name="weight"/> gives each month's multiplier from its offset from now in months (1 = real dollars).</summary>
    public static double[] Cumulative(Person x, int claimMonths, int[] ages, Func<int, double> weight, double? monthlyOverride = null)
    {
        var monthly = monthlyOverride ?? x.Own(claimMonths);
        var res = new double[ages.Length];
        double cum = 0;
        var m = Math.Max(claimMonths, x.AgeNowMonths);
        for (var i = 0; i < ages.Length; i++)
        {
            var end = (ages[i] + 1) * 12;
            for (; m < end; m++) cum += monthly * weight(m - x.AgeNowMonths);
            res[i] = cum;
        }
        return res;
    }

    /// <summary>The age (decimal) at which claiming at <paramref name="lateMonths"/> has paid as much in total as claiming at
    /// <paramref name="earlyMonths"/>, with each month weighted by <paramref name="weight"/>; null if never by 110.</summary>
    public static double? Breakeven(double earlyMonthly, int earlyMonths, double lateMonthly, int lateMonths, int ageNowMonths, Func<int, double> weight)
    {
        if (lateMonthly <= earlyMonthly) return null;
        double e = 0, l = 0;
        for (var m = Math.Max(earlyMonths, ageNowMonths); m < 110 * 12; m++)
        {
            var w = weight(m - ageNowMonths);
            e += earlyMonthly * w;
            if (m >= lateMonths) l += lateMonthly * w;
            if (m >= lateMonths && l >= e) return Math.Round((m + 1) / 12.0, 2);
        }
        return null;
    }

    public static Func<int, double> Discount(double realRate) => k => Math.Pow(1 + realRate, -k / 12.0);

    /// <summary>Lifetime value (discounted) through a death age.</summary>
    public static double ValueToDeath(Person x, int claimMonths, int deathAge, double rate, double? monthly = null)
    {
        var mo = monthly ?? x.Own(claimMonths);
        double v = 0;
        for (var m = Math.Max(claimMonths, x.AgeNowMonths); m < deathAge * 12; m++) v += mo * Math.Pow(1 + rate, -(m - x.AgeNowMonths) / 12.0);
        return v;
    }

    /// <summary>Probability-weighted lifetime value for one person (life table with health), discounted.</summary>
    public static double ExpectedValue(Person x, int claimMonths, double rate, double? monthly = null)
    {
        var mo = monthly ?? x.Own(claimMonths);
        var now = x.AgeNowMonths / 12.0;
        double v = 0;
        for (var m = Math.Max(claimMonths, x.AgeNowMonths); m < 115 * 12; m++)
            v += mo * Math.Pow(1 + rate, -(m - x.AgeNowMonths) / 12.0) * Mortality.Survival(now, (m + 0.5) / 12.0, x.Male, x.HealthFactor);
        return v;
    }

    /// <summary>
    /// A couple's probability-weighted lifetime benefits (both lives independent on the life table, discounted): while
    /// both live, each one's own benefit plus any spousal excess (from the later of the two filings); when one has died,
    /// the survivor gets the larger of their own and the survivor benefit (age-reduced, then the widow(er)'s limit).
    /// </summary>
    public static double CoupleExpected(Person a, int ca, Person b, int cb, double rate)
    {
        // Age of each when the other files (the spousal part starts at the later of the two filings).
        var spStartA = Math.Max(ca, cb - b.AgeNowMonths + a.AgeNowMonths);
        var spStartB = Math.Max(cb, ca - a.AgeNowMonths + b.AgeNowMonths);
        var spA = SocialSecurity.SpousalExcess(a.Pia, a.BirthYear, spStartA, b.Pia);
        var spB = SocialSecurity.SpousalExcess(b.Pia, b.BirthYear, spStartB, a.Pia);
        double ownA = a.Own(ca), ownB = b.Own(cb);
        double nowA = a.AgeNowMonths / 12.0, nowB = b.AgeNowMonths / 12.0;
        double v = 0;
        var months = Math.Max(0, 115 * 12 - Math.Min(a.AgeNowMonths, b.AgeNowMonths));
        for (var k = 0; k < months; k++)
        {
            int ma = a.AgeNowMonths + k, mb = b.AgeNowMonths + k;
            var sa = ma >= 115 * 12 ? 0 : Mortality.Survival(nowA, (ma + 0.5) / 12.0, a.Male, a.HealthFactor);
            var sb = mb >= 115 * 12 ? 0 : Mortality.Survival(nowB, (mb + 0.5) / 12.0, b.Male, b.HealthFactor);
            if (sa + sb < 1e-6) break;
            bool clA = ma >= ca, clB = mb >= cb;
            var both = (clA ? ownA + (clB && ma >= spStartA ? spA : 0) : 0) + (clB ? ownB + (clA && mb >= spStartB ? spB : 0) : 0);
            var aloneA = Math.Max(clA ? ownA : 0, ma >= 60 * 12 ? SocialSecurity.Survivor(b.Pia, b.BirthYear, clB, cb, mb, a.BirthYear, ma) : 0);
            var aloneB = Math.Max(clB ? ownB : 0, mb >= 60 * 12 ? SocialSecurity.Survivor(a.Pia, a.BirthYear, clA, ca, ma, b.BirthYear, mb) : 0);
            v += Math.Pow(1 + rate, -k / 12.0) * (sa * sb * both + sa * (1 - sb) * aloneA + sb * (1 - sa) * aloneB);
        }
        return v;
    }

    /// <summary>The real yield at which delaying from <paramref name="early"/> to <paramref name="late"/> stops paying
    /// (probability-weighted values equal); null when delaying loses even at -2% or still wins at 15%.</summary>
    public static double? BreakevenYield(Func<double, double> earlyValue, Func<double, double> lateValue)
    {
        double lo = -0.02, hi = 0.15;
        double Diff(double r) => lateValue(r) - earlyValue(r);
        if (Diff(lo) <= 0 || Diff(hi) >= 0) return null;
        for (var i = 0; i < 30; i++) { var mid = (lo + hi) / 2; if (Diff(mid) > 0) lo = mid; else hi = mid; }
        return Math.Round((lo + hi) / 2, 4);
    }

    private static string AgeLabel(double age, double fra) =>
        Math.Abs(age - fra) < 0.01 ? $"FRA {Fmt(fra)}" : Fmt(age);

    public static string Fmt(double age)
    {
        var y = (int)Math.Floor(age + 1e-9);
        var m = (int)Math.Round((age - y) * 12);
        if (m == 12) { y++; m = 0; }
        return m == 0 ? $"{y}" : $"{y} and {m} mo";
    }

    // ---- The analysis ----

    public static SsDecision Analyze(RetirementProfile p, IReadOnlyList<AccountBalance> accounts, DateOnly today, Household h, PathResult baseRun,
        double headSuccess, int comparePaths, ulong seed, bool historical, SsAnalysis? legacyGrid = null)
    {
        var d = new SsDecision();
        var people = new[] { p.Primary, p.Married ? p.Spouse : null };
        var rate = p.Assumptions.SsDiscountRate;
        var invest = p.Assumptions.SsInvestReturn > 0 ? p.Assumptions.SsInvestReturn : ExpectedRealReturn(h);
        var infl = h.InflMean;
        d.Assumptions = new SsAssumptionsOut
        {
            DiscountRate = rate, InvestReturn = Math.Round(invest, 4), Inflation = Math.Round(infl, 4),
            AfterTax = "After-tax uses each year's marginal federal bracket from the plan plus Colorado 4.4%, on up to 85% of the benefit.",
        };
        var taxRate = new Dictionary<int, double>();
        foreach (var r in baseRun.Rows ?? []) taxRate[r.Year] = r.TaxableIncome > 0 ? 0.85 * (r.Bracket + CoRate) : 0;

        var ps = new Person[2];
        var res = new PiaResolution[2];
        for (var i = 0; i < 2; i++)
        {
            if (people[i] is not { } x) continue;
            res[i] = SsInputs.Resolve(x, today);
            var bd = x.BirthDate ?? new DateOnly(today.Year - 55, 1, 1);
            var ageNow = (today.Year - bd.Year) * 12 + (today.Month - bd.Month);
            ps[i] = new Person(res[i].Pia, bd.Year, ageNow, Mortality.IsMale(x, i), Mortality.HealthFactor(x.Health));
        }
        if (!people.Where(x => x is not null).Select((x, i) => ps[i].Pia).Any(v => v > 0)) { d.Headline = "No Social Security benefit is in the plan."; return d; }
        d.Available = true;

        // Feasible claiming ages: 62-70 + FRA, not already past.
        var claimed = new bool[2];
        var options = new List<int>[2];
        for (var i = 0; i < 2; i++)
        {
            if (people[i] is not { } x) { options[i] = []; continue; }
            var planned = (int)Math.Round(x.SsClaimAge * 12);
            claimed[i] = ps[i].AgeNowMonths >= planned || ps[i].AgeNowMonths >= 70 * 12;
            var earliest = Math.Max(62 * 12, ps[i].AgeNowMonths + 1);
            var list = Enumerable.Range(62, 9).Select(a => a * 12).Append(ps[i].FraMonths).Append(earliest).Where(m => m >= earliest && m <= 70 * 12).Distinct().OrderBy(m => m).ToList();
            options[i] = claimed[i] ? [planned] : list.Count > 0 ? list : [70 * 12];
        }

        // Plan grid: single → every option; married → {earliest, FRA, 67, 70} each.
        var gridPaths = Math.Min(comparePaths, GridPathsMax);
        d.PlanPaths = gridPaths;
        var current = Projection.Run(h, MonteCarlo.Expected(h), record: true);
        List<int> GridAges(int i) => claimed[i] ? options[i] : options[i].Where(m => m == options[i][0] || m == ps[i].FraMonths || m == 67 * 12 || m == 70 * 12).Distinct().ToList();
        var g0 = GridAges(0);
        var g1 = p.Married ? GridAges(1) : [0];
        if (!p.Married) g0 = options[0];
        var plannedPair = (Math.Round(p.Primary.SsClaimAge * 12), p.Married ? Math.Round(p.Spouse!.SsClaimAge * 12) : 0);
        var grid = new List<(SsPlanOption O, int A0, int A1)>();
        foreach (var a0 in g0)
            foreach (var a1 in g1)
                grid.Add((RunOption(p, accounts, today, a0, a1, gridPaths, seed, historical, headSuccess, current, legacyGrid, ps, p.Married, rate), a0, a1));
        // Always include the planned pair so "vs your plan" is on the same paths.
        if (!grid.Any(g => g.A0 == (int)plannedPair.Item1 && g.A1 == (int)plannedPair.Item2))
            grid.Add((RunOption(p, accounts, today, (int)plannedPair.Item1, (int)plannedPair.Item2, gridPaths, seed, historical, headSuccess, current, legacyGrid, ps, p.Married, rate), (int)plannedPair.Item1, (int)plannedPair.Item2));
        var planned0 = grid.First(g => g.A0 == (int)plannedPair.Item1 && g.A1 == (int)plannedPair.Item2).O;
        planned0.Planned = true;
        foreach (var g in grid) g.O.SuccessDelta = Math.Round(g.O.Success - planned0.Success, 4);

        // Choose: success within sampling noise of the best, a bridge the portfolio can carry, then the most
        // probability-weighted lifetime benefits.
        var maxS = grid.Max(g => g.O.Success);
        var anySurvive = grid.Any(g => g.O.Survives2000);
        var pool = grid.Where(g => g.O.Success >= maxS - 0.015 && (g.O.Survives2000 || !anySurvive) && g.O.BridgePct <= 0.5).ToList();
        if (pool.Count == 0) pool = grid.Where(g => g.O.Success >= maxS - 0.015).ToList();
        var best = pool.MaxBy(g => g.O.ExpectedBenefits + g.O.Success * 1e-3)!;
        best.O.Recommended = true;
        d.PlanGrid = grid.Select(g => g.O).OrderBy(o => o.PrimaryAge).ThenBy(o => o.SpouseAge).ToList();
        d.PlanNote = $"Plan impact uses {gridPaths:N0} simulations per claiming choice (fewer than the headline, to stay fast), all on the same random paths, so differences come from the claiming choice; about ±{1.96 * Math.Sqrt(0.25 / gridPaths) * 100:0.#} points of sampling noise on each figure.";
        var recM = new[] { best.A0, best.A1 };

        // Per person
        for (var i = 0; i < 2; i++)
        {
            if (people[i] is not { } x) continue;
            var pp = ps[i];
            var other = 1 - i;
            var spousalOnly = pp.Pia <= 0 && p.Married && ps[other].Pia > 0;
            double MonthlyAt(int m) => spousalOnly ? SocialSecurity.SpousalExcess(0, pp.BirthYear, Math.Max(m, recM[other] - ps[other].AgeNowMonths + pp.AgeNowMonths), ps[other].Pia) : pp.Own(m);
            var pd = new SsPersonDecision
            {
                Index = i, Name = string.IsNullOrWhiteSpace(x.Name) ? (i == 0 ? "You" : "Spouse") : x.Name,
                Age = Math.Round(pp.AgeNowMonths / 12.0, 2), FraAge = Math.Round(pp.FraMonths / 12.0, 2), Pia = Math.Round(pp.Pia),
                PiaSource = res[i].Source, PiaSourceLabel = PiaSources.Label(res[i].Source), PiaNotes = res[i].Notes,
                StatementPia = res[i].StatementPia is { } sp ? Math.Round(sp) : null, EarningsPia = res[i].EarningsPia is { } ep ? Math.Round(ep) : null,
                SpousalOnly = spousalOnly, Health = x.Health, Sex = pp.Male ? "male" : "female",
                MedianLifespan = Math.Round(Mortality.MedianAgeAtDeath(pp.AgeNowMonths / 12.0, pp.Male, pp.HealthFactor), 1),
                AlreadyClaimed = claimed[i], PlannedAge = x.SsClaimAge, EarliestAge = Math.Round(options[i][0] / 12.0, 2),
            };
            if (pp.Pia <= 0 && !spousalOnly) { d.People.Add(pd); continue; }
            var fra = pp.FraMonths;
            var rec = recM[i];
            foreach (var m in Enumerable.Range(62, 9).Select(a => a * 12).Append(fra).Distinct().OrderBy(m => m))
            {
                var mo = MonthlyAt(m);
                var yearsToStart = Math.Max(0, (m - pp.AgeNowMonths) / 12.0);
                pd.Table.Add(new SsAgeRow
                {
                    Age = Math.Round(m / 12.0, 2), Label = AgeLabel(m / 12.0, fra / 12.0), Factor = Math.Round(pp.Pia > 0 ? SocialSecurity.OwnFactor(pp.BirthYear, m) : SocialSecurity.SpousalFactor(pp.BirthYear, m), 4),
                    MonthlyToday = Math.Round(mo), MonthlyNominal = Math.Round(mo * Math.Pow(1 + infl, yearsToStart)), StartYear = pp.BirthYear + (int)Math.Floor(m / 12.0),
                    Past = m <= pp.AgeNowMonths && !claimed[i], Recommended = m == rec, Planned = m == (int)Math.Round(x.SsClaimAge * 12),
                });
            }
            if (claimed[i]) { pd.Recommendation = new SsRecommendation { Age = x.SsClaimAge, Confidence = "", Summary = $"{pd.Name} is already past the planned claiming age ({Fmt(x.SsClaimAge)}): treated as collecting." }; d.People.Add(pd); continue; }

            // Curves and break-evens: earliest, FRA, 70 and the recommended / planned ages.
            var startYear = today.Year;
            double TaxW(int k) { var y = startYear + (int)Math.Floor((today.Month - 1 + k) / 12.0); return 1 - (taxRate.TryGetValue(y, out var t) ? t : taxRate.Count > 0 ? taxRate.Values.Last() : 0.15); }
            double NomW(int k) => Math.Pow(1 + infl, k / 12.0);
            var disc = Discount(rate);
            var curveAges = Enumerable.Range(Math.Max(62, pp.AgeNowMonths / 12), Math.Max(1, 101 - Math.Max(62, pp.AgeNowMonths / 12))).ToArray();
            var keys = new List<int> { options[i][0], fra, 70 * 12, rec, (int)Math.Round(x.SsClaimAge * 12) }.Where(m => m >= options[i][0] && m <= 70 * 12).Distinct().OrderBy(m => m).ToList();
            foreach (var m in keys)
            {
                var mo = MonthlyAt(m);
                pd.Curves.Add(new SsCumCurve
                {
                    Label = Curvelabel(m, options[i][0], fra, rec), ClaimAge = Math.Round(m / 12.0, 2), Monthly = Math.Round(mo), Ages = curveAges,
                    Real = R(Cumulative(pp, m, curveAges, _ => 1, mo)), Nominal = R(Cumulative(pp, m, curveAges, NomW, mo)),
                    AfterTax = R(Cumulative(pp, m, curveAges, TaxW, mo)), Discounted = R(Cumulative(pp, m, curveAges, disc, mo)),
                });
            }
            var now = pp.AgeNowMonths / 12.0;
            void AddBe(int e, int l)
            {
                if (l <= e) return;
                double me = MonthlyAt(e), ml = MonthlyAt(l);
                var be = new SsBreakeven
                {
                    Early = AgeLabel(e / 12.0, fra / 12.0), Late = AgeLabel(l / 12.0, fra / 12.0), EarlyAge = Math.Round(e / 12.0, 2), LateAge = Math.Round(l / 12.0, 2),
                    Nominal = Breakeven(me, e, ml, l, pp.AgeNowMonths, NomW), Real = Breakeven(me, e, ml, l, pp.AgeNowMonths, _ => 1),
                    AfterTax = Breakeven(me, e, ml, l, pp.AgeNowMonths, TaxW), Discounted = Breakeven(me, e, ml, l, pp.AgeNowMonths, disc),
                };
                be.ChancePastReal = be.Real is { } ra ? Math.Round(Mortality.Survival(now, ra, pp.Male, pp.HealthFactor), 3) : 0;
                if (!pd.Breakevens.Any(b => b.EarlyAge == be.EarlyAge && b.LateAge == be.LateAge)) pd.Breakevens.Add(be);
            }
            AddBe(options[i][0], fra); AddBe(fra, 70 * 12); AddBe(options[i][0], 70 * 12);
            if (rec != options[i][0]) AddBe(options[i][0], rec);
            var plannedM = (int)Math.Round(x.SsClaimAge * 12);
            if (plannedM != rec) AddBe(Math.Min(plannedM, rec), Math.Max(plannedM, rec));

            // Longevity lens (own benefit; the couple's survivor value is in the plan grid / couple section).
            foreach (var m in options[i])
            {
                var mo = MonthlyAt(m);
                pd.Longevity.Add(new SsLongevityRow
                {
                    Label = AgeLabel(m / 12.0, fra / 12.0), ClaimAge = Math.Round(m / 12.0, 2),
                    ValueAtDeath = pd.DeathAges.Select(a => Math.Round(ValueToDeath(pp, m, a, rate, mo))).ToArray(),
                    Expected = Math.Round(ExpectedValue(pp, m, rate, mo)),
                });
            }
            if (pd.Longevity.Count > 0) pd.Longevity.MaxBy(l => l.Expected)!.Best = true;
            var e0 = options[i][0];
            if (rec > e0)
            {
                pd.WaitWinsPast = Breakeven(MonthlyAt(e0), e0, MonthlyAt(rec), rec, pp.AgeNowMonths, _ => 1);
                pd.ChanceLivePastWaitWins = pd.WaitWinsPast is { } w ? Math.Round(Mortality.Survival(now, w, pp.Male, pp.HealthFactor), 3) : 0;
                // Couples: weigh the delay with the survivor benefit (the other spouse at their recommended age).
                double Ev(int m, double r) => p.Married && ps[other] is not null
                    ? (i == 0 ? CoupleExpected(pp, m, ps[1], recM[1], r) : CoupleExpected(ps[0], recM[0], pp, m, r))
                    : ExpectedValue(pp, m, r, MonthlyAt(m));
                pd.BreakevenRealYield = BreakevenYield(r => Ev(e0, r), r => Ev(rec, r));
            }

            // Claim early and invest the checks: the age the delayed claim catches up at the expected return.
            pd.ClaimAndInvest = new SsInvestOut
            {
                Return = Math.Round(invest, 4),
                CatchUpAge62To70 = e0 < 70 * 12 ? Breakeven(MonthlyAt(e0), e0, MonthlyAt(70 * 12), 70 * 12, pp.AgeNowMonths, Discount(invest)) : null,
                CatchUpEarlyToRecommended = rec > e0 ? Breakeven(MonthlyAt(e0), e0, MonthlyAt(rec), rec, pp.AgeNowMonths, Discount(invest)) : null,
                Note = $"Investing every early check at {invest:P1} a year above inflation, delaying catches up at the ages shown. That return isn't guaranteed: the delayed benefit is inflation-protected and lasts for life, so compare it with a TIPS yield ({rate:P1} assumed), not a stock return.",
            };

            pd.EarningsTest = EarningsTestFor(x, pp, options[i], today);
            pd.Recommendation = Recommend(pd, x, i, p, ps, options[i], rec, recM, grid, MonthlyAt, rate);
            pd.NowVsWait = NowVsWaitFor(pd, x, i, p, accounts, today, pp, ps, recM, MonthlyAt, rate, gridPaths, seed, historical, headSuccess, current, legacyGrid);
            pd.Dates = DatesFor(x, pp, rec, today);
            d.People.Add(pd);
        }

        if (p.Married && ps[0].Pia + ps[1].Pia > 0) d.Couple = CoupleFor(p, ps, recM, options, rate, claimed);
        d.Headline = HeadlineFor(d, p.Married);
        d.Notes.Add("Since 2015 law, filing for your own benefit or a spousal benefit files for both (deemed filing); restricted applications are gone for anyone born after January 1, 1954.");
        d.Notes.Add("Medicare Part B premiums (and any IRMAA) are taken out of the Social Security check once you claim; claiming doesn't change them, but a bigger check covers them with room to spare.");
        d.Notes.Add("Up to 85% of benefits are taxable once other income passes the (unindexed) thresholds; the plan impact includes this.");
        return d;
    }

    /// <summary>One claiming choice evaluated on demand (the agent's tool), with the planned choice on the same paths for
    /// the delta.</summary>
    public static (SsPlanOption Option, SsPlanOption Planned) Evaluate(RetirementProfile profile, IReadOnlyList<AccountBalance> accounts, DateOnly today,
        double primaryAge, double? spouseAge, int paths = GridPathsMax, ulong seed = MonteCarlo.DefaultSeed)
    {
        var p = profile.Clone();
        p.Normalize();
        var h = Household.Compile(p, accounts, today);
        var current = Projection.Run(h, MonteCarlo.Expected(h), record: true);
        var ps = new Person[2];
        var people = new[] { p.Primary, p.Married ? p.Spouse : null };
        for (var i = 0; i < 2; i++)
        {
            if (people[i] is not { } x) continue;
            var bd = x.BirthDate ?? new DateOnly(today.Year - 55, 1, 1);
            ps[i] = new Person(SsInputs.Resolve(x, today).Pia, bd.Year, (today.Year - bd.Year) * 12 + (today.Month - bd.Month), Mortality.IsMale(x, i), Mortality.HealthFactor(x.Health));
        }
        var hist = p.Assumptions.Model == "historical";
        int M(double a) => (int)Math.Round(Math.Clamp(a, 62, 70) * 12);
        var a1 = p.Married ? M(spouseAge ?? p.Spouse!.SsClaimAge) : 0;
        var opt = RunOption(p, accounts, today, M(primaryAge), a1, paths, seed, hist, 0, current, null, ps, p.Married, p.Assumptions.SsDiscountRate);
        var planned = RunOption(p, accounts, today, M(p.Primary.SsClaimAge), p.Married ? M(p.Spouse!.SsClaimAge) : 0, paths, seed, hist, 0, current, null, ps, p.Married, p.Assumptions.SsDiscountRate);
        opt.SuccessDelta = Math.Round(opt.Success - planned.Success, 4);
        planned.Planned = true;
        return (opt, planned);
    }

    private static string Curvelabel(int m, int earliest, int fra, int rec) =>
        m == rec ? $"Recommended {Fmt(m / 12.0)}" : m == fra ? $"FRA {Fmt(m / 12.0)}" : m == earliest ? $"Earliest {Fmt(m / 12.0)}" : m == 840 ? "70" : Fmt(m / 12.0);

    private static double[] R(double[] a) => a.Select(v => Math.Round(v)).ToArray();

    /// <summary>The expected real portfolio return at the plan's mix (pre-tax account weights).</summary>
    public static double ExpectedRealReturn(Household h)
    {
        double r = 0;
        for (var k = 0; k < 4; k++) r += h.WPreTax[k] * h.Mean[k];
        return Math.Clamp(r - h.InflMean, 0, 0.08);
    }

    private static SsPlanOption RunOption(RetirementProfile p, IReadOnlyList<AccountBalance> accounts, DateOnly today, int a0, int a1, int paths, ulong seed, bool historical,
        double headSuccess, PathResult current, SsAnalysis? legacyGrid, Person[] ps, bool married, double rate)
    {
        var x = p.Clone();
        x.Primary.SsClaimAge = a0 / 12.0;
        if (married && x.Spouse is not null) x.Spouse.SsClaimAge = a1 / 12.0;
        var hh = Household.Compile(x, accounts, today);
        var mc = MonteCarlo.Run(hh, paths, historical, seed, bands: false);
        var det = Projection.Run(hh, MonteCarlo.Expected(hh), record: true);
        var seq = Projection.Run(hh, MonteCarlo.HistoricalFromRetirement(hh, 2000));
        var rows = det.Rows!;
        var retireRow = rows.FirstOrDefault(r => r.Wages + r.Business <= 0);
        var retireYear = retireRow?.Year ?? rows[0].Year;
        var claimEnd = 0;
        for (var i = 0; i < (married ? 2 : 1); i++) claimEnd = Math.Max(claimEnd, ps[i].BirthYear + (int)Math.Floor((i == 0 ? a0 : a1) / 12.0));
        var bridge = rows.Where(r => r.Year >= retireYear && r.Year < claimEnd).ToList();
        var startIdx = rows.FindIndex(r => r.Year == retireYear);
        var liquidAtRetire = startIdx > 0 ? rows[startIdx - 1].EndLiquid / rows[startIdx - 1].Index : hh.Taxable + hh.Cash + hh.PreTax[0] + hh.PreTax[1] + hh.Roth[0] + hh.Roth[1] + hh.Hsa;
        var bridgeWd = bridge.Sum(r => (r.WdTaxable + r.WdPretax + r.WdRoth + r.WdCash) / r.Index);
        var legacy = legacyGrid?.Grid.FirstOrDefault(g => Math.Abs(g.PrimaryAge * 12 - a0) < 0.5 && Math.Abs(g.SpouseAge * 12 - a1) < 0.5);
        var expected = married && ps[1] is not null ? CoupleExpected(ps[0], a0, ps[1], a1, rate) : ExpectedValue(ps[0], a0, rate);
        return new SsPlanOption
        {
            PrimaryAge = Math.Round(a0 / 12.0, 2), SpouseAge = married ? Math.Round(a1 / 12.0, 2) : 0,
            Label = married ? $"{Fmt(a0 / 12.0)} / {Fmt(a1 / 12.0)}" : Fmt(a0 / 12.0),
            Success = Math.Round(mc.Success, 4), MedianEndWealth = Math.Round(mc.MedianEndReal),
            LifetimeTax = Math.Round(det.LifetimeTaxReal), LifetimeIrmaa = Math.Round(det.LifetimeIrmaaReal), IrmaaYears = rows.Count(r => r.IrmaaTier > 0),
            LifetimeBenefits = Math.Round(det.LifetimeSsReal),
            BridgeWithdrawals = Math.Round(bridgeWd), BridgePct = liquidAtRetire > 0 ? Math.Round(bridgeWd / liquidAtRetire, 3) : 0, BridgeYears = bridge.Count,
            BridgeConversions = Math.Round(bridge.Sum(r => r.Conversion / r.Index)), BridgeRoom = Math.Round(bridge.Sum(r => (r.Conversion + r.BracketRoomAfter) / r.Index)),
            Survives2000 = seq.Success, RuinAge2000 = seq.Success ? null : seq.RuinAge,
            ExpectedBenefits = Math.Round(expected),
            LegacyDelta = legacy?.LegacyDelta ?? Math.Round(det.LegacyAfterTaxReal - current.LegacyAfterTaxReal),
        };
    }

    private static SsEarningsTestOut? EarningsTestFor(PersonProfile x, Person pp, List<int> options, DateOnly today)
    {
        var earn = x.Wages + x.BusinessIncome;
        var fra = pp.FraMonths;
        var stop = (int)Math.Round(x.RetireAge * 12);
        if (earn <= 0 || stop <= options[0] || options[0] >= fra) return null;
        var f = Tables.Federal(today.Year);
        var lower = f.EarningsTest.Length > 0 ? f.EarningsTest[0] : 24480;
        var upper = f.EarningsTest.Length > 1 ? f.EarningsTest[1] : 65160;
        var o = new SsEarningsTestOut
        {
            Earnings = Math.Round(earn), Limit = lower,
            Note = $"Claiming before full retirement age while still earning: $1 of benefits is withheld for every $2 earned over ${lower:N0} (in the year you reach FRA, $1 per $3 over ${upper:N0}). Withheld months aren't lost: at full retirement age the benefit is recomputed as if you'd claimed that much later.",
        };
        foreach (var m in options.Where(m => m < Math.Min(stop, fra)))
        {
            var monthly = pp.Own(m);
            var perYear = SocialSecurity.EarningsTestWithholding(earn, monthly, 12, 12, false, lower, upper);
            var monthsPerYear = monthly > 0 ? (int)Math.Min(12, Math.Ceiling(perYear / monthly - 1e-9)) : 0;
            var workingMonths = Math.Min(stop, fra) - m;
            var withheld = (int)Math.Min(workingMonths, Math.Round(monthsPerYear * workingMonths / 12.0));
            var after = SocialSecurity.OwnFactor(pp.BirthYear, Math.Min(fra, m + withheld));
            o.Rows.Add(new SsEarningsTestRow
            {
                ClaimAge = Math.Round(m / 12.0, 2), WithheldPerYear = Math.Round(perYear), MonthsWithheld = withheld,
                FactorBefore = Math.Round(SocialSecurity.OwnFactor(pp.BirthYear, m), 4), FactorAfterRecompute = Math.Round(after, 4), MonthlyAfterRecompute = Math.Round(pp.Pia * after),
            });
        }
        return o.Rows.Count > 0 ? o : null;
    }

    private static SsRecommendation Recommend(SsPersonDecision pd, PersonProfile x, int i, RetirementProfile p, Person[] ps, List<int> options, int rec, int[] recM,
        List<(SsPlanOption O, int A0, int A1)> grid, Func<int, double> monthlyAt, double rate)
    {
        var pp = ps[i];
        var other = 1 - i;
        var best = grid.First(g => g.O.Recommended).O;
        // Alternatives: this person's other ages with the other spouse at the recommended age.
        var alts = grid.Where(g => (i == 0 ? g.A1 == recM[1] : g.A0 == recM[0])).Select(g => (Age: i == 0 ? g.A0 : g.A1, g.O)).GroupBy(a => a.Age).Select(g => g.First()).OrderBy(a => a.Age).ToList();
        var r = new SsRecommendation { Age = Math.Round(rec / 12.0, 2) };
        foreach (var (age, o) in alts)
            r.Alternatives.Add(new SsAlternative
            {
                Age = Math.Round(age / 12.0, 2), Label = AgeLabel(age / 12.0, pp.FraMonths / 12.0), Monthly = Math.Round(monthlyAt(age)),
                Success = o.Success, SuccessDelta = Math.Round(o.Success - best.Success, 4), ExpectedDelta = Math.Round(o.ExpectedBenefits - best.ExpectedBenefits), Recommended = age == rec,
            });
        var runner = alts.Where(a => a.Age != rec).OrderByDescending(a => a.O.ExpectedBenefits).FirstOrDefault();
        if (runner.O is null) r.Confidence = "high";
        else
        {
            var dS = best.Success - runner.O.Success;
            var dPv = best.ExpectedBenefits > 0 ? (best.ExpectedBenefits - runner.O.ExpectedBenefits) / best.ExpectedBenefits : 0;
            r.Confidence = dS > 0.03 || dPv > 0.04 ? "high" : dS > 0.01 || dPv > 0.015 ? "medium" : "low";
        }
        var name = pd.Name;
        var you = i == 0 && name == "You";
        var married = p.Married && ps[other] is { } op;
        var higher = married && pp.Pia >= ps[other].Pia;
        var monthlyRec = monthlyAt(rec);
        var e0 = options[0];
        r.Summary = $"{(you ? "Claim" : name + " claims")} at {Fmt(rec / 12.0)}: about ${monthlyRec:N0}/month in today's dollars" +
            (rec > e0 ? $", {(monthlyRec / Math.Max(1, monthlyAt(e0)) - 1):P0} more than at {Fmt(e0 / 12.0)}" : "") + $". Confidence: {r.Confidence}" +
            (r.Confidence == "low" ? " — a close call; the nearby ages are about as good." : ".");

        // Reasons
        if (pd.WaitWinsPast is { } w && rec > e0)
            r.Reasons.Add($"Longevity: waiting pays off if {(you ? "you live" : name + " lives")} past {w:0.#}; at {pd.Health} health the life table gives a {pd.ChanceLivePastWaitWins:P0} chance of that (half of people {(you ? "your" : "that")} age live past {pd.MedianLifespan:0}).");
        else if (rec == e0)
            r.Reasons.Add($"Longevity: claiming early wins unless {(you ? "you live" : name + " lives")} well past the break-even; with {pd.Health} health the probability-weighted value favors starting now.");
        if (married && higher)
        {
            var widowRec = SocialSecurity.Survivor(pp.Pia, pp.BirthYear, true, rec, 80 * 12, ps[other].BirthYear, Math.Max(60 * 12, 80 * 12 - pp.AgeNowMonths + ps[other].AgeNowMonths));
            var widowEarly = SocialSecurity.Survivor(pp.Pia, pp.BirthYear, true, e0, 80 * 12, ps[other].BirthYear, Math.Max(60 * 12, 80 * 12 - pp.AgeNowMonths + ps[other].AgeNowMonths));
            r.Reasons.Add($"Survivor protection: as the higher earner, this benefit becomes the survivor's check. Claiming at {Fmt(rec / 12.0)} leaves the widow(er) about ${widowRec:N0}/month vs ${widowEarly:N0} at {Fmt(e0 / 12.0)}, for as long as the longer-lived spouse lives.");
        }
        else if (married)
            r.Reasons.Add("Lower earner: this check stops at the first death (the survivor keeps the larger one), so it only pays while both are alive; that argues for claiming sooner than the higher earner.");
        // The bridge and the tax window belong to the household's delay decision: say them once (the higher earner, or single).
        var leadsDelay = !married || higher;
        var anySurvive = grid.Any(g => g.O.Survives2000);
        if (best.BridgeYears > 0 && leadsDelay)
            r.Reasons.Add($"Bridge: retiring before the last claim means {best.BridgeYears} year{(best.BridgeYears == 1 ? "" : "s")} of portfolio withdrawals (about {best.BridgePct:P0} of the portfolio at retirement, ${best.BridgeWithdrawals / Math.Max(1, best.BridgeYears):N0} a year) before the checks start." +
                (best.Survives2000 ? " The plan still survives a 2000-2009 start." : anySurvive ? " Note: a 2000-2009 start would run the plan out at this age though an earlier claim survives it — weigh that." : " No claiming choice survives a 2000-2009 start, so that risk is about spending and savings, not the claiming age."));
        if (best.BridgeRoom > 1000 && leadsDelay)
            r.Reasons.Add($"Tax window: the low-income years before claiming leave about ${best.BridgeRoom:N0} of room to the top of each year's bracket for Roth conversions" + (best.BridgeConversions > 0 ? $" (the plan converts ${best.BridgeConversions:N0} there)." : "."));
        var earliestOpt = alts.FirstOrDefault().O;
        if (earliestOpt is not null && earliestOpt != best)
            r.Reasons.Add($"Plan success: {best.Success:P0} at the recommended age vs {earliestOpt.Success:P0} claiming at {Fmt(alts[0].Age / 12.0)} (same simulations).");
        if (best.IrmaaYears > 0) r.Reasons.Add($"IRMAA: {best.IrmaaYears} year{(best.IrmaaYears == 1 ? "" : "s")} of Medicare surcharges in this plan; the larger delayed check adds to MAGI but the bridge years' conversions are what usually push it.");

        // What would change my mind
        if (rec > e0)
        {
            r.ChangeMyMind.Add($"A health change that makes living past {(pd.WaitWinsPast ?? 80):0} unlikely{(married && higher ? " for both of you" : "")} → claim earlier.");
            if (pd.BreakevenRealYield is { } y)
                r.ChangeMyMind.Add(y > rate
                    ? $"Real (TIPS) yields above {y:P1} would make claiming early and buying TIPS better (now assumed {rate:P1})."
                    : $"On lifetime benefits alone, claiming earlier is worth a little more at a {rate:P1} real yield; this call rests on plan success and the bridge — if those stop favoring the delay, claim sooner.");
            r.ChangeMyMind.Add("If a market drop before you claim leaves the bridge taking more than half the portfolio, claim sooner rather than sell low.");
        }
        else
        {
            r.ChangeMyMind.Add("Better-than-average health or family longevity → delaying is worth a fresh look.");
            if (married && higher) r.ChangeMyMind.Add("If your spouse is likely to outlive you by many years, delaying protects their survivor check.");
        }
        if (x.RetireAge * 12 > e0 && x.Wages + x.BusinessIncome > 0 && e0 < pp.FraMonths)
            r.ChangeMyMind.Add("If you keep working past the claiming age before full retirement age, the earnings test withholds checks: don't claim early while earning.");
        if (pd.PiaSource == PiaSources.Estimate) r.ChangeMyMind.Add("Your benefit is a rough estimate: enter the my Social Security statement figures before deciding.");
        return r;
    }

    private static SsNowVsWait? NowVsWaitFor(SsPersonDecision pd, PersonProfile x, int i, RetirementProfile p, IReadOnlyList<AccountBalance> accounts, DateOnly today, Person pp, Person[] ps,
        int[] recM, Func<int, double> monthlyAt, double rate, int paths, ulong seed, bool historical, double headSuccess, PathResult current, SsAnalysis? legacyGrid)
    {
        if (pp.AgeNowMonths < 62 * 12 - 1 || pp.AgeNowMonths >= 70 * 12) return null;
        var nowM = Math.Max(62 * 12, pp.AgeNowMonths + 1);
        var waitM = Math.Min(70 * 12, nowM + 12);
        if (waitM <= nowM) return null;
        double mn = monthlyAt(nowM), mw = monthlyAt(waitM);
        var other = 1 - i;
        var married = p.Married && ps[other] is not null;
        double Ev(int m) => married ? (i == 0 ? CoupleExpected(pp, m, ps[1], recM[1], rate) : CoupleExpected(ps[0], recM[0], pp, m, rate)) : ExpectedValue(pp, m, rate, monthlyAt(m));
        var o = new SsNowVsWait
        {
            NowAge = Math.Round(nowM / 12.0, 2), WaitAge = Math.Round(waitM / 12.0, 2), MonthlyNow = Math.Round(mn), MonthlyWait = Math.Round(mw),
            IncreasePct = mn > 0 ? Math.Round(mw / mn - 1, 4) : 0, CostOfWaiting = Math.Round(mn * (waitM - nowM)),
            Breakeven = Breakeven(mn, nowM, mw, waitM, pp.AgeNowMonths, _ => 1), ExpectedDelta = Math.Round(Ev(waitM) - Ev(nowM)),
        };
        int A0(int m) => i == 0 ? m : recM[0];
        int A1(int m) => i == 1 ? m : (married ? recM[1] : 0);
        var sNow = RunOption(p, accounts, today, A0(nowM), A1(nowM), paths, seed, historical, headSuccess, current, legacyGrid, ps, married, rate);
        var sWait = RunOption(p, accounts, today, A0(waitM), A1(waitM), paths, seed, historical, headSuccess, current, legacyGrid, ps, married, rate);
        o.SuccessNow = sNow.Success; o.SuccessWait = sWait.Success;
        var wait = o.ExpectedDelta > 0 && sWait.Success >= sNow.Success - 0.01;
        o.Verdict = wait ? "wait" : "claim";
        o.Answer = wait
            ? $"Wait. One more year raises the check {o.IncreasePct:P1} (${mn:N0} → ${mw:N0}/month) for life. It costs ${o.CostOfWaiting:N0} of checks, made back by {o.Breakeven:0.#}; weighted by the life table it's worth about ${o.ExpectedDelta:N0} more, and plan success goes {sNow.Success:P0} → {sWait.Success:P0}."
            : $"Claim now. Waiting a year adds {o.IncreasePct:P1} (${mn:N0} → ${mw:N0}/month) but costs ${o.CostOfWaiting:N0} of checks{(o.Breakeven is { } b ? $", only made back after {b:0.#}" : "")}; weighted by the life table that's {(o.ExpectedDelta < 0 ? $"${-o.ExpectedDelta:N0} less" : "not enough")}, and plan success is {sNow.Success:P0} now vs {sWait.Success:P0} waiting.";
        return o;
    }

    private static List<SsDecisionDate> DatesFor(PersonProfile x, Person pp, int rec, DateOnly today)
    {
        var bd = x.BirthDate ?? new DateOnly(pp.BirthYear, 1, 1);
        var list = new List<SsDecisionDate>();
        void Add(string label, int months)
        {
            // Benefits are payable for the month you're that age all month (SSA: the day before your birthday counts).
            var date = new DateOnly(bd.Year, bd.Month, 1).AddMonths(months + (bd.Day <= 2 ? 0 : 1));
            if (date < today.AddMonths(-1)) return;
            if (list.Any(l => l.Date == date.ToString("yyyy-MM-dd"))) { list.First(l => l.Date == date.ToString("yyyy-MM-dd")).Label += " · " + label; return; }
            list.Add(new SsDecisionDate { Label = label, Date = date.ToString("yyyy-MM-dd"), Age = Math.Round(months / 12.0, 2) });
        }
        Add("Earliest (62)", 62 * 12);
        Add("Full retirement age", pp.FraMonths);
        Add("Recommended", rec);
        Add("Latest (70)", 70 * 12);
        return list.OrderBy(l => l.Date).ToList();
    }

    private static SsCoupleOut CoupleFor(RetirementProfile p, Person[] ps, int[] recM, List<int>[] options, double rate, bool[] claimed)
    {
        var hi = ps[0].Pia >= ps[1].Pia ? 0 : 1;
        var lo = 1 - hi;
        var c = new SsCoupleOut { HigherEarner = hi };
        var name = new[] { string.IsNullOrWhiteSpace(p.Primary.Name) ? "You" : p.Primary.Name, string.IsNullOrWhiteSpace(p.Spouse?.Name) ? "Spouse" : p.Spouse!.Name };
        // Widow(er)'s benefit if the higher earner dies at 80 (after claiming), the lower earner then at their age.
        foreach (var m in Enumerable.Range(62, 9).Select(a => a * 12).Append(ps[hi].FraMonths).Distinct().OrderBy(m => m).Where(m => m >= options[hi][0] || claimed[hi]))
        {
            var loAge = Math.Max(60 * 12, 80 * 12 - ps[hi].AgeNowMonths + ps[lo].AgeNowMonths);
            var surv = SocialSecurity.Survivor(ps[hi].Pia, ps[hi].BirthYear, true, m, 80 * 12, ps[lo].BirthYear, loAge);
            var own = ps[lo].Own(recM[lo]);
            c.Survivor.Add(new SsSurvivorRow
            {
                HigherClaimAge = Math.Round(m / 12.0, 2), Label = AgeLabel(m / 12.0, ps[hi].FraMonths / 12.0), WidowMonthly = Math.Round(Math.Max(surv, own)),
                HigherMonthly = Math.Round(ps[hi].Own(m)), Recommended = m == recM[hi],
            });
        }
        var excessFra = Math.Max(0, 0.5 * ps[hi].Pia - ps[lo].Pia);
        if (excessFra > 0)
        {
            var start = Math.Max(recM[lo], recM[hi] - ps[hi].AgeNowMonths + ps[lo].AgeNowMonths);
            var amt = SocialSecurity.SpousalExcess(ps[lo].Pia, ps[lo].BirthYear, start, ps[hi].Pia);
            c.Spousal = new SsSpousalOut
            {
                Person = lo, ExcessAtFra = Math.Round(excessFra), MonthlyAtPlan = Math.Round(amt), StartAge = Math.Round(start / 12.0, 2),
                Note = $"{name[lo]} gets a spousal top-up of up to ${excessFra:N0}/month (half of {name[hi]}'s full benefit less {name[lo]}'s own), but only once {name[hi]} has filed. With the recommended ages it starts at {name[lo]}'s age {Fmt(start / 12.0)}, about ${amt:N0}/month. Spousal benefits don't grow after full retirement age, so there's no reason for {name[lo]} to wait past FRA for that part.",
            };
        }
        foreach (var a0 in options[0].Where(m => m % 12 == 0 || m == ps[0].FraMonths))
            foreach (var a1 in options[1].Where(m => m % 12 == 0 || m == ps[1].FraMonths))
                c.Combos.Add(new SsComboValue { PrimaryAge = Math.Round(a0 / 12.0, 2), SpouseAge = Math.Round(a1 / 12.0, 2), Expected = Math.Round(CoupleExpected(ps[0], a0, ps[1], a1, rate)) });
        c.Notes.Add($"The higher earner's ({name[hi]}'s) claiming age sets the survivor benefit for whoever lives longer; the lower earner's check stops at the first death.");
        if (ps[lo].Pia <= 0) c.Notes.Add($"{name[lo]} has no work record of their own: the benefit is the spousal one (up to half of {name[hi]}'s full benefit, reduced before full retirement age) and, after a death, the survivor benefit.");
        return c;
    }

    private static string HeadlineFor(SsDecision d, bool married)
    {
        var parts = d.People.Where(x => !x.AlreadyClaimed && x.Pia + (x.SpousalOnly ? 1 : 0) > 0 && x.Recommendation.Age > 0)
            .Select(x => $"{x.Name} at {Fmt(x.Recommendation.Age)} ({x.Recommendation.Confidence} confidence)").ToList();
        if (parts.Count == 0) return "Social Security is already being collected in the plan.";
        return "Recommended: " + string.Join(", ", parts) + ".";
    }
}
