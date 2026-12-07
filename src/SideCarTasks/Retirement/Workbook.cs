using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SideCarTasks.Retirement;

// ---- A spreadsheet as plain data (the desk writes it with ClosedXML; built and unit tested here) ----

public enum XlFormat { Text, Money, Percent, Integer, Year, Number, Date }

public sealed record XlColumn(string Header, XlFormat Format = XlFormat.Text);

/// <summary>A formula cell. Tokens: {first} / {last} = the block's first / last data row, {row} = this row; column
/// letters come from <see cref="Xl.Col"/>. Written without the leading "=".</summary>
public sealed record XlFormula(string A1, XlFormat? Format = null);

/// <summary>A hyperlink cell.</summary>
public sealed record XlLink(string Text, string Url);

/// <summary>A value with its own number format (overrides the column's).</summary>
public sealed record XlCell(object? Value, XlFormat Format);

/// <summary>One table on a sheet: a title, notes, a header row, data rows (an Excel table for sort / filter) and rows below
/// it (totals, usually formulas).</summary>
public sealed class XlBlock
{
    public string Title { get; set; } = "";
    public List<string> Notes { get; set; } = [];
    public List<XlColumn> Columns { get; set; } = [];
    public List<object?[]> Rows { get; set; } = [];
    public List<object?[]> Totals { get; set; } = [];
    public bool Table { get; set; } = true;
}

public sealed class XlSheet
{
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public List<string> Notes { get; set; } = [];
    public List<XlBlock> Blocks { get; set; } = [];
    /// <summary>Columns frozen on the left (the header row of the first block is always frozen).</summary>
    public int FreezeColumns { get; set; }
}

public sealed class XlWorkbook
{
    public List<XlSheet> Sheets { get; set; } = [];
}

/// <summary>Layout rules shared by the builder and the writer: where each block lands, column letters, formula tokens.</summary>
public static class Xl
{
    /// <summary>"A" for 0, "Z" for 25, "AA" for 26.</summary>
    public static string Col(int index)
    {
        var s = "";
        for (var n = index + 1; n > 0; n = (n - 1) / 26) s = (char)('A' + (n - 1) % 26) + s;
        return s;
    }

    /// <summary>The 1-based header row of each block: title row 1, the sheet's notes, a blank row, then per block its title
    /// (when set), its notes, the header, the data, the rows below, and two blank rows.</summary>
    public static List<int> HeaderRows(XlSheet s)
    {
        var rows = new List<int>();
        var r = 1 + s.Notes.Count + 2;
        foreach (var b in s.Blocks)
        {
            if (b.Title.Length > 0) r++;
            r += b.Notes.Count;
            rows.Add(r);
            r += 1 + b.Rows.Count + b.Totals.Count + 2;
        }
        return rows;
    }

    public static string Resolve(string a1, int first, int last, int row) =>
        a1.Replace("{first}", first.ToString(CultureInfo.InvariantCulture)).Replace("{last}", last.ToString(CultureInfo.InvariantCulture))
          .Replace("{row}", row.ToString(CultureInfo.InvariantCulture)).TrimStart('=');

    /// <summary>A sheet name Excel accepts (≤ 31 characters, none of : \ / ? * [ ]).</summary>
    public static string SheetName(string name)
    {
        var clean = new string(name.Select(c => ":\\/?*[]".Contains(c) ? '-' : c).ToArray()).Trim();
        return clean.Length == 0 ? "Sheet" : clean.Length > 31 ? clean[..31] : clean;
    }

    /// <summary>An Excel table name: letters, digits and underscores, starting with a letter, unique in the workbook.</summary>
    public static string TableName(string title, HashSet<string> used)
    {
        var s = new string(title.Where(char.IsLetterOrDigit).ToArray());
        if (s.Length == 0 || !char.IsLetter(s[0])) s = "T" + s;
        if (s.Length > 60) s = s[..60];
        var name = s;
        for (var i = 2; !used.Add(name); i++) name = s + i.ToString(CultureInfo.InvariantCulture);
        return name;
    }

