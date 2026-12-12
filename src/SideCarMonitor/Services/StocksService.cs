using System.Text.Json;
using System.Text.Json.Serialization;
using SideCarMonitor.Models;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// The Stocks tile's data: your portfolios (%APPDATA%\SideCarMonitor\portfolios.json, written atomically) and the
/// market data for them from <see cref="Tradier"/> (read-only). Quotes for every symbol across portfolios come in one
/// batched call: every <c>stocks.refreshSeconds</c> (60) while the market is open, every 5 minutes in the pre/post
/// sessions, every 15 minutes otherwise (and right when the clock's next change is due). The last quotes and the clock
/// are kept in %LOCALAPPDATA%\SideCarMonitor\stocks-cache.json so the page shows data at once and offline ("as of");
/// daily history (a year, fetched at most once a day per symbol, for sparklines and the 1M/1Y charts) and weekly
/// history (5Y, on demand) are in stocks-history.json. <see cref="Snapshot"/> returns all the computed figures as plain
/// records, for the page now and for gateway / agent / brief use later.
/// </summary>
public sealed class StocksService
{
    /// <summary>
    /// One holding, keyed by <see cref="Symbol"/> (for cash / CDs / other without a ticker, the key from
    /// <see cref="HoldingKinds.KeyFor"/>). <see cref="Kind"/> null = a stock (quoted by Tradier; older files have no kind).
    /// The manual kinds keep their own price: cash's shares are the amount, a CD / bond's shares are the face value and
    /// its price is % of par, other's price is per share; <see cref="AsOf"/> says when that price was set.
    /// </summary>
    public sealed class Holding
    {
        public string Symbol { get; set; } = "";
        public decimal Shares { get; set; }
        /// <summary>Average cost per share (per $1 of face for a CD / bond); null when not known.</summary>
        public decimal? CostPerShare { get; set; }
        public DateOnly? Acquired { get; set; }
        public string? Note { get; set; }
        /// <summary>null / "stock", "cash", "fixed" or "other".</summary>
        public string? Kind { get; set; }
        /// <summary>A name for holdings without a quote (the CD's description, "Cash", the fund's name).</summary>
        public string? Name { get; set; }
        /// <summary>The manual price: other per share, fixed % of par (cash is always 1).</summary>
        public decimal? Price { get; set; }
        public DateOnly? AsOf { get; set; }
        public DateOnly? Maturity { get; set; }
        /// <summary>Coupon / interest rate in percent: a CD / bond's coupon, or cash's interest rate (APY; null = not known,
        /// see <see cref="SideCarTasks.CashRates"/>).</summary>
        public decimal? Rate { get; set; }
        /// <summary>When a cash holding's rate was set (rates on savings and sweeps change; <see cref="AsOf"/> is the price / amount date).</summary>
        public DateOnly? RateAsOf { get; set; }
        /// <summary>Position monitoring on (true) or off (null; false is never written). Stocks and CDs / bonds only
        /// (a CD or bond gets maturity reminders and the portfolio note, no market wake-ups).</summary>
        public bool? Monitor { get; set; }
        /// <summary>Tax lots (date, shares, total cost) when a cost-basis import had them; null otherwise (older files).</summary>
        public List<TaxLot>? Lots { get; set; }
        /// <summary>CD / bond interest frequency (<see cref="SideCarTasks.CouponFrequency"/>); null = by term (semiannual over a year, else at maturity).</summary>
        public string? CouponFrequency { get; set; }

        [JsonIgnore] public bool Monitored => Monitor == true && HoldingKinds.Normalize(Kind) is HoldingKinds.Stock or HoldingKinds.Fixed;

        [JsonIgnore] public string KindOrStock => HoldingKinds.Normalize(Kind);
        [JsonIgnore] public bool IsManual => HoldingKinds.IsManual(Kind);
        public HoldingInput Input() => new(Symbol, Shares, CostPerShare, KindOrStock, Price);
        public Holding Copy() { var c = (Holding)MemberwiseClone(); c.Lots = Lots?.ToList(); return c; }
    }

