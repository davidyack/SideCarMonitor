using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SideCarTasks;

/// <summary>A row read from a brokerage export or a screenshot, before review. Anything not given is null.</summary>
public sealed record ImportedHolding(
    string Symbol, string? Description, decimal? Shares, decimal? CostPerShare, decimal? TotalCost,
    bool IsCash = false, string? Account = null)
{
    /// <summary>Cost per share, worked out from the total when only that was given.</summary>
    public decimal? AverageCost => CostPerShare ?? (TotalCost is { } t && Shares is { } s && s != 0 ? Math.Round(t / s, 6) : null);
}

public sealed record HoldingsImportResult(string Format, IReadOnlyList<ImportedHolding> Rows, IReadOnlyList<string> Warnings);

/// <summary>
/// Reads holdings out of a positions CSV: finds the header row by column names (Symbol/Ticker, Quantity/Shares/Qty,
/// cost basis total or per share, Description), skips preamble lines, blank separators, totals and pending-activity
/// rows, stops at the next section (Vanguard puts transactions under the positions), strips $ , % and "--", and marks
/// cash and money-market rows (SPAXX**, "Cash &amp; Cash Investments", VMFXX) so review can leave them unticked.
/// Recognizes Fidelity, Schwab and Vanguard position exports by their headers; anything else is a plain "CSV".
/// </summary>
public static class HoldingsCsv
{
    private static readonly string[] SymbolNames = ["symbol", "ticker", "tickersymbol", "symbolcusip", "securitysymbol"];
    private static readonly string[] SharesNames = ["quantity", "shares", "qty", "qtyquantity", "quantityheld", "sharesowned", "units", "shareqty"];
    private static readonly string[] TotalCostNames = ["costbasistotal", "costbasis", "totalcost", "totalcostbasis", "cost", "costbasisdollar", "costbasis$", "adjustedcostbasis"];
    private static readonly string[] PerShareNames = ["averagecostbasis", "averagecost", "avgcost", "costshare", "costpershare", "unitcost", "averageprice", "avgprice", "avgcostpershare", "averagecostpershare", "pricepaid"];
    private static readonly string[] DescriptionNames = ["description", "investmentname", "name", "securityname", "securitydescription", "fundname"];
    private static readonly string[] AccountNames = ["accountname", "accountnumber", "account"];

    /// <summary>Money-market and sweep funds that brokers list as positions.</summary>
    private static readonly HashSet<string> CashSymbols = new(StringComparer.OrdinalIgnoreCase)
    {
        "SPAXX", "FDRXX", "FZFXX", "SPRXX", "FCASH", "CORE", "SWVXX", "SNVXX", "SNSXX", "SWGXX", "VMFXX", "VMRXX", "VUSXX", "VMMXX", "CASH",
    };

