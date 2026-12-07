using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using SideCarTasks.Retirement;
using static SideCarMonitor.Controls.RetirementCharts;

namespace SideCarMonitor.Controls;

/// <summary>
/// The kiosk's Spending section, Simple | Budget: the two flat numbers, or the year-by-year budget (Budget.cs): items with
/// an editor (amount, required, category, inflation, start / end by age or year, steps, a repeat, survivor share), a
/// stacked chart of required vs discretionary by year, and the year grid (items × years, scrolls sideways; tap a cell to
/// override that year). Edits go into the draft; Done redraws the grid, Save stores it.
/// </summary>
public sealed partial class RetirementView
{
    private string? _budgetOpen;     // the item whose editor is open
    private bool _budgetGrid = true; // the year grid is shown

    private static readonly (string, string)[] PersonChoices = [("0", "Your age"), ("1", "Spouse's age")];

    private static int PlanYears(RetirementProfile d, int thisYear)
    {
        var last = new[] { d.Primary, d.Married ? d.Spouse : null }.OfType<PersonProfile>()
            .Select(p => (p.BirthDate?.Year ?? thisYear - 55) + p.LifeExpectancy).DefaultIfEmpty(thisYear + 30).Max();
        return Math.Clamp(last - thisYear + 1, 1, 60);
    }

