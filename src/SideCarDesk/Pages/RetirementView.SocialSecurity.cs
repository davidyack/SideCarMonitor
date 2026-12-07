using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarDesk.Services;
using SideCarTasks.Retirement;
using Windows.Storage.Streams;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The Social Security claiming decision on the desk (Retirement > Social Security): the call per person with
/// confidence, reasons and what would change it, claim now vs wait a year, benefits by age (today's dollars or with
/// COLAs), break-even curves with crossover markers (real / nominal / after-tax / discounted; the discount rate is
/// editable), the longevity lens, the plan impact of each claiming choice, spouse and survivor, the earnings test. Also the
/// profile's Social Security inputs: statement amounts, the earnings record (paste or CSV) and a statement import
/// (pictures or a PDF uploaded to /api/attachments and read by the kiosk's Vision at /api/retirement/ss-import; reviewed
/// before it goes into the profile).
/// </summary>
public sealed partial class RetirementView
{
    private string _ssTab = "decision";
    private bool _ssCola;
    private string _ssBeMode = "real";
    private SsImportResult? _ssImport;
    private int _ssImportPerson;
    private bool _ssImportBusy;
    private readonly Dictionary<int, string> _earningsPaste = [];

    private static readonly (string Key, string Label)[] SsTabs =
    [
        ("decision", "Decision"), ("benefits", "Benefit by age"), ("breakeven", "Break-even"), ("longevity", "Longevity"),
        ("impact", "Plan impact"), ("couple", "Spouse & survivor"), ("rules", "Earnings test, tax, Medicare"),
    ];

    private static string Fa(double a) => Claiming.Fmt(a);
    private static Brush ConfBrush(string c) => c switch { "high" => RetCharts.Good, "medium" => RetCharts.Warning, _ => RetCharts.Serious };

    private void DrawSocialSecurity(PlanResult r)
    {
        var d = r.SsDecision;
        if (!d.Available)
        {
            _body.Children.Add(Sec("Social Security", d.Headline.Length > 0 ? d.Headline : "No Social Security benefit is in the plan yet.",
                Actions(SSecondary("Enter my statement", () => { _open.Add("Social Security"); Go("profile"); return Task.CompletedTask; }, ""))));
            DrawSsLegacy(r);
            return;
        }
        var tabs = new List<UIElement>();
        foreach (var (key, label) in SsTabs)
        {
            if (key == "couple" && d.Couple is null) continue;
            var k = key;
            tabs.Add(key == _ssTab ? SPrimary(label, () => Task.CompletedTask) : SQuiet(label, () => { _ssTab = k; Draw(); }));
        }
        _body.Children.Add(Sec("Social Security: when to claim", d.Headline, Actions(tabs.ToArray())));
        switch (_ssTab)
        {
            case "benefits": SsBenefits(d); break;
            case "breakeven": SsBreakevens(d); break;
            case "longevity": SsLongevity(d); break;
            case "impact": SsImpact(r); break;
            case "couple": SsCouple(d); break;
            case "rules": SsRules(d); break;
            default: SsDecisionCards(d); break;
        }
    }

