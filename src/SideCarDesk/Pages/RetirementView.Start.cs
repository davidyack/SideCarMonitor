using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using SideCarTasks.Retirement;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// Progressive setup on the desk: Quick start (one card: married / single, birth month and year, retirement age, one
/// spending number or a typical figure, optional pay → POST /api/retirement/quickstart through the outbox), and on the
/// Overview the accuracy meter, the "Improve your plan" checklist (each item opens just its profile section; "Skip — use
/// the estimate" posts /api/retirement/improve) and every assumed value as a link to the section where the real number goes.
/// </summary>
public sealed partial class RetirementView
{
    private QuickStartInput? _qs;
    private bool _qsTypical = true;
    private string? _qsError;
    private bool _qsBusy;

    /// <summary>Checklist / assumption section → the desk editor's section title.</summary>
    private static string SectionTitle(string section) => section switch
    {
        "household" => "Household",
        "work" => "Work & savings",
        "ss" => "Social Security",
        "spending" or "healthcare" => "Spending & healthcare",
        "magi" => "Medicare IRMAA lookback",
        "accounts" => "Stocks accounts",
        "outside" or "basis" => "Outside assets",
        "income" => "Pensions & other income",
        "strategy" => "Assumptions",
        _ => "Household",
    };

    /// <summary>Checklist items a saved editor section counts as entered.</summary>
    private static string[] ItemsForSection(string title) => title switch
    {
        "Household" => ["household", Accuracy.Birth],
        "Work & savings" => [Accuracy.Work],
        "Social Security" => [Accuracy.Ss],
        "Spending & healthcare" => [Accuracy.Spending, Accuracy.Healthcare],
        "Medicare IRMAA lookback" => [Accuracy.Magi],
        "Stocks accounts" => [Accuracy.Accounts],
        "Outside assets" => [Accuracy.Outside],
        "Pensions & other income" => [Accuracy.Income],
        _ => [],
    };

    private void ClearFocus() { _focusTitle = null; _focusItem = null; _focusItemTitle = null; }

    /// <summary>Opens one profile section for a checklist item or an assumed value.</summary>
    private void OpenFocus(string section, string? item, string title)
    {
        _focusTitle = SectionTitle(section);
        _focusItem = item ?? "";
        _focusItemTitle = title;
        _seen.Clear();
        Go("profile");
    }

    // ---- Quick start ----

    private void DrawQuickStart()
    {
        if (_qs is null)
        {
            var e = _edit;
            _qs = new QuickStartInput
            {
                Married = e?.Married ?? true, BirthYear = e?.Primary.BirthDate?.Year ?? 0, BirthMonth = e?.Primary.BirthDate?.Month ?? 0,
                SpouseBirthYear = e?.Spouse?.BirthDate?.Year, SpouseBirthMonth = e?.Spouse?.BirthDate?.Month, RetireAge = e?.Primary.RetireAge ?? 65,
                Income = e is not null && e.Primary.Wages + e.Primary.BusinessIncome > 0 ? e.Primary.Wages + e.Primary.BusinessIncome : null,
            };
        }
        var q = _qs;
        var sp = new StackPanel { Spacing = 14 };
        sp.Children.Add(Fluent.Eyebrow("Quick start"));
        sp.Children.Add(Muted("Four answers and you'll see your plan. Everything else starts from clearly labelled estimates you can replace over time; the plan ranks which ones matter most.", 13));

        var household = new ComboBox { Header = "Household", Width = 220 };
        household.Items.Add(new ComboBoxItem { Content = "Married filing jointly", Tag = "married" });
        household.Items.Add(new ComboBoxItem { Content = "Single", Tag = "single" });
        household.SelectedIndex = q.Married ? 0 : 1;
        household.SelectionChanged += (_, _) => { try { q.Married = household.SelectedIndex == 0; Later(Draw); } catch (Exception ex) { Fail("That change", ex); } };
        sp.Children.Add(Fields(household));

        sp.Children.Add(Fields(QsBirth("Your birth", q.BirthMonth, q.BirthYear, m => q.BirthMonth = m, y => q.BirthYear = y),
            q.Married ? QsBirth("Your spouse's birth", q.SpouseBirthMonth ?? 0, q.SpouseBirthYear ?? 0, m => q.SpouseBirthMonth = m, y => q.SpouseBirthYear = y) : null));
        sp.Children.Add(Fields(
            QsNum("Retire at age", q.RetireAge, v => q.RetireAge = v ?? 65, 40, 80, 1),
            q.Married ? QsNum("Spouse retires at (blank = same)", q.SpouseRetireAge, v => q.SpouseRetireAge = v, 40, 80, 1) : null));

        var typical = new CheckBox { Content = "Use a typical spending figure", IsChecked = _qsTypical };
        typical.Click += (_, _) => { try { _qsTypical = typical.IsChecked == true; Later(Draw); } catch (Exception ex) { Fail("That change", ex); } };
        var pay = (q.Income ?? 0) + (q.Married ? q.SpouseIncome ?? 0 : 0);
        sp.Children.Add(Fields(typical, _qsTypical ? null : QsNum("Spending a year (today's $)", q.Spending, v => q.Spending = v, 0, 5_000_000, 1000)));
        sp.Children.Add(Muted(_qsTypical
            ? $"The plan will use {QuickStart.TypicalSpendingNote(pay, q.Married)}, before taxes and healthcare (the plan adds those)."
            : "What you'd spend a year in retirement, before income taxes and healthcare: the plan adds those itself.", 13));
        sp.Children.Add(Fields(
            QsNum("Your pay a year (optional)", q.Income, v => q.Income = v, 0, 10_000_000, 1000),
            q.Married ? QsNum("Spouse's pay a year (optional)", q.SpouseIncome, v => q.SpouseIncome = v, 0, 10_000_000, 1000) : null));
        var n = Portfolios.Count;
        sp.Children.Add(Muted(n > 0
            ? $"Your {n} Stocks portfolio{(n == 1 ? " is" : "s are")} linked automatically, with the account type guessed from the name (Roth, IRA, brokerage…). Social Security, healthcare and returns start from estimates."
            : "Your Stocks portfolios are linked automatically, with the account type guessed from the name. Social Security, healthcare and returns start from estimates.", 13));
        var go = SPrimary(_qsBusy ? "Building your plan…" : "See my plan", RunQuickStartAsync, "", 44);
        go.IsEnabled = !_qsBusy;
        sp.Children.Add(Actions(go, SQuiet("I'd rather fill in everything", () => { ClearFocus(); Go("profile"); }, "")));
        if (_qsError is { } err) sp.Children.Add(new TextBlock { Text = "⚠ " + err, Foreground = Res("WarnBrush"), FontSize = 13, TextWrapping = TextWrapping.Wrap });
        _body.Children.Add(Sec("Let's see where you stand", null, sp));
    }

