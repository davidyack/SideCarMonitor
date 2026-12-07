using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using SideCarTasks.Retirement;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The desk's year-by-year budget editor (profile.budget, see SideCarTasks Budget.cs): the Simple | Budget switch in the
/// Spending section, and a Budget section with a required vs discretionary chart, the item list with an inline editor
/// (every field), and the year grid (items × years, scrolls sideways; click a cell to override that year). The grid is
/// expanded locally with Budget.Expand on the profile being edited, so it follows unsaved edits after each redraw. Cells are
/// plain TextBlocks with one flyout editor; redraws go through Later().
/// </summary>
public sealed partial class RetirementView
{
    private string? _budgetOpen;

    private static readonly (string, string)[] BudgetPersons = [("0", "Your age"), ("1", "Spouse's age")];

    private static int BudgetYears(RetirementProfile e, int thisYear)
    {
        var last = new[] { e.Primary, e.Married ? e.Spouse : null }.OfType<PersonProfile>()
            .Select(p => (p.BirthDate?.Year ?? thisYear - 55) + p.LifeExpectancy).DefaultIfEmpty(thisYear + 30).Max();
        return Math.Clamp(last - thisYear + 1, 1, 60);
    }

    /// <summary>The Simple | Budget switch at the top of the Spending section.</summary>
    private UIElement SpendingModePick()
    {
        var e = _edit!;
        var today = DateOnly.FromDateTime(DateTime.Now);
        return Pick("Plan spending as", [("simple", "Simple: two numbers"), ("budget", "Budget: item by item, year by year")], e.Budget is null ? "simple" : "budget", v =>
        {
            if (v == "budget" && e.Budget is null) { Budget.StartBudget(e, today); _budgetOpen = null; _open.Add("Budget (year by year)"); }
            else if (v == "simple" && e.Budget is not null) Budget.StopBudget(e, today.Year);
        }, Draw, 320);
    }