    /// <summary>Headers made unique (an Excel table needs that).</summary>
    public static List<XlColumn> UniqueHeaders(List<XlColumn> cols)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return cols.Select(c =>
        {
            var h = string.IsNullOrWhiteSpace(c.Header) ? "Column" : c.Header.Trim();
            var name = h;
            for (var i = 2; !seen.Add(name); i++) name = $"{h} {i}";
            return c with { Header = name };
        }).ToList();
    }
}

/// <summary>
/// The retirement plan as a workbook (the desk's Export to Excel; private: it contains account totals, so the desk only
/// offers it while the Stocks eye is revealed). Sheets: Summary, Year by year, Budget (with a budget), Outcomes, Social
/// Security, Roth & strategies, Stress tests, What-if (the last one run), Assumptions & sources, Inputs. Amounts are today's
/// dollars unless a column says nominal. Totals and net worth are live formulas.
/// </summary>
public static class RetirementWorkbook
{
    public const string PrivateNote = "Private — contains account totals";

    private static XlColumn Money(string h) => new(h, XlFormat.Money);
    private static XlColumn Pct(string h) => new(h, XlFormat.Percent);
    private static XlColumn Int(string h) => new(h, XlFormat.Integer);
    private static XlColumn Text(string h) => new(h);
    private static object? Opt(double? v) => v;

    public static XlWorkbook Build(PlanResult r, RetirementProfile? p, ScenarioResult? whatIf, DateTime generated)
    {
        var wb = new XlWorkbook();
        wb.Sheets.Add(Summary(r, p, generated));
        wb.Sheets.Add(Years(r));
        if (r.Budget is { Items.Count: > 0 } b) wb.Sheets.Add(BudgetSheet(b));
        wb.Sheets.Add(Outcomes(r));
        wb.Sheets.Add(SocialSecurity(r));
        wb.Sheets.Add(Strategies(r));
        wb.Sheets.Add(Stress(r));
        wb.Sheets.Add(WhatIf(r, whatIf));
        wb.Sheets.Add(Assumptions(r));
        if (p is not null) wb.Sheets.Add(Inputs(p));
        return wb;
    }

    private static XlBlock KeyValues(string title, IEnumerable<(string Item, object? Value, string Note)> rows) => new()
    {
        Title = title,
        Columns = [Text("Item"), Text("Value"), Text("Note")],
        Rows = rows.Select(x => new object?[] { x.Item, x.Value, x.Note }).ToList(),
    };

    private static XlCell M(double v) => new(Math.Round(v), XlFormat.Money);
    private static XlCell P(double v) => new(v, XlFormat.Percent);

    // ---- Summary ----