    private async Task RunQuickStartAsync()
    {
        var q = _qs!;
        if (_qsTypical) q.Spending = null;
        var errors = QuickStart.Validate(q, DateOnly.FromDateTime(DateTime.Today));
        if (errors.Count > 0) { _qsError = string.Join(" ", errors); Draw(); return; }
        _qsError = null;
        _qsBusy = true;
        Draw();
        try
        {
            var body = JsonSerializer.SerializeToNode(q, RetirementProfile.Json)!.AsObject();
            body["device"] = "desk";
            var r = await _desk.Send("/api/retirement/quickstart", body, "Quick start");
            if (!r.Accepted) { _qsError = r.Error ?? "The kiosk refused it."; return; }
            _desk.Say(r.Queued ? "Quick start saved on this PC: the plan is built when the kiosk is back." : "Building your plan…");
            _qs = null;
            _edit = null;
            _dirty = false;
            _section = "overview";
            _pollUntil = DateTime.Now.AddMinutes(2);
            await RefreshAsync();
        }
        finally { _qsBusy = false; Draw(); }
    }

    /// <summary>Birth month + 4-digit year (Quick start's own copy: it doesn't mark the profile editor dirty).</summary>
    private UIElement QsBirth(string label, int month, int year, Action<int> setMonth, Action<int> setYear)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var m = new ComboBox { Header = label + " month", Width = 150, PlaceholderText = "Month" };
        foreach (var name in MonthNames) m.Items.Add(name);
        if (month is >= 1 and <= 12) m.SelectedIndex = month - 1;
        m.SelectionChanged += (_, _) => { try { setMonth(m.SelectedIndex + 1); } catch (Exception ex) { Fail("That change", ex); } };
        var y = new TextBox
        {
            Header = "Year", Width = 96, MaxLength = 4, PlaceholderText = "YYYY", Text = year > 0 ? year.ToString(CultureInfo.InvariantCulture) : "",
            InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } },
        };
        y.TextChanged += (_, _) => { try { setYear(int.TryParse(y.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0); } catch (Exception ex) { Fail("That change", ex); } };
        row.Children.Add(m);
        row.Children.Add(y);
        return row;
    }

    /// <summary>A plain number box (no Windows.Globalization formatter; blank = null).</summary>
    private NumberBox QsNum(string header, double? value, Action<double?> set, double min, double max, double step)
    {
        var nb = new NumberBox
        {
            Header = header, Minimum = min, Maximum = max, SmallChange = step, LargeChange = step * 10, Width = FieldWidth,
            Value = value is { } v && double.IsFinite(v) && v > 0 ? Math.Clamp(v, min, max) : double.NaN,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
        };
        nb.ValueChanged += (_, e) =>
        {
            try { set(double.IsFinite(e.NewValue) && e.NewValue > 0 ? Math.Round(Math.Clamp(e.NewValue, min, max), 2) : null); }
            catch (Exception ex) { Fail("That change", ex); }
        };
        return nb;
    }

    // ---- Accuracy meter and checklist (Overview) ----

    private UIElement AccuracySection(PlanResult r)
    {
        var a = r.Accuracy;
        var brush = a.Level switch { "Detailed" => RetCharts.Good, "Good" => RetCharts.Blue, _ => RetCharts.Warning };
        var sp = new StackPanel { Spacing = 10 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        head.Children.Add(Badge(a.Level, RetCharts.Ink, brush));
        head.Children.Add(new TextBlock { Text = $"{a.Score}/100 · {a.DoneCount} of {a.TotalCount} inputs entered", FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(head);
        sp.Children.Add(MiniBar("Accuracy", a.Score, 100, brush, $"{a.Score}", "Basic under 50 · Good 50–84 · Detailed 85+"));
        if (a.Summary.Length > 0) sp.Children.Add(Body(a.Summary, 14));
        var rank = 0;
        foreach (var it in a.Items)
        {
            rank++;
            var x = it;
            var item = new StackPanel { Spacing = 4 };
            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            title.Children.Add(new TextBlock { Text = $"{rank}. {x.Title}", FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            if (x.Swing is { } s && s >= 0.005) title.Children.Add(Badge($"±{Math.Round(s * 100 / 2):0} pts", RetCharts.Ink, RetCharts.Track));
            item.Children.Add(title);
            if (x.Detail.Length > 0) item.Children.Add(Body(x.Detail, 13));
            if (x.Impact.Length > 0) item.Children.Add(new TextBlock { Text = "Impact: " + x.Impact, FontSize = 13, Foreground = RetCharts.Warning, TextWrapping = TextWrapping.Wrap });
            var buttons = new List<UIElement>();
            if (x.Link == "stocks") buttons.Add(Muted("Cost basis lives in Stocks: open the account in the Accounts tab and edit each holding's cost.", 12));
            else buttons.Add(SSecondary(x.Action.Length > 0 ? x.Action : "Enter it", () => { OpenFocus(x.Section, x.Id, x.Title); return Task.CompletedTask; }, ""));
            buttons.Add(SQuiet("Skip — use the estimate", () => MarkAsync(x.Id, "skip"), ""));
            item.Children.Add(Actions(buttons.ToArray()));
            var card = Card(item);
            card.Padding = new Thickness(14, 10, 14, 12);
            sp.Children.Add(card);
        }
        if (a.Skipped.Count > 0)
        {
            sp.Children.Add(Muted("Skipped, using the estimate:", 12));
            sp.Children.Add(Actions(a.Skipped.Select(x => (UIElement)SQuiet("Undo skip: " + x.Title, () => MarkAsync(x.Id, "unskip"), "")).ToArray()));
        }
        foreach (var w in a.Warnings.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct())
            sp.Children.Add(new TextBlock { Text = "⚠ " + w, FontSize = 13, Foreground = Res("WarnBrush"), TextWrapping = TextWrapping.Wrap });
        return Sec(a.Items.Count > 0 ? "Improve your plan" : "Plan accuracy", "How much of the plan rests on your real numbers. Add the next item when you have a minute; each one firms up the answer.", sp);
    }

    /// <summary>Every assumed value; click one to enter the real number.</summary>
    private UIElement? AssumptionsSection(PlanResult r)
    {
        var list = r.Accuracy.Assumptions;
        if (list.Count == 0) return null;
        var sp = new StackPanel { Spacing = 4 };
        foreach (var av in list)
        {
            var x = av;
            var line = new Grid { ColumnSpacing = 10 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.Children.Add(new TextBlock { Text = $"Assumed: {x.Label} — {x.Value} ({x.Source})", FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            var b = SQuiet("Enter yours", () => { OpenFocus(x.Section, x.Item, x.Label); return Task.CompletedTask; }, "");
            Grid.SetColumn(b, 1);
            line.Children.Add(b);
            sp.Children.Add(line);
        }
        return Sec("What the plan assumes", "Each of these is a stand-in until you enter the real number.", sp);
    }

    private async Task MarkAsync(string item, string action)
    {
        var body = new JsonObject { ["item"] = item, ["action"] = action, ["device"] = "desk" };
        var r = await _desk.Send("/api/retirement/improve", body, action == "skip" ? "Skip" : "Undo skip");
        if (!r.Accepted) return;
        _pollUntil = DateTime.Now.AddMinutes(2);
        await RefreshAsync();
    }
}
