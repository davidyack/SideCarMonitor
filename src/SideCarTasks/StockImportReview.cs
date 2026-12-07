namespace SideCarTasks;

/// <summary>
/// One imported row as the phone and desk review it: ticked or not, and why it's flagged (null = fine). Picture is the
/// screenshot it was read from (1, 2, ...; 0 = a CSV, a row added by hand, or a single picture).
/// </summary>
public sealed record ReviewedHolding(
    string Symbol, string? Description, decimal? Shares, decimal? CostPerShare, decimal? TotalCost,
    bool IsCash, string? Account, bool? Known, bool Include, string? Flag, int Picture = 0,
    string Kind = HoldingKinds.Stock, decimal? Price = null, decimal? Value = null, DateOnly? Maturity = null, decimal? Rate = null,
    DateOnly? Acquired = null, IReadOnlyList<TaxLot>? Lots = null);

/// <summary>What identifies an import row when several screenshots are merged (cost per share, account and description optional).</summary>
public sealed record ImportRowKey(string Symbol, decimal? Shares, decimal? Cost, string? Account = null, string? Description = null);

/// <summary>A holding (held or imported) for matching a re-import: its key, kind, name, shares (amount, face) and maturity.</summary>
public sealed record HeldKey(string Symbol, string Kind, string? Name, decimal Shares, DateOnly? Maturity = null);

/// <summary>
/// How one more picture's rows join the review: <see cref="Add"/> = indexes of the new rows to append (in order),
/// <see cref="TwiceIncoming"/> / <see cref="TwiceExisting"/> = rows (new / already in the review) to flag
/// <see cref="StockImportReview.TwiceFlag"/>, <see cref="Duplicates"/> = new rows dropped as repeats.
/// </summary>
public sealed record PictureMergePlan(IReadOnlyList<int> Add, IReadOnlySet<int> TwiceIncoming, IReadOnlySet<int> TwiceExisting, int Duplicates);

/// <summary>
/// The import review rules the kiosk page uses, for the gateway's import endpoints. Every kind is ticked when it has
/// what it needs: a stock a symbol and shares and (when symbols were checked) a quote; cash an amount; a CD / bond a
/// face value and a price or value; other shares and a price. A stock that doesn't quote isn't dropped: with a price
/// from the file it becomes <see cref="HoldingKinds.Other"/> (manual price); only without any price is it unticked.
/// The flag says what's wrong or missing (null = fine).
/// </summary>
public static class StockImportReview
{
    public const string NoQuoteFlag = "Doesn't quote — kept with the file's price";

    /// <param name="known">Symbols that quote, or null when nothing could be checked (no token, Tradier down).</param>
    /// <param name="hasToken">Whether the kiosk has a Tradier token (only changes the "not checked" wording).</param>
    public static IReadOnlyList<ReviewedHolding> Review(IEnumerable<ImportedHolding> rows, IReadOnlySet<string>? known, bool hasToken, DateOnly? today = null) =>
        rows.Select(r => ReviewOne(r, known, hasToken, today ?? DateOnly.FromDateTime(DateTime.Today))).ToList();

    /// <summary>One row through the review rules (see the class summary).</summary>
    public static ReviewedHolding ReviewOne(ImportedHolding r, IReadOnlySet<string>? known, bool hasToken, DateOnly today) =>
        ReviewCore(r, known, hasToken, today) with { Acquired = r.Acquired, Lots = r.Lots is { Count: > 0 } l ? l : null };