    private static XlSheet Summary(PlanResult r, RetirementProfile? p, DateTime generated)
    {
        var h = r.Headline;
        var s = new XlSheet
        {
            Name = "Summary", Title = "Retirement plan — " + PrivateNote,
            Notes = [$"Generated {generated:MMM d, yyyy h:mm tt} from the plan computed {r.ComputedAt:MMM d, yyyy h:mm tt}. Today's dollars.", r.Disclaimer],
        };
        var target = p?.TargetSuccess is > 0 ? p.TargetSuccess : r.OnTrack.Target;
        var rows = new List<(string, object?, string)>
        {
            ("Chance of success", P(h.Success), $"{h.Model} model, {h.Paths:N0} futures; range {h.SuccessLow:P0}–{h.SuccessHigh:P0}"),
            ("Target", P(target), "Get on track aims for this"),
            ("Verdict", h.Verdict, ""),
            ("Can I retire as planned?", h.CanRetireAnswer, ""),
            ("Planned retirement age", h.RetireAge, ""),
            ("Earliest age at 85% confidence", Opt(h.EarliestRetireAge), ""),
            ("Planned spending (first year)", M(h.CurrentSpending), r.Budget is null ? "essential + discretionary" : "from the year-by-year budget"),
            ("Sustainable spending at 80%", M(h.SustainableSpending80), ""),
            ("Sustainable spending at 90%", M(h.SustainableSpending90), ""),
            ("Essential spending covered by guaranteed income", P(h.EssentialCoveredPct), $"from {h.GuaranteedYear}"),
            ("Lifetime tax", M(h.LifetimeTax), $"effective rate {h.EffectiveTaxRate:P1}"),
            ("Lifetime IRMAA", M(h.LifetimeIrmaa), ""),
            ("Net worth", M(h.NetWorth), "account total"),
            ("Investable", M(h.Investable), "account total"),
            ("Liabilities", M(h.Liabilities), ""),
            ("Property equity", M(h.PropertyEquity), ""),
            ("Median wealth at the end", M(h.MedianEndWealth), "today's dollars"),
            ("10th-percentile wealth at the end", M(h.P10EndWealth), ""),
            ("Median after-tax legacy", M(h.MedianLegacy), ""),
        };
        s.Blocks.Add(KeyValues("Headline", rows));

        var ss = new List<(string, object?, string)>();
        if (r.SsDecision.Headline.Length > 0) ss.Add(("Social Security", r.SsDecision.Headline, ""));
        foreach (var person in r.SsDecision.People)
            ss.Add(($"Claim at ({person.Name})", person.Recommendation.Age, $"{person.Recommendation.Confidence} confidence. {person.Recommendation.Summary}"));
        if (r.OnTrack.Available)
        {
            ss.Add(("Get on track", r.OnTrack.Headline, ""));
            if (r.OnTrack.Balanced is { } bal) ss.Add(("Recommended path", bal.Description, $"about {bal.Success:P0} success"));
            foreach (var l in r.OnTrack.Levers.Where(l => l.Reaches).Take(4)) ss.Add(("Lever: " + l.Title, l.Summary, $"{l.Success:P0} on its own"));
        }
        if (ss.Count > 0) s.Blocks.Add(KeyValues("Decisions", ss));

        s.Blocks.Add(new XlBlock
        {
            Title = "Top recommendations",
            Columns = [Int("Priority"), Text("Category"), Text("Recommendation"), Text("Detail"), Money("Impact"), Text("Impact is"), Text("Consult"), Text("Deadline")],
            Rows = r.Recommendations.OrderBy(x => x.Priority).Take(12).Select(x => new object?[] { x.Priority, x.Category, x.Title, x.Detail, Math.Round(x.Impact), x.ImpactLabel, x.Consult, x.Deadline }).ToList(),
        });
        s.Blocks.Add(new XlBlock
        {
            Title = "Next 12 months",
            Columns = [Text("Date"), Text("Action"), Text("Detail"), Text("Category"), Text("Consult")],
            Rows = r.Actions.Select(a => new object?[] { a.Date, a.Title, a.Detail, a.Category, a.Consult }).ToList(),
        });
        return s;
    }

    // ---- Year by year ----

    private static readonly (string Header, Func<YearOut, double> Get, XlFormat Format, bool Sum)[] YearColumns =
    [
        ("Wages", y => y.Wages, XlFormat.Money, true), ("Business", y => y.Business, XlFormat.Money, true),
        ("SS you", y => y.SsPrimary, XlFormat.Money, true), ("SS spouse", y => y.SsSpouse, XlFormat.Money, true),
        ("Pensions", y => y.Pensions, XlFormat.Money, true), ("RMD", y => y.Rmd, XlFormat.Money, true), ("QCD", y => y.Qcd, XlFormat.Money, true),
        ("From taxable", y => y.WdTaxable, XlFormat.Money, true), ("From pre-tax", y => y.WdPretax, XlFormat.Money, true),
        ("From Roth", y => y.WdRoth, XlFormat.Money, true), ("From HSA", y => y.WdHsa, XlFormat.Money, true), ("From cash", y => y.WdCash, XlFormat.Money, true),
        ("Roth conversion", y => y.Conversion, XlFormat.Money, true),
        ("Spending (all)", y => y.Spending, XlFormat.Money, true), ("Required", y => y.Essential, XlFormat.Money, true),
        ("Discretionary", y => y.Discretionary, XlFormat.Money, true), ("Goals", y => y.Goals, XlFormat.Money, true),
        ("Healthcare", y => y.Healthcare, XlFormat.Money, true), ("IRMAA", y => y.Irmaa, XlFormat.Money, true), ("Long-term care", y => y.Ltc, XlFormat.Money, true),
        ("Debt payments", y => y.Debt, XlFormat.Money, true),
        ("Federal tax", y => y.FederalTax, XlFormat.Money, true), ("Colorado tax", y => y.StateTax, XlFormat.Money, true),
        ("Payroll tax", y => y.PayrollTax, XlFormat.Money, true), ("Total tax", y => y.Tax, XlFormat.Money, true),
        ("MAGI (nominal)", y => y.Magi, XlFormat.Money, false), ("Taxable income (nominal)", y => y.TaxableIncome, XlFormat.Money, false),
        ("Bracket", y => y.Bracket, XlFormat.Percent, false), ("IRMAA tier", y => y.IrmaaTier, XlFormat.Integer, false),
        ("End taxable", y => y.EndTaxable, XlFormat.Money, false), ("End pre-tax", y => y.EndPretax, XlFormat.Money, false),
        ("End Roth", y => y.EndRoth, XlFormat.Money, false), ("End HSA", y => y.EndHsa, XlFormat.Money, false), ("End cash", y => y.EndCash, XlFormat.Money, false),
        ("End liquid", y => y.EndTotal, XlFormat.Money, false), ("Property", y => y.EndProperty, XlFormat.Money, false), ("Debt left", y => y.EndDebt, XlFormat.Money, false),
    ];

