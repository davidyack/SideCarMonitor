using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using SideCarTasks.Retirement;
using static SideCarMonitor.Controls.RetirementCharts;

namespace SideCarMonitor.Controls;

/// <summary>
/// Progressive setup on the kiosk: Quick start (one screen: birth month / year, married or single, retirement age, one
/// spending number or a typical figure, optional pay → "See my plan"), the accuracy meter with the "Improve your plan"
/// checklist and the assumed values on the Plan section. A checklist item or an assumed value opens just its profile
/// section (focus mode); saving it marks the item entered and recomputes. "Skip — use the estimate" hides an item.
/// </summary>
public sealed partial class RetirementView
{
    private QuickStartInput? _qs;
    private bool _qsTypical = true;
    private string _qsYear = "", _qsSpouseYear = "";
    private string? _qsError;
    // Focus mode: one profile section opened from a checklist item / assumed value (null = the whole editor).
    private string? _focusItem;
    private string? _focusTitle;
    private readonly HashSet<string> _visited = [];

    /// <summary>Checklist / assumption section → the kiosk editor's section.</summary>
    private static string EditorSection(string section) => section switch
    {
        "healthcare" or "magi" => "spending",
        "outside" or "basis" => "assets",
        "income" => "goals",
        "household" or "work" or "ss" or "spending" or "accounts" or "strategy" or "estate" or "goals" or "assets" => section,
        _ => "household",
    };

    /// <summary>Accuracy items a saved editor section counts as entered.</summary>
    private static string[] ItemsFor(string editorSection) => editorSection switch
    {
        "household" => ["household", Accuracy.Birth],
        "work" => [Accuracy.Work],
        "ss" => [Accuracy.Ss],
        "spending" => [Accuracy.Spending, Accuracy.Healthcare, Accuracy.Magi],
        "accounts" => [Accuracy.Accounts],
        "assets" => [Accuracy.Outside],
        "goals" => [Accuracy.Income],
        _ => [],
    };

    // ---- Quick start ----

