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

    public static List<RetirementCard> Due(PlanResult r, RetirementProfile p, DateOnly today)
    {
        var list = new List<RetirementCard>();
        if (!r.Ready) return list;
        var y = today.Year;
        var m = today.Month;
        var q4 = m >= 10;
        var yearEnd = m >= 11;
        var thisRow = r.Years.FirstOrDefault(x => x.Year == y);
        const string footer = "\n\n_Recommendation only: nothing is done for you._";

        if (q4 && r.Roth.ThisYearAmount >= 1000)
            list.Add(new($"roth-{y}", 1, "info", $"Roth conversion window: about {M(r.Roth.ThisYearAmount)} before Dec 31",
                $"Your plan's conversion strategy ({Advisor.RothName(r.Roth.Recommended).ToLowerInvariant()}) suggests converting about {M(r.Roth.ThisYearAmount)} from pre-tax to Roth this year, " +
                $"costing roughly {M(r.Roth.ThisYearTax)} in federal and Colorado tax now. Pay the tax from taxable money. Conversions can't be undone: confirm the amount once your year's income is known." + footer));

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
                    list.Add(new($"irmaa-{y}", 2, "warning", $"Income is {M(gap)} under an IRMAA tier",
                        $"This year's projected MAGI is about {M(gap)} below the {(i == 0 ? "first" : $"tier {i + 1}")} IRMAA threshold ({M(t)} {(joint ? "joint" : "single")}). " +
                        $"Crossing it by $1 raises Medicare premiums two years from now by about {M(12 * (f.IrmaaPartB[i + 1] - f.IrmaaPartB[i] + f.IrmaaPartD[i + 1] - f.IrmaaPartD[i]) * (joint ? 2 : 1))} for the year. " +
                        "Watch year-end conversions, capital gains and IRA withdrawals." + footer));
                    break;
                }
            }
        }

        var rmd = r.Rmds.FirstOrDefault(x => x.Year == y);
        if (yearEnd && rmd is not null)
            list.Add(new($"rmd-{y}", 1, "warning", $"Required minimum distribution due by Dec 31 (~{M(rmd.Amount + rmd.Qcd)})",
                $"Take this year's RMD before Dec 31 (about {M(rmd.Amount + rmd.Qcd)} in the plan). Missing it costs a 25% excise tax (10% if corrected quickly)." +
                (p.Giving.Annual > 0 ? " Qualified Charitable Distributions count toward it and keep it out of income." : "") + footer));

        if (yearEnd && r.Giving.QcdFromYear is { } qy && qy <= y && p.Giving.Annual > 0)
            list.Add(new($"qcd-{y}", 2, "info", "Give from your IRA as QCDs this year",
                $"Sending this year's gifts directly from the IRA as Qualified Charitable Distributions saves about {M(r.Giving.QcdTaxSaved)} in tax (they aren't income and count toward the RMD). The charity must receive them by Dec 31." + footer));

        var tlh = r.TaxLoss.Where(t => t.TaxValue > 0).ToList();
        if (yearEnd && tlh.Sum(t => t.TaxValue) >= 300)
            list.Add(new($"tlh-{y}", 2, "info", $"Tax-loss harvesting: {string.Join(", ", tlh.Take(3).Select(t => t.Symbol))}",
                "Unrealized losses in taxable accounts you could harvest before Dec 31:\n" +
                string.Join("\n", tlh.Take(6).Select(t => $"- {t.Symbol} ({t.Account}): loss {M(t.Loss)}, worth about {M(t.TaxValue)} in tax" + (t.WashSaleRisk ? " — also held in an IRA: wash-sale risk" : ""))) +
                "\n\nBuy a similar (not substantially identical) fund or wait 31 days; reinvested dividends count for the wash-sale rule." + footer));

        if (m == 12 || (m == 11 && today.Day >= 15))
        {
            var biz = r.BusinessPlans.FirstOrDefault(b => b.Id == "solo401k");
            var contributing = p.Primary.BusinessPlanContribution + (p.Spouse?.BusinessPlanContribution ?? 0);
            if (biz is not null && contributing < biz.MaxContribution * 0.9)
                list.Add(new($"contrib-biz-{y}", 1, "info", $"Room to shelter business income: up to {M(biz.MaxContribution)}",
                    $"A Solo 401(k) for your business could take up to {M(biz.MaxContribution)} this year (saving about {M(biz.TaxSaved)}). Employee deferrals must be set up by Dec 31; the employer part can wait until you file." + footer));
        }
        if (m is >= 2 and <= 3 || (m == 4 && today.Day <= 10))
        {
            if (r.Hsa.Eligible && r.Hsa.Contributing < r.Hsa.Limit)
                list.Add(new($"contrib-hsa-{y - 1}", 3, "info", $"HSA room for {y - 1}: {M(r.Hsa.Limit - r.Hsa.Contributing)}",
                    $"You can still contribute for {y - 1} until April 15. " + r.Hsa.Note + footer));
        }

        foreach (var med in r.Medicare)
        {
            if (!DateOnly.TryParse(med.IepStart, CultureInfo.InvariantCulture, out var s)) continue;
            var days = s.DayNumber - today.DayNumber;
            if (days is >= 0 and <= 90)
                list.Add(new($"medicare-{med.Person}-{s.Year}", 1, "warning", $"{med.Person}: Medicare enrollment opens {s:MMM d}",
                    $"{med.Person} turns 65 on {DateOnly.Parse(med.Turns65, CultureInfo.InvariantCulture):MMM d, yyyy}. The Initial Enrollment Period runs {s:MMM d} to {DateOnly.Parse(med.IepEnd, CultureInfo.InvariantCulture):MMM d, yyyy}. {med.Note}" +
                    (med.HsaStop.Length > 0 ? $" Stop HSA contributions: {med.HsaStop}." : "") + footer));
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
                    $"The plan starts {person.Name}'s benefit at {person.ClaimAge:0.#} ({claimDate:MMM yyyy}). You can apply up to four months ahead at ssa.gov." +
                    (r.SocialSecurity.BestPrimary > 0 && Math.Abs(r.SocialSecurity.BestPrimary - person.ClaimAge) >= 1 && person.Name == r.Household.People[0].Name
                        ? $" The claiming analysis favors {r.SocialSecurity.BestPrimary:0}: worth a second look before you apply." : "") + footer));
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
                "\n\nYou can apply up to four months ahead at ssa.gov." + footer));
        }

        var retired = r.Household.People.All(x => x.Age >= x.RetireAge);
        if (retired && r.Bucket.Years > 0 && r.Bucket.Target > 0 && r.Bucket.CashNow < r.Bucket.Target * 0.75)
            list.Add(new($"bucket-{y}-{m}", 2, "info", "Top up the cash bucket",
                $"Cash and CDs cover about {r.Bucket.CoveredYears:0.#} years of the essential-spending gap vs the {r.Bucket.Years:0.#} you planned. " + r.Bucket.RefillRule + footer));

        // The same numbers Stocks Concerns show: the household mix vs the plan's three-way target.
        var stocks = r.Allocation.Us + r.Allocation.Intl;
        var target = r.Allocation.TargetStocks > 0 ? r.Allocation.TargetStocks : r.Allocation.Glide.FirstOrDefault()?.StockPct ?? stocks;
        if (Math.Abs(stocks - target) >= 10)
            list.Add(new($"drift-{y}-q{(m - 1) / 3 + 1}", 3, "info", $"Allocation drift: stocks {stocks:0}% vs {target:0}% target",
                r.Allocation.Note + (r.Allocation.TargetLine.Length > 0 ? $"\n\n{r.Allocation.CurrentLine}\n{r.Allocation.TargetLine}" : "") +
                "\n\nRebalance inside IRAs first to avoid capital-gains tax; in taxable, direct new money and withdrawals toward what's underweight." + footer));

        var reviewed = p.Estate.BeneficiariesReviewed;
        if (reviewed is null || reviewed < today.AddYears(-1))
            list.Add(new($"beneficiaries-{y}", 3, "info", "Annual beneficiary review",
                "Check primary and contingent beneficiaries on every IRA, 401(k), HSA, annuity and life policy (they override your will), then mark it reviewed in the retirement profile." +
                "\n\n_Recommendation only: nothing is done for you._"));

        return list.OrderBy(c => c.Priority).ToList();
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