    private UIElement SourceLine(SsPersonDecision x)
    {
        var sp = new StackPanel { Spacing = 4 };
        var text = x.SpousalOnly ? "No work record of their own: the benefit is the spousal one (and the survivor benefit after a death)."
            : $"Full-retirement-age benefit {M(x.Pia)}/month, {x.PiaSourceLabel}. Full retirement age {Fa(x.FraAge)}.";
        sp.Children.Add(new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = x.PiaSource == PiaSources.Estimate ? RetCharts.Warning : RetCharts.Ink });
        if (x.PiaSource == PiaSources.Estimate)
            sp.Children.Add(Actions(SSecondary("Rough estimate: enter or import your statement", () => { _open.Add("Social Security"); Go("profile"); return Task.CompletedTask; }, "")));
        foreach (var n in x.PiaNotes) sp.Children.Add(Muted("⚠ " + n, 12));
        return sp;
    }

    private void SsDecisionCards(SsDecision d)
    {
        foreach (var x in d.People)
        {
            if (x.AlreadyClaimed || x.Recommendation.Age <= 0)
            {
                _body.Children.Add(Sec(x.Name, null, SourceLine(x), Muted(x.Recommendation.Summary.Length > 0 ? x.Recommendation.Summary : "No benefit of their own to decide on.", 13)));
                continue;
            }
            var rec = x.Recommendation;
            var head = new StackPanel { Spacing = 6 };
            head.Children.Add(new TextBlock { Text = $"★ Claim at {Fa(rec.Age)}", FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = ConfBrush(rec.Confidence) });
            head.Children.Add(Badge($"{rec.Confidence} confidence", ConfBrush(rec.Confidence)));
            head.Children.Add(new TextBlock { Text = rec.Summary, FontSize = 14, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
            UIElement? nw = null;
            if (x.NowVsWait is { } n)
            {
                var b = new StackPanel { Spacing = 4 };
                b.Children.Add(new TextBlock { Text = $"Claim now or wait a year? {(n.Verdict == "wait" ? "Wait." : "Claim now.")}", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = n.Verdict == "wait" ? RetCharts.Good : RetCharts.Warning });
                b.Children.Add(new TextBlock { Text = n.Answer, FontSize = 13, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                nw = Card(b);
            }
            var alt = rec.Alternatives.Count == 0 ? null : Table(["Claim at", "Monthly", "Plan success", "vs ★", "Life-table value"],
                rec.Alternatives.Select(a => new TRow([(a.Recommended ? "★ " : "") + a.Label, M(a.Monthly) + "/mo", a.Success is { } s ? P(s) : "", a.SuccessDelta is { } sd ? Pts(sd) : "", a.Recommended ? "best" : Dm(a.ExpectedDelta)], a.Recommended)));
            var health = QuickPick($"Health vs others the same age (half live past {x.MedianLifespan:0})", [("below", "Below average"), ("average", "Average"), ("above", "Above average")], x.Health,
                v => QuickSaveAsync(p => { var who = x.Index == 0 ? p.Primary : p.Spouse; if (who is not null) who.Health = v; }));
            _body.Children.Add(Sec(x.Name, null, SourceLine(x), head,
                Cap("Why"), Bullets(rec.Reasons), Cap("What would change my mind"), Bullets(rec.ChangeMyMind), nw,
                alt is null ? null : Cap("The alternatives"), alt, health,
                x.Dates.Count > 0 ? Muted("Decision dates: " + string.Join(" · ", x.Dates.Select(dd => $"{dd.Label} {Date(dd.Date)}")), 12) : null));
        }
        _body.Children.Add(Muted("A recommendation from your inputs and the life table, not a guarantee. You can apply up to four months before benefits start, at ssa.gov. " + Planner.Disclaimer, 12));
    }

    /// <summary>A picker that saves straight away (not part of the profile editor's unsaved changes).</summary>
    private ComboBox QuickPick(string header, (string Key, string Label)[] items, string selected, Func<string, Task> save)
    {
        var cb = new ComboBox { Header = header, Width = 320 };
        foreach (var (k, l) in items) { var it = new ComboBoxItem { Content = l, Tag = k }; cb.Items.Add(it); if (k == selected) cb.SelectedItem = it; }
        cb.SelectionChanged += (_, _) => { if (cb.SelectedItem is ComboBoxItem { Tag: string k } && k != selected) Later(() => _ = save(k)); };
        return cb;
    }

    /// <summary>Saves one change to the stored profile and recomputes (refused while the editor has unsaved changes).</summary>
    private async Task QuickSaveAsync(Action<RetirementProfile> change)
    {
        try
        {
            if (_dirty) { _desk.Say("Save or discard your profile changes first.", error: true); return; }
            await EnsureProfileAsync();
            if (_edit is null) return;
            change(_edit);
            await SaveProfileAsync(false);
        }
        catch (Exception ex) { Fail("Saving", ex); }
    }

    private void SsBenefits(SsDecision d)
    {
        _body.Children.Add(Actions(
            _ssCola ? SQuiet("Today's dollars", () => { _ssCola = false; Draw(); }) : SPrimary("Today's dollars", () => Task.CompletedTask),
            _ssCola ? SPrimary("With COLAs (first check)", () => Task.CompletedTask) : SQuiet("With COLAs (first check)", () => { _ssCola = true; Draw(); })));
        foreach (var x in d.People.Where(p => p.Table.Count > 0))
            _body.Children.Add(Sec(x.Name, null, SourceLine(x),
                Table(["Claim at", "% of FRA benefit", "Monthly", "A year", "Starts"],
                    x.Table.Select(t => new TRow([(t.Recommended ? "★ " : "") + t.Label + (t.Planned ? " (plan)" : "") + (t.Past ? " (passed)" : ""), P(t.Factor, "0.0"),
                        M(_ssCola ? t.MonthlyNominal : t.MonthlyToday), M(12 * (_ssCola ? t.MonthlyNominal : t.MonthlyToday)), t.StartYear.ToString(Us)], t.Recommended))),
                Muted(x.SpousalOnly ? "Spousal benefit: up to 50% of the worker's full benefit, reduced before full retirement age; no delayed credits after it."
                    : "Before full retirement age the benefit is cut 5/9 of 1% a month for the first 36 months and 5/12 of 1% beyond; after it, delayed credits add 2/3 of 1% a month (8% a year) up to 70.", 12)));
    }

    private void SsBreakevens(SsDecision d)
    {
        var a = d.Assumptions;
        var modes = new[] { ("real", "Today's dollars"), ("nominal", "With COLAs"), ("aftertax", "After tax"), ("discounted", "Discounted") };
        var rate = Actions(Muted("Discount rate (real, about the 10-year TIPS yield):", 13),
            SQuiet("−0.25%", () => QuickSaveAsync(p => p.Assumptions.SsDiscountRate = Math.Round(p.Assumptions.SsDiscountRate - 0.0025, 4)), ""),
            new TextBlock { Text = P(a.DiscountRate, "0.00"), FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
            SQuiet("+0.25%", () => QuickSaveAsync(p => p.Assumptions.SsDiscountRate = Math.Round(p.Assumptions.SsDiscountRate + 0.0025, 4)), ""));
        _body.Children.Add(Sec("Count the checks", a.AfterTax,
            Actions(modes.Select(m => (UIElement)(m.Item1 == _ssBeMode ? SPrimary(m.Item2, () => Task.CompletedTask) : SQuiet(m.Item2, () => { _ssBeMode = m.Item1; Draw(); }))).ToArray()), rate));
        var palette = new[] { RetCharts.Red, RetCharts.Yellow, RetCharts.Green, RetCharts.Blue, RetCharts.Violet };
        foreach (var x in d.People.Where(p => p.Curves.Count > 0))
        {
            double[] Vals(SsCumCurve c) => _ssBeMode switch { "nominal" => c.Nominal, "aftertax" => c.AfterTax, "discounted" => c.Discounted, _ => c.Real };
            double? Be(SsBreakeven b) => _ssBeMode switch { "nominal" => b.Nominal, "aftertax" => b.AfterTax, "discounted" => b.Discounted, _ => b.Real };
            var lines = x.Curves.Select((c, i) => (c.Label, (Brush)palette[i % palette.Length], c.Ages.Select(v => (double)v).ToArray(), Vals(c), false)).ToList();
            var markers = x.Breakevens.Where(b => Be(b) is not null).Select(b => (Be(b)!.Value, $"{b.Early}→{b.Late}: {Be(b):0.#}")).ToList();
            var chart = RetCharts.Lines(lines, K, v => Age(v), age => $"Age {Age(age)}\n" + string.Join("\n", x.Curves.Select(c =>
            {
                var idx = Array.IndexOf(c.Ages, (int)Math.Round(age));
                var vals = Vals(c);
                return $"{c.Label}: {(idx >= 0 && idx < vals.Length ? M(vals[idx]) : "--")}";
            })), null, 300, 5, markers);
            _body.Children.Add(Sec($"{x.Name}: benefits added up by age", "Where a later claim's line crosses an earlier one, waiting has paid off. With COLAs it moves earlier, discounted later.",
                chart, RetCharts.Legend(x.Curves.Select((c, i) => ($"{c.Label} · {M(c.Monthly)}/mo", (Brush)palette[i % palette.Length], true, false))),
                Table(["Claim earlier vs later", "Today's $", "With COLAs", "After tax", "Discounted", "Chance to live past"],
                    x.Breakevens.Select(b => new TRow([$"{b.Early} vs {b.Late}", B1(b.Real), B1(b.Nominal), B1(b.AfterTax), B1(b.Discounted), P(b.ChancePastReal)])))));
        }
        static string B1(double? v) => v is { } x ? x.ToString("0.#", Us) : "never";
    }

    private void SsLongevity(SsDecision d)
    {
        foreach (var x in d.People.Where(p => p.Longevity.Count > 0))
        {
            var items = new List<UIElement?>();
            if (x.WaitWinsPast is { } w)
                items.Add(new TextBlock { Text = $"If {(x.Name == "You" ? "you live" : x.Name + " lives")} past {w:0.#}, waiting until {Fa(x.Recommendation.Age)} wins — a {P(x.ChanceLivePastWaitWins)} chance on the life table.", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = RetCharts.Good, TextWrapping = TextWrapping.Wrap });
            var head = new[] { "Claim at" }.Concat(x.DeathAges.Select(a => $"Dies at {a}")).Append("Life-table weighted").ToArray();
            items.Add(Table(head, x.Longevity.Select(l => new TRow(new[] { (l.Best ? "★ " : "") + l.Label }.Concat(l.ValueAtDeath.Select(K)).Append(K(l.Expected)).ToArray(), l.Best))));
            items.Add(Muted($"Lifetime benefits in today's dollars, discounted at {P(d.Assumptions.DiscountRate, "0.0")} real. {d.Assumptions.Mortality}", 12));
            if (x.BreakevenRealYield is { } y && y > d.Assumptions.DiscountRate) items.Add(Muted($"Delaying stops paying only if real (TIPS) yields rise above {P(y, "0.0")}.", 13));
            if (x.ClaimAndInvest is { } ci)
                items.Add(Muted($"Claim early and invest the checks at {P(ci.Return, "0.0")} real: delaying to 70 still catches up by {(ci.CatchUpAge62To70 is { } c7 ? c7.ToString("0.#", Us) : "never")}" +
                    (ci.CatchUpEarlyToRecommended is { } r2 ? $"; to {Fa(x.Recommendation.Age)} by {r2:0.#}." : ".") + " " + ci.Note, 13));
            _body.Children.Add(Sec($"{x.Name}: what each choice is worth by how long you live", null, items.ToArray()));
        }
    }

    private void SsImpact(PlanResult r)
    {
        var d = r.SsDecision;
        var married = r.Household.Married;
        _body.Children.Add(Sec("Each claiming choice through the whole plan", d.PlanNote,
            Table([married ? "You / spouse" : "Claim at", "Success", "vs plan", "Lifetime tax", "IRMAA yrs", "Bridge", "Conversion room", "2000 start", "Life-table value", "Median left"],
                d.PlanGrid.Select(o => new TRow([(o.Recommended ? "★ " : "") + o.Label + (o.Planned ? " (plan)" : ""), P(o.Success), Pts(o.SuccessDelta), K(o.LifetimeTax), o.IrmaaYears.ToString(Us),
                    o.BridgeYears > 0 ? $"{o.BridgeYears} yrs · {P(o.BridgePct)}" : "none", o.BridgeRoom > 0 ? K(o.BridgeRoom) : "", o.Survives2000 ? "lasts" : $"runs out {o.RuinAge2000}",
                    K(o.ExpectedBenefits), Tot(o.MedianEndWealth)], o.Recommended)), 1.6),
            Muted("Bridge: years of portfolio withdrawals between retiring and the last claim, as a share of the portfolio at retirement. Conversion room: space to the top of each bridge year's bracket. 2000 start: retiring into 2000-2009 returns.", 12)));
        DrawSsLegacy(r);
    }

    private void SsCouple(SsDecision d)
    {
        if (d.Couple is not { } c) return;
        var hi = d.People.FirstOrDefault(p => p.Index == c.HigherEarner)?.Name ?? "The higher earner";
        _body.Children.Add(Sec("Spouse and survivor", null, Bullets(c.Notes),
            Cap($"The widow(er)'s check if {hi} dies at 80"),
            Table([$"{hi} claims at", $"{hi}'s check", "Survivor's check"], c.Survivor.Select(x => new TRow([(x.Recommended ? "★ " : "") + x.Label, M(x.HigherMonthly) + "/mo", M(x.WidowMonthly) + "/mo"], x.Recommended))),
            c.Spousal is { } sp ? Muted(sp.Note, 13) : null,
            Muted("Survivor benefit: 100% of the deceased's benefit including delayed credits, reduced if taken before the survivor's own survivor full retirement age; if the deceased claimed early, at least 82.5% of their full benefit. Deemed filing: one application covers own and spousal benefits.", 12),
            c.Combos.Count > 0 ? Cap("Best pairs for the couple (life-table weighted, survivor benefits included)") : null,
            c.Combos.Count > 0 ? Table(["You / spouse", "Weighted lifetime benefits"], c.Combos.OrderByDescending(x => x.Expected).Take(6).Select(x => new TRow([$"{Fa(x.PrimaryAge)} / {Fa(x.SpouseAge)}", K(x.Expected)]))) : null));
    }

    private void SsRules(SsDecision d)
    {
        foreach (var x in d.People.Where(p => p.EarningsTest is not null))
        {
            var et = x.EarningsTest!;
            _body.Children.Add(Sec($"{x.Name}: the earnings test", et.Note,
                Table(["Claim at", "Withheld a year", "Months withheld", "Benefit share", "After recomputation at FRA"],
                    et.Rows.Select(r => new TRow([Fa(r.ClaimAge), M(r.WithheldPerYear), r.MonthsWithheld.ToString(Us), P(r.FactorBefore, "0.0"), $"{P(r.FactorAfterRecompute, "0.0")} ({M(r.MonthlyAfterRecompute)}/mo)"])))));
        }
        var a = d.Assumptions;
        _body.Children.Add(Sec("Taxes, Medicare and the rules", null, Bullets(d.Notes),
            Muted($"Assumptions: inflation {P(a.Inflation, "0.0")}, discount rate {P(a.DiscountRate, "0.00")} real, invested checks {P(a.InvestReturn, "0.0")} real. {a.AfterTax} {a.Mortality}", 12)));
    }

    // ---- Profile: Social Security inputs ----

    private static string SsSummary(PersonProfile p)
    {
        var r = SsInputs.Resolve(p, DateOnly.FromDateTime(DateTime.Today));
        return r.Source switch { PiaSources.None => " (no benefit)", PiaSources.Estimate => $" (rough estimate {M(r.Pia)}/mo at FRA)", _ => $" ({M(r.Pia)}/mo at FRA, {PiaSources.Label(r.Source)})" };
    }

    /// <summary>Owner: you / spouse / joint (joint only for taxable, cash and property, explained inline).</summary>
    private UIElement OwnerPick(string type, int owner, Action<int> set)
    {
        var e = _edit!;
        var items = new List<(string, string)>(Owners);
        var joint = AccountOwners.AllowsJoint(type);
        if (joint) items.Add(("2", "Joint"));
        var pick = Pick("Owner", items.ToArray(), AccountOwners.Normalize(owner, type, e.Married).ToString(Us), v => set(int.Parse(v, Us)), null, 200);
        if (!joint) ToolTipService.SetToolTip(pick, AccountOwners.JointNotAllowed);
        return joint ? pick : new StackPanel { Spacing = 2, Children = { pick, Muted("Retirement accounts are one person's (no joint IRAs).", 11) } };
    }

    private UIElement SsFields()
    {
        var sp = new StackPanel { Spacing = 12 };
        sp.Children.Add(Muted("Enter what your my Social Security statement shows (ssa.gov/myaccount → Plan for retirement): the monthly benefit at 62, at full retirement age and/or at 70. Any one is enough; several are cross-checked. Or import the statement. Without them the plan uses a rough estimate from your wages.", 13));
        foreach (var (p, i) in People.Select((p, i) => (p, i)))
        {
            var person = p; var idx = i;
            SsStatement St() => person.SsStatement ??= new SsStatement();
            var st = person.SsStatement;
            var res = SsInputs.Resolve(person, DateOnly.FromDateTime(DateTime.Today));
            sp.Children.Add(Cap(Who(person, i == 0)));
            sp.Children.Add(new TextBlock
            {
                Text = person.NoSocialSecurity ? "Not covered by Social Security." : res.Source == PiaSources.None ? "Nothing entered yet." : $"The plan uses {M(res.Pia)}/month at full retirement age — {PiaSources.Label(res.Source)}.",
                FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = res.Source == PiaSources.Estimate ? RetCharts.Warning : RetCharts.Ink,
            });
            foreach (var n in res.Notes) sp.Children.Add(Muted("⚠ " + n, 12));
            sp.Children.Add(Fields(
                Money("Monthly at 62", st?.At62 ?? 0, v => St().At62 = v, "From the statement's 'at 62' line, today's dollars.", 10_000),
                Money("At full retirement age", st?.AtFra > 0 ? st.AtFra : person.SsPia, v => { St().AtFra = v; person.SsPia = v; }, "The statement's full-retirement-age figure (the PIA).", 10_000),
                Money("At 70", st?.At70 ?? 0, v => St().At70 = v, "From the statement's 'at 70' line.", 10_000),
                DateBox("Statement date", st?.AsOf, v => St().AsOf = v),
                Num("Claim at age", person.SsClaimAge, v => person.SsClaimAge = v, 62, 70, 1, "62 to 70. Each year of delay past full retirement age adds 8%.", 1)));
            sp.Children.Add(Muted("Your statement's figures assume you keep working at your current pay until you claim.", 12));
            if (_edit!.Married && i == 1 && res.Pia <= 0 && !person.NoSocialSecurity)
                sp.Children.Add(Muted("No work record? Then the benefit is the spousal one: up to half of your spouse's full-retirement-age benefit (less before full retirement age, and only once they've filed), and the survivor benefit after a death.", 12));
            var years = st?.Earnings.Count ?? 0;
            sp.Children.Add(Muted(years > 0 ? $"Earnings record: {years} years ({st!.Earnings.Min(e => e.Year)}-{st.Earnings.Max(e => e.Year)}){(years >= 10 ? ", used to compute the benefit with work stopping at the retirement age." : "; 10+ years needed before it's used.")}" : "Earnings record (optional): makes 'what if I stop working at X' exact.", 12));
            var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80, Width = 520, HorizontalAlignment = HorizontalAlignment.Left, Header = "Paste the earnings record (year, amount per line) or a CSV", Text = _earningsPaste.GetValueOrDefault(idx, "") };
            box.TextChanged += (_, _) => _earningsPaste[idx] = box.Text ?? "";
            sp.Children.Add(box);
            sp.Children.Add(Actions(
                SSecondary("Use these earnings", () =>
                {
                    var list = SsImport.ParseEarningsCsv(_earningsPaste.GetValueOrDefault(idx, ""));
                    if (list.Count == 0) { _desk.Say("No 'year, amount' lines found.", error: true); return Task.CompletedTask; }
                    St().Earnings = list; St().Source = "csv"; _earningsPaste.Remove(idx); MarkDirty(); Draw();
                    _desk.Say($"{list.Count} years of earnings added. Save the profile to use them.");
                    return Task.CompletedTask;
                }, ""),
                SSecondary("Load a CSV file…", () => LoadEarningsCsvAsync(idx), ""),
                SPrimary(_ssImportBusy && _ssImportPerson == idx ? "Reading…" : "Import my statement (pictures or PDF)", () => ImportStatementAsync(idx), ""),
                years > 0 ? SQuiet("Clear the earnings record", () => { St().Earnings = []; MarkDirty(); Draw(); }, "") : new Border()));
            if (_ssImport is { } imp && _ssImportPerson == idx) sp.Children.Add(ImportReview(person, imp));
            sp.Children.Add(Fields(
                Pick("Health (claiming analysis)", [("below", "Below average"), ("average", "Average"), ("above", "Above average")], person.Health, v => person.Health = v, null, 220),
                Pick("Life table", [("male", "Male"), ("female", "Female")], person.Sex.Length == 0 ? (i == 0 ? "male" : "female") : person.Sex, v => person.Sex = v, null, 160),
                Chk("Not covered by Social Security", person.NoSocialSecurity, v => person.NoSocialSecurity = v)));
        }
        return sp;
    }

    private UIElement ImportReview(PersonProfile p, SsImportResult imp)
    {
        var st = imp.Statement;
        var lines = new List<string>();
        if (st.AsOf is { } d) lines.Add($"Statement date {d:MMM d, yyyy}");
        if (st.At62 > 0) lines.Add($"At 62: {M(st.At62)}/mo");
        foreach (var (a, v) in st.ByAge.OrderBy(kv => kv.Key)) lines.Add($"At {a}: {M(v)}/mo");
        if (st.AtFra > 0) lines.Add($"At full retirement age{(imp.FraAge is { } f ? $" ({Fa(f)})" : "")}: {M(st.AtFra)}/mo");
        if (st.At70 > 0) lines.Add($"At 70: {M(st.At70)}/mo");
        if (st.Earnings.Count > 0) lines.Add($"Earnings record: {st.Earnings.Count} years ({st.Earnings[0].Year}-{st.Earnings[^1].Year})");
        if (imp.ImpliedPia > 0) lines.Add($"That means about {M(imp.ImpliedPia)}/month at full retirement age");
        var sp = new StackPanel { Spacing = 6 };
        sp.Children.Add(new TextBlock { Text = "Check what was read before using it", FontSize = 15, FontWeight = FontWeights.SemiBold });
        sp.Children.Add(Bullets(lines));
        foreach (var w in imp.Warnings) sp.Children.Add(Muted("⚠ " + w, 12));
        sp.Children.Add(Actions(
            SPrimary("Use these figures", () =>
            {
                var cur = p.SsStatement ??= new SsStatement();
                cur.AsOf = st.AsOf ?? cur.AsOf;
                if (st.At62 > 0) cur.At62 = st.At62;
                if (st.AtFra > 0) { cur.AtFra = st.AtFra; p.SsPia = st.AtFra; }
                if (st.At70 > 0) cur.At70 = st.At70;
                foreach (var (a, v) in st.ByAge) cur.ByAge[a] = v;
                if (st.Earnings.Count > 0) cur.Earnings = st.Earnings;
                cur.Source = "import";
                _ssImport = null; MarkDirty(); Draw();
                _desk.Say("Statement figures added. Save the profile to update the plan.");
                return Task.CompletedTask;
            }, ""),
            SQuiet("Discard", () => { _ssImport = null; Draw(); }, "")));
        return Card(sp);
    }

    private async Task LoadEarningsCsvAsync(int idx)
    {
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(_desk.WindowId) { SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.Downloads };
            picker.FileTypeFilter.Add(".csv"); picker.FileTypeFilter.Add(".txt");
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            _earningsPaste[idx] = await File.ReadAllTextAsync(file.Path);
            Draw();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { _desk.Say($"Couldn't open that file: {ex.Message}", error: true); }
    }

    private async Task ImportStatementAsync(int person)
    {
        if (_ssImportBusy) return;
        IReadOnlyList<string> paths;
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(_desk.WindowId)
            {
                SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.Downloads,
                ViewMode = Microsoft.Windows.Storage.Pickers.PickerViewMode.Thumbnail,
            };
            foreach (var ext in new[] { ".pdf", ".png", ".jpg", ".jpeg", ".webp", ".bmp" }) picker.FileTypeFilter.Add(ext);
            var picked = await picker.PickMultipleFilesAsync();
            if (picked is null || picked.Count == 0) return;
            paths = picked.Select(p => p.Path).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { _desk.Say($"Couldn't open the picker: {ex.Message}", error: true); return; }
        _ssImportBusy = true; _ssImportPerson = person; Draw();
        try
        {
            // PDFs become one picture per page (up to 6); pictures are downscaled JPEGs. Then up to the kiosk.
            var images = new List<PendingImage>();
            foreach (var path in paths.Take(6))
            {
                if (Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
                    var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(file);
                    for (uint i = 0; i < Math.Min(pdf.PageCount, 6u); i++)
                    {
                        using var page = pdf.GetPage(i);
                        using var ms = new InMemoryRandomAccessStream();
                        await page.RenderToStreamAsync(ms, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = (uint)Math.Min(2000, page.Size.Width * 2.5) });
                        ms.Seek(0);
                        images.Add(await ImageAttachments.FromStreamAsync(ms));
                    }
                }
                else images.Add(await ImageAttachments.FromFileAsync(path));
            }
            _desk.Say($"Reading {images.Count} page{(images.Count == 1 ? "" : "s")} on the kiosk…");
            var ids = new JsonArray();
            foreach (var img in images.Take(8)) ids.Add(await _desk.Client.UploadAttachmentAsync(img.File));
            var (status, body) = await _desk.Client.PostOnceAsync("/api/retirement/ss-import", new JsonObject { ["attachments"] = ids, ["person"] = person }, TimeSpan.FromMinutes(4));
            if (status == 404) { _desk.Say("The kiosk needs an update to read statements.", error: true); return; }
            if (status is < 200 or > 299 || body?["result"] is not JsonObject ro) { _desk.Say("Statement: " + (Str(body, "error") ?? $"the kiosk refused it (HTTP {status})"), error: true); return; }
            _ssImport = JsonSerializer.Deserialize<SsImportResult>(ro.ToJsonString(), RetirementProfile.Json);
            ImageAttachments.Delete(images.Select(i => i.File));
        }
        catch (KioskOfflineException) { _desk.Say("Kiosk out of reach: reading a statement needs the kiosk.", error: true); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or JsonException)
        {
            _desk.Say("Statement: " + ex.Message, error: true);
        }
        finally { _ssImportBusy = false; Draw(); }
    }
}
