using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Services;
using SideCarTasks.Retirement;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using static SideCarMonitor.Controls.RetirementCharts;

namespace SideCarMonitor.Controls;

/// <summary>
/// The Social Security claiming decision on the kiosk (Stocks > Retirement > Social Security): the call per person with
/// confidence, reasons and what would change it, "claim now or wait a year", benefits by age (today's dollars or with
/// COLAs), break-even curves with crossover markers (real / nominal / after-tax / discounted, discount rate editable),
/// the longevity lens, the plan impact of each claiming choice, spouse and survivor outcomes, and the earnings test.
/// Also the profile editor's Social Security inputs: statement amounts, an earnings record, and a statement import
/// (pictures or a PDF read by Vision, always reviewed before saving).
/// </summary>
public sealed partial class RetirementView
{
    private string _ssTab = "decision";
    private bool _ssCola;
    private string _ssBeMode = "real";
    private Func<Vision?> _vision = () => null;
    private Func<nint> _hwnd = () => 0;
    private SsImportResult? _ssImport;
    private int _ssImportPerson;
    private string? _ssImportNote;
    private bool _ssImportBusy;
    private readonly Dictionary<int, string> _earningsPaste = [];

    /// <summary>The picture reader and window handle for the statement import (set by MainWindow).</summary>
    public void SetImportHelpers(Func<Vision?> vision, Func<nint> hwnd) { _vision = vision; _hwnd = hwnd; }

    private static readonly (string Id, string Label)[] SsTabs =
    [
        ("decision", "Decision"), ("benefits", "Benefit by age"), ("breakeven", "Break-even"), ("longevity", "Longevity"),
        ("impact", "Plan impact"), ("couple", "Spouse & survivor"), ("rules", "Earnings test, tax, Medicare"),
    ];

    private static string Age(double a) => Claiming.Fmt(a);
    private static string Conf(string c) => c switch { "high" => Good, "medium" => Mid, _ => Bad };

    private void RenderSocialSecurity(PlanResult r)
    {
        var d = r.SsDecision;
        if (!d.Available)
        {
            _body.Children.Add(Card(Stack(Txt("Social Security", "FontTitle", bold: true), Txt(d.Headline.Length > 0 ? d.Headline : "No Social Security benefit is in the plan yet."),
                Btn("Enter my statement", "TileCobalt", () => { _section = "profile"; _profileSection = "ss"; Render(); }, ""))));
            return;
        }
        var tabs = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal };
        foreach (var (id, label) in SsTabs)
        {
            if (id == "couple" && d.Couple is null) continue;
            var b = Btn(label, id == _ssTab ? "TileTeal" : "PanelBorder", () => { _ssTab = id; Render(); });
            b.Margin = new Thickness(0, 0, 6, 6);
            tabs.Children.Add(b);
        }
        _body.Children.Add(Card(Stack(Txt("Social Security: when to claim", "FontTitle", bold: true), Txt(d.Headline, bold: true), tabs)));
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

