namespace SideCarTasks.Retirement;

/// <summary>How much of the plan rests on real inputs: a 0-100 score with a level, the "Improve your plan" checklist
/// (ranked by how much each input could move the result) and every value the plan had to assume.</summary>
public sealed class AccuracyOut
{
    /// <summary>0-100: the weight of the relevant inputs that are entered, over all relevant inputs.</summary>
    public int Score { get; set; }
    /// <summary>Basic (under 50), Good (50-84) or Detailed (85+).</summary>
    public string Level { get; set; } = "Basic";
    public string Summary { get; set; } = "";
    /// <summary>Open items, most valuable first.</summary>
    public List<ImproveItem> Items { get; set; } = [];
    /// <summary>Items skipped with "use the estimate" (hidden from the list; Undo brings them back).</summary>
    public List<ImproveItem> Skipped { get; set; } = [];
    public int DoneCount { get; set; }
    public int TotalCount { get; set; }
    /// <summary>Every assumed value in the plan; each opens the section where the real number goes.</summary>
    public List<AssumedValue> Assumptions { get; set; } = [];
    /// <summary>Data warnings that aren't checklist items (e.g. a statement and an earnings record that disagree).</summary>
    public List<string> Warnings { get; set; } = [];
}

/// <summary>One input that would make the plan more accurate.</summary>
public sealed class ImproveItem
{
    /// <summary>birth, ss, accounts, spending, outside, income, healthcare, magi, basis, work (Accuracy constants).</summary>
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Why it matters and what the plan assumes now.</summary>
    public string Detail { get; set; } = "";
    /// <summary>The estimated effect on the result, in words ("success moves between 71% and 88%").</summary>
    public string Impact { get; set; } = "";
    /// <summary>Points of success (0-1) this input could move the result, when measured; null otherwise.</summary>
    public double? Swing { get; set; }
    /// <summary>The measured range of success (0-1) when the input is moved (null when not measured): "Get on track"
    /// quotes it in its "confirm these first" caveat.</summary>
    public double? Low { get; set; }
    public double? High { get; set; }
    /// <summary>Its share of the accuracy score.</summary>
    public int Weight { get; set; }
    /// <summary>The profile editor section that holds it: household, work, ss, spending, healthcare, magi, accounts,
    /// outside, income, basis.</summary>
    public string Section { get; set; } = "";
    /// <summary>The button text ("Add your statement").</summary>
    public string Action { get; set; } = "";
    /// <summary>"stocks" when the data lives in Stocks (cost basis), else empty.</summary>
    public string Link { get; set; } = "";
    /// <summary>open, done or skipped.</summary>
    public string Status { get; set; } = "open";
}

/// <summary>A value the plan assumed instead of a real number.</summary>
public sealed class AssumedValue
{
    public string Field { get; set; } = "";
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    /// <summary>Where the figure came from: "typical benefit", "default", "guessed from the name"...</summary>
    public string Source { get; set; } = "";
    /// <summary>Editor section to replace it in (household, work, ss, spending, healthcare, magi, accounts, outside,
    /// income, basis, strategy).</summary>
    public string Section { get; set; } = "";
    /// <summary>The checklist item it belongs to, if any.</summary>
    public string? Item { get; set; }
}

/// <summary>
/// Scores what's entered vs assumed and ranks the next inputs worth adding (unit tested in RetirementAccuracyTests).
/// Detection comes from the data where it can (a statement, linked accounts, cost basis, prior MAGI) and otherwise from
/// <see cref="RetirementProfile.Confirmed"/> (the section was saved, so its values are real even if they equal a default).
/// The Social Security, spending and pre-65 healthcare items are measured: the plan is re-run on the same random paths
/// with the input moved (benefit ±25%, spending ±10%, healthcare +50%) to show how far the answer could move.
/// </summary>
public static class Accuracy
{
    /// <summary>Where the typical spending figure came from, e.g. "70% of the $184,000 pay entered for Pat".</summary>
    private static string TypicalBasis(RetirementProfile p)
    {
        var who = new List<(string Name, double Pay)>();
        if (p.Primary is { } a && a.Wages + a.BusinessIncome > 0) who.Add(("you", a.Wages + a.BusinessIncome));
        if (p.Married && p.Spouse is { } b && b.Wages + b.BusinessIncome > 0) who.Add((string.IsNullOrWhiteSpace(b.Name) ? "your spouse" : b.Name, b.Wages + b.BusinessIncome));
        if (who.Count == 0) return $"a standard figure for a {(p.Married ? "couple" : "single person")}, since no pay is entered";
        var pay = who.Sum(w => w.Pay);
        return $"70% of the ${Math.Round(pay):N0} a year of pay entered for {string.Join(" and ", who.Select(w => w.Name))}, a common rule of thumb for keeping the same lifestyle";
    }

