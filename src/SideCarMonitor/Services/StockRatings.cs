using System.Text.Json.Nodes;
using System.Globalization;
using System.Text.Json;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// The SideCar Rating (<see cref="StockRating"/>) for any symbol, and kept current for what you hold.
///
/// Data: valuation, growth and profitability from SEC filings, through XBRL frames (one request returns one figure for
/// every US filer; ~50 requests a week, cached in %LOCALAPPDATA%\SideCarMonitor\sec\financials.json), so it doesn't
/// depend on Tradier's fundamentals (which fail at times). Prices from Tradier daily history (read-only, through
/// <see cref="Tradier"/>/<see cref="TradierPolicy"/>). Peers: <see cref="RatingPeerLists"/> (~20 per sector), quoted once
/// a day in one batched call. Sector: the static map, Tradier's Morningstar sector, the peer lists, else the SEC SIC code.
///
/// Held stocks and ETFs are re-rated once a day after the close (and at once when never rated); summaries are kept in
/// %LOCALAPPDATA%\SideCarMonitor\stock-ratings.json with the previous rating, so a downgrade raises
/// <see cref="Downgraded"/> (Concerns and the position monitor use it). Any other symbol is rated on demand (cached 6 h).
/// </summary>
public sealed class StockRatings
{
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor");
    private static readonly string TablePath = Path.Combine(Dir, "sec", "financials.json");
    private static readonly string StorePath = Path.Combine(Dir, "stock-ratings.json");
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = false };
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");

    private readonly StocksService _stocks;
    private readonly SecEdgar _sec;
    private readonly StocksInsights _insights;
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _work = new(1, 1);
    private readonly SemaphoreSlim _tableGate = new(1, 1);
    private Table _table;
    private readonly Store _store;
    private readonly Dictionary<string, (DateTime At, StockRating.Result Result, RatingExtras Extras)> _results = new(StringComparer.OrdinalIgnoreCase);
    private PeerCache? _peers;
    private CancellationTokenSource? _cts;

    public bool ReadOnly { get; init; }
    public event Action? Changed;
    /// <summary>A held name's rating fell in a way worth raising (symbol, previous, now, why).</summary>
    public event Action<string, string?, string, string>? Downgraded;

    public StockRatings(StocksService stocks, SecEdgar sec, StocksInsights insights)
    {
        _stocks = stocks;
        _sec = sec;
        _insights = insights;
        _table = LoadJson<Table>(TablePath) ?? new Table();
        _store = LoadJson<Store>(StorePath) ?? new Store();
        _store.Items = new Dictionary<string, Entry>(_store.Items ?? [], StringComparer.OrdinalIgnoreCase);
    }

    // ---- State ----

    /// <summary>The filings table: per CIK, "concept:year" â†’ value.</summary>
    private sealed class Table
    {
        public DateTime? Fetched { get; set; }
        public DateTime? Tried { get; set; }
        public Dictionary<long, Dictionary<string, decimal>> Companies { get; set; } = [];
        /// <summary>The filer's name as SEC's tables give it (to find a predecessor filer after a reorganization).</summary>
        public Dictionary<long, string> Names { get; set; } = [];
    }

    /// <summary>A rating summary kept across restarts (for badges, concerns and change detection).</summary>
    public sealed class Entry
    {
        public string Rating { get; set; } = StockRating.NotRated;
        public double? Score { get; set; }
        public string Why { get; set; } = "";
        public DateTime AsOf { get; set; }
        public string? Previous { get; set; }
        public DateOnly? ChangedOn { get; set; }
        public Dictionary<string, string> Grades { get; set; } = [];
    }

    private sealed class Store
    {
        public Dictionary<string, Entry> Items { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed record PeerCache(DateTime At, Dictionary<string, Dictionary<string, double[]>> Sectors, Dictionary<string, double[]> All, Dictionary<string, int> Counts);

    /// <summary>What the stock page shows beside the rating: the quote, the sector source, the company's filing year.</summary>
    public sealed record RatingExtras(Tradier.Quote? Quote, string? Name, int? FiscalYear, string? SectorSource, decimal? MarketCap, double? DividendYield);

    private static T? LoadJson<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException) { return null; }
    }

    private void SaveJson(string path, object value)
    {
        if (ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value, Json));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (IOException) { }
    }

    /// <summary>The kept summary for a symbol (any age), or null.</summary>
    public Entry? Summary(string symbol) { lock (_lock) return _store.Items.GetValueOrDefault(StockMath.NormalizeSymbol(symbol)); }

    /// <summary>Kept summaries of the held names, for the concern rules.</summary>
    public IReadOnlyDictionary<string, RatingMark> HeldMarks()
    {
        var held = HeldSymbols().ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
            return _store.Items.Where(kv => held.Contains(kv.Key) && StockRating.Rank(kv.Value.Rating) >= 0)
                .ToDictionary(kv => kv.Key, kv => new RatingMark(kv.Value.Rating, kv.Value.Score, kv.Value.Why, kv.Value.Previous, kv.Value.ChangedOn), StringComparer.OrdinalIgnoreCase);
    }

    private List<string> HeldSymbols() =>
        _stocks.Portfolios.SelectMany(p => p.Holdings).Where(h => !h.IsManual).Select(h => StockMath.NormalizeSymbol(h.Symbol)).Distinct().ToList();

    // ---- Loop ----

    public void Start()
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(45), ct); } catch (OperationCanceledException) { return; }
            while (!ct.IsCancellationRequested)
            {
                try { await TickAsync(ct); }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) when (ex is SecEdgar.SecException or Tradier.TradierException or IOException or HttpRequestException or InvalidOperationException)
                {
                    SystemEvents.Report("SideCar Rating couldn't refresh", ex.Message, dedupe: TimeSpan.FromHours(6));
                }
                try { await Task.Delay(TimeSpan.FromMinutes(15), ct); } catch (OperationCanceledException) { return; }
            }
        }, ct);
    }

    public void Stop() => _cts?.Cancel();

    /// <summary>Refreshes the filings table when a week old, then re-rates held names not rated since the last close.</summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        await EnsureTableAsync(ct);
        var et = TimeZoneInfo.ConvertTime(DateTime.Now, Eastern);
        var afterClose = et.TimeOfDay >= new TimeSpan(16, 30, 0) || et.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        var due = new List<string>();
        lock (_lock)
            foreach (var s in HeldSymbols())
            {
                var e = _store.Items.GetValueOrDefault(s);
                if (e is null || (afterClose && e.AsOf.Date < DateTime.Today) || DateTime.Now - e.AsOf > TimeSpan.FromDays(2)) due.Add(s);
            }
        if (due.Count == 0) return;
        var changed = false;
        foreach (var s in due)
        {
            ct.ThrowIfCancellationRequested();
            try { changed |= await RateAsync(s, force: true, ct) is not null; }
            catch (Exception ex) when (ex is SecEdgar.SecException or Tradier.TradierException or HttpRequestException) { }
        }
        if (changed) Changed?.Invoke();
    }

    // ---- The filings table (SEC XBRL frames) ----

    private sealed record Concept(string Key, string[] Tags, string Unit, int Years, bool Instant = false);

    private static readonly Concept[] Concepts =
    [
        new("rev", ["Revenues", "RevenueFromContractWithCustomerExcludingAssessedTax", "RevenuesNetOfInterestExpense"], "USD", 6),
        new("eps", ["EarningsPerShareDiluted", "EarningsPerShareBasic"], "USD-per-shares", 6),
        new("ni", ["NetIncomeLoss"], "USD", 3),
        new("gp", ["GrossProfit"], "USD", 3),
        new("oi", ["OperatingIncomeLoss"], "USD", 3),
        new("ocf", ["NetCashProvidedByUsedInOperatingActivities"], "USD", 3),
        new("capex", ["PaymentsToAcquirePropertyPlantAndEquipment"], "USD", 3),
        new("sh", ["WeightedAverageNumberOfDilutedSharesOutstanding"], "shares", 3),
        new("eq", ["StockholdersEquity"], "USD", 3, Instant: true),
        new("as", ["Assets"], "USD", 3, Instant: true),
    ];

    private async Task EnsureTableAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (_table.Fetched is { } f && DateTime.Now - f < TimeSpan.FromDays(7)) return;
            if (_table.Tried is { } t && DateTime.Now - t < TimeSpan.FromHours(6)) return;
        }
        await _tableGate.WaitAsync(ct);
        try
        {
            lock (_lock) if (_table.Fetched is { } f2 && DateTime.Now - f2 < TimeSpan.FromDays(7)) return;
            var cur = DateTime.Today.Year;
            var fresh = new Dictionary<long, Dictionary<string, decimal>>();
            var names = new Dictionary<long, string>();
            var failed = 0;
            foreach (var c in Concepts)
                for (var y = cur; y > cur - c.Years; y--)
                {
                    var period = c.Instant ? $"CY{y}Q4I" : $"CY{y}";
                    foreach (var tag in c.Tags)
                    {
                        List<(long Cik, decimal Value, string? Name)> rows;
                        try { rows = await _sec.FrameAsync(tag, c.Unit, period, ct); }
                        catch (SecEdgar.SecException) { failed++; continue; }
                        foreach (var (cik, val, name) in rows)
                        {
                            if (name is { Length: > 0 }) names.TryAdd(cik, name);
                            if (!fresh.TryGetValue(cik, out var d)) fresh[cik] = d = [];
                            d.TryAdd($"{c.Key}:{y}", val); // the first tag wins (Revenues before contract revenue)
                        }
                    }
                }
            lock (_lock)
            {
                if (failed == 0 || fresh.Count > _table.Companies.Count / 2)
                {
                    // Keep what a failed request couldn't refresh.
                    foreach (var (cik, old) in _table.Companies)
                    {
                        if (!fresh.TryGetValue(cik, out var d)) fresh[cik] = d = [];
                        foreach (var (k, v) in old) d.TryAdd(k, v);
                    }
                    foreach (var (cik, nm) in _table.Names) names.TryAdd(cik, nm);
                    _table = new Table { Companies = fresh, Names = names, Fetched = failed == 0 ? DateTime.Now : _table.Fetched, Tried = DateTime.Now };
                }
                else _table.Tried = DateTime.Now;
                _peers = null;
            }
            SaveJson(TablePath, _table);
            if (failed > 0) SystemEvents.Report("SideCar Rating: some SEC data didn't load", $"{failed} of the filing tables failed; the rest are current.", dedupe: TimeSpan.FromHours(12));
        }
        finally { _tableGate.Release(); }
    }

    /// <summary>For the headless check: the SEC company found for a symbol and which table entries it has (keys only).</summary>
    internal async Task<JsonObject> DiagnoseAsync(string symbol)
    {
        var o = new JsonObject();
        lock (_lock) o["tableCompanies"] = _table.Companies.Count;
        if (await _sec.CompanyAsync(symbol) is not { } co) { o["cik"] = null; return o; }
        o["cik"] = co.Cik;
        Dictionary<string, decimal>? d;
        lock (_lock) d = _table.Companies.GetValueOrDefault(co.Cik);
        o["keys"] = d is null ? null : string.Join(" ", d.Keys.OrderBy(k => k));
        return o;
    }

    /// <summary>
    /// The annual numbers for a ticker's SEC company; when that filer has none (a new holding company after a
    /// reorganization, e.g. XOM's "ExxonMobil Holdings Corp" while the annual reports are still "Exxon Mobil
    /// Corporation"), the one filer whose name matches once spacing and corporate suffixes are ignored.
    /// </summary>
    private async Task<Financials?> FinancialsForSymbolAsync(string symbol, CancellationToken ct)
    {
        if (await _sec.CompanyAsync(symbol, ct) is not { } co) return null;
        if (FinancialsFor(co.Cik) is { } f) return f;
        var key = RatingPeerLists.CompanyKey(co.Name);
        if (key.Length < 4) return null;
        List<long> matches;
        lock (_lock) matches = _table.Names.Where(n => n.Key != co.Cik && RatingPeerLists.CompanyKey(n.Value) == key).Select(n => n.Key).ToList();
        return matches.Count == 1 ? FinancialsFor(matches[0]) : null;
    }

    /// <summary>A company's latest annual numbers from the table: the newest year (this year or the two before) with
    /// revenue or EPS, its prior year and three years before.</summary>
    private Financials? FinancialsFor(long cik)
    {
        Dictionary<string, decimal>? d;
        lock (_lock) d = _table.Companies.GetValueOrDefault(cik);
        if (d is null) return null;
        var cur = DateTime.Today.Year;
        int? baseYear = null;
        for (var y = cur; y >= cur - 2 && baseYear is null; y--)
            if (d.ContainsKey($"rev:{y}") || d.ContainsKey($"eps:{y}")) baseYear = y;
        if (baseYear is not { } b) return null;
        decimal? V(string k, int y) => d.TryGetValue($"{k}:{y}", out var v) ? v : null;
        return new Financials
        {
            FiscalYear = b, Revenue = V("rev", b), RevenuePrior = V("rev", b - 1), Revenue3y = V("rev", b - 3),
            Eps = V("eps", b), EpsPrior = V("eps", b - 1), Eps3y = V("eps", b - 3),
            NetIncome = V("ni", b), GrossProfit = V("gp", b), OperatingIncome = V("oi", b),
            OperatingCashFlow = V("ocf", b), Capex = V("capex", b), Shares = V("sh", b), Equity = V("eq", b), Assets = V("as", b),
        };
    }

    // ---- Peers ----

    private async Task<PeerCache> PeersAsync(CancellationToken ct)
    {
        lock (_lock) if (_peers is { } p && DateTime.Now - p.At < TimeSpan.FromHours(20)) return p;
        var symbols = RatingPeerLists.AllSymbols.ToList();
        var prices = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in symbols.Chunk(120))
            foreach (var q in await _stocks.Client.QuotesAsync(chunk, ct))
                if ((q.Last ?? q.PrevClose) is > 0 and var px) prices[q.Symbol] = px;
        var sectors = new Dictionary<string, Dictionary<string, List<double>>>();
        var all = new Dictionary<string, List<double>>();
        var counts = new Dictionary<string, int>();
        foreach (var (sector, list) in RatingPeerLists.Peers)
        {
            var bucket = sectors[sector] = [];
            foreach (var s in list)
            {
                if (await FinancialsForSymbolAsync(s, ct) is not { } f) continue;
                var m = StockRating.Fundamentals(f, prices.GetValueOrDefault(s) is > 0 and var px ? px : null);
                if (m.Count == 0) continue;
                counts[sector] = counts.GetValueOrDefault(sector) + 1;
                foreach (var (k, v) in m)
                {
                    if (!bucket.TryGetValue(k, out var l)) bucket[k] = l = [];
                    l.Add(v);
                    if (!all.TryGetValue(k, out var la)) all[k] = la = [];
                    la.Add(v);
                }
            }
        }
        var cache = new PeerCache(DateTime.Now,
            sectors.ToDictionary(kv => kv.Key, kv => kv.Value.ToDictionary(x => x.Key, x => x.Value.ToArray())),
            all.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()), counts);
        lock (_lock) _peers = cache;
        return cache;
    }

    // ---- Rating one symbol ----

    /// <summary>The cached full result when under 6 hours old.</summary>
    public (StockRating.Result Result, RatingExtras Extras)? Cached(string symbol)
    {
        lock (_lock)
            return _results.TryGetValue(StockMath.NormalizeSymbol(symbol), out var r) && DateTime.Now - r.At < TimeSpan.FromHours(6) ? (r.Result, r.Extras) : null;
    }

    /// <summary>Rates a symbol (cached 6 h unless <paramref name="force"/>). Null when it doesn't quote.</summary>
    public async Task<(StockRating.Result Result, RatingExtras Extras)?> RateAsync(string symbol, bool force = false, CancellationToken ct = default)
    {
        symbol = StockMath.NormalizeSymbol(symbol);
        if (!force && Cached(symbol) is { } hit) return hit;
        await _work.WaitAsync(ct);
        try
        {
            if (!force && Cached(symbol) is { } hit2) return hit2;
            await EnsureTableAsync(ct);
            var quote = _stocks.Quote(symbol);
            if (quote is null || quote.Last is null)
                quote = (await _stocks.Client.QuotesAsync([symbol], ct)).FirstOrDefault(q => q.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)) ?? quote;
            if (quote is null || (quote.Last ?? quote.PrevClose) is not > 0) return null;
            var price = quote.Last ?? quote.PrevClose;
            var isFund = SectorMap.IsKnownFund(symbol) || quote.Type is "etf" or "mutual_fund" or "fund" or "closed_end_fund";

            var bars = await _stocks.EnsureDailyBarsAsync(symbol);
            var spy = await _stocks.EnsureDailyBarsAsync("SPY");
            var prices = new PriceFacts(bars.Select(b => (b.Date, b.Close)).ToList(), spy.Select(b => (b.Date, b.Close)).ToList());

            var fund = _insights.FundFor(symbol);
            if (fund is null && !isFund)
                try { fund = await _insights.FundamentalsForAsync(symbol); } catch (Exception ex) when (ex is Tradier.TradierException or IOException or InvalidOperationException) { }

            string? sector = null, sectorSource = null;
            if (SectorMap.Known(symbol) is { } known) (sector, sectorSource) = (known.Sector, "map");
            else if (fund?.Sector is { Length: > 0 } fs) (sector, sectorSource) = (fs, "Morningstar");
            else if (RatingPeerLists.SectorOf(symbol) is { } ps) (sector, sectorSource) = (ps, "peer list");
            Financials? fin = null;
            if (!isFund)
            {
                try
                {
                    fin = await FinancialsForSymbolAsync(symbol, ct);
                    if (sector is null && await _sec.SicAsync(symbol, ct) is { } sic && RatingPeerLists.FromSic(sic) is { } ss) (sector, sectorSource) = (ss, "SEC industry code");
                }
                catch (SecEdgar.SecException) { }
            }

            RatingPeers? peers = null;
            if (!isFund)
            {
                var pc = await PeersAsync(ct);
                var sp = sector is not null ? pc.Sectors.GetValueOrDefault(sector) : null;
                peers = new RatingPeers((IReadOnlyDictionary<string, double[]>?)sp ?? new Dictionary<string, double[]>(), pc.All,
                    sector is not null ? pc.Counts.GetValueOrDefault(sector) : 0, sector);
            }

            var dividend = Dividend(fund, price!.Value);
            var result = StockRating.Rate(new RatingInput
            {
                Symbol = symbol, Kind = isFund ? "fund" : "stock", Sector = sector, Price = price, Financials = fin,
                FallbackPe = fund?.Pe is { } pe ? (double)pe : null, Prices = prices, Dividend = dividend,
            }, peers);
            var mcap = fin?.Shares is > 0 ? fin.Shares * price : fund?.MarketCap;
            var extras = new RatingExtras(quote, quote.Description, fin?.FiscalYear, sectorSource, mcap, dividend?.YieldPct);
            lock (_lock)
            {
                _results[symbol] = (DateTime.Now, result, extras);
                var held = HeldSymbols().Contains(symbol, StringComparer.OrdinalIgnoreCase);
                var old = _store.Items.GetValueOrDefault(symbol);
                var entry = new Entry
                {
                    Rating = result.Rating, Score = result.Score, Why = result.Why, AsOf = DateTime.Now,
                    Previous = old?.Previous, ChangedOn = old?.ChangedOn,
                    Grades = result.Factors.Where(f => f.Score is not null).ToDictionary(f => f.Key, f => f.Grade),
                };
                if (old is not null && old.Rating != result.Rating && StockRating.Rank(old.Rating) >= 0 && StockRating.Rank(result.Rating) >= 0)
                {
                    entry.Previous = old.Rating;
                    entry.ChangedOn = DateOnly.FromDateTime(DateTime.Today);
                    if (held && StockRating.IsDowngradeWorthRaising(old.Rating, result.Rating))
                    {
                        var (p, n, w) = (old.Rating, result.Rating, result.Why);
                        _ = Task.Run(() => Downgraded?.Invoke(symbol, p, n, w));
                    }
                }
                _store.Items[symbol] = entry;
                // Keep held names and the last 200 looked at.
                if (_store.Items.Count > 260)
                {
                    var heldSet = HeldSymbols().ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var k in _store.Items.Where(kv => !heldSet.Contains(kv.Key)).OrderBy(kv => kv.Value.AsOf).Take(_store.Items.Count - 260).Select(kv => kv.Key).ToList())
                        _store.Items.Remove(k);
                }
            }
            lock (_lock) SaveJson(StorePath, _store);
            return (result, extras);
        }
        finally { _work.Release(); }
    }

    /// <summary>Trailing-12-month yield, a cut of the regular payout in two years, and the payout's growth over a year.</summary>
    internal static DividendFacts? Dividend(StocksInsights.Fund? fund, decimal price)
    {
        if (fund is null || price <= 0) return null;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var divs = fund.Dividends.Where(d => d.ExDate <= today).OrderBy(d => d.ExDate).ToList();
        var ttm = divs.Where(d => d.ExDate > today.AddYears(-1)).Sum(d => d.Amount);
        if (ttm <= 0) return null;
        var regular = divs.Where(d => !d.Special).ToList();
        var cut = false;
        for (var i = 1; i < regular.Count; i++)
            if (regular[i].ExDate > today.AddYears(-2) && regular[i].Amount < regular[i - 1].Amount * 0.9m) cut = true;
        double? growth = null;
        if (regular.Count >= 2)
        {
            var last = regular[^1];
            var yearAgo = regular.Where(d => d.ExDate <= last.ExDate.AddDays(-300)).LastOrDefault();
            if (yearAgo is { Amount: > 0 }) growth = (double)((last.Amount / yearAgo.Amount - 1) * 100m);
        }
        return new DividendFacts((double)(ttm / price * 100m), cut, growth);
    }

    internal static string Money(decimal v) => PortfolioAnalytics.ShortMoney(v);
    internal static readonly CultureInfo Us = CultureInfo.InvariantCulture;
}