    private void SsDecisionCards(SsDecision d)
    {
        foreach (var x in d.People)
        {
            var c = Stack(Txt(x.Name, "FontTitle", bold: true), SourceLine(x));
            if (x.AlreadyClaimed || x.Recommendation.Age <= 0)
            {
                c.Children.Add(Txt(x.Recommendation.Summary.Length > 0 ? x.Recommendation.Summary : "No benefit of their own to decide on."));
                _body.Children.Add(Card(c));
                continue;
            }
            var rec = x.Recommendation;
            c.Children.Add(Txt($"★ Claim at {Age(rec.Age)}", "FontTitle", B(Conf(rec.Confidence)), bold: true));
            c.Children.Add(Txt(rec.Summary));
            c.Children.Add(Txt("Why", bold: true));
            foreach (var why in rec.Reasons) c.Children.Add(Txt("• " + why));
            c.Children.Add(Txt("What would change my mind", bold: true));
            foreach (var w in rec.ChangeMyMind) c.Children.Add(Muted("• " + w, "FontBody"));
            if (x.NowVsWait is { } n)
                c.Children.Add(Card(Stack(Txt($"Claim now or wait a year? {(n.Verdict == "wait" ? "Wait." : "Claim now.")}", bold: true, color: B(n.Verdict == "wait" ? Good : Mid)), Txt(n.Answer)), n.Verdict == "wait" ? Good : Mid));
            if (rec.Alternatives.Count > 0)
            {
                c.Children.Add(Txt("The alternatives", bold: true));
                c.Children.Add(Table(["Claim at", "Monthly", "Plan success", "vs ★", "Life-table value"],
                    rec.Alternatives.Select(a => new[]
                    {
                        (a.Recommended ? "★ " : "") + a.Label, M(a.Monthly) + "/mo", a.Success is { } s ? P(s) : "", a.SuccessDelta is { } sd ? Pts(sd) : "", a.Recommended ? "best" : Signed(a.ExpectedDelta),
                    })));
            }
            c.Children.Add(Health(x));
            if (x.Dates.Count > 0) c.Children.Add(Muted("Decision dates: " + string.Join(" · ", x.Dates.Select(dd => $"{dd.Label} {Date(dd.Date)}")), "FontBody"));
            _body.Children.Add(Card(c, Conf(rec.Confidence)));
        }
        _body.Children.Add(Card(Muted("A recommendation from your inputs and the life table, not a guarantee. You can apply up to four months before you want benefits to start, at ssa.gov. " + Planner.Disclaimer, "FontBody")));
    }

    private UIElement SourceLine(SsPersonDecision x)
    {
        var s = Stack();
        var text = x.SpousalOnly ? "No work record of their own: the benefit is the spousal one (and the survivor benefit after a death)."
            : $"Full-retirement-age benefit {M(x.Pia)}/month, {x.PiaSourceLabel}. Full retirement age {Age(x.FraAge)}.";
        s.Children.Add(Txt(text, color: B(x.PiaSource == PiaSources.Estimate ? Mid : "#FFFFFF")));
        if (x.PiaSource == PiaSources.Estimate)
            s.Children.Add(Btn("This is a rough estimate: enter or import the statement", "TileAmber", () => { _section = "profile"; _profileSection = "ss"; Render(); }, ""));
        foreach (var n in x.PiaNotes) s.Children.Add(Muted("⚠ " + n, "FontBody"));
        return s;
    }

    private UIElement Health(SsPersonDecision x)
    {
        return Choice($"{x.Name}'s health vs others the same age (shifts the life table; half live past {x.MedianLifespan:0})", x.Health,
            [("below", "Below average"), ("average", "Average"), ("above", "Above average")],
            v => QuickSave(p => { var who = x.Index == 0 ? p.Primary : p.Spouse; if (who is not null) who.Health = v; }));
    }

    /// <summary>Saves one change to the stored profile (not the editor's draft) and recomputes.</summary>
    private void QuickSave(Action<RetirementProfile> change)
    {
        if (_svc is null) return;
        var p = _svc.Profile;
        change(p);
        try { _svc.SaveProfile(p, "kiosk"); _status.Text = "Saved. Updating the plan…"; }
        catch (Exception ex) { _status.Text = "Couldn't save: " + ex.Message; }
    }

    private void SsBenefits(SsDecision d)
    {
        _body.Children.Add(Card(Choice("Show", _ssCola ? "cola" : "today", [("today", "Today's dollars"), ("cola", "With COLAs (first check)")], v => { _ssCola = v == "cola"; Render(); })));
        foreach (var x in d.People.Where(p => p.Table.Count > 0))
        {
            var c = Stack(Txt(x.Name, "FontTitle", bold: true), SourceLine(x),
                Table(["Claim at", "% of FRA benefit", "Monthly", "A year", "Starts"],
                    x.Table.Select(t => new[]
                    {
                        (t.Recommended ? "★ " : "") + t.Label + (t.Planned ? " (plan)" : "") + (t.Past ? " (passed)" : ""), P(t.Factor, 1),
                        M(_ssCola ? t.MonthlyNominal : t.MonthlyToday), M(12 * (_ssCola ? t.MonthlyNominal : t.MonthlyToday)), t.StartYear.ToString(CultureInfo.InvariantCulture),
                    })),
                Muted(x.SpousalOnly ? "Spousal benefit: up to 50% of the worker's full benefit, reduced before full retirement age; no delayed credits after it."
                    : "Before full retirement age the benefit is cut 5/9 of 1% a month for the first 36 months and 5/12 of 1% beyond; after it, delayed credits add 2/3 of 1% a month (8% a year) up to 70."));
            _body.Children.Add(Card(c));
        }
    }