    private UIElement BudgetFields()
    {
        var e = _edit!;
        var b = e.Budget!;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var years = BudgetYears(e, today.Year);
        var g = Budget.Expand(e, today.Year, years)!;
        var sp = new StackPanel { Spacing = 12 };
        sp.Children.Add(Muted("Today's dollars a year. Leave out income taxes, health insurance and Medicare (Healthcare adds them) and mortgage payments (Liabilities). Life-stage ages are " + (e.Married ? "the older of you" : "yours") + ". Changes show in the chart and grid as you go; Save profile to recompute the plan.", 13));
        if (b.Seeded && !b.Edited)
            sp.Children.Add(new TextBlock { Text = "Started from a typical retiree budget (BLS Consumer Expenditure Survey, households 65+) scaled to your numbers. Change any line to make it yours.", TextWrapping = TextWrapping.Wrap, Foreground = RetCharts.Warning });
        string At(int i) => i < years ? $"   ·   at {g.Ages[i]}: {M(g.Total[i])}" : "";
        sp.Children.Add(new TextBlock
        {
            Text = $"{today.Year}: {M(g.Essential.FirstOrDefault())} required + {M(g.Discretionary.FirstOrDefault())} discretionary = {M(g.Total.FirstOrDefault())}" + At(10) + At(20),
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        var series = new List<RetCharts.Series> { new("Required", RetCharts.Blue, g.Essential), new("Discretionary", RetCharts.Aqua, g.Discretionary) };
        sp.Children.Add(RetCharts.StackedBars(g.Years.ToList(), g.Ages.ToList(), series, [],
            i => $"{g.Years[i]} · age {g.Ages[i]}\nRequired {M(g.Essential[i])}\nDiscretionary {M(g.Discretionary[i])}\nTotal {M(g.Total[i])}", K, null, "", 200));
        sp.Children.Add(RetCharts.Legend(series.Select(s => (s.Label, s.Brush, false, false))));

        // Items
        sp.Children.Add(Cap("Items"));
        foreach (var it in b.Items.ToList())
        {
            var row = g.Items.FirstOrDefault(r => r.Id == it.Id);
            if (_budgetOpen == it.Id) { sp.Children.Add(Card(BudgetItemEditor(e, it, today))); continue; }
            var line = new Grid { ColumnSpacing = 10 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = new TextBlock { Text = it.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var kind = Muted(it.Essential ? "Required" : "Discretionary", 12); kind.VerticalAlignment = VerticalAlignment.Center;
            var sum = Muted(row?.Summary ?? M(it.Amount), 13); sum.VerticalAlignment = VerticalAlignment.Center;
            var edit = SQuiet("Edit", () => { _budgetOpen = it.Id; Later(Draw); }, "");
            Grid.SetColumn(kind, 1); Grid.SetColumn(sum, 2); Grid.SetColumn(edit, 3);
            line.Children.Add(name); line.Children.Add(kind); line.Children.Add(sum); line.Children.Add(edit);
            sp.Children.Add(line);
        }
        sp.Children.Add(Row(
            SSecondary("Add an item", () =>
            {
                var it = new BudgetItem { Id = Budget.NewId(), Name = "New item", Category = "other", Essential = false };
                b.Items.Add(it); b.Edited = true; _budgetOpen = it.Id; MarkDirty(); Later(Draw);
                return Task.CompletedTask;
            }, ""),
            SQuiet("Start over from the typical budget", async () =>
            {
                if (!await ConfirmAsync("Start over?", "Your budget lines are replaced by the typical budget, scaled to this year's totals.", "Start over")) return;
                Budget.StopBudget(e, today.Year); Budget.StartBudget(e, today); _budgetOpen = null; MarkDirty(); Later(Draw);
            }, "")));

        sp.Children.Add(Cap("Year by year"));
        sp.Children.Add(Muted("Click a cell to set that one year (highlighted cells are set by hand).", 12));
        sp.Children.Add(BudgetGrid(e, g));
        return sp;
    }

    private UIElement BudgetGrid(RetirementProfile e, BudgetYearsOut g)
    {
        const double cellW = 72, nameW = 230, rowH = 26;
        var rows = g.Items.Count + 5;
        var names = new Grid { Width = nameW };
        var cells = new Grid();
        for (var r = 0; r < rows; r++) { names.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rowH) }); cells.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rowH) }); }
        for (var t = 0; t < g.Years.Length; t++) cells.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(cellW) });
        var line = RetCharts.Grid;
        void Name(int r, string text, bool bold = false)
        {
            var tb = new TextBlock { Text = text, FontSize = 13, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetRow(tb, r); names.Children.Add(tb);
        }
        void Cell(int r, int t, string text, Brush? fg = null, bool bold = false, Action? click = null, bool accent = false, string? tip = null)
        {
            var tb = new TextBlock { Text = text, FontSize = 12, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            if (fg is not null) tb.Foreground = fg;
            var border = new Border { Child = tb, Padding = new Thickness(2, 0, 6, 0), BorderBrush = line, BorderThickness = new Thickness(0, 0, 1, 1) };
            if (accent) border.Background = RetCharts.Alpha(RetCharts.Warning, 0x40);
            if (click is not null)
            {
                border.Background ??= RetCharts.Clear;
                border.PointerPressed += (_, _) => { try { click(); } catch (Exception ex) { Fail("That cell", ex); } };
            }
            if (tip is not null) ToolTipService.SetToolTip(border, tip);
            Grid.SetRow(border, r); Grid.SetColumn(border, t); cells.Children.Add(border);
        }
        Name(0, "Year", true); Name(1, e.Married ? "Older age" : "Age", true);
        for (var t = 0; t < g.Years.Length; t++) { Cell(0, t, g.Years[t].ToString(CultureInfo.InvariantCulture), bold: true); Cell(1, t, g.Ages[t].ToString(CultureInfo.InvariantCulture)); }
        for (var i = 0; i < g.Items.Count; i++)
        {
            var row = g.Items[i];
            var item = e.Budget!.Items.FirstOrDefault(x => x.Id == row.Id);
            Name(2 + i, row.Name + (row.Essential ? "" : "  (d)"));
            for (var t = 0; t < g.Years.Length; t++)
            {
                var year = g.Years[t];
                var v = row.Amounts[t];
                var overridden = row.OverrideYears.Contains(year);
                Cell(2 + i, t, v < 0.5 ? "–" : K(v), click: item is null ? null : () => OverrideFlyout(e, item, year, v), accent: overridden,
                    tip: $"{row.Name}, {year}: {M(v)}" + (overridden ? " (set by hand)" : ""));
            }
        }
        var tr = 2 + g.Items.Count;
        Name(tr, "Required", true); Name(tr + 1, "Discretionary", true); Name(tr + 2, "Total", true);
        for (var t = 0; t < g.Years.Length; t++)
        {
            Cell(tr, t, K(g.Essential[t]), RetCharts.Blue, true);
            Cell(tr + 1, t, K(g.Discretionary[t]), RetCharts.Aqua, true);
            Cell(tr + 2, t, K(g.Total[t]), bold: true);
        }
        var scroll = new ScrollViewer
        {
            Content = cells, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Visible,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var host = new Grid { ColumnSpacing = 4 };
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(nameW) });
        host.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(scroll, 1);
        host.Children.Add(names);
        host.Children.Add(scroll);
        return host;
    }

    private void OverrideFlyout(RetirementProfile e, BudgetItem item, int year, double current)
    {
        var value = current;
        var panel = new StackPanel { Spacing = 8, Width = 260 };
        panel.Children.Add(new TextBlock { Text = $"{item.Name} in {year}", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(Num("Amount that year (today's $)", current, v => value = v, profile: false));
        var fly = new Flyout { Content = panel };
        var buttons = new List<UIElement>
        {
            SPrimary("Set", () => { CommitTypedNumbers(); item.Overrides[year] = Math.Round(value); e.Budget!.Edited = true; MarkDirty(); fly.Hide(); Later(Draw); return Task.CompletedTask; }),
        };
        if (item.Overrides.ContainsKey(year))
            buttons.Add(SQuiet("Clear (use the plan)", () => { item.Overrides.Remove(year); e.Budget!.Edited = true; MarkDirty(); fly.Hide(); Later(Draw); }));
        panel.Children.Add(Row(buttons.ToArray()));
        fly.ShowAt(_body, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Auto });
    }

    private UIElement BudgetItemEditor(RetirementProfile e, BudgetItem it, DateOnly today)
    {
        var b = e.Budget!;
        void E() { b.Edited = true; MarkDirty(); }
        var married = e.Married;
        var sp = new StackPanel { Spacing = 10 };
        sp.Children.Add(Fields(
            Txt("Name", it.Name, v => { it.Name = v; b.Edited = true; }, 280),
            Money("Amount a year (today's $)", it.Amount, v => { it.Amount = v; b.Edited = true; }),
            Chk("Required (else discretionary)", it.Essential, v => { it.Essential = v; b.Edited = true; }, "Guardrails cut only discretionary items in bad markets."),
            Pick("Category", BudgetCategories.All.Select(x => (x, BudgetCategories.Label(x))).ToArray(), it.Category, v => { it.Category = v; b.Edited = true; }, Draw, 240),
            Pick("Grows with", [(BudgetInflation.Cpi, "Inflation"), (BudgetInflation.Healthcare, "Healthcare inflation"), (BudgetInflation.Real, "Inflation + a fixed %")], it.Inflation, v => { it.Inflation = v; b.Edited = true; }, Draw, 220),
            it.Inflation == BudgetInflation.Real ? Percent("Above inflation (% a year)", it.RealGrowth, v => { it.RealGrowth = v; b.Edited = true; }, -10, 10, 0.25) : null,
            married ? Percent("Continues after the first death (%)", it.SurvivorShare ?? e.SurvivorSpendingPct, v => { it.SurvivorShare = v; b.Edited = true; }, 0, 100, 5) : null));
        if (it.Category == "health") sp.Children.Add(Muted("Out-of-pocket only: health insurance and Medicare are already in the plan.", 12));

        UIElement When(string label, Func<BudgetWhen?> get, Action<BudgetWhen?> set)
        {
            var cur = get() ?? new BudgetWhen();
            BudgetWhen Ensure() { var x = get(); if (x is null) { x = cur; set(x); } return x; }
            void Tidy() { if (get() is { Age: null, Year: null }) set(null); }
            return Fields(
                married ? Pick(label + " — whose age", BudgetPersons, cur.Person.ToString(CultureInfo.InvariantCulture), v => { Ensure().Person = int.Parse(v, CultureInfo.InvariantCulture); b.Edited = true; }) : null,
                Num(label + ": age (0 = none)", cur.Age ?? 0, v => { Ensure().Age = v > 0 ? (int)v : null; Tidy(); b.Edited = true; }, 0, 120, 1),
                Num("…or year (0 = none)", cur.Year ?? 0, v => { Ensure().Year = v >= 1950 ? (int)v : null; Tidy(); b.Edited = true; }, 0, 2200, 1));
        }
        sp.Children.Add(When("From", () => it.Start, v => it.Start = v));
        sp.Children.Add(When("Until", () => it.End, v => it.End = v));
        sp.Children.Add(Muted("Blank = from now / to the end of the plan. \"Until 87\" stops at 87.", 12));

        sp.Children.Add(Cap("Life stages"));
        foreach (var st in it.Steps.ToList())
        {
            var x = st;
            sp.Children.Add(Fields(
                married ? Pick("Whose age", BudgetPersons, x.Person.ToString(CultureInfo.InvariantCulture), v => { x.Person = int.Parse(v, CultureInfo.InvariantCulture); b.Edited = true; }, null, 150) : null,
                Num("From age", x.FromAge ?? 0, v => { x.FromAge = v > 0 ? (int)v : null; b.Edited = true; }, 0, 120, 1),
                Num("…or year", x.FromYear ?? 0, v => { x.FromYear = v >= 1950 ? (int)v : null; b.Edited = true; }, 0, 2200, 1),
                Money("Amount a year", x.Amount, v => { x.Amount = v; b.Edited = true; }),
                Txt("Label", x.Label, v => { x.Label = v; b.Edited = true; }, 180),
                SQuiet("Remove", () => { it.Steps.Remove(x); E(); Later(Draw); }, "")));
        }
        sp.Children.Add(SQuiet("Add a life stage", () =>
        {
            var age = today.Year - (e.Primary.BirthDate?.Year ?? today.Year - 60);
            it.Steps.Add(new BudgetStep { Person = Budget.Older(e, today.Year), FromAge = Math.Max(age + 5, 75), Amount = Math.Round(it.Amount / 2) });
            E(); Later(Draw);
        }, ""));

        sp.Children.Add(Cap("Comes back every few years"));
        if (it.Repeat is { } r)
            sp.Children.Add(Fields(
                Money("Amount each time", r.Amount, v => { r.Amount = v; b.Edited = true; }),
                Num("Every N years", r.EveryYears, v => { r.EveryYears = Math.Clamp((int)v, 1, 40); b.Edited = true; }, 1, 40, 1),
                Num("First in year (0 = when it starts)", r.FirstYear ?? 0, v => { r.FirstYear = v >= 1950 ? (int)v : null; b.Edited = true; }, 0, 2200, 1),
                SQuiet("Remove", () => { it.Repeat = null; E(); Later(Draw); }, "")));
        else
            sp.Children.Add(SQuiet("Add a repeat (e.g. a car every 8 years)", () => { it.Repeat = new BudgetRepeat { EveryYears = 8, Amount = 30000, FirstYear = today.Year + 2 }; E(); Later(Draw); }, ""));
        if (it.Overrides.Count > 0)
            sp.Children.Add(Muted("Years set by hand: " + string.Join(", ", it.Overrides.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key} {M(kv.Value)}")) + " (click the cell in the grid to change or clear).", 12));
        if (it.Note.Length > 0) sp.Children.Add(Muted(it.Note, 12));
        sp.Children.Add(Row(
            SPrimary("Done", () => { CommitTypedNumbers(); _budgetOpen = null; Later(Draw); return Task.CompletedTask; }, ""),
            SQuiet("Delete item", async () =>
            {
                if (!await ConfirmAsync("Delete this item?", $"\"{it.Name}\" is removed from the budget.", "Delete")) return;
                b.Items.Remove(it); E(); _budgetOpen = null; Later(Draw);
            }, "")));
        return sp;
    }
}