    private static XlSheet Years(PlanResult r)
    {
        var married = r.Household.Married || r.Years.Any(y => y.Ages.Length > 1);
        var cols = new List<XlColumn> { new("Year", XlFormat.Year), Int("Age you") };
        if (married) cols.Add(Int("Age spouse"));
        var lead = cols.Count;
        cols.AddRange(YearColumns.Select(c => new XlColumn(c.Header, c.Format)));
        var budget = r.Budget is { Items.Count: > 0 } bud ? bud : null;
        if (budget is not null) cols.Add(Money("Budget at today's prices"));
        cols.Add(Money("Net worth"));
        cols.Add(Pct("Stocks"));
        cols.Add(Money("Shortfall"));
        var liquid = Xl.Col(lead + Array.FindIndex(YearColumns, c => c.Header == "End liquid"));
        var prop = Xl.Col(lead + Array.FindIndex(YearColumns, c => c.Header == "Property"));
        var debt = Xl.Col(lead + Array.FindIndex(YearColumns, c => c.Header == "Debt left"));
        var block = new XlBlock { Columns = cols };
        foreach (var y in r.Years)
        {
            var row = new List<object?> { y.Year, y.Ages.ElementAtOrDefault(0) };
            if (married) row.Add(y.Ages.Length > 1 ? y.Ages[1] : null);
            row.AddRange(YearColumns.Select(c => (object?)(c.Format == XlFormat.Money ? Math.Round(c.Get(y)) : c.Get(y))));
            if (budget is not null) { var i = Array.IndexOf(budget.Years, y.Year); row.Add(i >= 0 ? budget.Total[i] : null); }
            row.Add(new XlFormula($"{liquid}{{row}}+{prop}{{row}}-{debt}{{row}}"));
            row.Add(y.StockPct / 100);
            row.Add(Math.Round(y.Shortfall));
            block.Rows.Add(row.ToArray());
        }
        var total = new object?[cols.Count];
        total[0] = "Lifetime";
        for (var i = 0; i < YearColumns.Length; i++)
            if (YearColumns[i].Sum) { var c = Xl.Col(lead + i); total[lead + i] = new XlFormula($"SUM({c}{{first}}:{c}{{last}})", XlFormat.Money); }
        block.Totals.Add(total);
        return new XlSheet
        {
            Name = "Year by year", Title = "Year by year (base case, median returns)", FreezeColumns = lead,
            Notes = ["Today's dollars except MAGI and taxable income (nominal, as IRMAA thresholds are). The first year is the rest of this year. Net worth = end liquid + property − debt (a formula)." + (budget is not null ? " Required and discretionary come from your budget; health items grow with healthcare inflation, so they can differ from the budget's today's-price column." : "")],
            Blocks = [block],
        };
    }