    private void SsBreakevens(SsDecision d)
    {
        var a = d.Assumptions;
        var rate = Stack(Muted("Discount rate (real, about the 10-year TIPS yield)"));
        var rateRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        rateRow.Children.Add(Btn("−0.25%", "PanelBorder", () => QuickSave(p => p.Assumptions.SsDiscountRate = Math.Round(p.Assumptions.SsDiscountRate - 0.0025, 4)), ""));
        rateRow.Children.Add(Txt(P(a.DiscountRate, 2), "FontTitle", bold: true));
        rateRow.Children.Add(Btn("+0.25%", "PanelBorder", () => QuickSave(p => p.Assumptions.SsDiscountRate = Math.Round(p.Assumptions.SsDiscountRate + 0.0025, 4)), ""));
        rate.Children.Add(rateRow);
        _body.Children.Add(Card(Stack(
            Choice("Count the checks", _ssBeMode, [("real", "Today's dollars"), ("nominal", "With COLAs"), ("aftertax", "After tax"), ("discounted", "Discounted")], v => { _ssBeMode = v; Render(); }),
            rate, Muted(a.AfterTax))));
        var colors = new[] { Bad, Mid, Good, SsPrimary, Roth };
        foreach (var x in d.People.Where(p => p.Curves.Count > 0))
        {
            double[] Vals(SsCumCurve c) => _ssBeMode switch { "nominal" => c.Nominal, "aftertax" => c.AfterTax, "discounted" => c.Discounted, _ => c.Real };
            double? Be(SsBreakeven b) => _ssBeMode switch { "nominal" => b.Nominal, "aftertax" => b.AfterTax, "discounted" => b.Discounted, _ => b.Real };
            var series = x.Curves.Select((c, i) => new Series($"{c.Label}: {M(c.Monthly)}/mo", colors[i % colors.Length], Vals(c))).ToList();
            var markers = x.Breakevens.Where(b => Be(b) is not null).Select(b => (Be(b)!.Value, $"{b.Early}→{b.Late}: {Be(b):0.#}", "#E5E7EB")).ToList();
            _body.Children.Add(Card(Stack(
                Txt($"{x.Name}: benefits added up by age", "FontTitle", bold: true),
                Legend(series.Select(s => (s.Name, s.Color))),
                Lines(x.Curves[0].Ages, series, ContentWidth - 40 * RetirementCharts.Scale, 200 * RetirementCharts.Scale, Short, markers),
                Table(["Claim earlier vs later", "Today's $", "With COLAs", "After tax", "Discounted", "Chance to live past"],
                    x.Breakevens.Select(b => new[] { $"{b.Early} vs {b.Late}", B1(b.Real), B1(b.Nominal), B1(b.AfterTax), B1(b.Discounted), P(b.ChancePastReal) })),
                Muted("Where a later claim's line crosses an earlier one, waiting has paid off. Counting with COLAs moves it earlier, discounting later. The chance uses the life table with health."))));
        }
        static string B1(double? v) => v is { } x ? x.ToString("0.#", CultureInfo.InvariantCulture) : "never";
    }