    public const string Birth = "birth", Ss = "ss", Accounts = "accounts", Spending = "spending", Outside = "outside", Income = "income",
        Healthcare = "healthcare", Magi = "magi", Basis = "basis", Work = "work", Loan = "loan";

    /// <summary>Sections the old full setup wizard walked through (a finished version-2 profile has them entered).</summary>
    public static readonly string[] WizardSections = [Spending, Healthcare, Outside, Income, Work];

    public static readonly string[] AllItems = [Birth, Ss, Accounts, Spending, Outside, Loan, Income, Healthcare, Magi, Basis, Work];

    /// <summary>Real-estate assets with no loan accounted for: none linked, not marked "No loan", and not matched by a
    /// plain debt named after it or, failing that, an unlinked mortgage / HELOC in the debts list (one per property).</summary>
    public static List<OutsideAsset> PropertiesWithoutLoan(RetirementProfile p)
    {
        var homes = p.OutsideAssets.Where(a => a.Type == "realEstate" && a.Value > 0 && !a.NoLoan && Loans.For(p, a) is null).ToList();
        var loose = p.Liabilities.Where(l => Loans.AssetOf(p, l) is null).ToList();
        static bool Names(Liability l, OutsideAsset a) => !string.IsNullOrWhiteSpace(a.Name) && (l.Name ?? "").Contains(a.Name.Trim(), StringComparison.OrdinalIgnoreCase);
        // Debts named after a property first, then any leftover mortgage / HELOC for the rest.
        var unmatched = new List<OutsideAsset>();
        foreach (var a in homes)
        {
            var named = loose.FirstOrDefault(l => Names(l, a));
            if (named is null) unmatched.Add(a); else loose.Remove(named);
        }
        var open = new List<OutsideAsset>();
        foreach (var a in unmatched)
        {
            var mortgage = loose.FirstOrDefault(l => l.Kind is "mortgage" or "heloc");
            if (mortgage is null) open.Add(a); else loose.Remove(mortgage);
        }
        return open;
    }

    public static string LevelFor(int score) => score >= 85 ? "Detailed" : score >= 50 ? "Good" : "Basic";

    private static string M(double v) => "$" + Math.Round(v).ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    private static string P(double v) => Math.Round(v * 100).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";