    // ---- Budget ----

    private static XlSheet BudgetSheet(BudgetYearsOut b)
    {
        var cols = new List<XlColumn> { Text("Item"), Text("Category"), Text("Type"), Text("Grows with"), Pct("After first death") };
        const int lead = 5;
        for (var t = 0; t < b.Years.Length; t++) cols.Add(Money($"{b.Years[t]} (age {b.Ages[t]})"));
        var block = new XlBlock { Columns = Xl.UniqueHeaders(cols) };
        foreach (var row in b.Items)
        {
            var cells = new List<object?> { row.Name, BudgetCategories.Label(row.Category), row.Essential ? "Required" : "Discretionary", row.Inflation switch { "healthcare" => "Healthcare inflation", "real" => "Inflation + fixed %", _ => "Inflation" }, row.SurvivorShare };
            cells.AddRange(row.Amounts.Select(a => (object?)a));
            block.Rows.Add(cells.ToArray());
        }
        object?[] Totals(string label, Func<string, string> formula)
        {
            var r = new object?[cols.Count];
            r[0] = label;
            for (var t = 0; t < b.Years.Length; t++) r[lead + t] = new XlFormula(formula(Xl.Col(lead + t)), XlFormat.Money);
            return r;
        }
        block.Totals.Add(Totals("Required", c => $"SUMIF($C${{first}}:$C${{last}},\"Required\",{c}{{first}}:{c}{{last}})"));
        block.Totals.Add(Totals("Discretionary", c => $"SUMIF($C${{first}}:$C${{last}},\"Discretionary\",{c}{{first}}:{c}{{last}})"));
        block.Totals.Add(Totals("Total", c => $"SUM({c}{{first}}:{c}{{last}})"));
        return new XlSheet
        {
            Name = "Budget", Title = "Budget, year by year", FreezeColumns = 1,
            Notes = [b.Note + (b.Seeded ? " Started from a typical retiree budget (BLS Consumer Expenditure Survey, 65+)" + (b.Edited ? ", since edited." : ", not edited yet.") : "")],
            Blocks = [block],
        };
    }

    // ---- Outcomes ----

    private static XlSheet Outcomes(PlanResult r)
    {
        var f = r.Fan;
        var block = new XlBlock { Columns = [new("Year", XlFormat.Year), Int("Age"), Money("10th percentile"), Money("25th"), Money("Median"), Money("75th"), Money("90th")] };
        for (var i = 0; i < f.Years.Length; i++)
            block.Rows.Add([f.Years[i], f.Ages.ElementAtOrDefault(i), f.P10.ElementAtOrDefault(i), f.P25.ElementAtOrDefault(i), f.P50.ElementAtOrDefault(i), f.P75.ElementAtOrDefault(i), f.P90.ElementAtOrDefault(i)]);
        var ruin = new XlBlock
        {
            Title = "When the money runs out, in the futures that fail",
            Columns = [Int("Age"), Pct("Share of all futures")],
            Rows = r.RuinAges.Select(x => new object?[] { x.Age, x.Share }).ToList(),
        };
        return new XlSheet
        {
            Name = "Outcomes", Title = "Liquid wealth across simulated futures",
            Notes = [$"Percentiles of liquid savings by year, today's dollars ({r.Headline.Paths:N0} futures)."], Blocks = [block, ruin],
        };
    }

    // ---- Social Security ----