    private void SsLongevity(SsDecision d)
    {
        foreach (var x in d.People.Where(p => p.Longevity.Count > 0))
        {
            var c = Stack(Txt($"{x.Name}: what each choice is worth by how long you live", "FontTitle", bold: true));
            if (x.WaitWinsPast is { } w)
                c.Children.Add(Txt($"If {(x.Index == 0 && x.Name == "You" ? "you live" : x.Name + " lives")} past {w:0.#}, waiting until {Age(x.Recommendation.Age)} wins. The life table gives a {P(x.ChanceLivePastWaitWins)} chance of that.", "FontTitle", B(Good), bold: true));
            var head = new[] { "Claim at" }.Concat(x.DeathAges.Select(a => $"Dies at {a}")).Append("Weighted by life table").ToArray();
            c.Children.Add(Table(head, x.Longevity.Select(l => new[] { (l.Best ? "★ " : "") + l.Label }.Concat(l.ValueAtDeath.Select(v => Short(v))).Append(Short(l.Expected)).ToArray())));
            c.Children.Add(Muted($"Lifetime benefits in today's dollars, discounted at {P(d.Assumptions.DiscountRate, 1)} real. {d.Assumptions.Mortality}"));
            if (x.BreakevenRealYield is { } y && y > d.Assumptions.DiscountRate) c.Children.Add(Txt($"Delaying stops paying only if real (TIPS) yields rise above {P(y, 1)}."));
            if (x.ClaimAndInvest is { } ci)
                c.Children.Add(Txt($"Claim early and invest the checks at {P(ci.Return, 1)} real: delaying to 70 still catches up by {(ci.CatchUpAge62To70 is { } a ? a.ToString("0.#", CultureInfo.InvariantCulture) : "never")}" +
                    (ci.CatchUpEarlyToRecommended is { } r2 ? $"; to {Age(x.Recommendation.Age)} by {r2:0.#}." : ".") + " " + ci.Note));
            c.Children.Add(Health(x));
            _body.Children.Add(Card(c));
        }
    }

    private void SsImpact(PlanResult r)
    {
        var d = r.SsDecision;
        var married = r.Household.Married;
        _body.Children.Add(Card(Stack(Txt("Each claiming choice through the whole plan", "FontTitle", bold: true), Muted(d.PlanNote, "FontBody"),
            Table([married ? "You / spouse" : "Claim at", "Success", "vs plan", "Lifetime tax", "IRMAA yrs", "Bridge", "Conversion room", "2000 start", "Life-table value", "Median left"],
                d.PlanGrid.Select(o => new[]
                {
                    (o.Recommended ? "★ " : "") + o.Label + (o.Planned ? " (plan)" : ""), P(o.Success), Pts(o.SuccessDelta), M(o.LifetimeTax), o.IrmaaYears.ToString(CultureInfo.InvariantCulture),
                    o.BridgeYears > 0 ? $"{o.BridgeYears} yrs · {P(o.BridgePct)}" : "none", o.BridgeRoom > 0 ? M(o.BridgeRoom) : "", o.Survives2000 ? "lasts" : $"runs out {o.RuinAge2000}",
                    Short(o.ExpectedBenefits), T(o.MedianEndWealth),
                })),
            Muted("Bridge: years of portfolio withdrawals between retiring and the last claim, as a share of the portfolio at retirement. Conversion room: the space to the top of each bridge year's bracket. 2000 start: retiring into 2000-2009 returns."))));
        RenderSsLegacy(r);
    }

    private void SsCouple(SsDecision d)
    {
        if (d.Couple is not { } c) return;
        var hi = d.People.FirstOrDefault(p => p.Index == c.HigherEarner)?.Name ?? "The higher earner";
        var s = Stack(Txt("Spouse and survivor", "FontTitle", bold: true));
        foreach (var n in c.Notes) s.Children.Add(Txt("• " + n));
        s.Children.Add(Txt($"The widow(er)'s check if {hi} dies at 80, by {hi}'s claiming age", bold: true));
        s.Children.Add(Table([$"{hi} claims at", $"{hi}'s check", "Survivor's check"], c.Survivor.Select(x => new[] { (x.Recommended ? "★ " : "") + x.Label, M(x.HigherMonthly) + "/mo", M(x.WidowMonthly) + "/mo" })));
        if (c.Spousal is { } sp) s.Children.Add(Txt(sp.Note));
        s.Children.Add(Muted("Survivor benefit: 100% of the deceased's benefit including delayed credits, reduced if the survivor takes it before their own survivor full retirement age; if the deceased claimed early it's at least 82.5% of their full benefit. Deemed filing: one application covers own and spousal benefits."));
        if (c.Combos.Count > 0)
        {
            s.Children.Add(Txt("Best pairs for the couple (life-table weighted, survivor benefits included)", bold: true));
            s.Children.Add(Table(["You / spouse", "Weighted lifetime benefits"], c.Combos.OrderByDescending(x => x.Expected).Take(6).Select(x => new[] { $"{Age(x.PrimaryAge)} / {Age(x.SpouseAge)}", Short(x.Expected) })));
        }
        _body.Children.Add(Card(s));
    }