    /// <param name="p">The normalized profile.</param>
    /// <param name="planProfile">The profile the plan ran (with the Roth strategy applied), for the sensitivity runs.</param>
    /// <param name="paths">Paths for each sensitivity run (0 = skip them).</param>
    public static AccuracyOut Compute(RetirementProfile p, RetirementProfile planProfile, IReadOnlyList<AccountBalance> accounts, DateOnly today,
        Household h, double success, int paths = 600, ulong seed = MonteCarlo.DefaultSeed, bool historical = false)
    {
        var o = new AccuracyOut();
        var items = new List<ImproveItem>();
        var confirmed = p.Confirmed.ToHashSet();
        var people = new List<(PersonProfile X, int I, string Who, string Whose)>();
        people.Add((p.Primary, 0, "You", "Your"));
        if (p.Married && p.Spouse is not null)
        {
            var n = string.IsNullOrWhiteSpace(p.Spouse.Name) || p.Spouse.Name == "Spouse" ? "Your spouse" : p.Spouse.Name;
            people.Add((p.Spouse, 1, n, n == "Your spouse" ? "Your spouse's" : n + "'s"));
        }

        // Sensitivity runs share one base on the same paths, so the moves are the input's, not noise.
        double baseRun = double.NaN;
        double Run(Action<Household> change)
        {
            var x = Household.Compile(planProfile, accounts, today);
            change(x);
            return MonteCarlo.Run(x, paths, historical, seed, bands: false).Success;
        }
        double Base() => double.IsNaN(baseRun) ? baseRun = Run(_ => { }) : baseRun;

        // ---- Birth dates ----
        var missingBirth = people.Where(x => x.X.BirthDate is null).ToList();
        items.Add(new ImproveItem
        {
            Id = Birth, Section = "household", Weight = 15, Action = "Add birth dates",
            Title = missingBirth.Count == 0 ? "Birth dates" : "Add birth dates",
            Detail = missingBirth.Count == 0 ? "" : string.Join(" ", missingBirth.Select(x => $"{x.Whose} birth date is missing: the plan assumes age {today.Year - h.BirthYear[x.I]}.")) + " Social Security, Medicare and RMD dates all hang on it.",
            Impact = missingBirth.Count == 0 ? "" : "Every date in the plan depends on it.",
            Status = missingBirth.Count == 0 ? "done" : "open",
        });
        foreach (var (x, i, who, _) in missingBirth)
            o.Assumptions.Add(new AssumedValue { Field = i == 0 ? "primary.birthDate" : "spouse.birthDate", Label = $"Birth date · {who}", Value = $"Jan {h.BirthYear[i]} (age {today.Year - h.BirthYear[i]})", Source = "assumed", Section = "household", Item = Birth });

        // ---- Social Security ----
        var ssOpen = new List<(int I, string Who, double Pia, bool Typical)>();
        var ssDone = new List<string>();
        foreach (var (x, i, who, _) in people)
        {
            var r = SsInputs.Resolve(x, today);
            var whose = i == 0 ? "Your" : who + "'s";
            if (r.Source == PiaSources.Earnings) ssDone.Add($"{whose} benefit comes from the earnings record ({x.SsStatement?.Earnings.Count ?? 0} years) ✓.");
            else if (r.Source == PiaSources.Statement) ssDone.Add($"{whose} benefit comes from the statement ✓.");
            else if (r.Source == PiaSources.Entered) ssDone.Add($"{whose} benefit is the amount you typed ✓.");
            if (r.Source == PiaSources.Estimate) ssOpen.Add((i, who, r.Pia, x.Wages + x.BusinessIncome <= 0));
            else if (r.Source == PiaSources.None && !x.NoSocialSecurity) ssOpen.Add((i, who, 0, false));
            foreach (var n in r.Notes.Where(n => n.Contains("don't quite agree") || n.Contains("earnings record works out"))) o.Warnings.Add($"{(i == 0 ? "Your" : who + "'s")} Social Security: {n}");
        }
        {
            // Name whose statement is missing: "your" earnings record may be in while the spouse's benefit is still a guess.
            var onlySpouse = ssOpen.Count > 0 && ssOpen.All(s => s.I != 0);
            var item = new ImproveItem
            {
                Id = Ss, Section = "ss", Weight = 20,
                Action = onlySpouse ? $"Add {ssOpen[0].Who}'s statement" : "Add your statement",
                Title = onlySpouse ? $"Add {ssOpen[0].Who}'s Social Security statement" : "Add your Social Security statement",
            };
            if (ssOpen.Count == 0) { item.Status = "done"; item.Detail = string.Join(" ", ssDone); }
            else
            {
                item.Detail = (ssDone.Count > 0 ? string.Join(" ", ssDone) + " " : "") + string.Join(" ", ssOpen.Select(s => s.Pia > 0
                    ? $"{(s.I == 0 ? "Your plan assumes" : s.Who + ": the plan assumes")} {M(s.Pia)}/mo at full retirement age ({(s.Typical ? "a typical benefit" : "estimated from pay")})."
                    : $"{(s.I == 0 ? "You have" : s.Who + " has")} no benefit counted ({(p.Married ? "only a spousal benefit" : "nothing")}).")) + " The my Social Security statement (ssa.gov/myaccount) gives the real figures; import a picture or PDF, or type the amounts.";
                if (paths > 0 && ssOpen.Any(s => s.Pia > 0))
                {
                    var lo = Run(x => { foreach (var s in ssOpen) x.Pia[s.I] *= 0.75; });
                    var hi = Run(x => { foreach (var s in ssOpen) x.Pia[s.I] *= 1.25; });
                    item.Swing = Math.Round(Math.Abs(hi - lo), 3);
                    item.Low = Math.Round(Math.Min(lo, hi), 3); item.High = Math.Round(Math.Max(lo, hi), 3);
                    item.Impact = $"If the real benefit is 25% lower or higher, success moves between {P(Math.Min(lo, hi))} and {P(Math.Max(lo, hi))}.";
                }
                else item.Impact = "Usually the biggest single input after spending.";
            }
            items.Add(item);
            foreach (var s in ssOpen.Where(s => s.Pia > 0))
                o.Assumptions.Add(new AssumedValue { Field = s.I == 0 ? "primary.ssPia" : "spouse.ssPia", Label = $"Social Security · {s.Who}", Value = $"{M(s.Pia)}/mo at full retirement age", Source = s.Typical ? "typical benefit (no statement or pay entered)" : "estimated from pay", Section = "ss", Item = Ss });
        }

        // ---- Account types ----
        var fromStocks = accounts.Where(a => a.FromStocks).ToList();
        var unlinked = fromStocks.Where(a => !p.Accounts.Any(l => l.PortfolioId == a.Id)).ToList();
        {
            var item = new ImproveItem { Id = Accounts, Section = "accounts", Weight = 12, Action = "Tag accounts", Title = "Tag which accounts are Roth, IRA or taxable" };
            if (fromStocks.Count == 0 || unlinked.Count == 0) item.Status = "done";
            else
            {
                var blind = unlinked.Count(a => TaxTypes.Guess(a.Name) is null);
                item.Detail = $"{unlinked.Count} of {fromStocks.Count} Stocks portfolio{(fromStocks.Count == 1 ? "" : "s")} {(unlinked.Count == 1 ? "has its" : "have their")} tax type guessed from the name" + (blind > 0 ? $" ({blind} assumed taxable: the name says nothing)" : "") + ", and the owner defaulted.";
                item.Impact = "Needed for taxes on withdrawals, Roth conversions, RMDs and tax-loss harvesting.";
            }
            items.Add(item);
            foreach (var a in unlinked)
                o.Assumptions.Add(new AssumedValue { Field = "account:" + a.Id, Label = a.Name, Value = TaxTypes.Label(a.TaxType) + " · " + AccountOwners.Label(a.Owner, p), Source = TaxTypes.Guess(a.Name) is null ? "assumed taxable (the name says nothing)" : "guessed from the name", Section = "accounts", Item = Accounts });
        }

        // ---- Spending split ----
        {
            var item = new ImproveItem { Id = Spending, Section = "spending", Weight = 12, Action = "Split spending", Title = "Split spending into essential and discretionary" };
            var total = p.EssentialSpending + p.DiscretionarySpending;
            // A year-by-year budget is the detailed form of this input.
            if (confirmed.Contains(Spending) || Budget.On(p)) item.Status = "done";
            else
            {
                item.Detail = (p.SpendingTypical ? $"The plan uses a typical {M(total)} a year ({TypicalBasis(p)}); replace it with what you expect to spend. It's" : $"Your {M(total)} a year is split") + $" as {M(p.EssentialSpending)} essential + {M(p.DiscretionarySpending)} discretionary. Essential spending is what guaranteed income should cover; discretionary can flex in bad years.";
                if (paths > 0 && total > 0)
                {
                    var lo = Run(x => { x.Essential *= 1.1; x.Discretionary *= 1.1; });
                    var hi = Run(x => { x.Essential *= 0.9; x.Discretionary *= 0.9; });
                    item.Swing = Math.Round(Math.Abs(hi - lo), 3);
                    item.Low = Math.Round(Math.Min(lo, hi), 3); item.High = Math.Round(Math.Max(lo, hi), 3);
                    item.Impact = $"Spending is the biggest lever: 10% more or less moves success between {P(Math.Min(lo, hi))} and {P(Math.Max(lo, hi))}.";
                }
                else item.Impact = "Spending is the biggest lever in any plan.";
            }
            items.Add(item);
            if (Budget.On(p) && p.Budget is { Seeded: true, Edited: false })
                o.Assumptions.Add(new AssumedValue { Field = "budget", Label = "Budget", Value = $"typical retiree budget scaled to {M(total)} a year, with life stages (travel, cars, health)", Source = "template from BLS Consumer Expenditure Survey shares (65+), not edited yet", Section = "spending", Item = Spending });
            else if (!confirmed.Contains(Spending) && !Budget.On(p))
                o.Assumptions.Add(new AssumedValue { Field = "spending", Label = "Spending", Value = $"{M(p.EssentialSpending)} essential + {M(p.DiscretionarySpending)} discretionary a year", Source = p.SpendingTypical ? "typical figure: " + TypicalBasis(p) : "your total, split 2/3 essential", Section = "spending", Item = Spending });
        }

        // ---- Outside accounts ----
        {
            var none = accounts.Count == 0 && p.OutsideAssets.Count == 0;
            var item = new ImproveItem { Id = Outside, Section = "outside", Weight = none ? 14 : 10, Action = "Add accounts", Title = "Add accounts outside Stocks (401(k), HSA, home)" };
            if (p.OutsideAssets.Count > 0 || confirmed.Contains(Outside)) item.Status = "done";
            else
            {
                item.Detail = none ? "No accounts are linked or entered, so the plan has no savings to draw on." : "Only the Stocks portfolios are counted. A workplace 401(k), an HSA, bank savings or home equity change what you can spend.";
                item.Impact = none ? "The plan can't be right without savings." : "Anything missing here makes the plan look worse than it is.";
                o.Assumptions.Add(new AssumedValue { Field = "outsideAssets", Label = "Accounts outside Stocks", Value = "none", Source = "nothing entered", Section = "outside", Item = Outside });
            }
            items.Add(item);
        }

        // ---- A loan on each property (only with real estate entered) ----
        if (p.OutsideAssets.Any(a => a.Type == "realEstate" && a.Value > 0))
        {
            var open = PropertiesWithoutLoan(p);
            static string NameOf(OutsideAsset a) => string.IsNullOrWhiteSpace(a.Name) ? "the property" : a.Name.Trim();
            var item = new ImproveItem
            {
                Id = Loan, Section = "outside", Weight = 4, Action = "Add the loan",
                Title = open.Count > 1 ? "Any mortgage on your properties?" : $"Any mortgage on {(open.Count == 1 ? NameOf(open[0]) : "your property")}?",
            };
            if (open.Count == 0) item.Status = "done";
            else
            {
                var names = open.Select(NameOf).ToList();
                item.Detail = $"Any mortgage on {string.Join(", ", names.Take(3))}{(names.Count > 3 ? $" and {names.Count - 3} more" : "")}? Add the balance so the plan counts your equity, not the full value. If there's no loan, mark it \"No loan\".";
                item.Impact = "A mortgage left out overstates net worth and leaves its payments out of spending.";
                foreach (var a in open)
                    o.Assumptions.Add(new AssumedValue { Field = "loan:" + a.Id, Label = $"Loan on {NameOf(a)}", Value = "none", Source = "nothing entered", Section = "outside", Item = Loan });
            }
            items.Add(item);
        }

        // ---- Pensions ----
        {
            var item = new ImproveItem { Id = Income, Section = "income", Weight = 6, Action = "Add income", Title = "Add pensions, annuities or rental income" };
            if (p.Income.Count > 0 || confirmed.Contains(Income)) item.Status = "done";
            else
            {
                item.Detail = "No pension, annuity or rental income is counted. Skip this if you don't have any.";
                item.Impact = "Guaranteed income covers essential spending and lowers what the portfolio has to do.";
                o.Assumptions.Add(new AssumedValue { Field = "income", Label = "Pensions and other income", Value = "none", Source = "nothing entered", Section = "income", Item = Income });
            }
            items.Add(item);
        }

        // ---- Healthcare before 65 ----
        var pre65 = people.Where(x => x.X.RetireAge < 65 && !(x.X.BirthDate is { } b && today.Year - b.Year >= 65)).ToList();
        {
            var item = new ImproveItem { Id = Healthcare, Section = "healthcare", Weight = 8, Action = "Set healthcare", Title = pre65.Count > 0 ? "Healthcare before 65" : "Healthcare costs" };
            if (confirmed.Contains(Healthcare)) item.Status = "done";
            else
            {
                var years = pre65.Sum(x => 65 - x.X.RetireAge);
                item.Detail = pre65.Count > 0
                    ? $"The plan assumes {M(p.Healthcare.Pre65PerPerson)} per person a year for coverage before Medicare ({years:0.#} person-year{(Math.Abs(years - 1) < 0.01 ? "" : "s")}), then {M(p.Healthcare.MedicareExtrasPerPerson)} a year each for Medigap / Part D / out-of-pocket."
                    : $"The plan assumes {M(p.Healthcare.MedicareExtrasPerPerson)} per person a year from 65 for Medigap or Advantage, Part D and out-of-pocket care (Part B and IRMAA come from the tables).";
                if (paths > 0 && pre65.Count > 0)
                {
                    var worse = Run(x => x.Pre65 *= 1.5);
                    item.Swing = Math.Round(Math.Abs(Base() - worse), 3);
                    item.Low = Math.Round(Math.Min(worse, Base()), 3); item.High = Math.Round(Math.Max(worse, Base()), 3);
                    item.Impact = $"If it costs 50% more, success is {P(worse)} instead of {P(Base())}.";
                }
                else item.Impact = "Healthcare grows faster than inflation, so the starting figure compounds.";
                if (pre65.Count > 0) o.Assumptions.Add(new AssumedValue { Field = "healthcare.pre65PerPerson", Label = "Healthcare before 65", Value = $"{M(p.Healthcare.Pre65PerPerson)} per person a year", Source = "default", Section = "healthcare", Item = Healthcare });
                o.Assumptions.Add(new AssumedValue { Field = "healthcare.medicareExtrasPerPerson", Label = "Medicare extras from 65", Value = $"{M(p.Healthcare.MedicareExtrasPerPerson)} per person a year", Source = "default", Section = "healthcare", Item = Healthcare });
            }
            items.Add(item);
        }

        // ---- Prior-year MAGI (only near Medicare) ----
        var medicareSoon = Enumerable.Range(0, 2).Any(i => h.HasPerson[i] && today.Year + 1 - h.BirthYear[i] >= 65);
        if (medicareSoon)
        {
            var missing = double.IsNaN(h.PriorMagi[0]) || double.IsNaN(h.PriorMagi[1]);
            var item = new ImproveItem { Id = Magi, Section = "magi", Weight = 5, Action = "Add MAGI", Title = "Prior-year MAGI for Medicare" };
            if (!missing) item.Status = "done";
            else
            {
                item.Detail = $"Medicare premiums for {today.Year} and {today.Year + 1} depend on your {today.Year - 2} and {today.Year - 1} tax returns (IRMAA). Without them the surcharge is estimated.";
                item.Impact = "An IRMAA tier adds about $1,000-$6,000 a year per person in premiums.";
                o.Assumptions.Add(new AssumedValue { Field = "priorMagi", Label = "Medicare IRMAA lookback", Value = "estimated from this year's income", Source = "missing", Section = "magi", Item = Magi });
            }
            items.Add(item);
        }

        // ---- Cost basis (taxable accounts) ----
        var noBasisStocks = accounts.Where(a => a.FromStocks && a.TaxType == TaxTypes.Taxable && a.Value > 1000 && a.Holdings.Any(l => l.Cost is null && l.Value > 100 && HoldingKinds.Normalize(l.Kind) != HoldingKinds.Cash)).Select(a => a.Name).ToList();
        var noBasisOutside = p.OutsideAssets.Where(a => a.Type == TaxTypes.Taxable && a.CostBasis is null && a.Value > 1000).Select(a => a.Name).ToList();
        if (accounts.Any(a => a.TaxType == TaxTypes.Taxable) || p.OutsideAssets.Any(a => a.Type == TaxTypes.Taxable))
        {
            var names = noBasisStocks.Concat(noBasisOutside).ToList();
            var item = new ImproveItem
            {
                Id = Basis, Weight = 6, Title = "Cost basis for taxable accounts",
                Section = noBasisStocks.Count > 0 ? "basis" : "outside", Link = noBasisStocks.Count > 0 ? "stocks" : "",
                Action = noBasisStocks.Count > 0 ? "Add cost in Stocks" : "Add cost basis",
            };
            if (names.Count == 0) item.Status = "done";
            else
            {
                item.Detail = $"No cost for some holdings in {string.Join(", ", names.Take(3))}{(names.Count > 3 ? $" and {names.Count - 3} more" : "")}: the plan assumes no gains there." + (noBasisStocks.Count > 0 ? " Add the average cost per holding in Stocks (open the account, tap a holding)." : "");
                item.Impact = "Understates capital-gains tax on withdrawals and hides tax-loss and 0% gain harvesting.";
                o.Assumptions.Add(new AssumedValue { Field = "costBasis", Label = "Cost basis", Value = "no unrealized gains in " + string.Join(", ", names.Take(3)), Source = "missing", Section = item.Section, Item = Basis });
            }
            items.Add(item);
        }

        // ---- Work (only while someone still works) ----
        var working = people.Where(x => x.X.BirthDate is null ? true : (today.Year - x.X.BirthDate.Value.Year) < x.X.RetireAge).ToList();
        if (working.Count > 0)
        {
            var item = new ImproveItem { Id = Work, Section = "work", Weight = 6, Action = "Add pay and savings", Title = "Pay and savings until you retire" };
            if (working.Any(x => x.X.Wages + x.X.BusinessIncome > 0) || confirmed.Contains(Work)) item.Status = "done";
            else
            {
                item.Detail = "No pay or savings are entered for the years before retirement, so the plan adds nothing to your accounts until then (and estimates Social Security without your earnings).";
                item.Impact = "Years of 401(k), IRA and HSA contributions add up; pay also sets taxes and the Social Security estimate.";
                o.Assumptions.Add(new AssumedValue { Field = "work", Label = "Pay and savings until retirement", Value = "none", Source = "nothing entered", Section = "work", Item = Work });
            }
            items.Add(item);
        }

        // ---- Plain assumptions with no checklist item (tap to change) ----
        if (p.Assumptions.Classes.Count == 0 && Math.Abs(p.Assumptions.ReturnAdjust) < 1e-9)
        {
            var mkt = Tables.Market;
            o.Assumptions.Add(new AssumedValue
            {
                Field = "returns", Label = "Investment returns",
                Value = string.Join(", ", mkt.Classes.Take(3).Select(c => $"{c.Name} {c.Mean * 100:0.#}%")) + " a year",
                Source = "capital-market defaults", Section = "strategy",
            });
        }
        if (p.Assumptions.Inflation is null)
            o.Assumptions.Add(new AssumedValue { Field = "inflation", Label = "Inflation", Value = $"{Tables.Market.InflationMean * 100:0.#}% a year", Source = "default", Section = "strategy" });
        foreach (var (x, i, who, _) in people)
            if (x.LifeExpectancy == 95 && !confirmed.Contains("household"))
                o.Assumptions.Add(new AssumedValue { Field = i == 0 ? "primary.lifeExpectancy" : "spouse.lifeExpectancy", Label = $"Plan to age · {who}", Value = "95", Source = "default (longevity test runs to 100)", Section = "household" });

        // ---- Score and ranking ----
        var skipped = p.Skipped.ToHashSet();
        foreach (var it in items) if (it.Status == "open" && skipped.Contains(it.Id)) it.Status = "skipped";
        var allWeight = items.Sum(i => i.Weight);
        var doneWeight = items.Where(i => i.Status == "done").Sum(i => i.Weight);
        o.Score = allWeight > 0 ? (int)Math.Round(100.0 * doneWeight / allWeight) : 100;
        o.Level = LevelFor(o.Score);
        o.TotalCount = items.Count;
        o.DoneCount = items.Count(i => i.Status == "done");
        static double Rank(ImproveItem i) => i.Weight + (i.Swing ?? 0) * 100;
        o.Items = items.Where(i => i.Status == "open").OrderByDescending(Rank).ToList();
        o.Skipped = items.Where(i => i.Status == "skipped").OrderByDescending(Rank).ToList();
        var next = o.Items.FirstOrDefault();
        o.Summary = o.Items.Count == 0
            ? (o.Skipped.Count == 0 ? "Everything the plan needs is entered." : $"Everything else is entered; {o.Skipped.Count} skipped item{(o.Skipped.Count == 1 ? " uses its" : "s use their")} estimate.")
            : $"{o.Level}: {o.DoneCount} of {o.TotalCount} inputs entered. Next most useful: {next!.Title}.";
        _ = success;
        return o;
    }
}