    private static ReviewedHolding ReviewCore(ImportedHolding r, IReadOnlySet<string>? known, bool hasToken, DateOnly today)
    {
        var kind = r.EffectiveKind;
        var sym = StockMath.NormalizeSymbol(r.Symbol);
        var price = r.Price;
        var shares = r.Shares;
        var value = r.Value;
        bool? isKnown = null;
        string? flag;
        bool include;
        switch (kind)
        {
            case HoldingKinds.Cash:
                var amount = value ?? (shares is { } s && price is { } p ? s * p : shares);
                sym = HoldingKinds.KeyFor(kind, sym, r.Description);
                shares = amount; price = 1m; value = amount;
                flag = FlagFor(kind, sym, shares, price, null, null, true, null, hasToken, today);
                include = flag is null;
                // The cash interest rate (APY) when the file or picture gave one, else from the description ("4.10% APY").
                return new ReviewedHolding(sym, r.Description, shares, null, null, true, r.Account, null, include, flag, 0, kind, price, value,
                    Rate: CashRates.CleanRate(r.Rate) ?? CashRates.ParseRate(r.Description));
            case HoldingKinds.Fixed:
                price ??= HoldingKinds.PriceFromValue(kind, value, shares);
                value ??= shares is { } face && price is { } pc ? face * pc / 100m : null;
                sym = HoldingKinds.KeyFor(kind, sym, r.Description);
                var terms = HoldingKinds.ParseTerms(r.Description);
                var maturity = r.Maturity ?? terms.Maturity;
                var unitCost = FixedUnitCost(r.TotalCost, r.CostPerShare, shares);
                flag = FlagFor(kind, sym, shares, price, unitCost, maturity, true, null, hasToken, today);
                include = shares is > 0 && price is not null;
                return new ReviewedHolding(sym, r.Description, shares, unitCost, r.TotalCost, false, r.Account, null, include, flag, 0, kind, price, value, maturity, r.Rate ?? terms.Rate);
            case HoldingKinds.Other:
                price ??= HoldingKinds.PriceFromValue(kind, value, shares);
                if (sym.Length == 0 || sym.Contains(' ')) sym = HoldingKinds.KeyFor(kind, "", r.Description);
                flag = FlagFor(kind, sym, shares, price, r.AverageCost, null, true, null, hasToken, today);
                include = shares is > 0 && price is not null && sym.Length > 0;
                return new ReviewedHolding(sym, r.Description, shares, r.AverageCost, r.TotalCost, false, r.Account, null, include, flag, 0, kind, price, value);
            default:
                isKnown = known is null || sym.Length == 0 ? null : known.Contains(sym);
                var filePrice = price ?? HoldingKinds.PriceFromValue(HoldingKinds.Other, value, shares);
                if (isKnown == false && filePrice is not null && shares is > 0 && !sym.Contains(' '))
                {
                    // Doesn't quote on Tradier (a mutual fund, say): kept, priced by the file.
                    return new ReviewedHolding(sym, r.Description, shares, r.AverageCost, r.TotalCost, false, r.Account, false, true, NoQuoteFlag, 0,
                        HoldingKinds.Other, filePrice, value ?? filePrice * shares);
                }
                flag = FlagFor(kind, sym, shares, price, r.AverageCost, null, known is not null, isKnown, hasToken, today);
                include = shares is > 0 && sym.Length > 0 && !sym.Contains(' ') && isKnown != false;
                return new ReviewedHolding(sym, r.Description, shares, r.AverageCost, r.TotalCost, false, r.Account, isKnown, include, flag, 0, kind, price, value);
        }
    }

    /// <summary>
    /// A CD / bond's cost per $1 of face (what the math multiplies by the face value): the total cost over the face when
    /// the file gives a total; a per-unit cost above 2 is read as % of par (brokers show 100.00) and divided by 100.
    /// </summary>
    public static decimal? FixedUnitCost(decimal? totalCost, decimal? costPerUnit, decimal? face) =>
        totalCost is { } t && face is { } f && f > 0 ? Math.Round(t / f, 6)
        : costPerUnit is { } c ? (c > 2m ? Math.Round(c / 100m, 6) : c) : null;

    /// <summary>The old stock-only flag (cash first).</summary>
    public static string? Flag(string symbol, decimal? shares, decimal? cost, bool isCash, bool isChecked, bool? known, bool hasToken) =>
        isCash ? "Cash / money market" : FlagFor(HoldingKinds.Stock, symbol, shares, null, cost, null, isChecked, known, hasToken, DateOnly.FromDateTime(DateTime.Today));

    /// <summary>What's wrong or missing for a row of this kind (null = fine). Price: other per share, fixed % of par.</summary>
    public static string? FlagFor(string kind, string symbol, decimal? shares, decimal? price, decimal? cost, DateOnly? maturity,
        bool isChecked, bool? known, bool hasToken, DateOnly today)
    {
        switch (HoldingKinds.Normalize(kind))
        {
            case HoldingKinds.Cash:
                return shares is > 0 ? null : "No amount";
            case HoldingKinds.Fixed:
                if (shares is not > 0) return "No face value";
                if (price is null) return "No price or value";
                if (HoldingKinds.IsMatured(maturity, today)) return HoldingKinds.MaturedFlag;
                return cost is null ? "No cost basis" : null;
            case HoldingKinds.Other:
                if (symbol.Length == 0) return "No symbol or name";
                if (shares is not > 0) return "No shares";
                if (price is null) return "No price";
                return cost is null ? "No cost basis" : null;
            default:
                if (symbol.Length == 0 || symbol.Contains(' ')) return "No symbol";
                if (shares is not > 0) return "No shares";
                if (!isChecked) return hasToken ? "Not checked" : "Not checked (no token)";
                if (known == false) return "Unknown symbol";
                if (cost is null) return "No cost basis";
                return null;
        }
    }