    private void SsRules(SsDecision d)
    {
        foreach (var x in d.People.Where(p => p.EarningsTest is not null))
        {
            var et = x.EarningsTest!;
            _body.Children.Add(Card(Stack(Txt($"{x.Name}: the earnings test", "FontTitle", bold: true), Txt(et.Note),
                Table(["Claim at", "Withheld a year", "Months withheld", "Benefit share", "After recomputation at FRA"],
                    et.Rows.Select(r => new[] { Age(r.ClaimAge), M(r.WithheldPerYear), r.MonthsWithheld.ToString(CultureInfo.InvariantCulture), P(r.FactorBefore, 1), $"{P(r.FactorAfterRecompute, 1)} ({M(r.MonthlyAfterRecompute)}/mo)" })))));
        }
        var s = Stack(Txt("Taxes, Medicare and the rules", "FontTitle", bold: true));
        foreach (var n in d.Notes) s.Children.Add(Txt("• " + n));
        var a = d.Assumptions;
        s.Children.Add(Muted($"Assumptions: inflation {P(a.Inflation, 1)}, discount rate {P(a.DiscountRate, 2)} real, invested checks {P(a.InvestReturn, 1)} real. {a.AfterTax} {a.Mortality}"));
        _body.Children.Add(Card(s));
    }

    // ---- Profile editor: Social Security inputs ----

