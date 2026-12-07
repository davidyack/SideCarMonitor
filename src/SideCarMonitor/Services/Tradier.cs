using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using SideCarMonitor.Models;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// Read-only Tradier market data: quotes, the market clock, daily/weekly/monthly history, intraday time and sales,
/// and symbol lookup. The token is in %APPDATA%\SideCarMonitor\tradier-token.txt (line 1 the token, optional line 2
/// "live" (default) or "sandbox"); it's sent only as a header, never logged or printed.
///
/// The token can trade, so every request goes through <see cref="TradierPolicy.IsAllowed"/> before it is sent: only
/// GETs of market-data paths. Anything else throws and is a System event. Nothing here touches accounts or orders;
/// anything beyond market data must go through a CoWorkStream approval card in its own reviewed code, never this class.
///
/// Tradier answers a single result as an object instead of a one-item array (quotes.quote, history.day,
/// securities.security, series.data) and an empty result as null or "null"; <see cref="Items"/> handles both.
/// A small client-side limiter keeps us under the ~120 market-data requests a minute.
/// </summary>
public sealed class Tradier
{
    public static string TokenPath { get; } = Path.Combine(AppSettings.SettingsDirectory, "tradier-token.txt");

    public sealed record Quote(
        string Symbol, string Description, string Type, string Exchange,
        decimal? Last, decimal? Change, decimal? ChangePercent, decimal? PrevClose,
        decimal? Open, decimal? High, decimal? Low, long? Volume, long? AverageVolume,
        decimal? Week52High, decimal? Week52Low, decimal? Bid, decimal? Ask, DateTimeOffset? TradeTime);

    /// <summary>state: premarket, open, postmarket or closed; NextChange is "HH:mm" (Eastern).</summary>
    public sealed record MarketClock(string State, string Description, string Date, string NextChange, string NextState, DateTimeOffset At)
    {
        public bool IsOpen => State == "open";
        public bool IsExtended => State is "premarket" or "postmarket";
    }

    public sealed record Bar(DateOnly Date, decimal Open, decimal High, decimal Low, decimal Close, long Volume);
    public sealed record TimePoint(DateTime Time, decimal Price, long Volume);
    public sealed record Security(string Symbol, string Description, string Type, string Exchange);

    public sealed class TradierException(string message, HttpStatusCode? status = null) : Exception(message)
    {
        public HttpStatusCode? Status { get; } = status;
    }

    private static readonly TimeSpan ReportEvery = TimeSpan.FromMinutes(30);
    private const int MaxPerMinute = 100; // Tradier allows ~120 market-data calls a minute; leave headroom.

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly Queue<DateTime> _sent = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    // The token and the base address change together on Reload (another thread may be sending): one immutable pair.
    // Requests use absolute URIs, so a reload after the first request (HttpClient.BaseAddress can't change then) works.
    private volatile Session? _session;
    private sealed record Session(string Token, Uri Base);
    private string? _token => _session?.Token;

    public bool HasToken => _token is not null;
    public bool Sandbox { get; private set; }

    /// <summary>Why there's no data source, or null when the token is loaded.</summary>
    public string? Problem { get; private set; }

    public Tradier() => Reload();

    /// <summary>Reads the token file again (it may have been added since start).</summary>
    public void Reload()
    {
        try
        {
            if (!File.Exists(TokenPath)) { _session = null; Problem = "Add your Tradier token to %APPDATA%\\SideCarMonitor\\tradier-token.txt"; return; }
            var lines = File.ReadAllLines(TokenPath).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            if (lines.Count == 0) { _session = null; Problem = "tradier-token.txt is empty: put your Tradier token on line 1"; return; }
            Sandbox = lines.Count > 1 && lines[1].Equals("sandbox", StringComparison.OrdinalIgnoreCase);
            _session = new Session(lines[0], new Uri(Sandbox ? "https://sandbox.tradier.com/v1/" : "https://api.tradier.com/v1/"));
            Problem = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _session = null;
            Problem = "Couldn't read tradier-token.txt";
        }
    }

    // ---- Calls ------------------------------------------------------------------------------

