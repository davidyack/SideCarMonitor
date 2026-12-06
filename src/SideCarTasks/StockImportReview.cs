namespace SideCarTasks;

/// <summary>One imported row as the phone and desk review it: ticked or not, and why it's flagged (null = fine).</summary>
public sealed record ReviewedHolding(
    string Symbol, string? Description, decimal? Shares, decimal? CostPerShare, decimal? TotalCost,
    bool IsCash, string? Account, bool? Known, bool Include, string? Flag);

/// <summary>
/// The import review rules the kiosk page uses, for the gateway's import endpoints: a row starts ticked when it has a
/// symbol and shares, isn't cash, and (when symbols were checked) quotes; the flag says what's wrong or missing, in the
/// order the kiosk shows it (cash, no symbol, no shares, not checked, unknown symbol, no cost basis).
/// </summary>
public static class StockImportReview
{
    /// <param name="known">Symbols that quote, or null when nothing could be checked (no token, Tradier down).</param>
    /// <param name="hasToken">Whether the kiosk has a Tradier token (only changes the "not checked" wording).</param>
    public static IReadOnlyList<ReviewedHolding> Review(IEnumerable<ImportedHolding> rows, IReadOnlySet<string>? known, bool hasToken) =>
        rows.Select(r =>
        {
            var sym = StockMath.NormalizeSymbol(r.Symbol);
            bool? isKnown = known is null || sym.Length == 0 ? null : known.Contains(sym);
            var flag = Flag(sym, r.Shares, r.AverageCost, r.IsCash, known is not null, isKnown, hasToken);
            var include = !r.IsCash && r.Shares is > 0 && sym.Length > 0 && !sym.Contains(' ') && isKnown != false;
            return new ReviewedHolding(sym, r.Description, r.Shares, r.AverageCost, r.TotalCost, r.IsCash, r.Account, isKnown, include, flag);
        }).ToList();

    public static string? Flag(string symbol, decimal? shares, decimal? cost, bool isCash, bool isChecked, bool? known, bool hasToken)
    {
        if (isCash) return "Cash / money market";
        if (symbol.Length == 0 || symbol.Contains(' ')) return "No symbol";
        if (shares is not > 0) return "No shares";
        if (!isChecked) return hasToken ? "Not checked" : "Not checked (no token)";
        if (known == false) return "Unknown symbol";
        if (cost is null) return "No cost basis";
        return null;
    }

    /// <summary>A symbol the gateway accepts in a URL or body: letters, digits and . - / ^, 1-15 long.</summary>
    public static bool IsValidSymbol(string? s) =>
        s is { Length: >= 1 and <= 15 } && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '/' or '^');
}