    public sealed class Portfolio
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public DateTime Created { get; set; }
        public List<Holding> Holdings { get; set; } = [];
        /// <summary>Account settings: options trading enabled here (null / false = off; older files have neither).</summary>
        public bool? OptionsEnabled { get; set; }
        /// <summary>Options approval level 1-4 (1 covered calls / cash-secured puts, 2 + long calls / puts, 3 + spreads,
        /// 4 naked); null = 1.</summary>
        public int? OptionsLevel { get; set; }
        [JsonIgnore] public bool Options => OptionsEnabled == true;
        [JsonIgnore] public int Level => Math.Clamp(OptionsLevel ?? 1, 1, 4);
        public Portfolio Copy() => new() { Id = Id, Name = Name, Created = Created, Holdings = Holdings.Select(h => h.Copy()).ToList(), OptionsEnabled = OptionsEnabled, OptionsLevel = OptionsLevel };
    }

    public sealed record PortfolioView(Portfolio Portfolio, PortfolioFigures Figures, IReadOnlyList<(DateOnly Date, decimal Value)> Series, Allocation Allocation);
    /// <summary>A concentration warning; <see cref="Portfolio"/> null means of the total across portfolios.</summary>
    /// <see cref="Fund"/>: a "large fund position" note for a diversified fund (never in <see cref="StocksSnapshot.Concentration"/>).
    public sealed record ConcentrationWarning(string? Portfolio, string Symbol, decimal Weight, bool Fund = false);

    public sealed record StocksSnapshot(
        bool HasToken, string? Problem, DateTime? AsOf, Tradier.MarketClock? Clock, DateTime? ClockAt,
        PortfolioFigures Total, IReadOnlyList<PortfolioView> Portfolios,
        IReadOnlyList<HoldingFigures> Gainers, IReadOnlyList<HoldingFigures> Losers,
        IReadOnlyList<ConcentrationWarning> Concentration, IReadOnlyDictionary<string, Tradier.Quote> Quotes,
        Allocation Allocation, IReadOnlyList<Maturity> Maturities, IReadOnlyList<ConcentrationWarning>? LargeFunds = null);

    /// <summary>CD / bond maturities within this many days show in Insights.</summary>
    public const int MaturityWindowDays = 60;

    public static string PortfoliosPath { get; } = Path.Combine(AppSettings.SettingsDirectory, "portfolios.json");
    private static readonly string LocalDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor");
    private static readonly string CachePath = Path.Combine(LocalDir, "stocks-cache.json");
    private static readonly string HistoryPath = Path.Combine(LocalDir, "stocks-history.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly StocksSettings _settings;
    private readonly Lock _lock = new();
    private List<Portfolio> _portfolios = [];
    private Dictionary<string, Tradier.Quote> _quotes = new(StringComparer.OrdinalIgnoreCase);
    private DateTime? _quotesAt;
    private Tradier.MarketClock? _clock;
    private DateTime? _clockAt;
    private Dictionary<string, HistoryEntry> _history = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime At, IReadOnlyList<(DateTime, decimal)> Points)> _intraday = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastAttempt = DateTime.MinValue;
    private bool _lastFailed;
    private string? _problem;
    private CancellationTokenSource? _cts;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    public Tradier Client { get; }

    /// <summary>True for headless checks: portfolios are read but never saved.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>Raised (on any thread) when portfolios, quotes or history change.</summary>
    public event Action? Changed;

    /// <summary>Raised (on any thread) after a quote refresh succeeded (the position monitor checks its wake-ups).</summary>
    public event Action? QuotesRefreshed;

    /// <summary>Raised (on any thread) when a holding's Monitor flag is turned on or off: (symbol, on).</summary>
    public event Action<string, bool>? MonitorChanged;

    public StocksService(StocksSettings settings, Tradier? client = null)
    {
        _settings = settings;
        Client = client ?? new Tradier();
        LoadPortfolios();
        LoadCache();
    }

    public void Start()
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(() => LoopAsync(ct));
    }

    public void Stop() => _cts?.Cancel();

    public bool HasToken => Client.HasToken;

    // ---- Portfolios ---------------------------------------------------------------------------

    public IReadOnlyList<Portfolio> Portfolios { get { lock (_lock) return _portfolios.Select(p => p.Copy()).ToList(); } }

    public Portfolio? Find(string id) { lock (_lock) return _portfolios.FirstOrDefault(p => p.Id == id)?.Copy(); }

    /// <summary>A portfolio id: "pf_" and 6-32 lower-case letters or digits (devices may make their own so an offline
    /// "new portfolio + its holdings" can queue in their outbox).</summary>
    public static bool IsValidPortfolioId(string? id) =>
        id is { Length: >= 9 and <= 35 } && id.StartsWith("pf_", StringComparison.Ordinal) && id[3..].All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9');

    /// <param name="id">The id to use (a device's own); the same id again returns the existing portfolio unchanged.</param>
    public Portfolio AddPortfolio(string name, string? id = null)
    {
        Portfolio p;
        lock (_lock)
        {
            if (id is not null && _portfolios.FirstOrDefault(x => x.Id == id) is { } existing) return existing.Copy();
            p = new Portfolio { Id = IsValidPortfolioId(id) ? id! : "pf_" + Guid.NewGuid().ToString("N")[..10], Name = CleanName(name), Created = DateTime.Now };
            _portfolios.Add(p);
            SavePortfolios();
        }
        Changed?.Invoke();
        return p.Copy();
    }

    /// <summary>What the screenshot importer asks <see cref="Vision"/> (kiosk page and gateway use the same words).</summary>
    public const string ScreenshotPrompt =
        "This is a screenshot of a brokerage account's holdings or positions. Extract every position and reply with strict JSON only: " +
        "an array of objects {\"symbol\": string or null, \"name\": string or null, \"kind\": \"stock\" | \"cash\" | \"fixed\" | \"other\", " +
        "\"shares\": number or null, \"price\": number or null, \"currentValue\": number or null, \"costBasisPerShare\": number or null, " +
        "\"totalCost\": number or null, \"acquired\": \"YYYY-MM-DD\" or null, \"maturity\": \"YYYY-MM-DD\" or null, \"rate\": number or null, \"couponFrequency\": \"monthly\" | \"quarterly\" | \"semiannual\" | \"annual\" | \"maturity\" or null}. " +
        "kind: \"stock\" for stocks and ETFs, \"cash\" for cash, core cash, sweep and money-market funds, \"fixed\" for CDs, bonds, notes " +
        "and T-bills, \"other\" for mutual funds and anything else. Use the ticker symbol exactly as shown (not the company name); for a " +
        "CD or bond use its CUSIP if shown, else null; for cash use the money-market ticker if shown, else null. name is the description " +
        "as shown. shares is the quantity held (can be fractional; for a CD or bond the face value / par amount). price is the last price " +
        "as shown (for a CD or bond the price as a percent of par, e.g. 99.85). currentValue is the market value as shown (for cash, the " +
        "amount). costBasisPerShare is the average cost per share if it is shown, totalCost the total cost basis if it is shown; otherwise " +
        "null (on a cost-basis or unrealized gain/loss page, the cost basis column is totalCost and average cost / cost per share is costBasisPerShare). acquired is the purchase / open date when shown (the earliest if several lots). maturity, rate (coupon %, e.g. 4.5) and couponFrequency (how often interest pays) for CDs and bonds when shown, including inside the description. " +
        "For a cash row (a savings account, deposit program, sweep or money-market fund), rate is its interest rate / APY / yield in percent " +
        "(e.g. 4.10) only when it is shown on the screen; never guess one. " +
        "Never work out cost from the price, market value or gain. Leave out totals rows and pending activity; include cash, money-market, " +
        "CD and bond rows. If no holdings are visible, reply []. Reply with the JSON array and nothing else.";

    public void RenamePortfolio(string id, string name) => Edit(id, p => p.Name = CleanName(name));

    public void DeletePortfolio(string id)
    {
        lock (_lock) { _portfolios.RemoveAll(p => p.Id == id); SavePortfolios(); }
        Changed?.Invoke();
    }

    /// <summary>Adds holdings to a portfolio; a symbol it already holds is merged (shares added, cost averaged).</summary>
    public void AddHoldings(string id, IEnumerable<Holding> holdings) => ImportHoldings(id, holdings, replace: false);

    /// <summary>
    /// Saves imported holdings. Rows with the same key (symbol, CUSIP, or the cash / CD key) are merged with each other
    /// first (two accounts' lots of one symbol add up); then, with <paramref name="replace"/>, each one replaces the
    /// portfolio's holding with that key (a re-import of the same account updates it instead of doubling it; its
    /// acquired date and note are kept when the import has none), otherwise it's merged into it (shares added). In
    /// replace mode a cash or CD row keyed differently from the held one (CUSIP vs a name hash) still replaces it
    /// (<see cref="StockImportReview.MatchHeld"/>), and <paramref name="remove"/> lists held symbols the import left out
    /// that you chose to remove ("Not in this import"); only symbols no import row replaced are removed.
    /// </summary>
    public void ImportHoldings(string id, IEnumerable<Holding> holdings, bool replace, IEnumerable<string>? remove = null)
    {
        var added = holdings.ToList();
        var removeSet = new HashSet<string>((remove ?? []).Select(StockMath.NormalizeSymbol), StringComparer.OrdinalIgnoreCase);
        Edit(id, p =>
        {
            if (!replace) { foreach (var h in added) MergeInto(p, h.Copy()); return; }
            var incoming = new Portfolio();
            foreach (var h in added) MergeInto(incoming, h.Copy());
            var matches = StockImportReview.MatchHeld(p.Holdings.Select(HeldKeyOf).ToList(), incoming.Holdings.Select(HeldKeyOf).ToList());
            var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < incoming.Holdings.Count; i++)
            {
                var h = incoming.Holdings[i];
                var old = matches[i] is { } heldSymbol ? p.Holdings.FindIndex(x => x.Symbol == heldSymbol) : -1;
                if (old < 0) { p.Holdings.Add(h); continue; }
                replaced.Add(p.Holdings[old].Symbol);
                h.Acquired ??= p.Holdings[old].Acquired;
                h.Note ??= p.Holdings[old].Note;
                h.Monitor ??= p.Holdings[old].Monitor;
                // Imported basis wins when present; never blank out a basis (or lots) the import didn't carry.
                h.CostPerShare ??= p.Holdings[old].CostPerShare;
                h.Lots ??= p.Holdings[old].Lots;
                h.CouponFrequency ??= p.Holdings[old].CouponFrequency;
                // A known rate (a cash APY, a coupon) stays when the import row has none.
                if (h.Rate is null) { h.Rate = p.Holdings[old].Rate; h.RateAsOf = p.Holdings[old].RateAsOf; }
                // A holding held under another key (e.g. FI-… and now its CUSIP): the import's key wins; one already
                // held under the import's key is folded in rather than duplicated.
                p.Holdings[old] = h;
                p.Holdings.RemoveAll(x => x != h && x.Symbol == h.Symbol);
            }
            p.Holdings.RemoveAll(x => removeSet.Contains(x.Symbol) && !replaced.Contains(x.Symbol) && !incoming.Holdings.Any(n => n.Symbol == x.Symbol));
        });
        bool missing;
        lock (_lock) missing = added.Any(h => !h.IsManual && !_quotes.ContainsKey(StockMath.NormalizeSymbol(h.Symbol)));
        if (missing) _ = Task.Run(() => RefreshAsync(force: true));
    }

    public sealed record BasisRow(string Symbol, string? Kind, string? Name, decimal? Shares, DateOnly? Maturity, decimal? TotalCost, decimal? CostPerShare,
        DateOnly? Acquired, IReadOnlyList<TaxLot>? Lots);
    public sealed record BasisOutcome(int Updated, int Unchanged, IReadOnlyList<string> NotHeld);

    /// <summary>
    /// "Update cost basis only": sets cost basis (and acquired date and lots when the file has them) on holdings that
    /// already exist, matched like a replace-mode import (key first, then the cash / CD fallbacks,
    /// <see cref="StockImportReview.MatchHeld"/>). Never changes shares, never adds or removes holdings. The cost per
    /// share is the import's total ÷ its shares (or its per-share figure). Rows that match nothing are listed.
    /// </summary>
    public BasisOutcome UpdateBasis(string id, IReadOnlyList<BasisRow> rows)
    {
        var updated = 0;
        var unchanged = 0;
        var notHeld = new List<string>();
        Edit(id, p =>
        {
            var incoming = rows.Select(r => new HeldKey(StockMath.NormalizeSymbol(r.Symbol), HoldingKinds.Normalize(r.Kind), r.Name, r.Shares ?? 0, r.Maturity)).ToList();
            var matches = StockImportReview.MatchHeld(p.Holdings.Select(HeldKeyOf).ToList(), incoming);
            for (var i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var h = matches[i] is { } sym ? p.Holdings.FirstOrDefault(x => x.Symbol == sym) : null;
                if (h is null) { if (r.Symbol.Length > 0) notHeld.Add(StockMath.NormalizeSymbol(r.Symbol)); continue; }
                var cps = r.CostPerShare ?? (r.TotalCost is { } t && r.Shares is > 0 ? t / r.Shares.Value : r.TotalCost is { } t2 && h.Shares > 0 ? t2 / h.Shares : null);
                if (cps is null) { unchanged++; continue; }
                var changed = h.CostPerShare is not { } old || Math.Abs(old - cps.Value) > 0.0001m;
                h.CostPerShare = Math.Round(cps.Value, 6);
                if (r.Acquired is { } a) h.Acquired = a;
                if (r.Lots is { Count: > 0 } lots) { h.Lots = lots.ToList(); changed = true; }
                if (changed) updated++; else unchanged++;
            }
        });
        return new BasisOutcome(updated, unchanged, notHeld.Distinct().ToList());
    }

    private static HeldKey HeldKeyOf(Holding h) => new(h.Symbol, h.KindOrStock, h.Name, h.Shares, h.Maturity);

    /// <summary>
    /// The holdings of a portfolio a replace-mode import would leave untouched (no row matches them, see
    /// <see cref="StockImportReview.MatchHeld"/>): the review shows them as "Not in this import — remove?", unticked.
    /// Empty when the portfolio doesn't exist.
    /// </summary>
    public IReadOnlyList<Holding> NotInImport(string id, IEnumerable<Holding> holdings)
    {
        var incoming = new Portfolio();
        foreach (var h in holdings) MergeInto(incoming, h.Copy());
        lock (_lock)
        {
            if (_portfolios.FirstOrDefault(x => x.Id == id) is not { } p) return [];
            var left = StockImportReview.NotInImport(p.Holdings.Select(HeldKeyOf).ToList(), incoming.Holdings.Select(HeldKeyOf).ToList());
            return left.Select(k => p.Holdings.First(h => h.Symbol == k.Symbol).Copy()).ToList();
        }
    }

    /// <summary>Replaces the holding <paramref name="symbol"/> (a changed symbol that's already held is merged into it).</summary>
    public void UpdateHolding(string id, string symbol, Holding updated)
    {
        Edit(id, p =>
        {
            var copy = updated.Copy();
            var before = p.Holdings.FirstOrDefault(h => h.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase));
            copy.Monitor ??= before?.Monitor;
            // Lots stay while shares and cost are unchanged (an edit of the note or price keeps them).
            if (copy.Lots is null && before?.Lots is { } lots && before.Shares == copy.Shares && before.CostPerShare == copy.CostPerShare) copy.Lots = lots.ToList();
            p.Holdings.RemoveAll(h => h.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase));
            MergeInto(p, copy);
        });
        bool missing;
        lock (_lock) missing = !updated.IsManual && !_quotes.ContainsKey(StockMath.NormalizeSymbol(updated.Symbol));
        if (missing) _ = Task.Run(() => RefreshAsync(force: true));
    }

    public void RemoveHolding(string id, string symbol) =>
        Edit(id, p => p.Holdings.RemoveAll(h => h.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Whether a holding's kind can be monitored: stocks (market wake-ups) and CDs / bonds (maturity reminders).</summary>
    public static bool CanMonitor(string? kind) => HoldingKinds.Normalize(kind) is HoldingKinds.Stock or HoldingKinds.Fixed;

    /// <summary>Turns position monitoring on or off for one holding. Null when done, else why not.</summary>
    public string? SetMonitor(string id, string symbol, bool on)
    {
        symbol = StockMath.NormalizeSymbol(symbol);
        string? problem = null;
        var changed = false;
        lock (_lock)
        {
            var h = _portfolios.FirstOrDefault(x => x.Id == id)?.Holdings.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase));
            if (h is null) problem = "That holding doesn't exist";
            else if (on && !CanMonitor(h.Kind)) problem = "Only stocks, ETFs and CDs / bonds can be monitored";
            else if ((h.Monitor == true) != on)
            {
                h.Monitor = on ? true : null;
                changed = true;
                SavePortfolios();
            }
        }
        if (problem is not null) return problem;
        if (changed)
        {
            Changed?.Invoke();
            MonitorChanged?.Invoke(symbol, on);
        }
        return null;
    }

    /// <summary>Account settings: options enabled and the approval level (1-4). Fields left null are kept. Null when
    /// done, else why not.</summary>
    public string? SetAccountSettings(string id, bool? optionsEnabled, int? optionsLevel)
    {
        if (optionsLevel is { } l && (l < 1 || l > 4)) return "The options level must be 1 to 4";
        var found = false;
        lock (_lock)
        {
            var p = _portfolios.FirstOrDefault(x => x.Id == id);
            if (p is null) return "That portfolio doesn't exist";
            found = true;
            if (optionsEnabled is { } on) p.OptionsEnabled = on ? true : null;
            if (optionsLevel is { } lv) p.OptionsLevel = lv;
            SavePortfolios();
        }
        if (found) Changed?.Invoke();
        return null;
    }

    /// <summary>One monitored holding with the portfolio it's in.</summary>
    public sealed record MonitoredHolding(string PortfolioId, string PortfolioName, Holding Holding);

    /// <summary>Every holding with Monitor on (a symbol held in two portfolios appears twice).</summary>
    public IReadOnlyList<MonitoredHolding> MonitoredHoldings()
    {
        lock (_lock)
            return _portfolios.SelectMany(p => p.Holdings.Where(h => h.Monitored).Select(h => new MonitoredHolding(p.Id, p.Name, h.Copy()))).ToList();
    }

    /// <summary>Whether any holding of this symbol is monitored.</summary>
    public bool IsMonitored(string symbol)
    {
        symbol = StockMath.NormalizeSymbol(symbol);
        lock (_lock) return _portfolios.Any(p => p.Holdings.Any(h => h.Monitored && h.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)));
    }

    private static void MergeInto(Portfolio p, Holding h)
    {
        h.Symbol = StockMath.NormalizeSymbol(h.Symbol);
        if (h.Symbol.Length == 0) return;
        if (h.KindOrStock == HoldingKinds.Stock) h.Kind = null;
        else if (h.KindOrStock == HoldingKinds.Cash) h.Price = null;
        if (h.KindOrStock == HoldingKinds.Fixed) h.CouponFrequency = SideCarTasks.CouponFrequency.Normalize(h.CouponFrequency) ?? SideCarTasks.CouponFrequency.Infer(h.Name);
        var existing = p.Holdings.FirstOrDefault(x => x.Symbol == h.Symbol);
        if (existing is null) { p.Holdings.Add(h); return; }
        var m = StockMath.Combine(existing.Input(), h.Input());
        existing.Shares = m.Shares;
        // Share-weighted; a row without a cost never blanks out a known one.
        existing.CostPerShare = m.CostPerShare ?? existing.CostPerShare ?? h.CostPerShare;
        if (h.Lots is { Count: > 0 }) existing.Lots = [.. existing.Lots ?? [], .. h.Lots];
        existing.Acquired = existing.Acquired is { } a && h.Acquired is { } b ? (a < b ? a : b) : existing.Acquired ?? h.Acquired;
        if (!string.IsNullOrWhiteSpace(h.Note)) existing.Note = string.IsNullOrWhiteSpace(existing.Note) ? h.Note : existing.Note + "; " + h.Note;
        // The newer manual details win (kind, price "as of", maturity, rate, name).
        if (h.Kind is not null) existing.Kind = h.Kind;
        if (h.Price is not null) { existing.Price = h.Price; existing.AsOf = h.AsOf ?? existing.AsOf; }
        existing.Name ??= h.Name;
        existing.Maturity = h.Maturity ?? existing.Maturity;
        if (h.Rate is not null) { existing.Rate = h.Rate; existing.RateAsOf = h.RateAsOf ?? existing.RateAsOf; }
        existing.CouponFrequency = h.CouponFrequency ?? existing.CouponFrequency;
    }

    private void Edit(string id, Action<Portfolio> change)
    {
        lock (_lock)
        {
            var p = _portfolios.FirstOrDefault(x => x.Id == id);
            if (p is null) return;
            change(p);
            SavePortfolios();
        }
        Changed?.Invoke();
    }

    private static string CleanName(string name) => string.IsNullOrWhiteSpace(name) ? "Portfolio" : name.Trim()[..Math.Min(60, name.Trim().Length)];

    private void LoadPortfolios()
    {
        try
        {
            if (File.Exists(PortfoliosPath))
                _portfolios = JsonSerializer.Deserialize<PortfolioFile>(File.ReadAllText(PortfoliosPath), Json)?.Portfolios ?? [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            SystemEvents.Report("Stocks: couldn't read portfolios.json", ex.Message, alert: true);
            // Keep a copy so a bad file isn't overwritten by the next save.
            try { File.Copy(PortfoliosPath, PortfoliosPath + ".bad", overwrite: true); } catch (IOException) { }
        }
    }

    private void SavePortfolios()
    {
        if (ReadOnly) return; // headless checks (--monitor-test) never write the user's portfolios
        Directory.CreateDirectory(AppSettings.SettingsDirectory);
        WriteAtomic(PortfoliosPath, JsonSerializer.Serialize(new PortfolioFile { Portfolios = _portfolios }, Json));
    }

    private static void WriteAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }

    private sealed class PortfolioFile { public List<Portfolio> Portfolios { get; set; } = []; }

    // ---- Quotes and refresh -------------------------------------------------------------------

    public Tradier.Quote? Quote(string symbol) { lock (_lock) return _quotes.GetValueOrDefault(StockMath.NormalizeSymbol(symbol)); }

    /// <summary>How long until the next quote refresh is due, from the market state.</summary>
    private TimeSpan Interval()
    {
        if (_lastFailed) return TimeSpan.FromMinutes(5);
        Tradier.MarketClock? clock;
        lock (_lock) clock = _clock;
        return clock switch
        {
            { IsOpen: true } => TimeSpan.FromSeconds(Math.Max(15, _settings.RefreshSeconds)),
            { IsExtended: true } => TimeSpan.FromMinutes(5),
            _ => TimeSpan.FromMinutes(15),
        };
    }

    /// <summary>The clock's next change (e.g. 09:30 open) as local time, if known.</summary>
    private DateTime? NextChangeLocal()
    {
        Tradier.MarketClock? clock;
        DateTime? clockAt;
        lock (_lock) { clock = _clock; clockAt = _clockAt; }
        if (clock is not { } c || !DateOnly.TryParse(c.Date, out var date) || !TimeOnly.TryParse(c.NextChange, out var t)) return null;
        try
        {
            var eastern = date.ToDateTime(t);
            var local = TimeZoneInfo.ConvertTime(eastern, Eastern, TimeZoneInfo.Local);
            return local < (clockAt ?? DateTime.Now) ? local.AddDays(1) : local;
        }
        catch (ArgumentException) { return null; }
    }

    private static readonly TimeZoneInfo Eastern = FindEastern();

    private static TimeZoneInfo FindEastern()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("America/New_York"); }
    }

    /// <summary>
    /// Whether today's regular session is over (Eastern, 16:15 with a little slack for the closing print; weekends count
    /// as over). Until then a daily bar dated today is a partial bar that would sit in the once-a-day history cache all
    /// day, so it's left out, and a fetch made before the close is fetched again after it.
    /// </summary>
    public static bool SessionOverToday()
    {
        var et = TimeZoneInfo.ConvertTime(DateTime.Now, TimeZoneInfo.Local, Eastern);
        return et.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || et.TimeOfDay >= new TimeSpan(16, 15, 0)
               || DateOnly.FromDateTime(et) > DateOnly.FromDateTime(DateTime.Today);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var lastReload = DateTime.Now;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!Client.HasToken && DateTime.Now - lastReload > TimeSpan.FromMinutes(1))
                {
                    lastReload = DateTime.Now;
                    Client.Reload();
                    if (Client.HasToken) _lastAttempt = DateTime.MinValue;
                }
                var due = DateTime.Now - _lastAttempt >= Interval()
                          || (NextChangeLocal() is { } next && DateTime.Now >= next.AddSeconds(30) && _lastAttempt < next.AddSeconds(30));
                if (due && Client.HasToken && _settings.Enabled) await RefreshAsync();
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { SystemEvents.Report("Stocks: refresh failed", ex.Message, dedupe: TimeSpan.FromMinutes(30)); }
        }
    }

    /// <summary>Gets the clock (when stale) and quotes for every held symbol in one batched call, then any missing daily history.</summary>
    public async Task RefreshAsync(bool force = false)
    {
        if (!Client.HasToken) { Client.Reload(); if (!Client.HasToken) { lock (_lock) _problem = Client.Problem; Changed?.Invoke(); return; } }
        if (!await _refreshGate.WaitAsync(force ? 15000 : 0)) return;
        try
        {
            _lastAttempt = DateTime.Now;
            bool clockStale;
            lock (_lock) clockStale = _clock is null || _clockAt is null || DateTime.Now - _clockAt > TimeSpan.FromMinutes(5);
            if (clockStale || NextChangeLocal() is { } n && DateTime.Now >= n)
            {
                var clock = await Client.ClockAsync();
                lock (_lock) { _clock = clock; _clockAt = DateTime.Now; }
            }
            var symbols = AllSymbols();
            if (symbols.Count > 0)
            {
                var quotes = await Client.QuotesAsync(symbols);
                lock (_lock)
                {
                    foreach (var q in quotes) _quotes[q.Symbol] = q;
                    _quotesAt = DateTime.Now;
                }
            }
            _lastFailed = false;
            lock (_lock) _problem = null;
            SaveCache();
            Changed?.Invoke();
            await EnsureDailyHistoryAsync(symbols);
            QuotesRefreshed?.Invoke();
        }
        catch (Tradier.TradierException ex)
        {
            _lastFailed = true;
            lock (_lock) _problem = ex.Message;
            Changed?.Invoke();
        }
        finally { _refreshGate.Release(); }
    }

    private List<string> AllSymbols()
    {
        // Only stocks quote; cash, CDs and other are priced by hand.
        lock (_lock) return _portfolios.SelectMany(p => p.Holdings).Where(h => !h.IsManual).Select(h => h.Symbol).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Quotes these symbols now (for validating new holdings). Null when there's no token (nothing can be checked).</summary>
    public async Task<IReadOnlyDictionary<string, Tradier.Quote>?> CheckSymbolsAsync(IEnumerable<string> symbols, CancellationToken ct = default)
    {
        if (!Client.HasToken) Client.Reload();
        if (!Client.HasToken) return null;
        var quotes = await Client.QuotesAsync(symbols, ct);
        lock (_lock) foreach (var q in quotes) _quotes[q.Symbol] = q;
        return quotes.ToDictionary(q => q.Symbol, StringComparer.OrdinalIgnoreCase);
    }

    private void LoadCache()
    {
        try
        {
            if (File.Exists(CachePath) && JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(CachePath), Json) is { } c)
            {
                _quotes = new Dictionary<string, Tradier.Quote>(c.Quotes ?? [], StringComparer.OrdinalIgnoreCase);
                _quotesAt = c.QuotesAt;
                _clock = c.Clock;
                _clockAt = c.ClockAt;
            }
            if (File.Exists(HistoryPath) && JsonSerializer.Deserialize<Dictionary<string, HistoryEntry>>(File.ReadAllText(HistoryPath), Json) is { } h)
                _history = new Dictionary<string, HistoryEntry>(h, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException) { }
    }

    private void SaveCache()
    {
        if (ReadOnly) return; // headless checks keep what they read in memory
        try
        {
            Directory.CreateDirectory(LocalDir);
            string text;
            lock (_lock) text = JsonSerializer.Serialize(new CacheFile { Quotes = new(_quotes), QuotesAt = _quotesAt, Clock = _clock, ClockAt = _clockAt }, Json);
            WriteAtomic(CachePath, text);
        }
        catch (IOException) { }
    }

    private void SaveHistory()
    {
        if (ReadOnly) return;
        try
        {
            Directory.CreateDirectory(LocalDir);
            string text;
            lock (_lock) text = JsonSerializer.Serialize(_history, Json);
            WriteAtomic(HistoryPath, text);
        }
        catch (IOException) { }
    }

    private sealed class CacheFile
    {
        public Dictionary<string, Tradier.Quote>? Quotes { get; set; }
        public DateTime? QuotesAt { get; set; }
        public Tradier.MarketClock? Clock { get; set; }
        public DateTime? ClockAt { get; set; }
    }

    private sealed class HistoryEntry
    {
        public DateOnly Fetched { get; set; }
        public DateOnly Start { get; set; }
        /// <summary>Fetched after the day's session was over (so today's daily bar, if any, is final).</summary>
        public bool AfterClose { get; set; }
        public List<Tradier.Bar> Bars { get; set; } = [];
    }

    // ---- History and charts -------------------------------------------------------------------

    private static string Key(string symbol, string interval) => $"{StockMath.NormalizeSymbol(symbol)}|{interval}";

    /// <summary>A year of daily closes for each symbol, fetched at most once a day (sparklines, 1M and 1Y charts).</summary>
    private async Task EnsureDailyHistoryAsync(IEnumerable<string> symbols)
    {
        var changed = false;
        foreach (var s in symbols)
        {
            try { changed |= await LoadHistoryAsync(s, "daily", DateOnly.FromDateTime(DateTime.Today.AddYears(-1).AddDays(-7))) is not null; }
            catch (Tradier.TradierException) { break; }
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>Bars for symbol/interval from <paramref name="start"/>, from the cache when fetched today and covering
    /// that start; otherwise fetched (returns null when the cache already had it, so callers know nothing changed).
    /// Before today's session is over (<see cref="SessionOverToday"/>) a daily bar dated today is partial, so it isn't
    /// stored, and a fetch made then is redone once after the close (weekly / monthly bars cover today's week or month
    /// and are kept as they come: they're only for the long charts).</summary>
    private async Task<IReadOnlyList<Tradier.Bar>?> LoadHistoryAsync(string symbol, string interval, DateOnly start)
    {
        var key = Key(symbol, interval);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var over = SessionOverToday();
        lock (_lock)
            if (_history.TryGetValue(key, out var e) && e.Fetched == today && e.Start <= start && (e.AfterClose || !over || interval != "daily")) return null;
        var bars = (await Client.HistoryAsync(symbol, interval, start, today)).ToList();
        if (interval == "daily" && !over) bars.RemoveAll(b => b.Date >= today);
        lock (_lock) _history[key] = new HistoryEntry { Fetched = today, Start = start, Bars = bars, AfterClose = over };
        SaveHistory();
        return bars;
    }

    /// <summary>The cached year of daily bars for a symbol (completed days and possibly today), oldest first.</summary>
    public IReadOnlyList<DailyBar> DailyBars(string symbol) =>
        CachedBars(symbol, "daily").Select(b => new DailyBar(b.Date, b.Open, b.High, b.Low, b.Close, b.Volume)).ToList();

    /// <summary>Daily bars for a year (cached once a day), fetching them when the symbol isn't held or not loaded yet.</summary>
    public async Task<IReadOnlyList<DailyBar>> EnsureDailyBarsAsync(string symbol)
    {
        symbol = StockMath.NormalizeSymbol(symbol);
        await LoadHistoryAsync(symbol, "daily", DateOnly.FromDateTime(DateTime.Today.AddYears(-1).AddDays(-7)));
        return DailyBars(symbol);
    }

    /// <summary>Bars for the agent: range 1m, 3m, 6m, 1y (daily) or 5y (weekly).</summary>
    public async Task<IReadOnlyList<Tradier.Bar>> BarsAsync(string symbol, string range)
    {
        symbol = StockMath.NormalizeSymbol(symbol);
        var weekly = range == "5y";
        var interval = weekly ? "weekly" : "daily";
        try { await LoadHistoryAsync(symbol, interval, DateOnly.FromDateTime(weekly ? DateTime.Today.AddYears(-5) : DateTime.Today.AddYears(-1).AddDays(-7))); }
        catch (Tradier.TradierException) when (CachedBars(symbol, interval).Count > 0) { }
        var from = DateOnly.FromDateTime(range switch
        {
            "1m" => DateTime.Today.AddMonths(-1), "3m" => DateTime.Today.AddMonths(-3), "6m" => DateTime.Today.AddMonths(-6),
            "5y" => DateTime.Today.AddYears(-5), _ => DateTime.Today.AddYears(-1),
        });
        return CachedBars(symbol, interval).Where(b => b.Date >= from).ToList();
    }

    /// <summary>The market clock from the last refresh, and when it was read.</summary>
    public (Tradier.MarketClock? Clock, DateTime? At) Clock { get { lock (_lock) return (_clock, _clockAt); } }

    private IReadOnlyList<Tradier.Bar> CachedBars(string symbol, string interval)
    {
        IReadOnlyList<Tradier.Bar> bars;
        lock (_lock) bars = _history.TryGetValue(Key(symbol, interval), out var e) ? e.Bars : [];
        // A partial "today" bar (from a cache written before this rule) never stands in for a close.
        if (interval == "daily" && bars.Count > 0 && bars[^1].Date >= DateOnly.FromDateTime(DateTime.Today) && !SessionOverToday())
            bars = bars.Where(b => b.Date < DateOnly.FromDateTime(DateTime.Today)).ToList();
        return bars;
    }

    /// <summary>Chart points for a holding: "1D" (5-minute time and sales of the latest session), "1M", "1Y" (daily), "5Y" (weekly).</summary>
    public async Task<IReadOnlyList<(DateTime Time, decimal Price)>> ChartAsync(string symbol, string range, CancellationToken ct = default)
    {
        symbol = StockMath.NormalizeSymbol(symbol);
        if (range == "1D") return await IntradayAsync(symbol, ct);
        var (interval, start) = range switch
        {
            "1M" => ("daily", DateTime.Today.AddMonths(-1)),
            "6M" => ("daily", DateTime.Today.AddMonths(-6)),
            "YTD" => ("daily", new DateTime(DateTime.Today.Year, 1, 1).AddDays(-1)),
            "5Y" => ("weekly", DateTime.Today.AddYears(-5)),
            _ => ("daily", DateTime.Today.AddYears(-1)),
        };
        try { await LoadHistoryAsync(symbol, interval, DateOnly.FromDateTime(interval == "daily" ? DateTime.Today.AddYears(-1).AddDays(-7) : start)); }
        catch (Tradier.TradierException) when (CachedBars(symbol, interval).Count > 0) { } // offline: show what's cached
        var from = DateOnly.FromDateTime(start);
        return CachedBars(symbol, interval).Where(b => b.Date >= from).Select(b => (b.Date.ToDateTime(TimeOnly.MinValue), b.Close)).ToList();
    }

    private async Task<IReadOnlyList<(DateTime, decimal)>> IntradayAsync(string symbol, CancellationToken ct)
    {
        lock (_lock)
            if (_intraday.TryGetValue(symbol, out var c) && DateTime.Now - c.At < TimeSpan.FromMinutes(2)) return c.Points;
        // The latest session: the clock's date, or the last few days back when today has no trades yet (weekend, holiday, pre-market).
        Tradier.MarketClock? clock;
        lock (_lock) clock = _clock;
        var day = clock is { } clk && DateOnly.TryParse(clk.Date, out var d) ? d : DateOnly.FromDateTime(DateTime.Today);
        IReadOnlyList<Tradier.TimePoint> points = [];
        for (var back = 0; back < 6 && points.Count == 0; back++)
        {
            var date = day.AddDays(-back);
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            points = await Client.TimeSalesAsync(symbol, "5min", date.ToDateTime(new TimeOnly(9, 30)), date.ToDateTime(new TimeOnly(16, 0)), ct);
        }
        var result = points.Select(p => (p.Time, p.Price)).ToList();
        lock (_lock) _intraday[symbol] = (DateTime.Now, result);
        return result;
    }

    // ---- Snapshot -----------------------------------------------------------------------------

    /// <summary>Everything the page (and later the gateway, agent tools and briefs) shows, computed from the saved data.</summary>
    public StocksSnapshot Snapshot()
    {
        List<Portfolio> portfolios;
        Dictionary<string, Tradier.Quote> quotes;
        DateTime? quotesAt, clockAt;
        Tradier.MarketClock? clock;
        string? problem;
        lock (_lock)
        {
            portfolios = _portfolios.Select(p => p.Copy()).ToList();
            quotes = new Dictionary<string, Tradier.Quote>(_quotes, StringComparer.OrdinalIgnoreCase);
            quotesAt = _quotesAt;
            clock = _clock;
            clockAt = _clockAt;
            problem = _problem;
        }
        PriceInput? Price(string s) => quotes.TryGetValue(s, out var q) && q.Last is not null ? new PriceInput(q.Last, q.PrevClose) : null;
        static IEnumerable<HoldingInput> Inputs(Portfolio p) => p.Holdings.Select(h => h.Input());

        var monthAgo = DateOnly.FromDateTime(DateTime.Today.AddMonths(-1));
        var today = DateOnly.FromDateTime(DateTime.Today);
        var views = new List<PortfolioView>();
        var warnings = new List<ConcentrationWarning>();   // individual stocks over 20%
        var funds = new List<ConcentrationWarning>();      // diversified funds over 50%: a softer note
        var maturities = new List<Maturity>();
        foreach (var p in portfolios)
        {
            var figures = StockMath.Portfolio(Inputs(p), Price);
            foreach (var h in p.Holdings.Where(h => h.KindOrStock == HoldingKinds.Fixed && h.Maturity is not null))
                maturities.Add(new Maturity(h.Symbol, h.Name, h.Maturity!.Value, HoldingKinds.DaysToMaturity(h.Maturity, today)!.Value,
                    figures.Holdings.FirstOrDefault(f => f.Symbol == h.Symbol)?.Value));
            var closes = p.Holdings.Where(h => !h.IsManual).Select(h => h.Symbol).Distinct().ToDictionary(
                s => s, s => (IReadOnlyList<(DateOnly, decimal)>)CachedBars(s, "daily").Where(b => b.Date >= monthAgo).Select(b => (b.Date, b.Close)).ToList());
            var series = StockMath.ValueSeries(Inputs(p), closes).ToList();
            // Today's live value as the last point on a weekday with today's quotes: the cached history never holds a
            // partial "today" bar (see CachedBars), so the last stored close is yesterday's until the session is over.
            if (series.Count > 0 && series[^1].Date < today && figures.Priced > 0 && quotesAt?.Date == DateTime.Today
                && today.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
                series.Add((today, figures.Value));
            views.Add(new PortfolioView(p, figures, series, StockMath.Allocate(figures)));
            foreach (var c in StockMath.Concentrated(figures, classify: Classifier(p.Holdings, quotes)))
                (c.Fund ? funds : warnings).Add(new ConcentrationWarning(p.Name, c.Symbol, c.Weight, c.Fund));
        }
        var total = StockMath.Total(portfolios.Select(Inputs), Price);
        if (portfolios.Count > 1)
            foreach (var c in StockMath.Concentrated(total, classify: Classifier(portfolios.SelectMany(p => p.Holdings), quotes)))
                (c.Fund ? funds : warnings).Add(new ConcentrationWarning(null, c.Symbol, c.Weight, c.Fund));

        return new StocksSnapshot(Client.HasToken, Client.HasToken ? problem : Client.Problem, quotesAt, clock, clockAt,
            total, views, StockMath.Movers(total.Holdings, 3, gainers: true), StockMath.Movers(total.Holdings, 3, gainers: false), warnings, quotes,
            StockMath.Allocate(total), HoldingKinds.Upcoming(maturities, MaturityWindowDays), funds);
    }

    /// <summary>Concentration classes from the holdings' kinds, Tradier's quote types and names (see
    /// <see cref="SectorMap.ConcentrationOf"/>): only individual stocks get the 20% warning.</summary>
    public static Func<HoldingFigures, ConcentrationClass> Classifier(IEnumerable<Holding> holdings, IReadOnlyDictionary<string, Tradier.Quote> quotes)
    {
        var names = holdings.GroupBy(h => h.Symbol, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
        return h =>
        {
            var q = quotes.GetValueOrDefault(h.Symbol);
            return SectorMap.ConcentrationOf(h.Symbol, h.Kind, q?.Type, q?.Description is { Length: > 0 } d ? d : names.GetValueOrDefault(h.Symbol));
        };
    }
}
