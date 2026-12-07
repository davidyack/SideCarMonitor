using ClosedXML.Excel;
using SideCarTasks.Retirement;

namespace SideCarDesk.Services;

/// <summary>
/// Writes an <see cref="XlWorkbook"/> (built and unit tested in SideCarTasks) to .xlsx with ClosedXML (MIT): a title and
/// notes per sheet, each block as an Excel table (sort / filter) with its rows below it (totals as live formulas), the
/// first header row frozen (and the sheet's frozen columns), currency / percent formats, links, and column widths fitted
/// to the contents.
/// </summary>
public static class XlsxWriter
{
    private static string FormatOf(XlFormat f) => f switch
    {
        XlFormat.Money => "$#,##0;-$#,##0",
        XlFormat.Percent => "0.0%",
        XlFormat.Integer => "#,##0",
        XlFormat.Year => "0",
        XlFormat.Number => "#,##0.0#",
        XlFormat.Date => "yyyy-mm-dd",
        _ => "",
    };

    public static void Save(XlWorkbook model, string path)
    {
        using var wb = new XLWorkbook();
        var tables = new HashSet<string>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sheet in model.Sheets)
        {
            var name = Xl.SheetName(sheet.Name);
            for (var i = 2; !names.Add(name); i++) name = Xl.SheetName(sheet.Name)[..Math.Min(28, Xl.SheetName(sheet.Name).Length)] + " " + i;
            var ws = wb.Worksheets.Add(name);
            ws.Cell(1, 1).Value = sheet.Title;
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 14;
            for (var n = 0; n < sheet.Notes.Count; n++)
            {
                var c = ws.Cell(2 + n, 1);
                c.Value = sheet.Notes[n];
                c.Style.Font.Italic = true;
                c.Style.Font.FontColor = XLColor.FromHtml("#595959");
            }
            var headers = Xl.HeaderRows(sheet);
            var maxCols = 1;
            for (var bi = 0; bi < sheet.Blocks.Count; bi++)
            {
                var b = sheet.Blocks[bi];
                var hr = headers[bi];
                var cols = Xl.UniqueHeaders(b.Columns);
                maxCols = Math.Max(maxCols, cols.Count);
                var r = hr - b.Notes.Count - (b.Title.Length > 0 ? 1 : 0);
                if (b.Title.Length > 0) { ws.Cell(r, 1).Value = b.Title; ws.Cell(r, 1).Style.Font.Bold = true; ws.Cell(r, 1).Style.Font.FontSize = 12; r++; }
                foreach (var note in b.Notes) { ws.Cell(r, 1).Value = note; ws.Cell(r, 1).Style.Font.Italic = true; r++; }
                for (var c = 0; c < cols.Count; c++)
                {
                    var cell = ws.Cell(hr, c + 1);
                    cell.Value = cols[c].Header;
                    cell.Style.Font.Bold = true;
                }
                var first = hr + 1;
                var last = hr + b.Rows.Count;
                for (var i = 0; i < b.Rows.Count; i++) WriteRow(ws, first + i, b.Rows[i], cols, first, last);
                if (b.Table && b.Rows.Count > 0)
                {
                    var table = ws.Range(hr, 1, last, cols.Count).CreateTable(Xl.TableName(sheet.Name + (b.Title.Length > 0 ? b.Title : "Data"), tables));
                    table.Theme = XLTableTheme.TableStyleLight9;
                    table.ShowAutoFilter = true;
                }
                else
                {
                    var head = ws.Range(hr, 1, hr, cols.Count);
                    head.Style.Fill.BackgroundColor = XLColor.FromHtml("#DDEBF7");
                }
                for (var i = 0; i < b.Totals.Count; i++)
                {
                    var row = last + 1 + i;
                    WriteRow(ws, row, b.Totals[i], cols, first, Math.Max(first, last));
                    ws.Row(row).Style.Font.Bold = true;
                    ws.Range(row, 1, row, cols.Count).Style.Border.TopBorder = i == 0 ? XLBorderStyleValues.Thin : XLBorderStyleValues.None;
                }
            }
            if (headers.Count > 0)
            {
                ws.SheetView.FreezeRows(headers[0]);
                if (sheet.FreezeColumns > 0) ws.SheetView.FreezeColumns(sheet.FreezeColumns);
            }
            // Fit widths to the table rows (not the long title and notes), within reason.
            var fromRow = headers.Count > 0 ? headers[0] : 1;
            for (var c = 1; c <= maxCols; c++)
            {
                var col = ws.Column(c);
                col.AdjustToContents(fromRow, ws.LastRowUsed()?.RowNumber() ?? fromRow);
                col.Width = Math.Clamp(col.Width, 8, 60);
            }
        }
        wb.SaveAs(path);
    }

    private static void WriteRow(IXLWorksheet ws, int row, object?[] values, List<XlColumn> cols, int first, int last)
    {
        for (var c = 0; c < values.Length && c < cols.Count; c++)
        {
            var cell = ws.Cell(row, c + 1);
            Write(cell, values[c], cols[c].Format, first, last, row);
        }
    }

    private static void Write(IXLCell cell, object? v, XlFormat format, int first, int last, int row)
    {
        switch (v)
        {
            case null: return;
            case XlCell xc: Write(cell, xc.Value, xc.Format, first, last, row); return;
            case XlFormula f:
                cell.FormulaA1 = Xl.Resolve(f.A1, first, last, row);
                format = f.Format ?? format;
                break;
            case XlLink l:
                cell.Value = l.Text;
                if (Uri.TryCreate(l.Url, UriKind.Absolute, out var u)) cell.SetHyperlink(new XLHyperlink(u));
                return;
            case double d: if (double.IsFinite(d)) cell.Value = d; break;
            case float fl: cell.Value = fl; break;
            case int i: cell.Value = i; break;
            case long lo: cell.Value = lo; break;
            case decimal de: cell.Value = de; break;
            case bool b: cell.Value = b ? "Yes" : "No"; return;
            default:
                var text = v.ToString() ?? "";
                cell.Value = text.Length > 32000 ? text[..32000] : text;
                if (format == XlFormat.Text) cell.Style.Alignment.WrapText = text.Length > 80;
                return;
        }
        var fmt = FormatOf(format);
        if (fmt.Length > 0) cell.Style.NumberFormat.Format = fmt;
    }
}