    private UIElement SsProfileBlock(RetirementProfile d, PersonProfile p, int index, string who)
    {
        var st = p.SsStatement;
        SsStatement St() => p.SsStatement ??= new SsStatement();
        var c = Stack(Txt(who, bold: true));
        var res = SsInputs.Resolve(p, DateOnly.FromDateTime(DateTime.Now));
        c.Children.Add(Txt(p.NoSocialSecurity ? "No Social Security." : res.Source == PiaSources.None ? "Nothing entered yet." : $"The plan uses {M(res.Pia)}/month at full retirement age — {PiaSources.Label(res.Source)}.",
            color: B(res.Source == PiaSources.Estimate ? Mid : "#FFFFFF")));
        foreach (var n in res.Notes) c.Children.Add(Muted("⚠ " + n, "FontBody"));
        c.Children.Add(Row(
            Num("Monthly at 62", st?.At62 ?? 0, v => St().At62 = Math.Max(0, v)),
            Num("At full retirement age", st?.AtFra > 0 ? st.AtFra : p.SsPia, v => { St().AtFra = Math.Max(0, v); p.SsPia = Math.Max(0, v); }),
            Num("At 70", st?.At70 ?? 0, v => St().At70 = Math.Max(0, v))));
        c.Children.Add(Row(
            Field("Statement date (yyyy-mm-dd)", st?.AsOf?.ToString("yyyy-MM-dd") ?? "", v => St().AsOf = DateOnly.TryParse(v, CultureInfo.InvariantCulture, out var dt) ? dt : null),
            Num("Claim at age (62-70)", p.SsClaimAge, v => p.SsClaimAge = v)));
        c.Children.Add(Muted("Your statement's figures assume you keep working at your current pay until you claim.", "FontBody"));
        if (d.Married && index == 1 && res.Pia <= 0 && !p.NoSocialSecurity)
            c.Children.Add(Muted("No work record? Then the benefit is the spousal one: up to half of your spouse's full-retirement-age benefit (less if started before full retirement age, and only once they've filed), and the survivor benefit after a death.", "FontBody"));
        // Earnings record
        var years = st?.Earnings.Count ?? 0;
        c.Children.Add(Txt(years > 0 ? $"Earnings record: {years} years ({st!.Earnings.Min(e => e.Year)}-{st.Earnings.Max(e => e.Year)}){(years >= 10 ? ", used to compute the benefit with work stopping at your retirement age" : ", needs 10+ years to be used")}." : "Earnings record (optional): makes 'what if I stop working at X' exact.", "FontCaption"));
        var box = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 3 * Res<double>("TouchTarget"), FontSize = F("FontBody"),
            Header = "Paste the earnings record: one year and amount per line (e.g. 2019, 54000)", Text = _earningsPaste.GetValueOrDefault(index, ""),
        };
        box.TextChanged += (_, _) => _earningsPaste[index] = box.Text ?? "";
        c.Children.Add(box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Btn("Use these earnings", "TileCobalt", () =>
        {
            var list = SsImport.ParseEarningsCsv(_earningsPaste.GetValueOrDefault(index, ""));
            if (list.Count == 0) { _ssImportNote = "No 'year, amount' lines found."; Render(); return; }
            St().Earnings = list; St().Source = "csv"; _earningsPaste.Remove(index); _ssImportNote = $"{list.Count} years of earnings added to {who}. Save to use them.";
            Render();
        }, ""));
        if (years > 0) buttons.Children.Add(Remove($"earn-{index}", () => { St().Earnings = []; }));
        buttons.Children.Add(Btn(_ssImportBusy && _ssImportPerson == index ? "Reading…" : "Import my statement (picture or PDF)", "TileTeal", () => _ = ImportStatementAsync(index), ""));
        c.Children.Add(buttons);
        c.Children.Add(Muted("Get it at ssa.gov/myaccount → sign in → 'Plan for retirement' (the benefit by age) and 'Earnings record'; download the statement PDF or take screenshots.", "FontBody"));
        if (_ssImport is { } imp && _ssImportPerson == index) c.Children.Add(ImportReview(p, imp));
        c.Children.Add(Row(
            Choice("Health (for the claiming analysis)", p.Health, [("below", "Below average"), ("average", "Average"), ("above", "Above average")], v => { p.Health = v; Render(); }),
            Choice("Life table", p.Sex.Length == 0 ? (index == 0 ? "male" : "female") : p.Sex, [("male", "Male"), ("female", "Female")], v => { p.Sex = v; Render(); })));
        c.Children.Add(Toggle("No Social Security", p.NoSocialSecurity, v => p.NoSocialSecurity = v));
        return c;
    }

    private UIElement ImportReview(PersonProfile p, SsImportResult imp)
    {
        var st = imp.Statement;
        var lines = new List<string>();
        if (st.AsOf is { } d) lines.Add($"Statement date {d:MMM d, yyyy}");
        if (st.At62 > 0) lines.Add($"At 62: {M(st.At62)}/mo");
        foreach (var (a, v) in st.ByAge.OrderBy(kv => kv.Key)) lines.Add($"At {a}: {M(v)}/mo");
        if (st.AtFra > 0) lines.Add($"At full retirement age{(imp.FraAge is { } f ? $" ({Age(f)})" : "")}: {M(st.AtFra)}/mo");
        if (st.At70 > 0) lines.Add($"At 70: {M(st.At70)}/mo");
        if (st.Earnings.Count > 0) lines.Add($"Earnings record: {st.Earnings.Count} years ({st.Earnings[0].Year}-{st.Earnings[^1].Year})");
        var s = Stack(Txt("Check what was read before saving", bold: true));
        foreach (var l in lines) s.Children.Add(Txt("• " + l));
        if (imp.ImpliedPia > 0) s.Children.Add(Txt($"That means about {M(imp.ImpliedPia)}/month at full retirement age."));
        foreach (var w in imp.Warnings) s.Children.Add(Muted("⚠ " + w, "FontBody"));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(Btn("Use these figures", "TileEmerald", () =>
        {
            var cur = p.SsStatement ??= new SsStatement();
            cur.AsOf = st.AsOf ?? cur.AsOf;
            if (st.At62 > 0) cur.At62 = st.At62;
            if (st.AtFra > 0) { cur.AtFra = st.AtFra; p.SsPia = st.AtFra; }
            if (st.At70 > 0) cur.At70 = st.At70;
            foreach (var (a, v) in st.ByAge) cur.ByAge[a] = v;
            if (st.Earnings.Count > 0) cur.Earnings = st.Earnings;
            cur.Source = "import";
            _ssImport = null; _ssImportNote = "Added. Save to update the plan.";
            Render();
        }, ""));
        row.Children.Add(Btn("Discard", "PanelBorder", () => { _ssImport = null; Render(); }, ""));
        s.Children.Add(row);
        return Card(s, Mid);
    }

    private async Task ImportStatementAsync(int person)
    {
        if (_ssImportBusy) return;
        if (_vision() is not { } vision) { _ssImportNote = "Reading a statement needs the assistant set up (assistant.foundryProject in settings)."; Render(); return; }
        var picker = new Windows.Storage.Pickers.FileOpenPicker { ViewMode = Windows.Storage.Pickers.PickerViewMode.Thumbnail, SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads };
        foreach (var t in new[] { ".pdf", ".png", ".jpg", ".jpeg", ".webp" }) picker.FileTypeFilter.Add(t);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd());
        IReadOnlyList<Windows.Storage.StorageFile> files;
        try { files = await picker.PickMultipleFilesAsync(); }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { _ssImportNote = "Couldn't open the file picker."; Render(); return; }
        if (files.Count == 0) return;
        _ssImportBusy = true; _ssImportPerson = person; _ssImportNote = "Reading the statement…"; Render();
        try
        {
            var pages = new List<byte[]>();
            foreach (var f in files.Take(6))
            {
                if (f.FileType.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(f);
                    for (uint i = 0; i < Math.Min(pdf.PageCount, 6u); i++)
                    {
                        using var page = pdf.GetPage(i);
                        using var ms = new InMemoryRandomAccessStream();
                        await page.RenderToStreamAsync(ms, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = (uint)Math.Min(2000, page.Size.Width * 2.5) });
                        pages.Add(await JpegAsync(ms));
                    }
                }
                else
                {
                    using var stream = await f.OpenReadAsync();
                    pages.Add(await JpegAsync(stream));
                }
            }
            var replies = new List<string>();
            var who = person == 1 ? _draft?.Spouse : _draft?.Primary;
            for (var i = 0; i < pages.Count; i++)
            {
                _ssImportNote = $"Reading page {i + 1} of {pages.Count}…"; Render();
                var jpeg = pages[i];
                try { replies.Add(await Task.Run(() => vision.PromptAsync(jpeg, "image/jpeg", SsImport.VisionPrompt))); }
                catch (Exception ex) { replies.Add(""); _ssImportNote = "A page couldn't be read: " + ex.Message; }
            }
            _ssImport = SsImport.Parse(replies.Where(x => x.Length > 0), who?.BirthDate?.Year ?? DateTime.Now.Year - 60);
            _ssImportNote = null;
        }
        catch (Exception ex) { _ssImportNote = "Couldn't read that file: " + ex.Message; }
        finally { _ssImportBusy = false; Render(); }
    }

    /// <summary>Any picture as a JPEG no bigger than 2400 px on the long side.</summary>
    private static async Task<byte[]> JpegAsync(IRandomAccessStream input)
    {
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output);
        encoder.SetSoftwareBitmap(bitmap);
        var longSide = Math.Max(decoder.PixelWidth, decoder.PixelHeight);
        if (longSide > 2400)
        {
            var scale = 2400.0 / longSide;
            encoder.BitmapTransform.ScaledWidth = (uint)Math.Round(decoder.PixelWidth * scale);
            encoder.BitmapTransform.ScaledHeight = (uint)Math.Round(decoder.PixelHeight * scale);
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        await encoder.FlushAsync();
        output.Seek(0);
        using var mem = new MemoryStream();
        await output.AsStreamForRead().CopyToAsync(mem);
        return mem.ToArray();
    }
}