    private static XlSheet SocialSecurity(PlanResult r)
    {
        var d = r.SsDecision;
        var s = new XlSheet { Name = "Social Security", Title = "Social Security claiming", Notes = d.Headline.Length > 0 ? [d.Headline] : [] };
        s.Blocks.Add(new XlBlock
        {
            Title = "Benefit by claiming age",
            Columns = [Text("Person"), new("Claim age", XlFormat.Number), Text("Label"), Pct("Of full benefit"), Money("Monthly (today's $)"), Money("First check (nominal)"), new("Starts", XlFormat.Year), Text("Recommended"), Text("Planned")],
            Rows = d.People.SelectMany(p => p.Table.Select(t => new object?[] { p.Name, t.Age, t.Label, t.Factor, Math.Round(t.MonthlyToday), Math.Round(t.MonthlyNominal), t.StartYear, t.Recommended ? "Yes" : "", t.Planned ? "Yes" : "" })).ToList(),
        });
        s.Blocks.Add(new XlBlock
        {
            Title = "Break-even ages",
            Columns = [Text("Person"), Text("Earlier"), Text("Later"), new("Nominal", XlFormat.Number), new("Real", XlFormat.Number), new("After tax", XlFormat.Number), new("Discounted", XlFormat.Number), Pct("Chance of living past (real)")],
            Rows = d.People.SelectMany(p => p.Breakevens.Select(b => new object?[] { p.Name, b.Early, b.Late, b.Nominal, b.Real, b.AfterTax, b.Discounted, b.ChancePastReal })).ToList(),
        });
        s.Blocks.Add(new XlBlock
        {
            Title = "Each choice through the whole plan",
            Notes = d.PlanNote.Length > 0 ? [d.PlanNote] : [],
            Columns = [Text("Choice"), new("You claim at", XlFormat.Number), new("Spouse claims at", XlFormat.Number), Pct("Success"), Pct("Change"), Money("Median end wealth"), Money("Lifetime tax"), Money("Lifetime IRMAA"), Int("IRMAA years"), Money("Lifetime benefits"), Money("Bridge withdrawals"), Pct("Bridge share"), Money("Expected benefits"), Text("Survives a 2000 start"), Text("Recommended"), Text("Planned")],
            Rows = d.PlanGrid.Select(o => new object?[] { o.Label, o.PrimaryAge, o.SpouseAge > 0 ? o.SpouseAge : null, o.Success, o.SuccessDelta, Math.Round(o.MedianEndWealth), Math.Round(o.LifetimeTax), Math.Round(o.LifetimeIrmaa), o.IrmaaYears, Math.Round(o.LifetimeBenefits), Math.Round(o.BridgeWithdrawals), o.BridgePct, Math.Round(o.ExpectedBenefits), o.Survives2000 ? "Yes" : o.RuinAge2000 is { } ra ? $"No (runs out at {ra})" : "No", o.Recommended ? "Yes" : "", o.Planned ? "Yes" : "" }).ToList(),
        });
        var rec = d.People.Select(p => (p.Name + ": claim at", (object?)p.Recommendation.Age, $"{p.Recommendation.Confidence} confidence. {p.Recommendation.Summary} " + string.Join(" ", p.Recommendation.Reasons))).ToList();
        if (rec.Count > 0) s.Blocks.Add(KeyValues("Recommendation", rec));
        return s;
    }

    // ---- Roth & strategies ----