    /// <summary>Flags that only inform (the row is fine to save).</summary>
    public static bool IsSoftFlag(string? flag) =>
        flag is null or "No cost basis" or "Not checked" or "Not checked (no token)" or NoQuoteFlag or HoldingKinds.MaturedFlag;

    public const string TwiceFlag = "Appears twice with different shares — check";

    /// <summary>
    /// Merging screenshots of one long holdings list: overlapping pictures repeat rows. A new row is a repeat (dropped)
    /// when a row already in the review (from another picture) has the same symbol (or, without a symbol, the same
    /// description), the same shares, the same cost per share when both have one (to the cent), and no different
    /// account; each review row absorbs at most one repeat per picture. The same symbol with different shares is kept
    /// and both sides are flagged (never summed silently). Rows inside one picture are never compared with each other.
    /// </summary>
    public static PictureMergePlan PlanPicture(IReadOnlyList<ImportRowKey> existing, IReadOnlyList<ImportRowKey> incoming)
    {
        var add = new List<int>();
        var twiceIn = new HashSet<int>();
        var twiceEx = new HashSet<int>();
        var used = new HashSet<int>();
        var duplicates = 0;
        for (var i = 0; i < incoming.Count; i++)
        {
            var n = incoming[i];
            var id = Identity(n);
            if (id is null) { add.Add(i); continue; }
            var same = new List<int>();
            for (var j = 0; j < existing.Count; j++)
                if (Identity(existing[j]) == id && SameAccount(existing[j].Account, n.Account)) same.Add(j);
            var match = same.FirstOrDefault(j => !used.Contains(j) && existing[j].Shares == n.Shares && SameCost(existing[j].Cost, n.Cost), -1);
            if (match >= 0) { used.Add(match); duplicates++; continue; }
            add.Add(i);
            // Only a different share count is a conflict; a repeat already absorbed (same shares) isn't.
            var differ = same.Where(j => existing[j].Shares != n.Shares).ToList();
            if (differ.Count > 0) { twiceIn.Add(i); foreach (var j in differ) twiceEx.Add(j); }
        }
        return new PictureMergePlan(add, twiceIn, twiceEx, duplicates);
    }

    /// <summary>
    /// Adds one picture's reviewed rows to the review rows so far (see <see cref="PlanPicture"/>): kept rows get
    /// <paramref name="picture"/>; flagged new rows start unticked (the first one keeps its tick); cash keeps its own flag.
    /// </summary>
    public static IReadOnlyList<ReviewedHolding> MergePicture(IReadOnlyList<ReviewedHolding> existing, IReadOnlyList<ReviewedHolding> incoming, int picture) =>
        MergePicture(existing, incoming, picture, out _);

    public static IReadOnlyList<ReviewedHolding> MergePicture(IReadOnlyList<ReviewedHolding> existing, IReadOnlyList<ReviewedHolding> incoming, int picture, out int duplicates)
    {
        var plan = PlanPicture(existing.Select(Key).ToList(), incoming.Select(Key).ToList());
        duplicates = plan.Duplicates;
        var result = existing.Select((r, j) => plan.TwiceExisting.Contains(j) && !r.IsCash ? r with { Flag = TwiceFlag } : r).ToList();
        foreach (var i in plan.Add)
        {
            var r = incoming[i] with { Picture = picture };
            if (plan.TwiceIncoming.Contains(i) && !r.IsCash) r = r with { Flag = TwiceFlag, Include = false };
            result.Add(r);
        }
        return result;
    }

    /// <summary>Merges several pictures' reviewed rows, numbering the pictures from <paramref name="firstPicture"/>.</summary>
    public static IReadOnlyList<ReviewedHolding> Merge(IEnumerable<IReadOnlyList<ReviewedHolding>> pictures, int firstPicture = 1)
    {
        IReadOnlyList<ReviewedHolding> all = [];
        var n = firstPicture;
        foreach (var p in pictures) all = MergePicture(all, p, n++);
        return all;
    }

    public static ImportRowKey Key(ReviewedHolding r) =>
        new(r.Symbol, r.Shares, r.CostPerShare ?? (r.TotalCost is { } t && r.Shares is { } s && s != 0 ? t / s : null), r.Account, r.Description);

