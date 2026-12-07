using System.Globalization;

namespace SideCarTasks.Retirement;

/// <summary>A proactive Workstream card the retirement planner wants to publish. <see cref="Key"/> makes it once-only
/// (e.g. "roth-2026"); <see cref="Severity"/> is info / warning.</summary>
public sealed record RetirementCard(string Key, int Priority, string Severity, string Title, string Body);

/// <summary>
/// Which retirement cards are due today (unit tested; the kiosk publishes them through CoWorkStream with the
/// "SideCar > retirement planner" attribution, at most <see cref="MaxPerMonth"/> a month, each key once). Seasonal
/// windows: Roth conversion and IRMAA proximity Oct-Dec; RMD, QCD, tax-loss harvesting and year-end contribution room
/// Nov-Dec; IRA / HSA room for last year Feb-Apr 15; Medicare enrollment within 90 days of the window opening; Social
/// Security application within 120 days of the planned claim; the cash bucket below 75% of target once retired;
/// allocation drift of 10+ points (once a quarter); the beneficiary review once a year. Amounts are line items
/// (conversion amount, tax saved, a single loss), never wealth totals; every card is a recommendation, nothing runs.
/// </summary>
public static class RetirementCards
{
    public const int MaxPerMonth = 6;
    private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
    private static string M(double v) => "$" + Math.Round(Math.Abs(v)).ToString("N0", Us);