    private static XlSheet Strategies(PlanResult r)
    {
        var s = new XlSheet { Name = "Roth & strategies", Title = "Roth conversions and strategies", Notes = [$"Roth plan applied: {r.Roth.Applied} (recommended {r.Roth.Recommended}). {r.Roth.Window}".Trim()] };
        s.Blocks.Add(new XlBlock
        {
            Title = "Roth conversion strategies",
            Columns = [Text("Strategy"), Money("Total converted"), Money("Lifetime tax"), Money("Lifetime IRMAA"), Money("Heirs' tax"), Money("After-tax legacy"), Money("Legacy vs none"), Pct("Success"), Text("Recommended")],
            Rows = r.Roth.Strategies.Select(x => new object?[] { x.Name, Math.Round(x.TotalConverted), Math.Round(x.LifetimeTax), Math.Round(x.LifetimeIrmaa), Math.Round(x.HeirsTax), Math.Round(x.Legacy), Math.Round(x.LegacyDelta), x.Success, x.Id == r.Roth.Recommended ? "Yes" : "" }).ToList(),
        });
        var plan = new XlBlock
        {
            Title = "Conversion plan by year",
            Columns = [new("Year", XlFormat.Year), Int("Age"), Money("Convert"), Pct("Bracket"), Int("IRMAA tier"), Money("Tax it adds"), Pct("Rate on it"), Money("MAGI (nominal)")],
            Rows = r.Roth.Plan.Select(x => new object?[] { x.Year, x.Age, Math.Round(x.Amount), x.Bracket, x.IrmaaTier, Math.Round(x.Tax), x.Rate, Math.Round(x.Magi) }).ToList(),
        };
        if (plan.Rows.Count > 0) plan.Totals.Add(["Total", null, new XlFormula("SUM(C{first}:C{last})", XlFormat.Money), null, null, new XlFormula("SUM(F{first}:F{last})", XlFormat.Money), null, null]);
        s.Blocks.Add(plan);
        s.Blocks.Add(new XlBlock
        {
            Title = "Withdrawal order",
            Columns = [Text("Strategy"), Pct("Success"), Money("Lifetime tax"), Money("After-tax legacy"), Money("Legacy vs current"), Text("Recommended")],
            Rows = r.Withdrawal.Select(x => new object?[] { x.Name, x.Success, Math.Round(x.LifetimeTax), Math.Round(x.Legacy), Math.Round(x.LegacyDelta), x.Id == r.WithdrawalRecommended ? "Yes" : "" }).ToList(),
        });
        var g = r.Guardrails;
        s.Blocks.Add(KeyValues("Guardrails vs fixed spending",
        [
            ("Success with fixed spending", P(g.FixedSuccess), ""), ("Success with guardrails", P(g.GuardrailsSuccess), g.Rule),
            ("Deepest discretionary cut (bad 10%)", P(g.WorstCutPct), ""), ("Median spending, fixed", M(g.MedianSpendingFixed), ""), ("Median spending, guardrails", M(g.MedianSpendingGuardrails), ""),
        ]));
        s.Blocks.Add(new XlBlock
        {
            Title = "Required minimum distributions",
            Columns = [new("Year", XlFormat.Year), Int("Age"), Money("RMD after QCD"), Money("QCD")],
            Rows = r.Rmds.Select(x => new object?[] { x.Year, x.Age, x.Amount, x.Qcd }).ToList(),
        });
        return s;
    }

    private static XlSheet Stress(PlanResult r) => new()
    {
        Name = "Stress tests", Title = "Stress tests",
        Blocks =
        [
            new XlBlock
            {
                Columns = [Text("Test"), Text("What happens"), Pct("Success"), Pct("Change"), Text("Lasts"), Int("Runs out at age"), Money("End wealth")],
                Rows = r.Stress.Select(x => new object?[] { x.Name, x.Description, x.Success, x.SuccessDelta, x.Survives ? "Yes" : "No", x.RuinAge, Math.Round(x.EndWealth) }).ToList(),
            },
        ],
    };

    private static XlSheet WhatIf(PlanResult r, ScenarioResult? w)
    {
        var s = new XlSheet { Name = "What-if", Title = "Last what-if" };
        if (w is null) { s.Notes.Add("No what-if was run in this session: try one on the What-if tab, then export again."); return s; }
        s.Blocks.Add(KeyValues(w.Description,
        [
            ("Success", P(w.Success), $"{(w.SuccessDelta >= 0 ? "+" : "")}{w.SuccessDelta * 100:0.0} points vs the plan"),
            ("Sustainable spending at 80%", M(w.SustainableSpending), $"{w.SustainableDelta:+$#,0;-$#,0;$0} vs the plan"),
            ("Lifetime tax", M(w.LifetimeTax), $"{w.LifetimeTaxDelta:+$#,0;-$#,0;$0}"),
            ("Lifetime IRMAA change", M(w.LifetimeIrmaaDelta), ""),
            ("After-tax legacy", M(w.Legacy), $"{w.LegacyDelta:+$#,0;-$#,0;$0}"),
            ("Median end wealth", M(w.MedianEndWealth), $"{w.MedianEndDelta:+$#,0;-$#,0;$0}"),
            ("This year's tax change", M(w.ThisYearTaxDelta), ""),
            ("Runs out at age (base case)", w.RuinAge, ""),
            .. w.Notes.Select(n => ("Note", (object?)n, "")),
        ]));
        var married = w.Years.Any(y => y.Ages.Length > 1);
        s.Blocks.Add(new XlBlock
        {
            Title = "Year by year with the change",
            Columns = [new("Year", XlFormat.Year), Int("Age"), Money("Income (pay, SS, pensions)"), Money("Spending"), Money("Healthcare"), Money("Tax"), Money("Roth conversion"), Money("End liquid"), Money("Shortfall")],
            Rows = w.Years.Select(y => new object?[] { y.Year, y.Ages.ElementAtOrDefault(0), Math.Round(y.Wages + y.Business + y.SsPrimary + y.SsSpouse + y.Pensions), Math.Round(y.Spending), Math.Round(y.Healthcare), Math.Round(y.Tax), Math.Round(y.Conversion), Math.Round(y.EndTotal), Math.Round(y.Shortfall) }).ToList(),
        });
        _ = married;
        return s;
    }

