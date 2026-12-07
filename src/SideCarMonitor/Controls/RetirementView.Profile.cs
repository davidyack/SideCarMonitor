using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SideCarTasks.Retirement;
using static SideCarMonitor.Controls.RetirementCharts;

namespace SideCarMonitor.Controls;

/// <summary>
/// The retirement profile editor on the kiosk: a guided first-run wizard (household → work → Social Security → spending
/// → accounts → other assets → review) and afterwards the same fields in sections, plus goals, pensions, strategy,
/// assumptions, giving and estate. Edits go into a draft; Save stores it on the kiosk and recomputes the plan. Text boxes
/// open the touch keyboard; nothing here is keyboard-only.
/// </summary>
public sealed partial class RetirementView
{
    private static readonly (string Id, string Label)[] ProfileSections =
    [
        ("household", "Household"), ("work", "Work & income"), ("ss", "Social Security"), ("spending", "Spending & health"),
        ("accounts", "Accounts"), ("assets", "Other assets & debts"), ("goals", "Goals & pensions"), ("strategy", "Strategy"), ("estate", "Giving & estate"),
    ];
    private static readonly string[] WizardSteps = ["household", "work", "ss", "spending", "accounts", "assets", "review"];

    private bool Wizard => _draft is { SetupDone: false };
    private string? _wizardError;
    // Birth month / year as typed, until both are there (the profile stores the 1st of the month).
    private readonly Dictionary<PersonProfile, (int Month, string Year)> _birthEntry = [];