    private static string? Identity(ImportRowKey k)
    {
        var sym = StockMath.NormalizeSymbol(k.Symbol);
        if (sym.Length > 0) return "S:" + sym;
        var d = k.Description?.Trim();
        return string.IsNullOrEmpty(d) ? null : "D:" + d.ToUpperInvariant();
    }

    private static bool SameAccount(string? a, string? b) =>
        string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b) || string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool SameCost(decimal? a, decimal? b) => a is null || b is null || Math.Abs(a.Value - b.Value) < 0.01m;

    // ---- Re-import ("replace" mode): which holdings an import replaces, and which it leaves out ----

    /// <summary>
    /// Which held holding each import row replaces in "replace" mode (the held symbol per import row, null = a new
    /// holding). The same key first (symbol, CUSIP, or the cash / CD key); then, since a CSV keys cash and CDs by ticker /
    /// CUSIP and a screenshot may key them by a hash of the name (CASH-…, FI-…), a fallback: a CD / bond matches a held
    /// CD / bond with the same name, or the same face value and maturity; cash matches held cash with the same name, or
    /// the only unmatched held cash when the import has just one unmatched cash row. Each held holding matches once.
    /// </summary>
    public static IReadOnlyList<string?> MatchHeld(IReadOnlyList<HeldKey> held, IReadOnlyList<HeldKey> incoming)
    {
        var result = new string?[incoming.Count];
        var taken = new HashSet<int>();
        // 1. The same key.
        for (var i = 0; i < incoming.Count; i++)
        {
            var sym = StockMath.NormalizeSymbol(incoming[i].Symbol);
            var j = IndexOf(held, h => StockMath.NormalizeSymbol(h.Symbol) == sym, taken);
            if (j >= 0) { taken.Add(j); result[i] = held[j].Symbol; }
        }
        // 2. CDs / bonds by name, then by face + maturity; cash by name.
        for (var i = 0; i < incoming.Count; i++)
        {
            if (result[i] is not null) continue;
            var n = incoming[i];
            var kind = HoldingKinds.Normalize(n.Kind);
            if (kind is not (HoldingKinds.Fixed or HoldingKinds.Cash)) continue;
            var name = NormName(n.Name);
            var j = name.Length == 0 ? -1 : IndexOf(held, h => HoldingKinds.Normalize(h.Kind) == kind && NormName(h.Name) == name, taken);
            if (j < 0 && kind == HoldingKinds.Fixed && n.Maturity is { } m)
                j = IndexOf(held, h => HoldingKinds.Normalize(h.Kind) == kind && h.Maturity == m && Math.Abs(h.Shares - n.Shares) < 0.01m, taken);
            if (j >= 0) { taken.Add(j); result[i] = held[j].Symbol; }
        }
        // 3. The one remaining cash on each side.
        var cashIn = Enumerable.Range(0, incoming.Count).Where(i => result[i] is null && HoldingKinds.Normalize(incoming[i].Kind) == HoldingKinds.Cash).ToList();
        var cashHeld = Enumerable.Range(0, held.Count).Where(j => !taken.Contains(j) && HoldingKinds.Normalize(held[j].Kind) == HoldingKinds.Cash).ToList();
        if (cashIn.Count == 1 && cashHeld.Count == 1) { taken.Add(cashHeld[0]); result[cashIn[0]] = held[cashHeld[0]].Symbol; }
        return result;
    }

    /// <summary>Held holdings that no import row matches (see <see cref="MatchHeld"/>): "Not in this import", offered
    /// for removal (unticked by default) when re-importing an account in replace mode, in the held order.</summary>
    public static IReadOnlyList<HeldKey> NotInImport(IReadOnlyList<HeldKey> held, IReadOnlyList<HeldKey> incoming)
    {
        var matched = new HashSet<string>(MatchHeld(held, incoming).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        return held.Where(h => !matched.Contains(h.Symbol)).ToList();
    }

    private static int IndexOf(IReadOnlyList<HeldKey> held, Func<HeldKey, bool> match, HashSet<int> taken)
    {
        for (var j = 0; j < held.Count; j++) if (!taken.Contains(j) && match(held[j])) return j;
        return -1;
    }

    /// <summary>A name compared loosely: upper case, letters and digits, single spaces.</summary>
    public static string NormName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var chars = name.ToUpperInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray();
        return string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>A symbol the gateway accepts in a URL or body: letters, digits and . - / ^, 1-15 long.</summary>
    public static bool IsValidSymbol(string? s) =>
        s is { Length: >= 1 and <= 15 } && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '/' or '^');
}
