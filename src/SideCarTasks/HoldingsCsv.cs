using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SideCarTasks;

/// <summary>
/// A row read from a brokerage export or a screenshot, before review. Anything not given is null. Kind is what the
/// file says it is (see <see cref="HoldingKinds"/>; null = a stock, or cash when <see cref="IsCash"/>); Price is the
/// file's last price (a CD / bond's is % of par), Value its current / market value; Maturity and Rate are for CDs and bonds.
/// </summary>
public sealed record ImportedHolding(
    string Symbol, string? Description, decimal? Shares, decimal? CostPerShare, decimal? TotalCost,
    bool IsCash = false, string? Account = null,
    string? Kind = null, decimal? Price = null, decimal? Value = null, DateOnly? Maturity = null, decimal? Rate = null,
    DateOnly? Acquired = null, IReadOnlyList<TaxLot>? Lots = null)
{
    /// <summary>Cost per share, worked out from the total when only that was given.</summary>
    public decimal? AverageCost => CostPerShare ?? (TotalCost is { } t && Shares is { } s && s != 0 ? Math.Round(t / s, 6) : null);

    public string EffectiveKind => Kind is null ? (IsCash ? HoldingKinds.Cash : HoldingKinds.Stock) : HoldingKinds.Normalize(Kind);
}

public sealed record HoldingsImportResult(string Format, IReadOnlyList<ImportedHolding> Rows, IReadOnlyList<string> Warnings);