    public static List<RetirementCard> Due(PlanResult r, RetirementProfile p, DateOnly today, IReadOnlyList<AccountBalance>? accounts = null)
    {
        var list = new List<RetirementCard>();
        if (!r.Ready) return list;
        var y = today.Year;
        var m = today.Month;
        var q4 = m >= 10;
        var yearEnd = m >= 11;
        var thisRow = r.Years.FirstOrDefault(x => x.Year == y);
        const string footer = "\n\n_Recommendation only: nothing is done for you._";
        // Where to do it: the accounts by tax type, by name (never their values).
        string Names(string type, string fallback)
        {
            var names = (accounts ?? []).Where(a => TaxTypes.Normalize(a.TaxType) == type).Select(a => a.Name).Distinct().ToList();
            return names.Count == 0 ? fallback : Join(names);
        }
        var pretax = Names(TaxTypes.PreTax, "your traditional IRA / 401(k)");
        var roth = Names(TaxTypes.Roth, "a Roth IRA");
        string Link(string section) => "\n\n" + CardLinks.Retirement(section);

        if (q4 && r.Roth.ThisYearAmount >= 1000)
        {
            var others = r.Roth.Strategies.Where(s => s.Id != r.Roth.Recommended && s.Id != "none").OrderByDescending(s => s.LegacyDelta).Take(2).ToList();
            list.Add(new($"roth-{y}", 1, "info", $"Roth conversion: move about {M(r.Roth.ThisYearAmount)} to Roth by Dec 31",
                $"**Do this by Dec 31 ({DaysTo(today)} days):** convert about {M(r.Roth.ThisYearAmount)} from {pretax} to {roth} " +
                $"({Advisor.RothName(r.Roth.Recommended).ToLowerInvariant()}). It adds roughly {M(r.Roth.ThisYearTax)} of federal + Colorado tax ({r.Roth.ThisYearRate:P0} of the amount)." +
                "\n\n**How**" +
                "\n- Ask the custodian for a Roth conversion (an internal transfer; no withholding, so the whole amount lands in the Roth)." +
                "\n- Pay the tax from taxable money, and add it to the Jan 15 estimated payment if your withholding won't cover it." +
                "\n- Conversions can't be undone: set the final amount once this year's income is known." +
                (r.ThisYear.IrmaaHeadroom is { } h and > 0 ? $"\n- Keep this year's MAGI under the next IRMAA tier: {M(h)} of room." : "") +
                (others.Count > 0 ? "\n\n**Alternatives:** " + string.Join("; ", others.Select(s => s.Name + (s.LegacyDelta != 0 ? $" (heirs {(s.LegacyDelta > 0 ? "+" : "-")}{M(s.LegacyDelta)} after tax vs none)" : ""))) + "; or don't convert this year." : "") +
                Link("roth") + footer));
        }

        if (q4 && thisRow is not null && r.Household.People.Any(x => x.Age >= 62))
        {
            var joint = r.Household.Married;
            var f = Tables.Federal(y);
            var tiers = f.Irmaa(joint);
            foreach (var (t, i) in tiers.Select((t, i) => (t, i)))
            {
                var gap = t - thisRow.Magi;
                if (gap > 0 && gap < Math.Max(5000, t * 0.05))
                {
                    list.Add(new($"irmaa-{y}", 2, "warning", $"Income is {M(gap)} under an IRMAA tier: keep {y} MAGI under {M(t)}",
                        $"This year's projected MAGI is about {M(gap)} below the {(i == 0 ? "first" : $"tier {i + 1}")} IRMAA threshold ({M(t)} {(joint ? "joint" : "single")}). " +
                        $"Crossing it by $1 raises Medicare premiums in {y + 2} by about {M(12 * (f.IrmaaPartB[i + 1] - f.IrmaaPartB[i] + f.IrmaaPartD[i + 1] - f.IrmaaPartD[i]) * (joint ? 2 : 1))} for the year." +
                        "\n\n**Before Dec 31**" +
                        $"\n- Add no more than {M(gap)} of income: Roth conversions, realized gains, IRA withdrawals and fund distributions all count." +
                        (r.Roth.ThisYearAmount >= 1000 ? $"\n- The plan's {M(r.Roth.ThisYearAmount)} Roth conversion is already in that projection: convert less if other income came in higher." : "") +
                        "\n- Need cash? Take it from cash or the cash bucket rather than selling winners or drawing more from the IRA." +
                        Link("taxes") + footer));
                    break;
                }
            }
        }

        var rmd = r.Rmds.FirstOrDefault(x => x.Year == y);
        if (yearEnd && rmd is not null)
            list.Add(new($"rmd-{y}", 1, "warning", $"Required minimum distribution due by Dec 31 (~{M(rmd.Amount + rmd.Qcd)})",
                $"**Do this by Dec 31 ({DaysTo(today)} days):** withdraw about {M(rmd.Amount + rmd.Qcd)} from {pretax} (the plan's figure; the custodian's RMD notice is exact, and what you've already taken this year counts)." +
                (rmd.Qcd > 0 ? $"\n- Send {M(rmd.Qcd)} of it straight from the IRA to charity as a QCD: it counts toward the RMD and stays out of income." : p.Giving.Annual > 0 ? "\n- Gifts sent straight from the IRA as Qualified Charitable Distributions count toward it and keep it out of income." : "") +
                "\n- Ask for withholding on the distribution if your estimated payments won't cover the tax." +
                "\n\nMissing it costs a 25% excise tax (10% if corrected quickly)." + Link("rmd") + footer));

        if (yearEnd && r.Giving.QcdFromYear is { } qy && qy <= y && p.Giving.Annual > 0)
            list.Add(new($"qcd-{y}", 2, "info", "Give from your IRA as QCDs this year",
                $"**Do this by Dec 31:** have the custodian send this year's gifts (about {M(p.Giving.Annual)}) directly from {pretax} to each charity as Qualified Charitable Distributions (checks payable to the charity). " +
                $"They aren't income and count toward the RMD: about {M(r.Giving.QcdTaxSaved)} less tax. The charity must receive them by Dec 31; donor-advised funds don't qualify." + Link("giving") + footer));

        var tlh = r.TaxLoss.Where(t => t.TaxValue > 0).ToList();
        if (yearEnd && tlh.Sum(t => t.TaxValue) >= 300)
        {
            var back = today.AddDays(31);
            list.Add(new($"tlh-{y}", 2, "info", $"Tax-loss harvesting: {string.Join(", ", tlh.Take(3).Select(t => t.Symbol))}",
                $"**Do this by Dec 31 ({DaysTo(today)} days; trade date counts):**\n" +
                string.Join("\n", tlh.Take(6).Select((t, i) =>
                {
                    var (with, _, risk) = TaxHarvest.Replacements.TryGetValue(t.Symbol, out var rep) ? rep : ("a fund on a different index in the same category", "", "medium");
                    return $"{i + 1}. Sell {t.Symbol} in {t.Account}: {M(t.Loss)} loss, worth about {M(t.TaxValue)} in tax. Same day, buy {with} to stay invested ({risk} tracking risk). " +
                           $"Don't buy {t.Symbol} back in any account (IRAs included) or let dividends reinvest before {back.ToString("MMM d, yyyy", Us)}." +
                           (t.WashSaleRisk ? $" ⚠ {t.Symbol} is also held in an IRA: a buy there within 30 days is a wash sale." : "");
                })) +
                "\n\nThe year-end tax plan in SideCar has the share counts, lots and a buy-back reminder for each." + "\n\n" + CardLinks.Drill("/api/stocks/taxharvest") + footer));
        }

        if (m == 12 || (m == 11 && today.Day >= 15))
        {
            var biz = r.BusinessPlans.FirstOrDefault(b => b.Id == "solo401k");
            var contributing = p.Primary.BusinessPlanContribution + (p.Spouse?.BusinessPlanContribution ?? 0);
            if (biz is not null && contributing < biz.MaxContribution * 0.9)
                list.Add(new($"contrib-biz-{y}", 1, "info", $"Room to shelter business income: up to {M(biz.MaxContribution)}",
                    $"A Solo 401(k) for your business could take up to {M(biz.MaxContribution)} this year (you're putting in about {M(contributing)}), saving about {M(biz.TaxSaved)}." +
                    "\n\n**Do this by Dec 31**" +
                    "\n1. Open a Solo 401(k) for the business at a brokerage (the plan must be adopted by Dec 31 for employee deferrals)." +
                    "\n2. Elect the employee deferral in writing by Dec 31; fund it from business income." +
                    "\n3. The employer part (up to 25% of compensation) can be paid until you file the business return, extensions included." +
                    Link("business") + footer));
        }
        if (m is >= 2 and <= 3 || (m == 4 && today.Day <= 10))
        {
            if (r.Hsa.Eligible && r.Hsa.Contributing < r.Hsa.Limit)
                list.Add(new($"contrib-hsa-{y - 1}", 3, "info", $"HSA room for {y - 1}: {M(r.Hsa.Limit - r.Hsa.Contributing)}",
                    $"**Do this by April 15:** contribute up to {M(r.Hsa.Limit - r.Hsa.Contributing)} to your HSA and mark it as a {y - 1} contribution with the HSA custodian. " + r.Hsa.Note +
                    Link("hsa") + footer));
        }

        foreach (var med in r.Medicare)
        {
            if (!DateOnly.TryParse(med.IepStart, CultureInfo.InvariantCulture, out var s)) continue;
            var days = s.DayNumber - today.DayNumber;
            if (days is >= 0 and <= 90)
                list.Add(new($"medicare-{med.Person}-{s.Year}", 1, "warning", $"{med.Person}: Medicare enrollment opens {s:MMM d}",
                    $"{med.Person} turns 65 on {DateOnly.Parse(med.Turns65, CultureInfo.InvariantCulture):MMM d, yyyy}. The Initial Enrollment Period runs {s:MMM d} to {DateOnly.Parse(med.IepEnd, CultureInfo.InvariantCulture):MMM d, yyyy}. {med.Note}" +
                    "\n\n**How:** enroll in Part A and B at ssa.gov (or by phone with SSA), in the months before the birthday month so coverage starts on time; pick Medigap or Medicare Advantage and Part D at medicare.gov." +
                    (med.HsaStop.Length > 0 ? $"\n- Stop HSA contributions: {med.HsaStop}." : "") + Link("medicare") + footer));
        }

        foreach (var person in r.Household.People)
        {
            var claimYear = person.BirthYear + person.ClaimAge;
            var claimDate = new DateOnly(person.BirthYear, 1, 1).AddMonths((int)Math.Round(person.ClaimAge * 12));
            var source = (person.Name == r.Household.People[0].Name ? p.Primary : p.Spouse)?.BirthDate;
            if (source is { } bd) claimDate = bd.AddMonths((int)Math.Round(person.ClaimAge * 12));
            var days = claimDate.DayNumber - today.DayNumber;
            if (days is >= 0 and <= 120 && claimYear > 0)
                list.Add(new($"ss-{person.Name}-{claimDate.Year}", 1, "info", $"{person.Name}: apply for Social Security",
                    $"The plan starts {person.Name}'s benefit at {person.ClaimAge:0.#} ({claimDate:MMM yyyy}). **Apply now** at ssa.gov (my Social Security > apply for benefits), up to four months ahead, with {claimDate:MMMM yyyy} as the start month." +
                    (r.SocialSecurity.BestPrimary > 0 && Math.Abs(r.SocialSecurity.BestPrimary - person.ClaimAge) >= 1 && person.Name == r.Household.People[0].Name
                        ? $" The claiming analysis favors {r.SocialSecurity.BestPrimary:0}: worth a second look before you apply." : "") + Link("social-security") + footer));
        }

        // Social Security decision window: within 90 days of 62, full retirement age or the recommended age.
        foreach (var sp in r.SsDecision.People.Where(x => !x.AlreadyClaimed && x.Recommendation.Age > 0 && x.Recommendation.Alternatives.Count > 0))
        {
            var near = sp.Dates.Select(dd => (dd, ok: DateOnly.TryParse(dd.Date, CultureInfo.InvariantCulture, out var dt), dt))
                .Where(x => x.ok && x.dt.DayNumber - today.DayNumber is >= 0 and <= 90).Select(x => (x.dd, x.dt)).FirstOrDefault();
            if (near.dd is null) continue;
            var rec = sp.Recommendation;
            var lines = rec.Alternatives.Select(a => $"- {(a.Recommended ? "★ " : "")}{a.Label}: ${a.Monthly:N0}/month" +
                (a.Success is { } s ? $", plan success {s:P0}" : "") + (a.Recommended ? " (recommended)" : a.ExpectedDelta != 0 ? $", {(a.ExpectedDelta > 0 ? "+" : "-")}{M(a.ExpectedDelta)} life-table value" : ""));
            list.Add(new($"ss-decision-{sp.Name}-{near.dt:yyyyMM}", 1, "info", $"{sp.Name}: Social Security decision — {near.dd.Label.ToLowerInvariant()} on {near.dt:MMM d}",
                $"{rec.Summary}\n\n" + string.Join("\n", lines) + "\n\n" + string.Join("\n", rec.Reasons.Take(4).Select(x => "- " + x)) +
                (rec.ChangeMyMind.Count > 0 ? "\n\nWhat would change this: " + string.Join(" ", rec.ChangeMyMind.Take(2)) : "") +
                (sp.NowVsWait is { } nw ? $"\n\nClaim now or wait a year? {nw.Answer}" : "") +
                "\n\nYou can apply up to four months ahead at ssa.gov." + Link("social-security") + footer));
        }

        var retired = r.Household.People.All(x => x.Age >= x.RetireAge);
        if (retired && r.Bucket.Years > 0 && r.Bucket.Target > 0 && r.Bucket.CashNow < r.Bucket.Target * 0.75)
        {
            var need = r.Bucket.Target - r.Bucket.CashNow;
            list.Add(new($"bucket-{y}-{m}", 2, "info", $"Top up the cash bucket: move about {M(need)}",
                $"Cash and CDs cover about {r.Bucket.CoveredYears:0.#} years of the essential-spending gap vs the {r.Bucket.Years:0.#} you planned." +
                $"\n\n**Do this:** move about {M(need)} into the bucket: the next year's spending in a Treasury money-market fund or SGOV, the rest in T-bill / CD rungs maturing in each of the following years. " +
                $"Sell what's over target first, inside {pretax} where selling isn't taxed. " + r.Bucket.RefillRule + Link("bucket") + footer));
        }

        // The same numbers Stocks Concerns show: the household mix vs the plan's three-way target.
        var stocks = r.Allocation.Us + r.Allocation.Intl;
        var target = r.Allocation.TargetStocks > 0 ? r.Allocation.TargetStocks : r.Allocation.Glide.FirstOrDefault()?.StockPct ?? stocks;
        if (Math.Abs(stocks - target) >= 10)
        {
            var over = stocks > target;
            var shelters = Join(new[] { Names(TaxTypes.PreTax, ""), Names(TaxTypes.Roth, "") }.Where(n => n.Length > 0));
            list.Add(new($"drift-{y}-q{(m - 1) / 3 + 1}", 3, "info", $"Allocation drift: stocks {stocks:0}% vs {target:0}% target",
                r.Allocation.Note + (r.Allocation.TargetLine.Length > 0 ? $"\n\n{r.Allocation.CurrentLine}\n{r.Allocation.TargetLine}" : "") +
                $"\n\n**Do this:** move about {Math.Abs(stocks - target):0} points of the portfolio from {(over ? "stocks to bonds / cash" : "bonds / cash to stocks")}" +
                (shelters.Length > 0 ? $", inside {shelters} first (no capital-gains tax there)" : ", inside IRAs first to avoid capital-gains tax") +
                "; in taxable accounts, direct new money and withdrawals toward what's underweight instead of selling gains." +
                (over ? " Trim the largest stock funds or single names first." : " Add broad funds (VTI, VXUS) over 2-3 months.") + Link("allocation") + footer));
        }

        var reviewed = p.Estate.BeneficiariesReviewed;
        if (reviewed is null || reviewed < today.AddYears(-1))
        {
            var named = Join(new[] { Names(TaxTypes.PreTax, ""), Names(TaxTypes.Roth, ""), Names(TaxTypes.Hsa, "") }.Where(n => n.Length > 0));
            list.Add(new($"beneficiaries-{y}", 3, "info", "Annual beneficiary review",
                $"Log in to each custodian and check the primary and contingent beneficiaries on {(named.Length > 0 ? named + " and every other IRA, 401(k), HSA, annuity and life policy" : "every IRA, 401(k), HSA, annuity and life policy")} (they override your will), " +
                "then mark it reviewed in the retirement profile." + Link("estate") +
                "\n\n_Recommendation only: nothing is done for you._"));
        }

        return list.OrderBy(c => c.Priority).ToList();
    }