    private void RenderQuickStart()
    {
        if (_qs is null)
        {
            var prof = _svc!.Profile;
            _qs = new QuickStartInput
            {
                Married = prof.Married, BirthYear = prof.Primary.BirthDate?.Year ?? 0, BirthMonth = prof.Primary.BirthDate?.Month ?? 0,
                SpouseBirthYear = prof.Spouse?.BirthDate?.Year, SpouseBirthMonth = prof.Spouse?.BirthDate?.Month,
                RetireAge = prof.Primary.RetireAge,
                Income = prof.Primary.Wages + prof.Primary.BusinessIncome is var w and > 0 ? w : null,
            };
            _qsYear = _qs.BirthYear > 0 ? _qs.BirthYear.ToString(CultureInfo.InvariantCulture) : "";
            _qsSpouseYear = _qs.SpouseBirthYear is { } sy ? sy.ToString(CultureInfo.InvariantCulture) : "";
        }
        var q = _qs;
        var c = Stack(
            Txt("Quick start", "FontTitle", bold: true),
            Muted("Four answers and you'll see your plan. Everything else starts from clearly labelled estimates you can replace over time; the plan tells you which ones matter most.", "FontBody"),
            Choice("Household", q.Married ? "married" : "single", [("married", "Married"), ("single", "Single")], v => { q.Married = v == "married"; Render(); }));
        c.Children.Add(BirthPicker("Your birth month and year", q.BirthMonth, _qsYear, m => q.BirthMonth = m, y => _qsYear = y));
        if (q.Married) c.Children.Add(BirthPicker("Your spouse's birth month and year", q.SpouseBirthMonth ?? 0, _qsSpouseYear, m => q.SpouseBirthMonth = m, y => _qsSpouseYear = y));
        c.Children.Add(Row(Num("Retire at age", q.RetireAge, v => q.RetireAge = v), q.Married ? Num("Spouse retires at age (blank = same)", q.SpouseRetireAge ?? 0, v => q.SpouseRetireAge = v > 0 ? v : null) : new Border()));
        c.Children.Add(Txt("Spending in retirement", bold: true));
        c.Children.Add(Toggle("Use a typical figure", _qsTypical, v => { _qsTypical = v; Render(); }));
        var pay = (q.Income ?? 0) + (q.Married ? q.SpouseIncome ?? 0 : 0);
        if (_qsTypical) c.Children.Add(Muted($"The plan will use {QuickStart.TypicalSpendingNote(pay, q.Married)}, before taxes and healthcare (the plan adds those). Add your pay below for a figure based on it.", "FontBody"));
        else c.Children.Add(Num("Spending a year (today's dollars, before taxes and healthcare)", q.Spending ?? 0, v => q.Spending = v));
        c.Children.Add(Row(Num("Your pay a year (optional)", q.Income ?? 0, v => q.Income = v > 0 ? v : null),
            q.Married ? Num("Spouse's pay a year (optional)", q.SpouseIncome ?? 0, v => q.SpouseIncome = v > 0 ? v : null) : new Border()));
        var n = _svc!.Portfolios().Count;
        c.Children.Add(Muted(n > 0
            ? $"Your {n} Stocks portfolio{(n == 1 ? " is" : "s are")} linked automatically, with the account type guessed from the name (Roth, IRA, brokerage…). Social Security, healthcare and returns start from estimates."
            : "No Stocks portfolios yet: the plan starts with no savings. Add accounts in Stocks, or later under Other assets.", "FontBody"));
        c.Children.Add(Btn("See my plan", "TileEmerald", RunQuickStart, ""));
        if (_qsError is { } e) c.Children.Add(Txt("⚠ " + e, color: B(Bad)));
        c.Children.Add(Btn("I'd rather fill in everything (full profile)", "PanelBorder", () => { _section = "profile"; _focusItem = null; Render(); }, ""));
        _body.Children.Add(Card(c));
        _body.Children.Add(Muted(Planner.Disclaimer));
    }

    private void RunQuickStart()
    {
        var q = _qs!;
        q.BirthYear = int.TryParse(_qsYear.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var y) ? y : 0;
        q.SpouseBirthYear = int.TryParse(_qsSpouseYear.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var sy) ? sy : null;
        if (_qsTypical) q.Spending = null;
        var (ok, problems) = _svc!.QuickStart(q, "kiosk");
        if (!ok) { _qsError = string.Join(" ", problems); Render(); return; }
        _qsError = null;
        _qs = null;
        _draft = null;
        _draftNote = null;
        _section = "plan";
        Render();
        _scroll.ChangeView(null, 0, null, true);
    }