    /// <summary>Quotes for the symbols (batched, up to 100 per request). Unknown symbols are simply missing from the result.</summary>
    public async Task<IReadOnlyList<Quote>> QuotesAsync(IEnumerable<string> symbols, CancellationToken ct = default)
    {
        var list = symbols.Select(StockMath.NormalizeSymbol).Where(s => s.Length > 0 && s.All(IsSymbolChar)).Distinct().ToList();
        var quotes = new List<Quote>();
        foreach (var chunk in list.Chunk(100))
        {
            var json = await GetAsync("markets/quotes", $"symbols={Uri.EscapeDataString(string.Join(',', chunk))}&greeks=false", ct);
            foreach (var q in Items(json?["quotes"]?["quote"]))
                if (ParseQuote(q) is { } quote) quotes.Add(quote);
        }
        return quotes;
    }

    public async Task<MarketClock?> ClockAsync(CancellationToken ct = default)
    {
        var c = (await GetAsync("markets/clock", "", ct))?["clock"];
        if (c is not JsonObject) return null;
        var ts = Long(c["timestamp"]);
        return new MarketClock(Str(c["state"]), Str(c["description"]), Str(c["date"]), Str(c["next_change"]), Str(c["next_state"]),
            ts is { } t ? DateTimeOffset.FromUnixTimeSeconds(t) : DateTimeOffset.Now);
    }