/// <summary>
/// Reads holdings out of a positions CSV: finds the header row by column names (Symbol/Ticker, Quantity/Shares/Qty,
/// cost basis total or per share, Description), skips preamble lines, blank separators, totals and pending-activity
/// rows, stops at the next section (Vanguard puts transactions under the positions), strips $ , % and "--", and gives
/// each row a kind: the broker's Asset/Security Type column first (Equity / ETFs → stock, Fixed Income → fixed, Cash and
/// Money Market → cash), else cash and money-market rows (SPAXX**, "Cash &amp; Cash Investments", VMFXX) are cash and
/// CUSIP symbols (or a blank symbol with a CD / bond description) are fixed, with the rate and maturity read from the
/// description. Price ("Last Price", "Price", % of par for CDs) and value ("Current Value", "Mkt Val") are kept for
/// holdings that don't quote. Recognizes Fidelity, Schwab and Vanguard position exports by their headers; anything
/// else is a plain "CSV".
/// </summary>
public static class HoldingsCsv
{
    private static readonly string[] SymbolNames = ["symbol", "ticker", "tickersymbol", "symbolcusip", "securitysymbol"];
    private static readonly string[] SharesNames = ["quantity", "shares", "qty", "qtyquantity", "quantityheld", "sharesowned", "units", "shareqty"];
    private static readonly string[] TotalCostNames = ["costbasistotal", "costbasis", "totalcost", "totalcostbasis", "cost", "costbasisdollar", "costbasis$", "adjustedcostbasis"];
    private static readonly string[] PerShareNames = ["averagecostbasis", "averagecost", "avgcost", "costshare", "costpershare", "unitcost", "averageprice", "avgprice", "avgcostpershare", "averagecostpershare", "pricepaid"];
    private static readonly string[] DescriptionNames = ["description", "investmentname", "name", "securityname", "securitydescription", "fundname"];
    private static readonly string[] AccountNames = ["accountname", "accountnumber", "account"];
    private static readonly string[] PriceNames = ["lastprice", "price", "shareprice", "currentprice", "marketprice", "closingprice", "pricepershare", "last"];
    private static readonly string[] ValueNames = ["currentvalue", "mktvalmarketvalue", "marketvalue", "mktval", "totalvalue", "currentmarketvalue", "value", "marketvalue$"];
    private static readonly string[] AssetTypeNames = ["assettype", "securitytype", "investmenttype", "producttype", "assetclass", "securityclass"];
    private static readonly string[] MaturityNames = ["maturitydate", "maturity"];
    private static readonly string[] RateNames = ["couponrate", "coupon", "interestrate", "rate"];
    /// <summary>A cash row's yield (Morgan Stanley lists savings with an APY; Schwab money funds a yield): cash rows only.</summary>
    private static readonly string[] YieldNames = ["apy", "annualpercentageyield", "interestrateapy", "apyrate", "currentyield", "7dayyield", "sevendayyield", "yield", "dividendyield"];
    private static readonly string[] AcquiredNames = ["dateacquired", "acquired", "acquireddate", "opendate", "purchasedate", "tradedate", "acquisitiondate", "dateopened"];
    private static readonly string[] TermNames = ["term", "holdingperiod", "shortlongterm", "longshort", "termtype"];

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
            var price = cols.Price >= 0 ? Number(Cell(r, cols.Price)) : null;
            var value = cols.Value >= 0 ? Number(Cell(r, cols.Value)) : null;
            var symbol = StockMath.NormalizeSymbol(rawSymbol);
            var kind = KindFromAssetType(Cell(r, cols.AssetType));
            if (kind is null)
            {
                var cash = IsCash(rawSymbol, desc) || (symbol.Contains(' ') && symbol.Contains("CASH"));
                if (cash) kind = HoldingKinds.Cash;
                else if (HoldingKinds.IsCusip(symbol) || ((symbol.Length == 0 || symbol.Contains(' ')) && HoldingKinds.LooksFixed(desc))) kind = HoldingKinds.Fixed;
            }
            if (symbol.Length == 0 && kind is not (HoldingKinds.Cash or HoldingKinds.Fixed)) continue;
            if (kind == HoldingKinds.Cash && symbol.Contains(' ')) symbol = "CASH";
            if (kind == HoldingKinds.Fixed && symbol.Contains(' ')) symbol = "";
            DateOnly? maturity = null;
            decimal? rate = null;
            if (kind == HoldingKinds.Fixed)
            {
                var terms = HoldingKinds.ParseTerms(desc);
                maturity = DateCell(Cell(r, cols.Maturity)) ?? terms.Maturity;
                rate = (cols.Rate >= 0 ? Number(Cell(r, cols.Rate)) : null) ?? terms.Rate;
            }
            else if (kind == HoldingKinds.Cash)
                rate = CashRates.CleanRate((cols.Yield >= 0 ? Number(Cell(r, cols.Yield)) : null) ?? (cols.Rate >= 0 ? Number(Cell(r, cols.Rate)) : null)) ?? CashRates.ParseRate(desc);
            result.Add(new ImportedHolding(symbol, desc, shares, per, total, kind == HoldingKinds.Cash, account, kind, price, value, maturity, rate,
                cols.Acquired >= 0 ? DateCell(Cell(r, cols.Acquired)) : null));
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
                var sym = StockMath.NormalizeSymbol(Str(e, "symbol") ?? Str(e, "ticker") ?? Str(e, "cusip"));
                var desc = Str(e, "name") ?? Str(e, "description");
                var shares = Num(e, "shares") ?? Num(e, "quantity") ?? Num(e, "faceValue");
                var per = Num(e, "costBasisPerShare") ?? Num(e, "averageCost");
                var total = Num(e, "totalCost") ?? Num(e, "costBasis");
                var price = Num(e, "price") ?? Num(e, "lastPrice");
                var value = Num(e, "currentValue") ?? Num(e, "marketValue") ?? Num(e, "value");
                string? kind = Str(e, "kind") is { } k ? HoldingKinds.Normalize(k) : null;
                if (kind is null or HoldingKinds.Stock)
                {
                    if (IsCash(sym, desc)) kind = HoldingKinds.Cash;
                    else if (HoldingKinds.IsCusip(sym) || (sym.Length == 0 && HoldingKinds.LooksFixed(desc))) kind = HoldingKinds.Fixed;
                }
                if (kind == HoldingKinds.Cash && (sym.Length == 0 || sym.Contains(' '))) sym = "CASH";
                if (sym.Contains(' ')) sym = "";
                if (sym.Length == 0 && (kind != HoldingKinds.Fixed || string.IsNullOrWhiteSpace(desc))) continue;
                DateOnly? maturity = null;
                decimal? rate = null;
                if (kind == HoldingKinds.Fixed)
                {
                    var terms = HoldingKinds.ParseTerms(desc);
                    maturity = (Str(e, "maturity") is { } m ? DateCell(m) : null) ?? terms.Maturity;
                    rate = Num(e, "rate") ?? Num(e, "coupon") ?? terms.Rate;
                }
                else if (kind == HoldingKinds.Cash)
                    rate = CashRates.CleanRate(Num(e, "apy") ?? Num(e, "rate") ?? Num(e, "interestRate") ?? Num(e, "yield")) ?? CashRates.ParseRate(desc);
                var acquired = Str(e, "acquired") ?? Str(e, "dateAcquired") ?? Str(e, "openDate");
                list.Add(new ImportedHolding(sym, desc, shares, per ?? Num(e, "averageCostPerShare") ?? Num(e, "costPerShare"), total ?? Num(e, "totalCostBasis"),
                    kind == HoldingKinds.Cash, null, kind, price, value, maturity, rate, acquired is { } a ? DateCell(a) : null));
            }
            return list;
        }
        catch (JsonException) { return []; }
    }

    /// <summary>
    /// Reads a cost-basis file for "Update cost basis only": a broker's lot-detail / unrealized gain-loss export
    /// (Schwab "Unrealized Gain/Loss" lot details, Fidelity and Vanguard cost-basis exports: one row per lot with an
    /// acquired / open date; Schwab leaves the symbol blank on a position's lot rows and adds a summary row, both
    /// handled) or a plain positions CSV (one row per holding). Lots are summed per symbol into total cost and average
    /// cost per share, with the earliest acquired date and the lot list; summary rows are used only when a symbol has
    /// no dated lots. Cash rows are skipped (no basis).
    /// </summary>
    public static HoldingsImportResult ParseBasis(string text)
    {
        var lines = SplitLines(text.TrimStart('\uFEFF'));
        var rows = lines.Select(ParseLine).ToList();
        Columns? cols = null;
        var headerAt = -1;
        for (var i = 0; i < rows.Count && i < 60; i++)
        {
            var c = Columns.From(rows[i]);
            if (c.Symbol >= 0 && c.Shares >= 0 && (c.TotalCost >= 0 || c.PerShare >= 0)) { headerAt = i; cols = c; break; }
        }
        if (cols is null)
        {
            var plain = Parse(text);
            return plain with { Rows = plain.Rows.Where(r => r.EffectiveKind != HoldingKinds.Cash && (r.TotalCost is not null || r.CostPerShare is not null)).ToList() };
        }
        if (cols.Acquired < 0)
        {
            var plain = Parse(text);
            return plain with { Format = plain.Format + " positions", Rows = plain.Rows.Where(r => r.EffectiveKind != HoldingKinds.Cash && (r.TotalCost is not null || r.CostPerShare is not null)).ToList() };
        }
        var preamble = string.Join(" ", lines.Take(headerAt));
        var format = DetectFormat(rows[headerAt], preamble);
        if (preamble.Contains("Lot Details", StringComparison.OrdinalIgnoreCase) || preamble.Contains("Unrealized Gain", StringComparison.OrdinalIgnoreCase)) format = "Schwab";
        var lots = new Dictionary<string, List<(DateOnly? Date, decimal Shares, decimal Cost)>>(StringComparer.OrdinalIgnoreCase);
        var summary = new Dictionary<string, (decimal? Shares, decimal? Cost)>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        var current = "";
        for (var i = headerAt + 1; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.All(string.IsNullOrWhiteSpace) || r.Count < 2) continue;
            var raw = Cell(r, cols.Symbol);
            var desc = NullIfEmpty(Cell(r, cols.Description));
            if (IsTotalRow(raw) || IsTotalRow(desc) || IsTotalRow(Cell(r, 0))) continue;
            var sym = StockMath.NormalizeSymbol(raw);
            if (sym.Length > 0) current = sym; else sym = current;
            if (sym.Length == 0 || IsCash(raw.Length > 0 ? raw : sym, desc) || sym.Contains(' ')) continue;
            if (!order.Contains(sym)) order.Add(sym);
            if (desc is not null) names.TryAdd(sym, desc);
            var shares = Number(Cell(r, cols.Shares));
            var total = cols.TotalCost >= 0 ? Number(Cell(r, cols.TotalCost)) : null;
            var per = cols.PerShare >= 0 ? Number(Cell(r, cols.PerShare)) : null;
            total ??= per is { } p && shares is { } q ? Math.Round(p * q, 2) : null;
            var date = DateCell(Cell(r, cols.Acquired));
            if (date is null)
            {
                if (shares is not null || total is not null) summary[sym] = (shares, total);
                continue;
            }
            if (shares is not { } sh || sh <= 0 || total is not { } tc) continue;
            if (!lots.TryGetValue(sym, out var l)) lots[sym] = l = [];
            l.Add((date, sh, tc));
        }
        var result = new List<ImportedHolding>();
        foreach (var sym in order)
        {
            if (lots.TryGetValue(sym, out var l) && l.Count > 0)
            {
                var sh = l.Sum(x => x.Shares);
                var tc = l.Sum(x => x.Cost);
                result.Add(new ImportedHolding(sym, names.GetValueOrDefault(sym), sh, sh > 0 ? Math.Round(tc / sh, 6) : null, Math.Round(tc, 2),
                    Acquired: l.Min(x => x.Date), Lots: l.OrderBy(x => x.Date).Select(x => new TaxLot(x.Date, x.Shares, Math.Round(x.Cost, 2))).ToList()));
            }
            else if (summary.TryGetValue(sym, out var s) && s.Cost is { } cost)
                result.Add(new ImportedHolding(sym, names.GetValueOrDefault(sym), s.Shares, s.Shares is > 0 ? Math.Round(cost / s.Shares.Value, 6) : null, cost));
        }
        var warnings = new List<string>();
        if (result.Count == 0) warnings.Add("No cost basis rows found.");
        return new HoldingsImportResult(format + " lots", result, warnings);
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

    /// <summary>A broker's asset type column (Schwab "Asset Type" / "Security Type", others): the strongest kind signal.
    /// Null when there's no column or it doesn't say (mutual funds stay stocks here: the quote check decides).</summary>
    private static string? KindFromAssetType(string assetType)
    {
        var t = assetType.Trim().ToLowerInvariant();
        if (t.Length == 0 || t == "--") return null;
        if (t.Contains("cash") || t.Contains("money market") || t.Contains("sweep")) return HoldingKinds.Cash;
        if (t.Contains("fixed") || t.Contains("bond") || t.Contains("certificate") || t is "cd" or "cds" || t.Contains("treasur") || t.Contains("municipal") || t.Contains("t-bill"))
            return HoldingKinds.Fixed;
        if (t.Contains("equity") || t.Contains("etf") || t.Contains("stock") || t.Contains("closed end")) return HoldingKinds.Stock;
        return null;
    }

    private static DateOnly? DateCell(string s) =>
        s.Length > 0 && DateTime.TryParse(s, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var d) ? DateOnly.FromDateTime(d) : null;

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

    private sealed record Columns(int Symbol, int Shares, int TotalCost, int PerShare, int Description, int Account,
        int Price = -1, int Value = -1, int AssetType = -1, int Maturity = -1, int Rate = -1, int Acquired = -1, int Term = -1, int Yield = -1)
    {
        public static Columns From(List<string> row)
        {
            var n = row.Select(Normalize).ToList();
            int Find(string[] names)
            {
                foreach (var name in names) { var i = n.IndexOf(name); if (i >= 0) return i; }
                return -1;
            }
            return new Columns(Find(SymbolNames), Find(SharesNames), Find(TotalCostNames), Find(PerShareNames), Find(DescriptionNames), Find(AccountNames),
                Find(PriceNames), Find(ValueNames), Find(AssetTypeNames), Find(MaturityNames), Find(RateNames), Find(AcquiredNames), Find(TermNames), Find(YieldNames));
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