    private void RenderProfile()
    {
        if (_draft is null) { _draft = _svc!.Profile; _draft.Normalize(); } // a partial file (nulls, NaN) becomes a complete draft
        var d = _draft;
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (Wizard)
        {
            var step = WizardSteps[_wizardStep];
            _body.Children.Add(Txt($"Set up your plan — step {_wizardStep + 1} of {WizardSteps.Length}", "FontTitle", bold: true));
            _body.Children.Add(Muted("Rough numbers are fine; you can refine everything later. Amounts are today's dollars a year unless noted.", "FontBody"));
            if (step == "review") RenderReview(); else RenderProfileSection(step);
            void GoStep(int i) { _wizardStep = Math.Clamp(i, 0, WizardSteps.Length - 1); _wizardError = null; Render(); _scroll.ChangeView(null, 0, null, true); }
            if (_wizardStep > 0) top.Children.Add(Btn("Back", "PanelBorder", () => GoStep(_wizardStep - 1), ""));
            if (step != "review")
            {
                top.Children.Add(Btn("Next", "TileCobalt", () =>
                {
                    // Only your birth month and year are required; everything else has a default.
                    if (step == "household" && d.Primary.BirthDate is null)
                    {
                        _wizardError = "Enter your birth month and year to continue (everything else has a default and can be filled in later).";
                        Render();
                        return;
                    }
                    GoStep(_wizardStep + 1);
                }, ""));
                if (_wizardStep > 0) top.Children.Add(Btn("Skip to review", "PanelBorder", () => GoStep(WizardSteps.Length - 1), ""));
            }
            else top.Children.Add(Btn("Save and build my plan", "TileEmerald", () => SaveDraft(setupDone: true), ""));
            _body.Children.Add(top);
            if (_wizardError is { } we) _body.Children.Add(Txt("⚠ " + we, color: B(Bad)));
        }
        else
        {
            var chips = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 190 * RetirementCharts.Scale };
            foreach (var (id, label) in ProfileSections)
            {
                var b = Btn(label, id == _profileSection ? "TileTeal" : "PanelBorder", () => { _profileSection = id; Render(); });
                b.Margin = new Thickness(0, 0, 6, 6);
                b.HorizontalAlignment = HorizontalAlignment.Stretch;
                chips.Children.Add(b);
            }
            _body.Children.Add(chips);
            RenderProfileSection(_profileSection);
            top.Children.Add(Btn("Save", "TileEmerald", () => SaveDraft(setupDone: true), ""));
            top.Children.Add(Btn("Discard changes", "PanelBorder", () => { _draft = null; _draftNote = null; Render(); }, ""));
            _body.Children.Add(top);
        }
        if (_draftNote is { } note) _body.Children.Add(Txt(note, color: B(note.StartsWith("Saved", StringComparison.Ordinal) ? Good : Mid)));
        _body.Children.Add(Muted(Planner.Disclaimer));
    }

    private void SaveDraft(bool setupDone)
    {
        if (_draft is null || _svc is null) return;
        if (_draft.Primary.BirthDate is null)
        {
            _draftNote = "Enter your birth month and year before saving.";
            _wizardError = Wizard ? _draftNote : null;
            if (Wizard) _wizardStep = 0; else _profileSection = "household";
            Render();
            return;
        }
        _draft.SetupDone = setupDone || _draft.SetupDone;
        try
        {
            var problems = _svc.SaveProfile(_draft, "kiosk");
            _draftNote = problems.Count == 0 ? "Saved. Updating the plan…" : "Saved. " + string.Join(" ", problems);
            _draft = null;
            if (setupDone && _section == "profile" && _wizardStep > 0) { _wizardStep = 0; _section = "plan"; }
        }
        catch (Exception ex) { _draftNote = "Couldn't save: " + ex.Message; }
        Render();
    }

    private void RenderProfileSection(string id)
    {
        var d = _draft!;
        switch (id)
        {
            case "household":
            {
                var c = Stack(Txt("Household", "FontTitle", bold: true));
                c.Children.Add(Choice("Filing", d.Filing, [("married", "Married"), ("single", "Single")], v => { d.Filing = v; if (v == "married") d.Spouse ??= new PersonProfile { Name = "Spouse" }; Render(); }));
                c.Children.Add(Person(d.Primary, "You", required: true));
                if (d.Married) c.Children.Add(Person(d.Spouse!, "Spouse (optional now: fill in later if you like)", required: false));
                c.Children.Add(Field("State", d.State, v => d.State = v.Trim().ToUpperInvariant(), "Colorado (CO) tax is modeled; other states are treated as no income tax."));
                _body.Children.Add(Card(c));
                break;
            }
            case "work":
            {
                var c = Stack(Txt("Work and income", "FontTitle", bold: true), Muted("Business = your consulting company's net profit (Schedule C / K-1) before your own retirement-plan contribution."));
                foreach (var (p, who) in People(d))
                    c.Children.Add(Stack(Txt(who, bold: true),
                        Row(Num("Retire at age", p.RetireAge, v => p.RetireAge = v), Num("W-2 wages", p.Wages, v => p.Wages = v), Num("Business profit", p.BusinessIncome, v => p.BusinessIncome = v)),
                        Row(Num("401(k) deferral", p.Deferral401k, v => p.Deferral401k = v), Num("…of which Roth (%)", p.RothShare * 100, v => p.RothShare = v / 100), Num("Employer match", p.EmployerMatch, v => p.EmployerMatch = v)),
                        Row(Num("IRA contribution", p.IraContribution, v => p.IraContribution = v), Num("HSA contribution", p.HsaContribution, v => p.HsaContribution = v), Num("Business plan (Solo 401k/SEP)", p.BusinessPlanContribution, v => p.BusinessPlanContribution = v)),
                        Row(Num("Taxable savings", p.TaxableSavings, v => p.TaxableSavings = v), Num("Real raise %/yr", p.RaisePct * 100, v => p.RaisePct = v / 100)),
                        Row(Toggle("IRA is Roth", p.IraIsRoth, v => p.IraIsRoth = v), Toggle("HSA-eligible plan", p.HsaEligible, v => p.HsaEligible = v), Toggle("Employer health coverage", p.EmployerCoverage, v => p.EmployerCoverage = v)),
                        Row(Toggle("Specified service business (consulting, health, law, finance...)", p.BusinessSstb, v => p.BusinessSstb = v), Num("W-2 wages the business pays", p.BusinessW2Wages, v => p.BusinessW2Wages = Math.Max(0, v)))));
                c.Children.Add(Toggle("Save leftover pay to the taxable account (off = assume it's spent)", d.Strategy.SaveSurplus, v => d.Strategy.SaveSurplus = v));
                _body.Children.Add(Card(c));
                break;
            }
            case "ss":
            {
                var c = Stack(Txt("Social Security", "FontTitle", bold: true),
                    Muted("Enter what your my Social Security statement shows (ssa.gov/myaccount): the monthly benefit at 62, at full retirement age and/or at 70. Any one is enough; several are cross-checked. Or import the statement. Without them the plan uses a rough estimate from your wages.", "FontBody"));
                if (_ssImportNote is { } sn) c.Children.Add(Txt(sn, color: B(Mid)));
                var idx = 0;
                foreach (var (p, who) in People(d)) c.Children.Add(Card(SsProfileBlock(d, p, idx++, who)));
                _body.Children.Add(Card(c));
                break;
            }
            case "spending":
            {
                var c = Stack(Txt("Spending", "FontTitle", bold: true), Muted("Essential: housing, food, utilities, insurance, transport. Discretionary: travel, hobbies, dining, gifts. Don't include income taxes, healthcare or mortgage payments: those are added separately."),
                    Row(Num("Essential a year", d.EssentialSpending, v => d.EssentialSpending = v), Num("Discretionary a year", d.DiscretionarySpending, v => d.DiscretionarySpending = v)),
                    Row(Num("Survivor spends (% of couple)", d.SurvivorSpendingPct * 100, v => d.SurvivorSpendingPct = v / 100), Num("Discretionary drop after 75 (%/yr)", d.DiscretionaryDeclineAfter75 * 100, v => d.DiscretionaryDeclineAfter75 = v / 100)),
                    Txt("Healthcare", "FontTitle", bold: true),
                    Row(Num("Before 65, per person a year", d.Healthcare.Pre65PerPerson, v => d.Healthcare.Pre65PerPerson = v), Num("From 65: Medigap + Part D + out-of-pocket, per person", d.Healthcare.MedicareExtrasPerPerson, v => d.Healthcare.MedicareExtrasPerPerson = v)),
                    Row(Num("Healthcare inflation %", (d.Healthcare.Inflation ?? 0.05) * 100, v => d.Healthcare.Inflation = v / 100), Num("Long-term-care policy, $/day", d.Healthcare.LtcPolicyDaily, v => d.Healthcare.LtcPolicyDaily = v)),
                    Row(Stack(Num("Pre-65 cost that is premium (%)", d.Healthcare.Pre65PremiumShare * 100, v => d.Healthcare.Pre65PremiumShare = Math.Clamp(v / 100, 0, 1)), Muted("Default 70%. An HSA can't pay individual-market premiums; it can pay the rest (care you pay for).")),
                        Stack(Num("COBRA months after leaving work", d.Healthcare.CobraMonths, v => d.Healthcare.CobraMonths = (int)Math.Clamp(v, 0, 36)), Muted("Default 0. Up to 18 (36 in some cases); an HSA can pay COBRA premiums.")),
                        Stack(Num("Medicare extras that are Medigap premium (%)", d.Healthcare.MedigapShare * 100, v => d.Healthcare.MedigapShare = Math.Clamp(v / 100, 0, 1)), Muted("Default 55%. An HSA can't pay Medigap; it can pay Part B, Part D, Advantage premiums and care."))),
                    Choice("Roth conversions run", d.Strategy.ConversionEnd, [("life", "Through life expectancy (default)"), ("rmd", "Stop before RMDs start")], v => { d.Strategy.ConversionEnd = v; Render(); }),
                    Muted("Stopping before RMDs keeps conversions to the low-income years before required distributions; through life keeps filling the bracket in later years too."),
                    Txt("Medicare IRMAA lookback", "FontTitle", bold: true),
                    Muted("Medicare premiums are set by the modified AGI on your return from two years earlier (Form 1040 lines 11 + 2a). Enter the last two years; leave 0 if you don't know."));
                var thisYear = DateTime.Now.Year;
                foreach (var year in new[] { thisYear - 1, thisYear - 2 })
                {
                    var y = year;
                    var cur = d.PriorMagi.FirstOrDefault(m => m is not null && m.Year == y);
                    MagiYear Entry()
                    {
                        var m = d.PriorMagi.FirstOrDefault(x => x is not null && x.Year == y);
                        if (m is null) { m = new MagiYear { Year = y, Filing = d.Married ? "married" : "single" }; d.PriorMagi.Add(m); }
                        return m;
                    }
                    c.Children.Add(Row(Num($"{y} MAGI", cur?.Magi ?? 0, v => Entry().Magi = Math.Max(0, v)),
                        Choice($"{y} return", cur?.Filing ?? (d.Married ? "married" : "single"), [("married", "Joint"), ("single", "Single")], v => { Entry().Filing = v; Render(); })));
                }
                _body.Children.Add(Card(c));
                break;
            }
            case "accounts":
            {
                var c = Stack(Txt("Your Stocks portfolios", "FontTitle", bold: true), Muted("Tell the plan what kind of account each portfolio is and whose it is. Names like \"Roth Contributory IRA\" are recognised."));
                var portfolios = _svc!.Portfolios();
                if (portfolios.Count == 0) c.Children.Add(Muted("No portfolios in Stocks yet: add them there, or enter accounts under Other assets.", "FontBody"));
                foreach (var pf in portfolios)
                {
                    var link = d.Accounts.FirstOrDefault(a => a.PortfolioId == pf.Id);
                    if (link is null) { link = new AccountLink { PortfolioId = pf.Id, TaxType = pf.Guess, Owner = AccountOwners.Default(pf.Guess, d.Married) }; d.Accounts.Add(link); }
                    var l = link;
                    c.Children.Add(Stack(Txt($"{pf.Name} ({pf.Holdings} holdings)", bold: true),
                        Choice("Type", l.TaxType, TaxTypes.All.Select(t => (t, TaxTypes.Label(t))).ToArray(), v => { l.TaxType = v; l.Owner = AccountOwners.Normalize(l.Owner, v, d.Married); Render(); }),
                        Row(d.Married ? Owner(d, l.TaxType, l.Owner, v => l.Owner = v) : new Border(),
                            Toggle("Include in the plan", l.Include, v => l.Include = v))));
                }
                _body.Children.Add(Card(c));
                break;
            }
            case "assets":
            {
                var c = Stack(Txt("Accounts and assets outside Stocks", "FontTitle", bold: true), Muted("401(k)s, HSA, bank savings, home equity, business value, insurance cash value."));
                foreach (var a in d.OutsideAssets.ToList())
                {
                    var x = a;
                    c.Children.Add(Card(Stack(
                        Row(Field("Name", x.Name, v => x.Name = v), Num("Value", x.Value, v => x.Value = v), Num("Cost basis (taxable)", x.CostBasis ?? 0, v => x.CostBasis = v > 0 ? v : null)),
                        Choice("Type", x.Type, [(TaxTypes.PreTax, "Pre-tax"), (TaxTypes.Roth, "Roth"), (TaxTypes.Taxable, "Taxable"), (TaxTypes.Hsa, "HSA"), (TaxTypes.Cash, "Cash"), ("realEstate", "Real estate"), ("business", "Business"), ("insurance", "Insurance"), ("other", "Other")], v => { x.Type = v; x.Owner = AccountOwners.Normalize(x.Owner, v, d.Married); Render(); }),
                        Row(Num("Stocks %", x.StockPct, v => x.StockPct = v), Num("Bonds %", x.BondPct, v => x.BondPct = v), Num("Cash %", x.CashPct, v => x.CashPct = v)),
                        Row(d.Married ? Owner(d, x.Type, x.Owner, v => x.Owner = v) : new Border(),
                            Num("Sale year (0 = never)", x.SaleYear, v => x.SaleYear = (int)v), Toggle("Spendable", x.Spendable, v => x.Spendable = v)),
                        Remove("asset-" + x.Id, () => d.OutsideAssets.Remove(x)))));
                }
                c.Children.Add(Btn("Add an account or asset", "TileCobalt", () => { d.OutsideAssets.Add(new OutsideAsset { Id = "oa_" + Guid.NewGuid().ToString("N")[..10], Name = "401(k)" }); Render(); }, ""));
                c.Children.Add(Txt("Debts", "FontTitle", bold: true));
                foreach (var l in d.Liabilities.ToList())
                {
                    var x = l;
                    c.Children.Add(Card(Stack(Row(Field("Name", x.Name, v => x.Name = v), Num("Balance", x.Balance, v => x.Balance = v), Num("Rate %", x.Rate * 100, v => x.Rate = v / 100), Num("Monthly payment", x.MonthlyPayment, v => x.MonthlyPayment = v)),
                        d.Married ? Owner(d, "debt", x.Owner, v => x.Owner = v) : new Border(),
                        Remove("debt-" + x.Id, () => d.Liabilities.Remove(x)))));
                }
                c.Children.Add(Btn("Add a debt", "TileCobalt", () => { d.Liabilities.Add(new Liability { Id = "li_" + Guid.NewGuid().ToString("N")[..10], Name = "Mortgage" }); Render(); }, ""));
                _body.Children.Add(Card(c));
                break;
            }
            case "goals":
            {
                var c = Stack(Txt("Goals", "FontTitle", bold: true), Muted("Travel, a new car every few years, a roof, gifts to kids, a long-term-care reserve."));
                foreach (var g in d.Goals.ToList())
                {
                    var x = g;
                    c.Children.Add(Card(Stack(Row(Field("Goal", x.Name, v => x.Name = v), Num("Amount", x.Amount, v => x.Amount = v), Num("First year", x.Year, v => x.Year = (int)v)),
                        Row(Num("Times", x.Repeat, v => x.Repeat = (int)v), Num("Every N years", x.Every, v => x.Every = (int)v), Toggle("Essential", x.Essential, v => x.Essential = v)),
                        Remove("goal-" + x.Id, () => d.Goals.Remove(x)))));
                }
                c.Children.Add(Btn("Add a goal", "TileCobalt", () => { d.Goals.Add(new Goal { Id = "g_" + Guid.NewGuid().ToString("N")[..10], Name = "Travel", Year = DateTime.Now.Year + 1 }); Render(); }, ""));
                c.Children.Add(Txt("Pensions, annuities and other income", "FontTitle", bold: true));
                foreach (var s in d.Income.ToList())
                {
                    var x = s;
                    c.Children.Add(Card(Stack(Row(Field("Name", x.Name, v => x.Name = v), Num("Per year", x.Annual, v => x.Annual = v), Num("Starts at age", x.StartAge, v => x.StartAge = v)),
                        Row(Num("COLA %", x.Cola * 100, v => x.Cola = v / 100), Num("Survivor %", x.SurvivorPct * 100, v => x.SurvivorPct = v / 100),
                            d.Married ? Choice("Owner", x.Owner.ToString(CultureInfo.InvariantCulture), [("0", PName(d.Primary, "You")), ("1", PName(d.Spouse!, "Spouse"))], v => { x.Owner = v == "1" ? 1 : 0; Render(); }) : new Border()),
                        Remove("inc-" + x.Id, () => d.Income.Remove(x)))));
                }
                c.Children.Add(Btn("Add income", "TileCobalt", () => { d.Income.Add(new IncomeStream { Id = "in_" + Guid.NewGuid().ToString("N")[..10], Name = "Pension" }); Render(); }, ""));
                _body.Children.Add(Card(c));
                break;
            }
            case "strategy":
            {
                var st = d.Strategy; var a = d.Assumptions;
                var c = Stack(Txt("Strategy", "FontTitle", bold: true),
                    Choice("Roth conversions", st.RothConversion, [("auto", "Best (auto)"), ("none", "None"), ("bracket", "Fill bracket"), ("irmaa", "Stay under IRMAA"), ("fixed", "Fixed amount")], v => { st.RothConversion = v; Render(); }),
                    Row(Num("Target bracket %", st.ConversionBracket * 100, v => st.ConversionBracket = v / 100), Num("Fixed amount a year", st.ConversionAmount, v => st.ConversionAmount = v), Num("Highest IRMAA tier", st.IrmaaMaxTier, v => st.IrmaaMaxTier = (int)v)),
                    Choice("Withdrawals", st.Withdrawal, [("conventional", "Taxable → pre-tax → Roth"), ("proportional", "Proportional"), ("bracket", "Fill low bracket first")], v => { st.Withdrawal = v; Render(); }),
                    Row(Toggle("Spending guardrails", st.Guardrails, v => st.Guardrails = v), Num("Cash bucket (years)", st.BucketYears, v => st.BucketYears = v)),
                    Txt("Assumptions", "FontTitle", bold: true),
                    Row(Num("Inflation %", (a.Inflation ?? Tables.Market.InflationMean) * 100, v => a.Inflation = v / 100), Num("Returns vs default (pts)", a.ReturnAdjust * 100, v => a.ReturnAdjust = v / 100), Num("Heirs' tax rate %", a.HeirsTaxRate * 100, v => a.HeirsTaxRate = v / 100)),
                    Row(Num("Stocks % at retirement (0 = keep)", a.StockPctAtRetirement, v => a.StockPctAtRetirement = v), Num("Stocks % at 85", a.StockPctAt85, v => a.StockPctAt85 = v), Num("Simulations", a.Paths, v => a.Paths = (int)v)),
                    Row(Choice("Headline model", a.Model, [("parametric", "Market model"), ("historical", "History 1928–2025")], v => { a.Model = v; Render(); }), Toggle("Fat tails", a.FatTails, v => a.FatTails = v)),
                    Muted(string.Join(" · ", Tables.Market.Classes.Select(k => $"{k.Name}: {k.Mean * 100:0.#}% ± {k.Vol * 100:0.#}%")) + " (defaults; override per class in the profile file)."));
                _body.Children.Add(Card(c));
                break;
            }
            case "estate":
            {
                var g = d.Giving; var e = d.Estate;
                var c = Stack(Txt("Giving", "FontTitle", bold: true),
                    Row(Num("Charitable giving a year", g.Annual, v => g.Annual = v), Num("Other itemized (SALT, mortgage interest)", g.OtherItemized, v => g.OtherItemized = v), Toggle("Use QCDs from 70½", g.UseQcd, v => g.UseQcd = v)),
                    Txt("Estate", "FontTitle", bold: true),
                    Row(Toggle("Revocable trust", e.HasTrust, v => e.HasTrust = v), Toggle("Financial power of attorney", e.HasPoa, v => e.HasPoa = v), Toggle("Healthcare directive", e.HasHealthcareDirective, v => e.HasHealthcareDirective = v)),
                    Row(Num("Life insurance (death benefit)", e.LifeInsurance, v => e.LifeInsurance = v), Field("Will reviewed (yyyy-mm-dd)", e.WillReviewed?.ToString("yyyy-MM-dd") ?? "", v => e.WillReviewed = DateOnly.TryParse(v, CultureInfo.InvariantCulture, out var dt) ? dt : null)),
                    Txt(e.BeneficiariesReviewed is { } br ? $"Beneficiaries last reviewed {br:MMM d, yyyy}." : "Beneficiaries not reviewed yet."),
                    Btn("I reviewed my beneficiaries today", "TileTeal", () => { e.BeneficiariesReviewed = DateOnly.FromDateTime(DateTime.Now); Render(); }, ""));
                _body.Children.Add(Card(c));
                break;
            }
        }
    }

    private void RenderReview()
    {
        var d = _draft!;
        var lines = new List<string>
        {
            $"{(d.Married ? "Married" : "Single")}, {d.State}. " + string.Join("; ", People(d).Select(x => $"{x.Who}: born {(x.P.BirthDate is { } bd ? bd.ToString("MMM yyyy", Us) : "(not entered)")}, retire at {x.P.RetireAge:0.#}, claim Social Security at {x.P.SsClaimAge:0.#}" + SsSummary(x.P))),
            $"Spending {M(d.EssentialSpending)} essential + {M(d.DiscretionarySpending)} discretionary a year; healthcare {M(d.Healthcare.Pre65PerPerson)} per person before 65.",
            $"{d.Accounts.Count(a => a.Include)} Stocks portfolios linked; {d.OutsideAssets.Count} other assets; {d.Liabilities.Count} debts.",
        };
        var problems = d.Clone().Normalize();
        var c = Stack(Txt("Review", "FontTitle", bold: true));
        foreach (var l in lines) c.Children.Add(Txt("• " + l));
        foreach (var p in problems) c.Children.Add(Txt("⚠ " + p, color: B(Mid)));
        c.Children.Add(Muted("Save, and the plan runs in a few seconds. The advisor's written report follows within a couple of minutes."));
        _body.Children.Add(Card(c));
    }

    private static IEnumerable<(PersonProfile P, string Who)> People(RetirementProfile d)
    {
        yield return (d.Primary, PName(d.Primary, "You"));
        if (d.Married) yield return (d.Spouse!, PName(d.Spouse!, "Spouse"));
    }

    private static string SsSummary(PersonProfile p)
    {
        var r = SsInputs.Resolve(p, DateOnly.FromDateTime(DateTime.Now));
        return r.Source switch { PiaSources.None => " (no benefit)", PiaSources.Estimate => $" (rough estimate {M(r.Pia)}/mo at FRA)", _ => $" ({M(r.Pia)}/mo at FRA, {PiaSources.Label(r.Source)})" };
    }

    /// <summary>Owner picker: you / spouse / joint (joint only for taxable, cash and property; explained inline).</summary>
    private UIElement Owner(RetirementProfile d, string type, int owner, Action<int> set)
    {
        var allowsJoint = AccountOwners.AllowsJoint(type);
        var opts = new List<(string, string)> { ("0", PName(d.Primary, "You")), ("1", PName(d.Spouse!, "Spouse")) };
        if (allowsJoint) opts.Add(("2", "Joint"));
        var choice = Choice("Owner", AccountOwners.Normalize(owner, type, d.Married).ToString(CultureInfo.InvariantCulture), opts.ToArray(), v => { set(int.Parse(v, CultureInfo.InvariantCulture)); Render(); });
        return allowsJoint ? choice : Stack(choice, Muted(AccountOwners.JointNotAllowed));
    }

    private static string PName(PersonProfile p, string fallback) => string.IsNullOrWhiteSpace(p.Name) ? fallback : p.Name;

    private static readonly string[] MonthNames = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    /// <summary>Name, birth month (12 big buttons) + 4-digit year (number keypad), retirement age, plan-to age. The
    /// profile stores the 1st of the month; a message shows right under the field when something's missing.</summary>
    private UIElement Person(PersonProfile p, string who, bool required)
    {
        (int Month, string Year) entry = _birthEntry.TryGetValue(p, out var e) ? e : (p.BirthDate?.Month ?? 0, p.BirthDate?.Year.ToString(CultureInfo.InvariantCulture) ?? "");
        _birthEntry[p] = entry;
        var thisYear = DateTime.Now.Year;
        var message = Txt("", color: B(Bad));
        message.Visibility = Visibility.Collapsed;
        void Apply(bool show)
        {
            var (m, ys) = _birthEntry[p];
            var ok = int.TryParse(ys.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y >= thisYear - 110 && y <= thisYear - 15;
            string? text = null;
            if (m >= 1 && ok) { p.BirthDate = new DateOnly(y, m, 1); if (required) _wizardError = null; }
            else
            {
                p.BirthDate = null;
                var typed = ys.Trim();
                text = typed.Length == 4 && !ok ? $"Enter a year between {thisYear - 110} and {thisYear - 15}."
                    : m < 1 && typed.Length == 4 ? "Tap the birth month."
                    : required && (show || _wizardError is not null) ? "Your birth month and year are needed to continue." : null;
            }
            message.Text = text ?? "";
            message.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        }
        var months = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal };
        for (var i = 1; i <= 12; i++)
        {
            var mi = i;
            var b = Btn(MonthNames[i - 1], entry.Month == i ? "TileCobalt" : "PanelBorder", () => { _birthEntry[p] = (mi, _birthEntry[p].Year); Apply(false); Render(); });
            b.Margin = new Thickness(0, 0, 6, 6);
            months.Children.Add(b);
        }
        var year = new TextBox
        {
            Text = entry.Year, Header = "Birth year", PlaceholderText = "YYYY", MaxLength = 4, FontSize = F("FontBody"), MinHeight = Res<double>("TouchTarget"),
            InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } },
        };
        year.TextChanged += (_, _) => { try { _birthEntry[p] = (_birthEntry[p].Month, year.Text ?? ""); if ((year.Text ?? "").Trim().Length is 0 or 4) Apply(false); } catch (Exception ex) { Failed?.Invoke("Birth year", ex); } };
        year.LostFocus += (_, _) => { try { Apply(true); } catch (Exception ex) { Failed?.Invoke("Birth year", ex); } };
        Apply(false);
        return Stack(
            Txt(who, bold: true),
            Row(Field("Name", p.Name, v => p.Name = v), year, Num("Retire at age", p.RetireAge, v => p.RetireAge = Math.Clamp(v, 40, 80)), Num("Plan to age", p.LifeExpectancy, v => p.LifeExpectancy = (int)Math.Clamp(v, 70, 105))),
            Muted("Birth month"), months, message);
    }

    // ---- Field helpers (edit the draft in place; no re-render while typing) ----

    private static Grid Row(params UIElement[] items)
    {
        var g = new Grid { ColumnSpacing = 10 };
        for (var i = 0; i < items.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn((FrameworkElement)items[i], i);
            g.Children.Add(items[i]);
        }
        return g;
    }

    private static UIElement Field(string label, string value, Action<string> set, string? hint = null)
    {
        var box = new TextBox { Text = value, FontSize = F("FontBody"), MinHeight = Res<double>("TouchTarget"), Header = label };
        box.TextChanged += (_, _) => { try { set(box.Text ?? ""); } catch (Exception ex) { Failed?.Invoke(label, ex); } };
        return hint is null ? box : Stack(box, Muted(hint));
    }

    private static UIElement Num(string label, double value, Action<double> set)
    {
        var box = new TextBox
        {
            Text = !double.IsFinite(value) || value == 0 ? "0" : value.ToString(Math.Abs(value) >= 1000 ? "#,0" : "0.##", CultureInfo.InvariantCulture),
            FontSize = F("FontBody"), MinHeight = Res<double>("TouchTarget"), Header = label,
            InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } },
        };
        box.TextChanged += (_, _) =>
        {
            try
            {
                if (double.TryParse((box.Text ?? "").Replace("$", "").Replace(",", "").Replace("%", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)) set(v);
            }
            catch (Exception ex) { Failed?.Invoke(label, ex); }
        };
        box.GotFocus += (_, _) => box.SelectAll();
        return box;
    }

    private static UIElement Toggle(string label, bool value, Action<bool> set)
    {
        var t = new ToggleSwitch { IsOn = value, Header = label, FontSize = F("FontBody"), MinHeight = Res<double>("TouchTarget") };
        t.Toggled += (_, _) => { try { set(t.IsOn); } catch (Exception ex) { Failed?.Invoke(label, ex); } };
        return t;
    }

    private UIElement Choice(string label, string value, (string Id, string Label)[] options, Action<string> set)
    {
        var wrap = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal };
        foreach (var (id, text) in options)
        {
            var b = Btn(text, id == value ? "TileCobalt" : "PanelBorder", () => set(id));
            b.Margin = new Thickness(0, 0, 6, 6);
            wrap.Children.Add(b);
        }
        return Stack(Muted(label), wrap);
    }

    /// <summary>Remove with a second tap within 4 seconds.</summary>
    private UIElement Remove(string key, Action remove)
    {
        var armed = _armed == key;
        return Btn(armed ? "Tap again to remove" : "Remove", armed ? "AlertBrush" : "PanelBorder", () =>
        {
            if (_armed != key)
            {
                _armed = key;
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                t.Tick += (_, _) => { t.Stop(); if (_armed == key) { _armed = null; Render(); } };
                t.Start();
                Render();
                return;
            }
            _armed = null;
            remove();
            Render();
        }, "");
    }
}