    private static XlSheet Assumptions(PlanResult r)
    {
        var a = r.Assumptions;
        var s = new XlSheet { Name = "Assumptions & sources", Title = "Assumptions and sources" };
        s.Blocks.Add(KeyValues("Economy",
        [
            ("Inflation", P(a.Inflation), ""), ("Healthcare inflation", P(a.HealthcareInflation), ""), ("Return adjustment", P(a.ReturnAdjust), "added to every risky class"),
            ("Heirs' tax rate on pre-tax money", P(a.HeirsTaxRate), ""), ("Tax tables year", a.TablesYear, ""), ("Home care (an hour)", M(a.HomeCareHourly), "CareScout Colorado"),
        ]));
        s.Blocks.Add(new XlBlock { Title = "Asset classes", Columns = [Text("Class"), Pct("Expected return"), Pct("Volatility")], Rows = a.Classes.Select(c => new object?[] { c.Name, c.Mean, c.Vol }).ToList() });
        var sources = a.Sources.Select(x => new object?[] { x.Name, Uri.TryCreate(x.Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? new XlLink(x.Url, x.Url) : x.Url }).ToList();
        if (r.Budget is { Seeded: true, Source.Length: > 0 } b) sources.Add(["Budget template (BLS Consumer Expenditure Survey, 65+)", new XlLink(b.Source, b.Source)]);
        s.Blocks.Add(new XlBlock { Title = "Sources", Columns = [Text("Source"), Text("Link")], Rows = sources });
        s.Blocks.Add(new XlBlock
        {
            Title = "Values the plan estimated (replace them for a sharper plan)",
            Columns = [Text("Input"), Text("Estimated value"), Text("Where it came from"), Text("Flag")],
            Rows = r.Accuracy.Assumptions.Select(x => new object?[] { x.Label, x.Value, x.Source, "Estimate" })
                .Concat(r.Headline.Warnings.Select(wn => new object?[] { "Warning", wn, "", "Check" }))
                .Concat(a.Notes.Select(n => new object?[] { "Note", n, "", "" })).ToList(),
        });
        return s;
    }

    // ---- Inputs ----

    private static XlSheet Inputs(RetirementProfile p)
    {
        var node = JsonSerializer.SerializeToNode(p, RetirementProfile.Json);
        var rows = new List<object?[]>();
        void Walk(JsonNode? n, string path)
        {
            switch (n)
            {
                case JsonObject o: foreach (var (k, v) in o) Walk(v, path.Length == 0 ? k : path + "." + k); break;
                case JsonArray a: for (var i = 0; i < a.Count; i++) Walk(a[i], $"{path}[{i}]"); break;
                case JsonValue v:
                    object? val = v.TryGetValue<double>(out var d) ? d : v.TryGetValue<bool>(out var b) ? (b ? "true" : "false") : v.ToString();
                    rows.Add([path, val]);
                    break;
                default: rows.Add([path, null]); break;
            }
        }
        Walk(node, "");
        return new XlSheet
        {
            Name = "Inputs", Title = "Profile as entered", Notes = ["Every field of the retirement profile (the plan's inputs). Today's dollars; shares are 0-1."],
            Blocks = [new XlBlock { Columns = [Text("Field"), Text("Value")], Rows = rows }],
        };
    }
}