    /// <summary>Daily, weekly or monthly bars from <paramref name="start"/> to <paramref name="end"/> (inclusive), oldest first.</summary>
    public async Task<IReadOnlyList<Bar>> HistoryAsync(string symbol, string interval, DateOnly start, DateOnly end, CancellationToken ct = default)
    {
        if (interval is not ("daily" or "weekly" or "monthly")) throw new ArgumentException("interval must be daily, weekly or monthly");
        var sym = CheckSymbol(symbol);
        var json = await GetAsync("markets/history", $"symbol={Uri.EscapeDataString(sym)}&interval={interval}&start={start:yyyy-MM-dd}&end={end:yyyy-MM-dd}", ct);
        var bars = new List<Bar>();
        foreach (var d in Items(json?["history"]?["day"]))
        {
            if (!DateOnly.TryParseExact(Str(d?["date"]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
            if (Num(d?["close"]) is not { } close) continue;
            bars.Add(new Bar(date, Num(d?["open"]) ?? close, Num(d?["high"]) ?? close, Num(d?["low"]) ?? close, close, Long(d?["volume"]) ?? 0));
        }
        return bars.OrderBy(b => b.Date).ToList();
    }

    /// <summary>Intraday prices (interval 1min, 5min or 15min) between two Eastern times, regular session only.</summary>
    public async Task<IReadOnlyList<TimePoint>> TimeSalesAsync(string symbol, string interval, DateTime start, DateTime end, CancellationToken ct = default)
    {
        if (interval is not ("1min" or "5min" or "15min")) throw new ArgumentException("interval must be 1min, 5min or 15min");
        var sym = CheckSymbol(symbol);
        var q = $"symbol={Uri.EscapeDataString(sym)}&interval={interval}&start={Uri.EscapeDataString(start.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))}" +
                $"&end={Uri.EscapeDataString(end.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))}&session_filter=open";
        var json = await GetAsync("markets/timesales", q, ct);
        var points = new List<TimePoint>();
        foreach (var p in Items(json?["series"]?["data"]))
        {
            if (!DateTime.TryParse(Str(p?["time"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) continue;
            if ((Num(p?["close"]) ?? Num(p?["price"])) is not { } price) continue;
            points.Add(new TimePoint(time, price, Long(p?["volume"]) ?? 0));
        }
        return points.OrderBy(p => p.Time).ToList();
    }

    /// <summary>Symbols starting with <paramref name="q"/> (stocks, ETFs, indexes, mutual funds).</summary>
    public async Task<IReadOnlyList<Security>> LookupAsync(string q, CancellationToken ct = default)
    {
        q = q.Trim();
        if (q.Length == 0) return [];
        var json = await GetAsync("markets/lookup", $"q={Uri.EscapeDataString(q)}&types={Uri.EscapeDataString(LookupTypes)}", ct);
        return Securities(json);
    }

    /// <summary>The types asked of lookup (Tradier's names).</summary>
    public static string LookupTypes { get; set; } = "stock,etf,index,mutual_fund";

    /// <summary>Securities whose company name (or symbol) matches <paramref name="q"/>, e.g. "apple".</summary>
    public async Task<IReadOnlyList<Security>> SearchAsync(string q, CancellationToken ct = default)
    {
        q = q.Trim();
        if (q.Length == 0) return [];
        var json = await GetAsync("markets/search", $"q={Uri.EscapeDataString(q)}&indexes=true", ct);
        return Securities(json);
    }

    /// <summary>What the Add holding box shows: symbol matches first, then name matches, up to <paramref name="max"/>.</summary>
    public async Task<IReadOnlyList<Security>> FindAsync(string q, int max = 8, CancellationToken ct = default)
    {
        var bySymbol = q.Trim().All(IsSymbolChar) ? await LookupAsync(q, ct) : [];
        var exact = bySymbol.Where(s => s.Symbol.Equals(q.Trim(), StringComparison.OrdinalIgnoreCase));
        var byName = bySymbol.Count >= max ? [] : await SearchAsync(q, ct);
        // Index variants like "MSFTCW:CGI" can't be quoted as holdings, so they're left out.
        return exact.Concat(bySymbol).Concat(byName).Where(s => s.Symbol.All(IsSymbolChar)).DistinctBy(s => s.Symbol).Take(max).ToList();
    }

    // ---- For the position monitor (market data only: calendar, options chains, fundamentals) ----

    /// <summary>Years Tradier hasn't published a calendar for yet (it answers 400 "Invalid Parameter: year" for next year
    /// until then), with when that was learned; re-asked after 12 hours.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, DateTime> _calendarUnpublished = new();

    /// <summary>A month of the market calendar, or null when it's a future year Tradier hasn't published yet (no System
    /// event for that: it's expected every December).</summary>
    private async Task<JsonNode?> CalendarJsonAsync(int year, int month, CancellationToken ct)
    {
        var future = year > DateTime.Today.Year;
        if (future && _calendarUnpublished.TryGetValue(year, out var at) && DateTime.UtcNow - at < TimeSpan.FromHours(12)) return null;
        try { return await GetAsync("markets/calendar", $"month={month:00}&year={year}", ct, quietBadRequest: future); }
        catch (TradierException ex) when (future && ex.Status == HttpStatusCode.BadRequest)
        {
            _calendarUnpublished[year] = DateTime.UtcNow;
            return null;
        }
    }

    /// <summary>Market days of one month: date → "open" / "closed" (holidays and weekends closed).</summary>
    public async Task<IReadOnlyDictionary<DateOnly, string>> CalendarAsync(int year, int month, CancellationToken ct = default)
    {
        var json = await CalendarJsonAsync(year, month, ct);
        var days = new Dictionary<DateOnly, string>();
        foreach (var d in Items(json?["calendar"]?["days"]?["day"]))
            if (DateOnly.TryParseExact(Str(d?["date"]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                days[date] = Str(d?["status"]);
        return days;
    }

    /// <summary>One market day: status open / closed, Tradier's description ("Market is closed for Thanksgiving Day")
    /// and the regular session's close ("13:00" on an early close).</summary>
    public sealed record MarketDay(DateOnly Date, string Status, string Description, string? OpenEnd);

    /// <summary>The month's market days with descriptions and session close times (same read-only call as <see cref="CalendarAsync"/>).</summary>
    public async Task<IReadOnlyList<MarketDay>> CalendarDaysAsync(int year, int month, CancellationToken ct = default)
    {
        var json = await CalendarJsonAsync(year, month, ct);
        var days = new List<MarketDay>();
        foreach (var d in Items(json?["calendar"]?["days"]?["day"]))
            if (DateOnly.TryParseExact(Str(d?["date"]), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                days.Add(new MarketDay(date, Str(d?["status"]), Str(d?["description"]), Str(d?["open"]?["end"]) is { Length: > 0 } e ? e : null));
        return days;
    }

    /// <summary>Option expiration dates for a symbol, soonest first.</summary>
    public async Task<IReadOnlyList<DateOnly>> OptionExpirationsAsync(string symbol, CancellationToken ct = default)
    {
        var sym = CheckSymbol(symbol);
        var json = await GetAsync("markets/options/expirations", $"symbol={Uri.EscapeDataString(sym)}&includeAllRoots=true", ct);
        var node = json?["expirations"]?["date"];
        IEnumerable<JsonNode?> items = node is JsonArray a ? a : node is JsonValue ? [node] : [];
        return items
            .Select(n => DateOnly.TryParseExact(Str(n), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateOnly?)null)
            .OfType<DateOnly>().Order().ToList();
    }

    /// <summary>One expiration's option chain (no greeks): type, strike, volume, open interest, last.</summary>
    public async Task<IReadOnlyList<OptionContract>> OptionChainAsync(string symbol, DateOnly expiration, CancellationToken ct = default)
    {
        var sym = CheckSymbol(symbol);
        var json = await GetAsync("markets/options/chains", $"symbol={Uri.EscapeDataString(sym)}&expiration={expiration:yyyy-MM-dd}&greeks=false", ct);
        var list = new List<OptionContract>();
        foreach (var o in Items(json?["options"]?["option"]))
        {
            if (Num(o?["strike"]) is not { } strike) continue;
            var type = Str(o?["option_type"]);
            if (type is not ("call" or "put")) continue;
            list.Add(new OptionContract(type, strike, expiration, Long(o?["volume"]) ?? 0, Long(o?["open_interest"]) ?? 0, Num(o?["last"])));
        }
        return list;
    }

    /// <summary>One expiration's chain with quotes and greeks (Tradier's ORATS greeks when the account has them: delta,
    /// gamma, theta per day, vega per vol point, mid IV). Market data only, same allowed path as <see cref="OptionChainAsync"/>.</summary>
    public async Task<IReadOnlyList<OptionQuote>> OptionQuotesAsync(string symbol, DateOnly expiration, CancellationToken ct = default)
    {
        var sym = CheckSymbol(symbol);
        var json = await GetAsync("markets/options/chains", $"symbol={Uri.EscapeDataString(sym)}&expiration={expiration:yyyy-MM-dd}&greeks=true", ct);
        var list = new List<OptionQuote>();
        foreach (var o in Items(json?["options"]?["option"]))
        {
            if (Num(o?["strike"]) is not { } strike) continue;
            var type = Str(o?["option_type"]);
            if (type is not ("call" or "put")) continue;
            var g = o?["greeks"] as JsonObject;
            double? G(string k) => Num(g?[k]) is { } v ? (double)v : null;
            var iv = G("mid_iv") is > 0 and var mid ? mid : G("smv_vol");
            list.Add(new OptionQuote(Str(o?["symbol"]), type, strike, expiration, Num(o?["bid"]), Num(o?["ask"]), Num(o?["last"]),
                Long(o?["volume"]) ?? 0, Long(o?["open_interest"]) ?? 0, iv is > 0 ? iv : null, G("delta"), G("gamma"), G("theta"), G("vega")));
        }
        return list;
    }

    /// <summary>The fundamentals kinds the monitor reads (Tradier's beta fundamentals API).</summary>
    public static readonly string[] FundamentalKinds = ["company", "calendars", "dividends", "ratios", "statistics", "corporate_actions"];

    /// <summary>One kind of fundamentals for a symbol, as Tradier sends it (a JSON array of result sets).</summary>
    public async Task<JsonNode?> FundamentalsAsync(string kind, string symbol, CancellationToken ct = default)
    {
        if (!FundamentalKinds.Contains(kind)) throw new ArgumentException("Unknown fundamentals kind");
        var sym = CheckSymbol(symbol);
        // The beta API lives beside /v1/ (https://api.tradier.com/beta/...): a rooted path, still checked by TradierPolicy.
        return await GetAsync($"/beta/markets/fundamentals/{kind}", $"symbols={Uri.EscapeDataString(sym)}", ct);
    }

    private static List<Security> Securities(JsonNode? json) =>
        Items(json?["securities"]?["security"])
            .Select(s => new Security(Str(s?["symbol"]), Str(s?["description"]), Str(s?["type"]), Str(s?["exchange"])))
            .Where(s => s.Symbol.Length > 0).ToList();

    // ---- Transport --------------------------------------------------------------------------

    private async Task<JsonNode?> GetAsync(string path, string query, CancellationToken ct, bool quietBadRequest = false)
    {
        try { return await SendOnceAsync(path, query, ct, quietBadRequest); }
        catch (TradierException ex) when (ex.Status == HttpStatusCode.Unauthorized && _session is { } used)
        {
            // The token may have been replaced in the file since it was read: read it again and, when it changed, try
            // once more with the new one (the allowlist check runs again inside).
            Reload();
            if (_session is not { } fresh || fresh.Token == used.Token) throw;
            return await SendOnceAsync(path, query, ct, quietBadRequest);
        }
    }

    private async Task<JsonNode?> SendOnceAsync(string path, string query, CancellationToken ct, bool quietBadRequest = false)
    {
        // The allowlist is checked first, every time, before anything is sent.
        if (!TradierPolicy.IsAllowed(HttpMethod.Get.Method, path))
        {
            SystemEvents.Report("Stocks: refused a Tradier call", $"Not a market-data read: {path}", alert: true, dedupe: ReportEvery);
            throw new TradierException("That Tradier call isn't allowed (market data only).");
        }
        if (_session is not { } session) throw new TradierException(Problem ?? "No Tradier token");

        await ThrottleAsync(ct);
        // Relative to the session's base: "markets/quotes" → …/v1/markets/quotes, a rooted "/beta/…" → https://host/beta/….
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(session.Base, query.Length > 0 ? $"{path}?{query}" : path));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        HttpResponseMessage res;
        try { res = await _http.SendAsync(req, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            Fail(path, "can't reach Tradier");
            throw new TradierException("Can't reach Tradier");
        }
        using (res)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                var why = res.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "Tradier rejected the token (401)",
                    HttpStatusCode.Forbidden => "Tradier refused the request (403)",
                    HttpStatusCode.TooManyRequests => "Tradier rate limit (429)",
                    _ => $"Tradier error ({(int)res.StatusCode})",
                };
                if (!(quietBadRequest && res.StatusCode == HttpStatusCode.BadRequest)) Fail(path, why);
                throw new TradierException(why, res.StatusCode);
            }
            try { return JsonNode.Parse(text); }
            catch (System.Text.Json.JsonException)
            {
                Fail(path, "unreadable reply");
                throw new TradierException("Tradier sent an unreadable reply");
            }
        }
    }

    private static void Fail(string path, string why) =>
        SystemEvents.Report("Stocks: Tradier request failed", $"{path}: {why}", dedupe: ReportEvery);

    private async Task ThrottleAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            while (true)
            {
                var now = DateTime.UtcNow;
                while (_sent.Count > 0 && now - _sent.Peek() > TimeSpan.FromMinutes(1)) _sent.Dequeue();
                if (_sent.Count < MaxPerMinute) { _sent.Enqueue(now); return; }
                await Task.Delay(TimeSpan.FromMinutes(1) - (now - _sent.Peek()) + TimeSpan.FromMilliseconds(50), ct);
            }
        }
        finally { _gate.Release(); }
    }

    // ---- JSON helpers -------------------------------------------------------------------------

    /// <summary>Tradier's "one or many": an array's items, a single object as one item, null / "null" as none.</summary>
    public static IEnumerable<JsonNode?> Items(JsonNode? node) => node switch
    {
        JsonArray a => a.AsEnumerable(),
        JsonObject o => new JsonNode?[] { o },
        _ => Array.Empty<JsonNode?>(),
    };

    private static Quote? ParseQuote(JsonNode? q)
    {
        var sym = Str(q?["symbol"]);
        if (q is not JsonObject || sym.Length == 0) return null;
        var tradeMs = Long(q["trade_date"]);
        return new Quote(sym, Str(q["description"]), Str(q["type"]), Str(q["exch"]),
            Num(q["last"]), Num(q["change"]), Num(q["change_percentage"]), Num(q["prevclose"]),
            Num(q["open"]), Num(q["high"]), Num(q["low"]), Long(q["volume"]), Long(q["average_volume"]),
            Num(q["week_52_high"]), Num(q["week_52_low"]), Num(q["bid"]), Num(q["ask"]),
            tradeMs is { } ms and > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null);
    }

    private static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && s != "null" ? s : n is JsonValue v2 && v2.TryGetValue<double>(out var d) ? d.ToString(CultureInfo.InvariantCulture) : "";

    public static decimal? Num(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<decimal>(out var m)) return m;
        if (v.TryGetValue<double>(out var d) && double.IsFinite(d)) return (decimal)d;
        if (v.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) return p;
        return null;
    }

    private static long? Long(JsonNode? n) => Num(n) is { } d ? (long)Math.Round(d) : null;

    private static bool IsSymbolChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '/' or '^' or '$';

    private static string CheckSymbol(string symbol)
    {
        var s = StockMath.NormalizeSymbol(symbol);
        if (s.Length == 0 || s.Length > 25 || !s.All(IsSymbolChar)) throw new TradierException($"Not a symbol: {symbol}");
        return s;
    }
}