    private static int DaysTo(DateOnly today) => new DateOnly(today.Year, 12, 31).DayNumber - today.DayNumber;

    private static string Join(IEnumerable<string> items)
    {
        var l = items.ToList();
        return l.Count switch { 0 => "", 1 => l[0], 2 => $"{l[0]} and {l[1]}", _ => string.Join(", ", l.Take(l.Count - 1)) + " and " + l[^1] };
    }

    /// <summary>The cards to send now, given what was already sent (key → date) and this month's count.</summary>
    public static List<RetirementCard> ToSend(IEnumerable<RetirementCard> due, IReadOnlySet<string> sent, int sentThisMonth) =>
        due.Where(c => !sent.Contains(c.Key)).Take(Math.Max(0, MaxPerMonth - sentThisMonth)).ToList();
}

/// <summary>The plan's allocation as Stocks Concerns, pitches and options ideas read it (<see cref="SideCarTasks.PlanAllocation"/>).</summary>
public static class PlanAllocations
{
    /// <summary>Null when the plan isn't ready or was computed before the three-way target existed (recomputed soon).</summary>
    public static SideCarTasks.PlanAllocation? From(PlanResult? r)
    {
        if (r is not { Ready: true } || r.Allocation.TargetLine.Length == 0) return null;
        var a = r.Allocation;
        return new SideCarTasks.PlanAllocation
        {
            Target = new SideCarTasks.AllocationMix(a.TargetStocks, a.TargetBonds, a.TargetCash),
            Current = new SideCarTasks.AllocationMix(Math.Round(a.Us + a.Intl, 1), a.Bonds, a.Cash),
            CashBasis = a.CashBasis, BucketYears = r.Bucket.Years, BucketActive = r.Bucket.Active, BucketCoveredYears = r.Bucket.CoveredYears,
            BucketStartYear = r.Bucket.Active ? null : r.Bucket.StartYear, ReservedShare = a.ReservedShare, TargetLine = a.TargetLine,
        };
    }
}
