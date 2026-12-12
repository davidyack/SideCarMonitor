using System.Text.Json;
using System.Text.Json.Nodes;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// Tap-a-ticker: the symbols the apps treat as tickers when written bare (<see cref="KnownSymbols"/>) and the small info
/// card for one symbol (<see cref="BriefAsync"/>): name, price and day change, a one- or two-sentence description, sector,
/// market cap, P/E, yield, 52-week range, next earnings and "You hold it" (shares, weight of everything, gain %, monitored;
/// never an account or portfolio total). Reuses the quote cache, <see cref="StocksInsights.StatsAsync"/> (fundamentals,
/// cached 3 days) and keeps company descriptions in <c>%LOCALAPPDATA%\SideCarMonitor\ticker-descriptions.json</c> (30 days).
/// Every Tradier call goes through <see cref="Tradier"/> (read-only market data, <see cref="TradierPolicy"/>).
/// </summary>
public sealed class TickerBriefs(StocksService stocks)
{
    private static readonly string DescPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "ticker-descriptions.json");
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    public Func<StocksInsights?>? Insights { get; set; }
    public Func<PositionMonitor?>? Monitor { get; set; }
    public Func<WeeklyPitch?>? Pitches { get; set; }

    private readonly Lock _lock = new();
    private Dictionary<string, Desc>? _desc;
    private readonly Dictionary<string, (DateTime At, JsonObject Brief)> _recent = new(StringComparer.OrdinalIgnoreCase);
    private (DateTime At, List<string> Symbols)? _known;

    public sealed class Desc
    {
        public DateTime Fetched { get; set; }
        public string? Name { get; set; }
        public string? Text { get; set; }
    }

    /// <summary>Held (quoting kinds), monitored, pitched / watched, the funds SectorMap knows and the market strip. Cached a minute.</summary>
    /// <summary>The SideCar Rating (its kept summaries go on the card).</summary>
    public Func<StockRatings?>? Ratings { get; set; }

    public IReadOnlyList<string> KnownSymbols()
    {
        lock (_lock) if (_known is { } k && DateTime.Now - k.At < TimeSpan.FromMinutes(1)) return k.Symbols;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in stocks.Portfolios)
            foreach (var h in p.Holdings)
                if (!h.IsManual || h.KindOrStock == HoldingKinds.Other) Add(h.Symbol);
        foreach (var m in stocks.MonitoredHoldings()) Add(m.Holding.Symbol);
        try { foreach (var s in Pitches?.Invoke()?.WatchSymbols() ?? []) Add(s); } catch (Exception) { }
        foreach (var s in SectorMap.KnownSymbols) Add(s);
        foreach (var (s, _, _) in StocksInsights.MarketSymbols) Add(s);
        var list = set.OrderBy(s => s, StringComparer.Ordinal).ToList();
        lock (_lock) _known = (DateTime.Now, list);
        return list;

        void Add(string? s)
        {
            var n = StockMath.NormalizeSymbol(s);
            // Only things that look like tickers (manual keys like CASH-1A2B or FI-… don't).
            if (n.Length is >= 1 and <= 7 && System.Text.RegularExpressions.Regex.IsMatch(n, @"^[A-Z]{1,5}([.\-][A-Z])?$")) set.Add(n);
        }
    }

    /// <summary>Forget the cached known set (portfolios changed).</summary>
    public void Invalidate() { lock (_lock) _known = null; }

    /// <summary>The info card for one symbol (already validated). ok false with "Not found" when nothing quotes it.</summary>
    public async Task<JsonObject> BriefAsync(string symbol, CancellationToken ct = default)
    {
        symbol = TickerLinks.Normalize(StockMath.NormalizeSymbol(symbol));
        lock (_lock)
            if (_recent.TryGetValue(symbol, out var r) && DateTime.Now - r.At < TimeSpan.FromSeconds(45)) return (JsonObject)r.Brief.DeepClone();

        string? problem = null;
        var quote = stocks.Quote(symbol);
        var held = stocks.Portfolios.Any(p => p.Holdings.Any(h => h.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)));
        if ((quote is null || !held) && stocks.HasToken)
        {
            try { if (await stocks.CheckSymbolsAsync([symbol], ct) is { } q) quote = q.GetValueOrDefault(symbol) ?? quote; }
            catch (Tradier.TradierException ex) { problem = ex.Message; }
        }
        var snap = stocks.Snapshot();
        var heldInfo = TickerBrief.Held(
            snap.Portfolios.SelectMany(v => v.Figures.Holdings.Where(h => h.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)).Select(h => (v.Portfolio.Id, h))),
            snap.Total.Holdings.FirstOrDefault(h => h.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)), stocks.IsMonitored(symbol));
        var heldName = snap.Portfolios.SelectMany(v => v.Portfolio.Holdings).FirstOrDefault(h => h.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase))?.Name;

        string? name = quote?.Description is { Length: > 0 } d ? d : heldName;
        string? type = quote?.Type;
        if (quote is null && heldInfo is null && stocks.HasToken && problem is null)
        {
            // Not a quoting symbol: maybe a lookup knows it (a fund that doesn't quote here), else "Not found".
            try
            {
                var found = await stocks.Client.FindAsync(symbol, 5, ct);
                if (found.FirstOrDefault(f => f.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)) is { } f) { name = f.Description; type = f.Type; }
            }
            catch (Tradier.TradierException ex) { problem = ex.Message; }
            if (name is null)
                return Remember(symbol, new JsonObject { ["ok"] = false, ["symbol"] = symbol, ["error"] = $"Not found: {symbol} doesn't quote on Tradier." });
        }
        if (quote is null && heldInfo is null && !stocks.HasToken && SectorMap.Known(symbol) is null)
            return new JsonObject { ["ok"] = false, ["symbol"] = symbol, ["error"] = "The kiosk has no Tradier token, so it can't look that up." };

        var kind = TickerBrief.TypeOf(type, symbol, name);
        HoldingStats? stats = null;
        if (kind is "stock" or "etf" && Insights?.Invoke() is { } ins && (quote is not null || heldInfo is not null))
        {
            try { stats = await ins.StatsAsync(symbol); } catch (Exception ex) when (ex is Tradier.TradierException or IOException or InvalidOperationException) { }
        }
        var description = kind == "index" ? null : await DescriptionAsync(symbol, kind, ct) ?? TickerBrief.FundLine(symbol);
        var price = quote?.Last ?? quote?.PrevClose;
        var low = quote?.Week52Low ?? stats?.Week52Low;
        var high = quote?.Week52High ?? stats?.Week52High;
        var clock = snap.Clock;

        var o = new JsonObject
        {
            ["ok"] = true, ["symbol"] = symbol, ["name"] = name ?? symbol, ["type"] = kind, ["exchange"] = quote?.Exchange,
            ["price"] = price, ["change"] = quote?.Change, ["changePct"] = quote?.ChangePercent is { } cp ? Math.Round(cp, 2) : null,
            ["asOf"] = (quote?.TradeTime ?? (snap.AsOf is { } a ? new DateTimeOffset(a) : null))?.ToString("o"),
            ["market"] = clock?.State, ["marketText"] = clock?.Description,
            ["sector"] = stats?.Sector is { Length: > 0 } sec && sec != SectorMap.Other ? sec : SectorMap.Known(symbol)?.Sector,
            ["theme"] = SectorMap.Known(symbol)?.Theme,
            ["marketCap"] = stats?.MarketCap, ["marketCapText"] = TickerBrief.MarketCapText(stats?.MarketCap),
            ["pe"] = stats?.Pe is > 0 ? stats.Pe : null, ["dividendYield"] = stats?.DividendYieldPct is > 0 ? stats.DividendYieldPct : null,
            ["week52Low"] = low, ["week52High"] = high, ["rangePos"] = TickerBrief.RangePosition(low, high, price),
            ["nextEarnings"] = stats?.NextEarnings?.ToString("yyyy-MM-dd"), ["nextExDate"] = stats?.NextExDate?.ToString("yyyy-MM-dd"),
            ["description"] = description, ["problem"] = problem,
            ["held"] = heldInfo is null ? null : new JsonObject
            {
                ["inAccounts"] = heldInfo.InAccounts, ["shares"] = heldInfo.Shares, ["weightPct"] = heldInfo.WeightPct,
                ["gainPct"] = heldInfo.GainPct, ["monitored"] = heldInfo.Monitored, ["portfolioId"] = heldInfo.PortfolioId,
            },
            ["canScenarios"] = heldInfo is not null && kind is "stock" or "etf" && quote is not null,
        };
        // The SideCar Rating when one is kept (held names are rated daily; others once looked at in Discover).
        if (Ratings?.Invoke()?.Summary(symbol) is { } rt && SideCarTasks.StockRating.Rank(rt.Rating) >= 0)
        {
            o["rating"] = rt.Rating;
            o["ratingWhy"] = rt.Why;
        }
        o["discoverPath"] = "/api/stocks/discover/" + Uri.EscapeDataString(symbol);
        // Agent-free text, but descriptions come from a data vendor: mask anything that could read as an account total.
        if (o["description"] is JsonValue dv && dv.TryGetValue<string>(out var ds)) o["description"] = MonitorPrivacy.Redact(ds, PositionMonitor.SensitiveAmounts(stocks));
        return Remember(symbol, o);
    }

    private JsonObject Remember(string symbol, JsonObject o)
    {
        lock (_lock)
        {
            _recent[symbol] = (DateTime.Now, (JsonObject)o.DeepClone());
            if (_recent.Count > 200) foreach (var k in _recent.OrderBy(kv => kv.Value.At).Take(50).Select(kv => kv.Key).ToList()) _recent.Remove(k);
        }
        return o;
    }

    /// <summary>A company's first sentence or two (Tradier's company profile long description), cached 30 days. Funds the
    /// static map knows skip the call (their line comes from <see cref="TickerBrief.FundLine"/>).</summary>
    private async Task<string?> DescriptionAsync(string symbol, string kind, CancellationToken ct)
    {
        Desc? have;
        lock (_lock) { LoadDesc(); have = _desc!.GetValueOrDefault(symbol); }
        if (have is not null && DateTime.Now - have.Fetched < TimeSpan.FromDays(have.Text is null ? 3 : 30)) return have.Text;
        if (SectorMap.IsKnownFund(symbol) || !stocks.HasToken) return have?.Text;
        string? text = null;
        try
        {
            var company = await stocks.Client.FundamentalsAsync("company", symbol, ct);
            var sum = Fundamentals.Summarize("company", company) as JsonObject;
            if (sum?["description"] is JsonValue v && v.TryGetValue<string>(out var s)) text = TickerBrief.ShortDescription(s);
        }
        catch (Tradier.TradierException) { return have?.Text; }
        lock (_lock)
        {
            _desc![symbol] = new Desc { Fetched = DateTime.Now, Text = text };
            SaveDesc();
        }
        return text;
    }

    private void LoadDesc()
    {
        if (_desc is not null) return;
        try { _desc = File.Exists(DescPath) ? JsonSerializer.Deserialize<Dictionary<string, Desc>>(File.ReadAllText(DescPath), Json) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        _desc = new Dictionary<string, Desc>(_desc ?? [], StringComparer.OrdinalIgnoreCase);
    }

    private void SaveDesc()
    {
        try
        {
            foreach (var k in _desc!.Where(kv => DateTime.Now - kv.Value.Fetched > TimeSpan.FromDays(90)).Select(kv => kv.Key).ToList()) _desc.Remove(k);
            Directory.CreateDirectory(Path.GetDirectoryName(DescPath)!);
            var tmp = DescPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_desc, Json));
            File.Move(tmp, DescPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
