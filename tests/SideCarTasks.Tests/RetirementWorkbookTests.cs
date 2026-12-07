using SideCarTasks.Retirement;

namespace SideCarTasks.Tests;

/// <summary>The Excel export's workbook model (the desk only writes it with ClosedXML): sheets, rows, formulas, layout.</summary>
public class RetirementWorkbookTests
{
    private static readonly DateOnly Today = RetirementFixtures.Today;

    private static (PlanResult R, RetirementProfile P) Plan(bool budget)
    {
        var p = RetirementFixtures.Couple();
        if (budget) Budget.StartBudget(p, Today);
        var r = Planner.Run(p, RetirementFixtures.Accounts(), Today, new PlanOptions { Paths = 500, ComparePaths = 200, Quick = true });
        return (r, p);
    }

    [Fact]
    public void ColumnLetters_AndFormulaTokens()
    {
        Assert.Equal("A", Xl.Col(0));
        Assert.Equal("Z", Xl.Col(25));
        Assert.Equal("AA", Xl.Col(26));
        Assert.Equal("AZ", Xl.Col(51));
        Assert.Equal("BA", Xl.Col(52));
        Assert.Equal("SUM(D5:D29)", Xl.Resolve("=SUM(D{first}:D{last})", 5, 29, 7));
        Assert.Equal("A7+B7", Xl.Resolve("A{row}+B{row}", 5, 29, 7));
        Assert.Equal("Roth - strategies", Xl.SheetName("Roth / strategies"));
        Assert.Equal(31, Xl.SheetName(new string('x', 40)).Length);
        var used = new HashSet<string>();
        Assert.Equal("SummaryHeadline", Xl.TableName("Summary Headline", used));
        Assert.Equal("SummaryHeadline2", Xl.TableName("Summary · Headline", used));
        Assert.Equal("T2026", Xl.TableName("2026", used));
        var u = Xl.UniqueHeaders([new("Age"), new("Age"), new("")]);
        Assert.Equal(["Age", "Age 2", "Column"], u.Select(c => c.Header));
    }

    [Fact]
    public void HeaderRows_FollowTitlesNotesAndPreviousBlocks()
    {
        var s = new XlSheet
        {
            Notes = ["n1", "n2"],
            Blocks =
            [
                new XlBlock { Title = "A", Rows = [[1], [2], [3]], Totals = [[null]] },
                new XlBlock { Title = "", Notes = ["x"], Rows = [[1]] },
            ],
        };
        // Row 1 title, 2-3 notes, 4 blank, 5 block title, 6 header, 7-9 data, 10 total, 11-12 blank, 13 note, 14 header.
        Assert.Equal([6, 14], Xl.HeaderRows(s));
    }

    [Fact]
    public void Build_HasEverySheet_AndThePrivacyMark()
    {
        var (r, p) = Plan(budget: true);
        var wb = RetirementWorkbook.Build(r, p, null, new DateTime(2026, 12, 6, 9, 0, 0));
        Assert.Equal(["Summary", "Year by year", "Budget", "Outcomes", "Social Security", "Roth & strategies", "Stress tests", "What-if", "Assumptions & sources", "Inputs"],
            wb.Sheets.Select(s => s.Name));
        var summary = wb.Sheets[0];
        Assert.Contains(RetirementWorkbook.PrivateNote, summary.Title);
        Assert.Contains(summary.Blocks[0].Rows, row => (string)row[0]! == "Net worth");
        Assert.Contains(summary.Notes, n => n.Contains("not tax", StringComparison.OrdinalIgnoreCase) || n.Contains("Planning analysis", StringComparison.Ordinal));

        var years = wb.Sheets.Single(s => s.Name == "Year by year").Blocks[0];
        Assert.Equal(r.Years.Count, years.Rows.Count);
        Assert.Contains(years.Columns, c => c.Header == "Budget at today's prices");
        // Net worth is a live formula per row; lifetime totals are SUMs.
        var nwCol = years.Columns.FindIndex(c => c.Header == "Net worth");
        Assert.IsType<XlFormula>(years.Rows[0][nwCol]);
        Assert.Contains("{row}", ((XlFormula)years.Rows[0][nwCol]!).A1);
        Assert.Single(years.Totals);
        Assert.Contains(years.Totals[0], c => c is XlFormula f && f.A1.StartsWith("SUM(", StringComparison.Ordinal));
        Assert.All(years.Rows, row => Assert.Equal(years.Columns.Count, row.Length));

        var budget = wb.Sheets.Single(s => s.Name == "Budget").Blocks[0];
        Assert.Equal(r.Budget!.Items.Count, budget.Rows.Count);
        Assert.Equal(5 + r.Budget.Years.Length, budget.Columns.Count);
        Assert.Equal(3, budget.Totals.Count);
        Assert.Contains("SUMIF($C${first}:$C${last},\"Required\"", ((XlFormula)budget.Totals[0][5]!).A1);
        Assert.Equal(budget.Columns.Count, budget.Columns.Select(c => c.Header).Distinct().Count());

        var ss = wb.Sheets.Single(s => s.Name == "Social Security");
        Assert.Contains(ss.Blocks, b => b.Title == "Benefit by claiming age" && b.Rows.Count > 0);
        var src = wb.Sheets.Single(s => s.Name == "Assumptions & sources");
        Assert.Contains(src.Blocks.Single(b => b.Title == "Sources").Rows, row => row[1] is XlLink);
        Assert.Contains(wb.Sheets.Single(s => s.Name == "Inputs").Blocks[0].Rows, row => (string)row[0]! == "essentialSpending");
        Assert.Contains("No what-if", wb.Sheets.Single(s => s.Name == "What-if").Notes[0]);
    }

    [Fact]
    public void Build_WithoutBudget_SkipsTheBudgetSheet_AndIncludesAWhatIf()
    {
        var (r, p) = Plan(budget: false);
        var w = Planner.WhatIf(p, RetirementFixtures.Accounts(), Today, new ScenarioChanges { RetireAge = 65 }, paths: 300);
        var wb = RetirementWorkbook.Build(r, p, w, DateTime.Now);
        Assert.DoesNotContain(wb.Sheets, s => s.Name == "Budget");
        var wi = wb.Sheets.Single(s => s.Name == "What-if");
        Assert.Equal(2, wi.Blocks.Count);
        Assert.Contains("retire at 65", wi.Blocks[0].Title);
        Assert.Equal(w.Years.Count, wi.Blocks[1].Rows.Count);
    }
}