    /// <summary>The Spending block (replaces the two number boxes in the spending section).</summary>
    private UIElement SpendingBlock(RetirementProfile d)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var c = Stack(Txt("Spending", "FontTitle", bold: true));
        c.Children.Add(Choice("Plan spending as", d.Budget is null ? "simple" : "budget", [("simple", "Simple: two numbers"), ("budget", "Budget: item by item, year by year")], v =>
        {
            if (v == "budget" && d.Budget is null) { Budget.StartBudget(d, today); _budgetOpen = null; }
            else if (v == "simple" && d.Budget is not null) Budget.StopBudget(d, today.Year);
            Render();
        }));
        if (d.Budget is null)
        {
            c.Children.Add(Muted("Essential: housing, food, utilities, insurance, transport. Discretionary: travel, hobbies, dining, gifts. Don't include income taxes, healthcare or mortgage payments: those are added separately."));
            c.Children.Add(Row(Num("Essential a year", d.EssentialSpending, v => d.EssentialSpending = v), Num("Discretionary a year", d.DiscretionarySpending, v => d.DiscretionarySpending = v)));
            c.Children.Add(Row(Num("Survivor spends (% of couple)", d.SurvivorSpendingPct * 100, v => d.SurvivorSpendingPct = v / 100), Num("Discretionary drop after 75 (%/yr)", d.DiscretionaryDeclineAfter75 * 100, v => d.DiscretionaryDeclineAfter75 = v / 100)));
            c.Children.Add(Muted("Budget starts from a typical retiree budget scaled to these numbers, with life stages (travel slowing down, two cars to one to none, health costs rising), which you can change line by line."));
            return c;
        }
        BudgetEditor(d, today, c);
        return c;
    }

    private void BudgetEditor(RetirementProfile d, DateOnly today, StackPanel c)
    {
        var b = d.Budget!;
        var s = RetirementCharts.Scale;
        var years = PlanYears(d, today.Year);
        var grid = Budget.Expand(d, today.Year, years)!;
        c.Children.Add(Muted("Today's dollars a year. Leave out income taxes, health insurance and Medicare (the Healthcare section adds them) and mortgage payments (Liabilities). Life-stage ages are " + (d.Married ? "the older of you" : "yours") + "."));
        if (b.Seeded && !b.Edited) c.Children.Add(Txt("Started from a typical retiree budget (BLS Consumer Expenditure Survey, households 65+) scaled to your numbers. Change any line to make it yours.", color: B(Mid)));
        var first = grid.Total.Length > 0 ? grid.Total[0] : 0;
        c.Children.Add(Txt($"{today.Year}: {M(grid.Essential.FirstOrDefault())} required + {M(grid.Discretionary.FirstOrDefault())} discretionary = {M(first)}" +
            (years > 10 ? $"   ·   at {grid.Ages[Math.Min(10, years - 1)]}: {M(grid.Total[Math.Min(10, years - 1)])}" : "") +
            (years > 20 ? $"   ·   at {grid.Ages[Math.Min(20, years - 1)]}: {M(grid.Total[Math.Min(20, years - 1)])}" : ""), bold: true));
        // Required vs discretionary by year.
        var labels = grid.Years.Select((y, i) => grid.Ages[i].ToString(CultureInfo.InvariantCulture)).ToArray();
        c.Children.Add(StackedBars(labels, [new("Required", SsPrimary, grid.Essential), new("Discretionary", Taxable, grid.Discretionary)], [], 150 * s, Short,
            i => { _draftNote = $"{grid.Years[i]} (age {grid.Ages[i]}): {M(grid.Essential[i])} required + {M(grid.Discretionary[i])} discretionary"; Render(); }));
        c.Children.Add(Legend([("Required", SsPrimary), ("Discretionary", Taxable)]));
        c.Children.Add(Num("Survivor spends (% of couple) for lines without their own share", d.SurvivorSpendingPct * 100, v => d.SurvivorSpendingPct = v / 100));

        // Items
        c.Children.Add(Txt("Items", "FontTitle", bold: true));
        foreach (var it in b.Items.ToList())
        {
            var row = grid.Items.FirstOrDefault(r => r.Id == it.Id);
            if (_budgetOpen == it.Id) { c.Children.Add(Card(ItemEditor(d, it, today), Good)); continue; }
            var text = $"{it.Name} · {(it.Essential ? "required" : "discretionary")} · {row?.Summary ?? M(it.Amount)}";
            var btn = Btn(text, "PanelBorder", () => { _budgetOpen = it.Id; Render(); });
            btn.HorizontalAlignment = HorizontalAlignment.Stretch;
            btn.HorizontalContentAlignment = HorizontalAlignment.Left;
            c.Children.Add(btn);
        }
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(Btn("Add an item", "TileCobalt", () =>
        {
            var it = new BudgetItem { Id = Budget.NewId(), Name = "New item", Category = "other", Amount = 0, Essential = false };
            b.Items.Add(it); b.Edited = true; _budgetOpen = it.Id; Render();
        }, ""));
        actions.Children.Add(Btn(_budgetGrid ? "Hide the year grid" : "Show the year grid", "PanelBorder", () => { _budgetGrid = !_budgetGrid; Render(); }));
        actions.Children.Add(Btn("Start over from the typical budget", "PanelBorder", () => { Budget.StopBudget(d, today.Year); Budget.StartBudget(d, today); _budgetOpen = null; Render(); }));
        c.Children.Add(actions);
        if (_budgetGrid) c.Children.Add(YearGrid(d, grid));
    }

    /// <summary>Items × years: names on the left, years scroll sideways, totals at the bottom; tap a cell to override it.</summary>
    private UIElement YearGrid(RetirementProfile d, BudgetYearsOut g)
    {
        var s = RetirementCharts.Scale;
        double cellW = 86 * s, nameW = 240 * s, rowH = Res<double>("TouchTarget") * 0.75;
        var rows = g.Items.Count + 5;
        var names = new Grid { Width = nameW };
        var cells = new Grid();
        for (var r = 0; r < rows; r++) { names.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rowH) }); cells.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rowH) }); }
        for (var t = 0; t < g.Years.Length; t++) cells.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(cellW) });
        void Name(int r, string text, bool bold = false)
        {
            var tb = Txt(text, "FontCaption", bold: bold, wrap: false);
            tb.VerticalAlignment = VerticalAlignment.Center;
            tb.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetRow(tb, r); names.Children.Add(tb);
        }
        void Cell(int r, int t, string text, Brush? color = null, bool bold = false, Action? tap = null, bool accent = false)
        {
            var tb = Txt(text, "FontCaption", color, bold, wrap: false);
            tb.HorizontalAlignment = HorizontalAlignment.Right;
            tb.VerticalAlignment = VerticalAlignment.Center;
            var border = new Border { Child = tb, Padding = new Thickness(4 * s, 0, 6 * s, 0), BorderBrush = Res<Brush>("PanelBorder"), BorderThickness = new Thickness(0, 0, 1, 1) };
            if (accent) border.Background = B(Mid, 0.25);
            if (tap is not null) { border.Background ??= new SolidColorBrush(Microsoft.UI.Colors.Transparent); border.Tapped += (_, _) => { try { tap(); } catch (Exception ex) { Failed?.Invoke("cell", ex); } }; }
            Grid.SetRow(border, r); Grid.SetColumn(border, t); cells.Children.Add(border);
        }
        Name(0, "Year", true); Name(1, d.Married ? "Older age" : "Age", true);
        for (var t = 0; t < g.Years.Length; t++) { Cell(0, t, g.Years[t].ToString(CultureInfo.InvariantCulture), bold: true); Cell(1, t, g.Ages[t].ToString(CultureInfo.InvariantCulture)); }
        for (var i = 0; i < g.Items.Count; i++)
        {
            var row = g.Items[i];
            var item = d.Budget!.Items.FirstOrDefault(x => x.Id == row.Id);
            Name(2 + i, row.Name + (row.Essential ? "" : " ·d"));
            for (var t = 0; t < g.Years.Length; t++)
            {
                var year = g.Years[t];
                var v = row.Amounts[t];
                Cell(2 + i, t, v < 0.5 ? "–" : Short(v), tap: item is null ? null : () => OverrideFlyout(d, item, year, v), accent: row.OverrideYears.Contains(year));
            }
        }
        var tr = 2 + g.Items.Count;
        Name(tr, "Required", true); Name(tr + 1, "Discretionary", true); Name(tr + 2, "Total", true);
        for (var t = 0; t < g.Years.Length; t++)
        {
            Cell(tr, t, Short(g.Essential[t]), B(SsPrimary), true);
            Cell(tr + 1, t, Short(g.Discretionary[t]), B(Taxable), true);
            Cell(tr + 2, t, Short(g.Total[t]), bold: true);
        }
        var scroll = new ScrollViewer
        {
            Content = cells, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Visible,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var host = new Grid();
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(nameW) });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(scroll, 1);
        host.Children.Add(names);
        host.Children.Add(scroll);
        return Stack(Txt("Year by year", "FontTitle", bold: true), Muted("Tap a cell to set that one year (a highlighted cell is set by hand). ·d = discretionary."), host);
    }

    private void OverrideFlyout(RetirementProfile d, BudgetItem item, int year, double current)
    {
        double value = current;
        var panel = Stack(Txt($"{item.Name} in {year}", bold: true), Num("Amount that year (today's $)", current, v => value = Math.Max(0, v)));
        var flyout = new Flyout { Content = panel };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(Btn("Set", "TileEmerald", () => { item.Overrides[year] = Math.Round(value); d.Budget!.Edited = true; flyout.Hide(); Render(); }));
        if (item.Overrides.ContainsKey(year))
            buttons.Children.Add(Btn("Clear (use the plan)", "PanelBorder", () => { item.Overrides.Remove(year); d.Budget!.Edited = true; flyout.Hide(); Render(); }));
        buttons.Children.Add(Btn("Cancel", "PanelBorder", () => flyout.Hide()));
        panel.Children.Add(buttons);
        flyout.ShowAt(_body, new FlyoutShowOptions { Placement = FlyoutPlacementMode.Full });
    }

    /// <summary>The editor for one item (all fields; edits go straight into the draft, Done redraws).</summary>
    private UIElement ItemEditor(RetirementProfile d, BudgetItem it, DateOnly today)
    {
        var b = d.Budget!;
        void E() => b.Edited = true;
        var married = d.Married;
        var c = Stack(Row(Field("Name", it.Name, v => { it.Name = v; E(); }), Num("Amount a year (today's $)", it.Amount, v => { it.Amount = Math.Max(0, v); E(); })));
        c.Children.Add(Row(Toggle("Required (off = discretionary: cut first in bad years)", it.Essential, v => { it.Essential = v; E(); }),
            married ? Num("Continues after the first death (%)", (it.SurvivorShare ?? d.SurvivorSpendingPct) * 100, v => { it.SurvivorShare = Math.Clamp(v / 100, 0, 1); E(); }) : new Border()));
        c.Children.Add(Choice("Category", it.Category, BudgetCategories.All.Select(x => (x, BudgetCategories.Label(x))).ToArray(), v => { it.Category = v; E(); Render(); }));
        if (it.Category == "health") c.Children.Add(Muted("Out-of-pocket only: health insurance and Medicare are already in the plan."));
        c.Children.Add(Choice("Grows with", it.Inflation, [(BudgetInflation.Cpi, "Inflation"), (BudgetInflation.Healthcare, "Healthcare inflation"), (BudgetInflation.Real, "Inflation + a fixed %")], v => { it.Inflation = v; E(); Render(); }));
        if (it.Inflation == BudgetInflation.Real) c.Children.Add(Num("Above inflation, % a year", it.RealGrowth * 100, v => { it.RealGrowth = v / 100; E(); }));

        UIElement When(string label, BudgetWhen? w, Action<BudgetWhen?> set)
        {
            var cur = w ?? new BudgetWhen();
            BudgetWhen Ensure() { var x = w ?? cur; set(x); w = x; return x; }
            var parts = new List<UIElement>
            {
                Num(label + ": age (0 = none)", cur.Age ?? 0, v => { var x = Ensure(); x.Age = v > 0 ? (int)v : null; if (x.Age is null && x.Year is null) set(null); E(); }),
                Num("…or year (0 = none)", cur.Year ?? 0, v => { var x = Ensure(); x.Year = v >= 1950 ? (int)v : null; if (x.Age is null && x.Year is null) set(null); E(); }),
            };
            if (married) parts.Insert(0, Choice("Whose age", cur.Person.ToString(CultureInfo.InvariantCulture), PersonChoices, v => { Ensure().Person = int.Parse(v, CultureInfo.InvariantCulture); E(); Render(); }));
            return Row(parts.ToArray());
        }
        c.Children.Add(When("From", it.Start, v => it.Start = v));
        c.Children.Add(When("Until", it.End, v => it.End = v));
        c.Children.Add(Muted("Blank = from now / to the end of the plan. \"Until 87\" stops at 87."));

        // Steps (life stages)
        c.Children.Add(Txt("Life stages: from an age or year on, the amount changes", bold: true));
        foreach (var st in it.Steps.ToList())
        {
            var x = st;
            var parts = new List<UIElement>
            {
                Num("From age", x.FromAge ?? 0, v => { x.FromAge = v > 0 ? (int)v : null; E(); }),
                Num("…or year", x.FromYear ?? 0, v => { x.FromYear = v >= 1950 ? (int)v : null; E(); }),
                Num("Amount a year", x.Amount, v => { x.Amount = Math.Max(0, v); E(); }),
                Field("Label", x.Label, v => { x.Label = v; E(); }),
                Remove("step:" + it.Id + it.Steps.IndexOf(x), () => { it.Steps.Remove(x); E(); }),
            };
            if (married) parts.Insert(0, Choice("Whose age", x.Person.ToString(CultureInfo.InvariantCulture), PersonChoices, v => { x.Person = int.Parse(v, CultureInfo.InvariantCulture); E(); Render(); }));
            c.Children.Add(Row(parts.ToArray()));
        }
        c.Children.Add(Btn("Add a life stage", "PanelBorder", () =>
        {
            var age = today.Year - (d.Primary.BirthDate?.Year ?? today.Year - 60);
            it.Steps.Add(new BudgetStep { Person = Budget.Older(d, today.Year), FromAge = Math.Max(age + 5, 75), Amount = Math.Round(it.Amount / 2) });
            E(); Render();
        }, ""));

        // Repeat
        if (it.Repeat is { } r)
        {
            c.Children.Add(Txt("Comes back every few years", bold: true));
            c.Children.Add(Row(Num("Amount each time", r.Amount, v => { r.Amount = Math.Max(0, v); E(); }), Num("Every N years", r.EveryYears, v => { r.EveryYears = Math.Clamp((int)v, 1, 40); E(); }),
                Num("First in year (0 = when the item starts)", r.FirstYear ?? 0, v => { r.FirstYear = v >= 1950 ? (int)v : null; E(); }),
                Remove("repeat:" + it.Id, () => { it.Repeat = null; E(); })));
        }
        else c.Children.Add(Btn("Add a repeat (e.g. a car every 8 years)", "PanelBorder", () => { it.Repeat = new BudgetRepeat { EveryYears = 8, Amount = 30000, FirstYear = today.Year + 2 }; E(); Render(); }, ""));

        if (it.Overrides.Count > 0)
            c.Children.Add(Muted("Years set by hand: " + string.Join(", ", it.Overrides.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key} {M(kv.Value)}")) + " (tap the cell in the grid to change or clear)."));
        if (it.Note.Length > 0) c.Children.Add(Muted(it.Note));
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        bar.Children.Add(Btn("Done", "TileEmerald", () => { _budgetOpen = null; Render(); }, ""));
        bar.Children.Add(Remove("item:" + it.Id, () => { b.Items.Remove(it); E(); _budgetOpen = null; }));
        c.Children.Add(bar);
        return c;
    }
}