    /// <summary>Birth month (12 big buttons) and a 4-digit year (number keypad).</summary>
    private UIElement BirthPicker(string label, int month, string year, Action<int> setMonth, Action<string> setYear)
    {
        var months = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal };
        for (var i = 1; i <= 12; i++)
        {
            var mi = i;
            var b = Btn(MonthNames[i - 1], month == i ? "TileCobalt" : "PanelBorder", () => { setMonth(mi); Render(); });
            b.Margin = new Thickness(0, 0, 6, 6);
            months.Children.Add(b);
        }
        var box = new TextBox
        {
            Text = year, Header = "Birth year", PlaceholderText = "YYYY", MaxLength = 4, FontSize = F("FontBody"), MinHeight = Res<double>("TouchTarget"), Width = 200 * RetirementCharts.Scale,
            HorizontalAlignment = HorizontalAlignment.Left, InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } },
        };
        box.TextChanged += (_, _) => { try { setYear(box.Text ?? ""); } catch (Exception ex) { Failed?.Invoke("Birth year", ex); } };
        return Stack(Txt(label, bold: true), months, box);
    }

    // ---- Accuracy meter, checklist, assumptions ----

    private UIElement AccuracyCard(PlanResult r)
    {
        var a = r.Accuracy;
        var color = a.Level switch { "Detailed" => Good, "Good" => "#3B82F6", _ => Mid };
        var c = Stack(Txt($"Plan accuracy: {a.Level}", "FontTitle", B(color), bold: true));
        // Three bands: Basic | Good | Detailed, the score marked.
        var bar = new Grid { Height = 14 * RetirementCharts.Scale, CornerRadius = new CornerRadius(6 * RetirementCharts.Scale), Background = B("#2A3139") };
        var f = Math.Clamp(a.Score / 100.0, 0.001, 1);
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(f, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1 - f), GridUnitType.Star) });
        bar.Children.Add(new Border { Background = B(color), CornerRadius = new CornerRadius(6 * RetirementCharts.Scale) });
        c.Children.Add(bar);
        c.Children.Add(Muted($"{a.Score}/100 · Basic → Good (50) → Detailed (85) · {a.DoneCount} of {a.TotalCount} inputs entered", "FontBody"));
        if (a.Summary.Length > 0) c.Children.Add(Txt(a.Summary));
        if (a.Items.Count > 0) c.Children.Add(Txt("Improve your plan", "FontTitle", bold: true));
        var rank = 0;
        foreach (var it in a.Items)
        {
            rank++;
            var x = it;
            var s = Stack(Txt($"{rank}. {x.Title}", bold: true));
            if (x.Detail.Length > 0) s.Children.Add(Txt(x.Detail));
            if (x.Impact.Length > 0) s.Children.Add(Txt("Impact: " + x.Impact, color: B(Mid)));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (x.Link != "stocks") buttons.Children.Add(Btn(x.Action.Length > 0 ? x.Action : "Enter it", "TileCobalt", () => OpenFocus(x.Section, x.Id, x.Title), ""));
            buttons.Children.Add(Btn("Skip — use the estimate", "PanelBorder", () => Mark(x.Id, "skip"), ""));
            s.Children.Add(buttons);
            c.Children.Add(Card(s));
        }
        if (a.Skipped.Count > 0)
        {
            c.Children.Add(Muted($"Skipped (using the estimate): {string.Join(", ", a.Skipped.Select(x => x.Title))}", "FontBody"));
            var undo = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal };
            foreach (var it in a.Skipped)
            {
                var x = it;
                var b = Btn("Undo skip: " + x.Title, "PanelBorder", () => Mark(x.Id, "unskip"), "");
                b.Margin = new Thickness(0, 0, 6, 6);
                undo.Children.Add(b);
            }
            c.Children.Add(undo);
        }
        foreach (var w in a.Warnings.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct()) c.Children.Add(Txt("⚠ " + w, color: B(Mid)));
        return Card(c, color);
    }

    /// <summary>Every assumed value; tap one to put in the real number.</summary>
    private UIElement? AssumptionsCard(PlanResult r)
    {
        var list = r.Accuracy.Assumptions;
        if (list.Count == 0) return null;
        var c = Stack(Txt("What the plan assumes", "FontTitle", bold: true), Muted("Tap any of these to enter your real number.", "FontBody"));
        foreach (var av in list)
        {
            var x = av;
            var b = Btn($"Assumed: {x.Label} — {x.Value} ({x.Source}). Enter yours", "PanelBorder",
                () => OpenFocus(x.Section, x.Item, x.Label), "");
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            c.Children.Add(b);
        }
        return Card(c);
    }

    private void Mark(string item, string action)
    {
        if (_svc is null) return;
        if (!_svc.MarkImprovement(item, action, "kiosk")) { _status.Text = "That item couldn't be updated."; return; }
        Render();
    }

    /// <summary>Opens one profile section for a checklist item or an assumed value.</summary>
    private void OpenFocus(string section, string? item, string title)
    {
        _draft = null;
        _draftNote = null;
        _visited.Clear();
        _profileSection = EditorSection(section);
        _focusItem = item ?? "";
        _focusTitle = title;
        _section = "profile";
        Render();
        _scroll.ChangeView(null, 0, null, true);
    }
}