    public static HoldingsImportResult Parse(string text)
    {
        var warnings = new List<string>();
        var lines = SplitLines(text.TrimStart('﻿'));
        var rows = lines.Select(ParseLine).ToList();

        int headerAt = -1;
        Columns? cols = null;
        for (var i = 0; i < rows.Count && i < 60; i++)
        {
            var c = Columns.From(rows[i]);
            if (c.Symbol >= 0 && c.Shares >= 0) { headerAt = i; cols = c; break; }
        }
        if (cols is null)
            return new HoldingsImportResult("CSV", [], ["Couldn't find a header row with a Symbol and a Quantity/Shares column."]);

        var preamble = string.Join(" ", lines.Take(headerAt));
        var format = DetectFormat(rows[headerAt], preamble);
        var result = new List<ImportedHolding>();
        var started = false;
        for (var i = headerAt + 1; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.All(string.IsNullOrWhiteSpace))
            {
                if (started) break; // Vanguard: a blank line ends the positions, transactions follow
                continue;
            }
            if (r.Count < 2) { if (started) break; continue; } // disclaimer / footnote text
            if (Columns.From(r) is { Symbol: >= 0, Shares: >= 0 } && started) break; // a second table
            var rawSymbol = Cell(r, cols.Symbol);
            var desc = NullIfEmpty(Cell(r, cols.Description));
            var account = NullIfEmpty(Cell(r, cols.Account));
            if (IsTotalRow(rawSymbol) || IsTotalRow(desc) || IsTotalRow(Cell(r, 0))) continue;
            if (rawSymbol.Length == 0 && desc is null) continue;
            if (rawSymbol.Contains("pending", StringComparison.OrdinalIgnoreCase) || (desc?.Contains("pending activity", StringComparison.OrdinalIgnoreCase) ?? false)) continue;
            started = true;

            var shares = Number(Cell(r, cols.Shares));
            var total = cols.TotalCost >= 0 ? Number(Cell(r, cols.TotalCost)) : null;
            var per = cols.PerShare >= 0 ? Number(Cell(r, cols.PerShare)) : null;
            var cash = IsCash(rawSymbol, desc);
            var symbol = StockMath.NormalizeSymbol(rawSymbol);
            if (symbol.Contains(' ')) { cash = cash || symbol.Contains("CASH"); }
            if (symbol.Length == 0 && !cash) continue;
            if (cash && symbol.Contains(' ')) symbol = "CASH";
            result.Add(new ImportedHolding(symbol, desc, shares, per, total, cash, account));
        }
        if (result.Count == 0) warnings.Add("No holdings found under the header row.");
        if (cols.TotalCost < 0 && cols.PerShare < 0) warnings.Add("This file has no cost basis column, so gains won't show until you add costs.");
        return new HoldingsImportResult(format, result, warnings);
    }

    /// <summary>
    /// Reads the screenshot reader's reply: a JSON array of {symbol, shares, costBasisPerShare, totalCost}, possibly
    /// wrapped in a code fence or a sentence. Bad entries are skipped; returns an empty list when there's no array.
    /// </summary>
    public static IReadOnlyList<ImportedHolding> ParseScreenshotReply(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return [];
        var start = reply.IndexOf('[');
        var end = reply.LastIndexOf(']');
        if (start < 0 || end <= start) return [];
        try
        {
            using var doc = JsonDocument.Parse(reply[start..(end + 1)], new JsonDocumentOptions { AllowTrailingCommas = true });
            var list = new List<ImportedHolding>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                var sym = StockMath.NormalizeSymbol(Str(e, "symbol") ?? Str(e, "ticker"));
                if (sym.Length == 0 || sym.Contains(' ')) continue;
                var shares = Num(e, "shares") ?? Num(e, "quantity");
                var per = Num(e, "costBasisPerShare") ?? Num(e, "averageCost");
                var total = Num(e, "totalCost") ?? Num(e, "costBasis");
                var desc = Str(e, "name") ?? Str(e, "description");
                list.Add(new ImportedHolding(sym, desc, shares, per, total, IsCash(sym, desc)));
            }
            return list;
        }
        catch (JsonException) { return []; }
    }

    private static string? Str(JsonElement e, string name) =>
        TryProp(e, name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static decimal? Num(JsonElement e, string name)
    {
        if (!TryProp(e, name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetDecimal(out var d) ? d : null,
            JsonValueKind.String => Number(v.GetString()),
            _ => null,
        };
    }

    private static bool TryProp(JsonElement e, string name, out JsonElement value)
    {
        foreach (var p in e.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) { value = p.Value; return true; }
        value = default;
        return false;
    }

    /// <summary>"$1,234.56" → 1234.56; "(12.5)" → -12.5; "--", "n/a", "" → null.</summary>
    public static decimal? Number(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim().Replace("$", "").Replace(",", "").Replace("%", "").Replace(" ", "").Replace(" ", "");
        if (t.Length == 0 || t.Trim('-').Length == 0) return null;
        var neg = false;
        if (t.StartsWith('(') && t.EndsWith(')')) { neg = true; t = t[1..^1]; }
        if (t.StartsWith('+')) t = t[1..];
        if (!decimal.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return null;
        return neg ? -d : d;
    }

    private static bool IsCash(string rawSymbol, string? desc)
    {
        var sym = rawSymbol.Trim();
        if (sym.EndsWith("**", StringComparison.Ordinal)) return true;
        if (CashSymbols.Contains(StockMath.NormalizeSymbol(sym))) return true;
        if (sym.Contains("cash", StringComparison.OrdinalIgnoreCase)) return true;
        var d = desc ?? "";
        return d.Contains("money market", StringComparison.OrdinalIgnoreCase) || d.Contains("cash & cash", StringComparison.OrdinalIgnoreCase)
            || d.Equals("cash", StringComparison.OrdinalIgnoreCase) || d.Contains("held in money market", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTotalRow(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim().ToLowerInvariant();
        return t is "total" or "totals" or "account total" or "grand total" || t.StartsWith("account total") || t.StartsWith("total ") || t.EndsWith(" total");
    }

    private static string DetectFormat(List<string> header, string preamble)
    {
        var h = header.Select(Normalize).ToHashSet();
        if (h.Contains("accountnumber") && (h.Contains("costbasistotal") || h.Contains("averagecostbasis") || h.Contains("lastprice"))) return "Fidelity";
        if (preamble.Contains("Positions for", StringComparison.OrdinalIgnoreCase) || h.Contains("securitytype") || h.Contains("ofaccount") || h.Contains("qtyquantity")) return "Schwab";
        if (h.Contains("investmentname") && h.Contains("shareprice")) return "Vanguard";
        return "CSV";
    }

    private static string Normalize(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s.ToLowerInvariant()) if (char.IsLetterOrDigit(ch) || ch == '$') sb.Append(ch);
        return sb.ToString();
    }

    private static string Cell(List<string> r, int i) => i >= 0 && i < r.Count ? r[i].Trim() : "";
    private static string? NullIfEmpty(string s) => s.Length == 0 || s == "--" ? null : s;

    private sealed record Columns(int Symbol, int Shares, int TotalCost, int PerShare, int Description, int Account)
    {
        public static Columns From(List<string> row)
        {
            var n = row.Select(Normalize).ToList();
            int Find(string[] names)
            {
                foreach (var name in names) { var i = n.IndexOf(name); if (i >= 0) return i; }
                return -1;
            }
            return new Columns(Find(SymbolNames), Find(SharesNames), Find(TotalCostNames), Find(PerShareNames), Find(DescriptionNames), Find(AccountNames));
        }
    }

    private static List<string> SplitLines(string text)
    {
        // Quote-aware: a newline inside quotes stays in the field.
        var lines = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        foreach (var ch in text)
        {
            if (ch == '"') inQuotes = !inQuotes;
            if ((ch == '\n' || ch == '\r') && !inQuotes)
            {
                if (ch == '\n') { lines.Add(sb.ToString()); sb.Clear(); }
                continue;
            }
            sb.Append(ch);
        }
        if (sb.Length > 0) lines.Add(sb.ToString());
        return lines;
    }

    private static List<string> ParseLine(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuotes)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (ch == '"') inQuotes = false;
                else sb.Append(ch);
            }
            else if (ch == '"') inQuotes = true;
            else if (ch == ',') { fields.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        fields.Add(sb.ToString());
        // A trailing comma (Fidelity, Vanguard) leaves an empty last field: harmless.
        return fields;
    }
}
