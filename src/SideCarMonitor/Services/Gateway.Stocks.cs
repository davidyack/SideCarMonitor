using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// Stocks for the phone, tablet and desk. The Tradier token never leaves the kiosk: devices only get market data and
/// your own portfolios from <see cref="StocksService"/>, and every Tradier call still goes through
/// <see cref="Tradier"/> (so <see cref="TradierPolicy"/> stays the single gate: read-only market data only). Writes are
/// POSTs (the clients' outboxes send an Idempotency-Key); refusals are 4xx <c>{ok: false, error}</c> so they aren't
/// retried, and the imports (CSV / screenshot parsing) are live-only and never save anything: the device reviews the
/// rows and sends the ones you keep to <c>holdings/bulk</c>. StocksService is lock-based and raises Changed, which
/// redraws the kiosk page and tile, so nothing here needs the UI thread.
/// </summary>
public sealed partial class Gateway
{
    /// <summary>The kiosk's stocks service, or null when stocks.enabled is off.</summary>
    public StocksService? Stocks { get; set; }

    /// <summary>The kiosk's picture reader for screenshot imports (null when the assistant isn't set up).</summary>
    public Func<Vision?>? StocksVision { get; set; }

    private const int MaxCsvBytes = 2 * 1024 * 1024;

    private static decimal? R(decimal? d, int places = 2) => d is { } v ? Math.Round(v, places) : null;

    private static object? MarketJson(Tradier.MarketClock? c) =>
        c is null ? null : new { state = c.State, description = c.Description, nextChange = c.NextChange, nextState = c.NextState, date = c.Date };

    private static object MoverJson(HoldingFigures h, IReadOnlyDictionary<string, Tradier.Quote> quotes) => new
    {
        symbol = h.Symbol,
        description = quotes.GetValueOrDefault(h.Symbol)?.Description,
        last = h.Price, change = h.Price is { } p && h.PrevClose is { } pc ? p - pc : (decimal?)null, changePct = R(h.DayChangePercent),
        dayChange = R(h.DayChange), value = R(h.Value),
    };

    /// <summary>For /api/summary: the home tiles' total, today's change and whether the kiosk has market data.</summary>
    private object? StocksSummary()
    {
        if (Stocks is not { } s) return null;
        var snap = s.Snapshot();
        var t = snap.Total;
        return new
        {
            value = R(t.Value), dayChange = R(t.DayChange), dayChangePct = R(t.DayChangePercent),
            connected = snap.HasToken && snap.Problem is null, problem = snap.Problem,
            portfolios = snap.Portfolios.Count, priced = t.Priced, asOf = snap.AsOf,
        };
    }

    private object StocksSnapshotJson()
    {
        if (Stocks is not { } s)
            return new { available = false, connected = false, problem = "Stocks is turned off on the kiosk", portfolios = Array.Empty<object>() };
        var snap = s.Snapshot();
        var t = snap.Total;
        return new
        {
            available = true,
            connected = snap.HasToken && snap.Problem is null,
            hasToken = snap.HasToken,
            problem = snap.Problem,
            asOf = snap.AsOf,
            market = MarketJson(snap.Clock),
            totals = new
            {
                value = R(t.Value), dayChange = R(t.DayChange), dayChangePct = R(t.DayChangePercent),
                cost = R(t.Cost), gain = R(t.Gain), gainPct = R(t.GainPercent), priced = t.Priced, unpriced = t.Unpriced, costCovered = t.CostCovered,
            },
            insights = new
            {
                up = snap.Gainers.Select(h => MoverJson(h, snap.Quotes)),
                down = snap.Losers.Select(h => MoverJson(h, snap.Quotes)),
                concentration = snap.Concentration.Select(c => new { portfolio = c.Portfolio, symbol = c.Symbol, weight = R(c.Weight, 1) }),
            },
            portfolios = snap.Portfolios.Select(v => new
            {
                id = v.Portfolio.Id, name = v.Portfolio.Name,
                value = R(v.Figures.Value), dayChange = R(v.Figures.DayChange), dayChangePct = R(v.Figures.DayChangePercent),
                gain = R(v.Figures.Gain), gainPct = R(v.Figures.GainPercent),
                sparkline = v.Series.Select(p => R(p.Value)),
                sparklineFrom = v.Series.Count > 0 ? v.Series[0].Date.ToString("yyyy-MM-dd") : null,
                topMovers = v.Figures.Holdings.Where(h => h.DayChangePercent is { } d && d != 0)
                    .OrderByDescending(h => Math.Abs(h.DayChangePercent!.Value)).ThenBy(h => h.Symbol, StringComparer.Ordinal).Take(3)
                    .Select(h => MoverJson(h, snap.Quotes)),
                holdingsCount = v.Portfolio.Holdings.Count, priced = v.Figures.Priced,
            }),
        };
    }

    private object? PortfolioJson(string id)
    {
        if (Stocks is not { } s) return null;
        var snap = s.Snapshot();
        if (snap.Portfolios.FirstOrDefault(v => v.Portfolio.Id == id) is not { } v) return null;
        var bySymbol = v.Portfolio.Holdings.ToDictionary(h => h.Symbol, StringComparer.OrdinalIgnoreCase);
        return new
        {
            id = v.Portfolio.Id, name = v.Portfolio.Name, created = v.Portfolio.Created,
            asOf = snap.AsOf, connected = snap.HasToken && snap.Problem is null, problem = snap.Problem, market = MarketJson(snap.Clock),
            value = R(v.Figures.Value), dayChange = R(v.Figures.DayChange), dayChangePct = R(v.Figures.DayChangePercent),
            cost = R(v.Figures.Cost), gain = R(v.Figures.Gain), gainPct = R(v.Figures.GainPercent),
            sparkline = v.Series.Select(p => R(p.Value)),
            concentration = StockMath.Concentrated(v.Figures).Select(c => new { symbol = c.Symbol, weight = R(c.Weight, 1) }),
            holdings = v.Figures.Holdings.Select(h =>
            {
                var q = snap.Quotes.GetValueOrDefault(h.Symbol);
                var held = bySymbol.GetValueOrDefault(h.Symbol);
                return new
                {
                    symbol = h.Symbol, description = q?.Description, type = q?.Type,
                    last = h.Price, prevClose = h.PrevClose,
                    change = h.Price is { } p && h.PrevClose is { } pc ? p - pc : (decimal?)null, changePct = R(h.DayChangePercent),
                    dayChange = R(h.DayChange), value = R(h.Value), gain = R(h.Gain), gainPct = R(h.GainPercent), weight = R(h.Weight, 1),
                    shares = h.Shares, costPerShare = h.CostPerShare, costBasis = R(h.Cost),
                    acquired = held?.Acquired?.ToString("yyyy-MM-dd"), note = held?.Note,
                };
            }),
        };
    }

    private static object QuoteJson(Tradier.Quote q) => new
    {
        symbol = q.Symbol, description = q.Description, type = q.Type, exchange = q.Exchange,
        last = q.Last, change = q.Change, changePct = R(q.ChangePercent), prevClose = q.PrevClose,
        open = q.Open, high = q.High, low = q.Low, volume = q.Volume, averageVolume = q.AverageVolume,
        week52High = q.Week52High, week52Low = q.Week52Low, bid = q.Bid, ask = q.Ask, tradeTime = q.TradeTime,
    };

    private static string? Str(JsonObject b, string k) => b[k] is JsonValue v && v.TryGetValue<string>(out var s) && s.Trim().Length > 0 ? s.Trim() : null;

    /// <summary>A number sent as a JSON number or a string ("1,234.5", "$12"); null when missing or not a number.</summary>
    private static decimal? Dec(JsonObject b, string k) => b[k] switch
    {
        JsonValue v when v.TryGetValue<decimal>(out var d) => d,
        JsonValue v when v.TryGetValue<double>(out var f) && double.IsFinite(f) => (decimal)f,
        JsonValue v when v.TryGetValue<string>(out var s) => HoldingsCsv.Number(s),
        _ => null,
    };

    private static DateOnly? Date(JsonObject b, string k) =>
        Str(b, k) is { } s && DateOnly.TryParse(s.Length > 10 ? s[..10] : s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static IResult Refuse(string error, int status = 400) => Results.Json(new { ok = false, error }, statusCode: status);

    private static async Task<(JsonObject? Body, IResult? Error)> ReadBody(HttpRequest req)
    {
        try { return (await JsonNode.ParseAsync(req.Body) as JsonObject ?? [], null); }
        catch (System.Text.Json.JsonException) { return (null, Refuse("That request isn't valid JSON")); }
    }

    /// <summary>A holding from a request body; error says what's wrong. Cost is per share (<c>costPerShare</c>, alias
    /// <c>costBasisPerShare</c>), or worked out from <c>totalCost</c>.</summary>
    private static (StocksService.Holding? Holding, string? Error) HoldingFrom(JsonObject b, StocksService.Holding? existing = null)
    {
        var symbol = StockMath.NormalizeSymbol(Str(b, "symbol") ?? existing?.Symbol);
        if (!StockImportReview.IsValidSymbol(symbol)) return (null, "That symbol isn't valid");
        var shares = Dec(b, "shares") ?? existing?.Shares;
        if (shares is not > 0 || shares > 1_000_000_000m) return (null, "Shares must be more than 0");
        decimal? cost;
        if (b.ContainsKey("costPerShare") || b.ContainsKey("costBasisPerShare") || b.ContainsKey("totalCost"))
        {
            cost = Dec(b, "costPerShare") ?? Dec(b, "costBasisPerShare");
            if (cost is null && Dec(b, "totalCost") is { } total) cost = Math.Round(total / shares.Value, 6);
        }
        else cost = existing?.CostPerShare;
        if (cost is < 0 or > 100_000_000m) return (null, "Cost per share isn't valid");
        var note = b.ContainsKey("note") ? Str(b, "note") : existing?.Note;
        if (note is { Length: > 200 }) note = note[..200];
        return (new StocksService.Holding
        {
            Symbol = symbol, Shares = shares.Value, CostPerShare = cost,
            Acquired = b.ContainsKey("acquired") ? Date(b, "acquired") : existing?.Acquired, Note = note,
        }, null);
    }

    private static string Unescape(string s)
    {
        try { return Uri.UnescapeDataString(s); } catch (UriFormatException) { return s; }
    }

    /// <summary>Rows for review: symbols checked against Tradier (quotes only) when the kiosk has a token.</summary>
    private async Task<object> ReviewJson(string format, IReadOnlyList<ImportedHolding> rows, IReadOnlyList<string> warnings, CancellationToken ct)
    {
        var s = Stocks!;
        HashSet<string>? known = null;
        string? checkProblem = null;
        var symbols = rows.Select(r => StockMath.NormalizeSymbol(r.Symbol)).Where(StockImportReview.IsValidSymbol).Distinct().ToList();
        if (symbols.Count > 0)
        {
            try
            {
                if (await s.CheckSymbolsAsync(symbols, ct) is { } quotes) known = new HashSet<string>(quotes.Keys, StringComparer.OrdinalIgnoreCase);
            }
            catch (Tradier.TradierException ex) { checkProblem = $"Couldn't check the symbols: {ex.Message}"; }
        }
        var reviewed = StockImportReview.Review(rows, known, s.HasToken);
        return new
        {
            ok = true, format, warnings = checkProblem is null ? warnings : warnings.Append(checkProblem).ToList(), @checked = known is not null,
            rows = reviewed.Select(r => new
            {
                symbol = r.Symbol, description = r.Description, shares = r.Shares, costPerShare = r.CostPerShare, totalCost = r.TotalCost,
                isCash = r.IsCash, account = r.Account, known = r.Known, include = r.Include, flag = r.Flag,
            }),
        };
    }

    private void MapStocks(WebApplication app)
    {
        app.MapGet("/api/stocks", () => Results.Json(StocksSnapshotJson()));

        app.MapGet("/api/stocks/portfolios/{id}", (string id) =>
            Stocks is null ? Refuse("Stocks is turned off on the kiosk", 404)
            : PortfolioJson(id) is { } p ? Results.Json(p) : Refuse("That portfolio doesn't exist", 404));

        // One symbol's quote (ranges, volume…): a held symbol from the kiosk's last refresh, anything else asked fresh.
        app.MapGet("/api/stocks/quote/{symbol}", async (string symbol, CancellationToken ct) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            symbol = StockMath.NormalizeSymbol(Unescape(symbol));
            if (!StockImportReview.IsValidSymbol(symbol)) return Refuse("That symbol isn't valid");
            var held = s.Portfolios.Any(p => p.Holdings.Any(h => h.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)));
            var quote = s.Quote(symbol);
            string? problem = null;
            if ((!held || quote is null) && s.HasToken)
            {
                try { if (await s.CheckSymbolsAsync([symbol], ct) is { } q) quote = q.GetValueOrDefault(symbol) ?? quote; }
                catch (Tradier.TradierException ex) { problem = ex.Message; }
            }
            if (quote is null) return Results.Json(new { ok = false, symbol, error = problem ?? (s.HasToken ? $"{symbol} doesn't quote on Tradier" : "The kiosk has no Tradier token") }, statusCode: 404);
            return Results.Json(new { ok = true, quote = QuoteJson(quote), problem });
        });

        // Chart points: 1d (5-minute, latest session), 1m and 1y (daily), 5y (weekly). Cached on the kiosk.
        app.MapGet("/api/stocks/chart/{symbol}", async (string symbol, string? range, CancellationToken ct) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            symbol = StockMath.NormalizeSymbol(Unescape(symbol));
            if (!StockImportReview.IsValidSymbol(symbol)) return Refuse("That symbol isn't valid");
            var r = (range ?? "1m").ToUpperInvariant();
            if (r is not ("1D" or "1M" or "1Y" or "5Y")) return Refuse("range must be 1d, 1m, 1y or 5y");
            IReadOnlyList<(DateTime Time, decimal Price)> points = [];
            string? problem = null;
            try { points = await s.ChartAsync(symbol, r, ct); }
            catch (Tradier.TradierException ex) { problem = ex.Message; }
            catch (ArgumentException) { return Refuse("That symbol isn't valid"); }
            return Results.Json(new
            {
                ok = problem is null, symbol, range = r.ToLowerInvariant(), problem, prevClose = s.Quote(symbol)?.PrevClose,
                points = points.Select(p => new { t = p.Time.ToString(r == "1D" ? "yyyy-MM-ddTHH:mm" : "yyyy-MM-dd", CultureInfo.InvariantCulture), p = p.Price }),
            });
        });

        // Symbol / company search for the Add holding box.
        app.MapGet("/api/stocks/lookup", async (string? q, CancellationToken ct) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            q = (q ?? "").Trim();
            if (q.Length == 0) return Results.Json(new { ok = true, results = Array.Empty<object>() });
            if (q.Length > 40) q = q[..40];
            if (!s.HasToken) return Results.Json(new { ok = false, error = "The kiosk has no Tradier token", results = Array.Empty<object>() });
            try
            {
                var found = await s.Client.FindAsync(q, 8, ct);
                return Results.Json(new { ok = true, results = found.Select(f => new { symbol = f.Symbol, description = f.Description, type = f.Type, exchange = f.Exchange }) });
            }
            catch (Tradier.TradierException ex) { return Results.Json(new { ok = false, error = ex.Message, results = Array.Empty<object>() }, statusCode: 502); }
        });

        // ---- Writes (outbox, Idempotency-Key) ----

        // {name, id?}: a device may pass its own id ("pf_" + 6-32 a-z0-9); the same id again returns the existing one.
        app.MapPost("/api/stocks/portfolios", async (HttpRequest req) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            var id = Str(b, "id");
            if (id is not null && !StocksService.IsValidPortfolioId(id)) return Refuse("That portfolio id isn't valid");
            var p = s.AddPortfolio(Str(b, "name") ?? "Portfolio", id);
            return Results.Json(new { ok = true, id = p.Id, name = p.Name });
        });

        app.MapPost("/api/stocks/portfolios/{id}/rename", async (string id, HttpRequest req) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            if (s.Find(id) is null) return Refuse("That portfolio doesn't exist", 404);
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            if (Str(b, "name") is not { } name) return Refuse("Give the portfolio a name");
            s.RenamePortfolio(id, name);
            return Results.Json(new { ok = true });
        });

        app.MapPost("/api/stocks/portfolios/{id}/delete", (string id) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            s.DeletePortfolio(id); // already gone is fine
            return Results.Json(new { ok = true });
        });

        // Add (or merge into) one holding: {symbol, shares, costPerShare? | totalCost?, acquired?, note?}. A symbol that
        // doesn't quote is refused when the kiosk can check it.
        app.MapPost("/api/stocks/portfolios/{id}/holdings", async (string id, HttpRequest req, CancellationToken ct) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            if (s.Find(id) is null) return Refuse("That portfolio doesn't exist", 404);
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            var (h, error) = HoldingFrom(b);
            if (h is null) return Refuse(error!);
            try
            {
                if (await s.CheckSymbolsAsync([h.Symbol], ct) is { } q && !q.ContainsKey(h.Symbol))
                    return Refuse($"{h.Symbol} doesn't quote on Tradier");
            }
            catch (Tradier.TradierException) { /* can't check now: keep it, it shows as unpriced */ }
            s.AddHoldings(id, [h]);
            return Results.Json(new { ok = true, symbol = h.Symbol });
        });

        // Replace one holding: fields left out keep their value; "costPerShare": null clears the cost.
        app.MapPost("/api/stocks/portfolios/{id}/holdings/{symbol}/update", async (string id, string symbol, HttpRequest req) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            symbol = StockMath.NormalizeSymbol(Unescape(symbol));
            if (s.Find(id)?.Holdings.FirstOrDefault(h => h.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)) is not { } existing)
                return Refuse("That holding doesn't exist", 404);
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            var (h, error) = HoldingFrom(b, existing);
            if (h is null) return Refuse(error!);
            s.UpdateHolding(id, symbol, h);
            return Results.Json(new { ok = true, symbol = h.Symbol });
        });

        app.MapPost("/api/stocks/portfolios/{id}/holdings/{symbol}/delete", (string id, string symbol) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            s.RemoveHolding(id, StockMath.NormalizeSymbol(Unescape(symbol))); // already gone is fine
            return Results.Json(new { ok = true });
        });

        // Save reviewed import rows: {rows: [{symbol, shares, costPerShare?, totalCost?, acquired?, note?}], name?}.
        // id "new" (or an unknown device-made id) creates the portfolio first, named `name`.
        app.MapPost("/api/stocks/portfolios/{id}/holdings/bulk", async (string id, HttpRequest req) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            if (b["rows"] is not JsonArray rows || rows.Count == 0) return Refuse("No rows to save");
            if (rows.Count > 500) return Refuse("That's more than 500 rows");
            var holdings = new List<StocksService.Holding>();
            var skipped = new List<string>();
            foreach (var row in rows)
            {
                if (row is not JsonObject o) continue;
                var (h, error) = HoldingFrom(o);
                if (h is null) { skipped.Add($"{Str(o, "symbol") ?? "?"}: {error}"); continue; }
                holdings.Add(h);
            }
            if (holdings.Count == 0) return Refuse("Nothing to save: every row needs a symbol and shares");
            if (s.Find(id) is null)
            {
                if (id != "new" && !StocksService.IsValidPortfolioId(id)) return Refuse("That portfolio doesn't exist", 404);
                id = s.AddPortfolio(Str(b, "name") ?? "Imported", id == "new" ? null : id).Id;
            }
            s.AddHoldings(id, holdings);
            return Results.Json(new { ok = true, id, saved = holdings.Count, skipped });
        });

        // ---- Imports (live only; parse for review, nothing is saved) ----

        // A positions CSV as the raw body (text/csv, text/plain) or {csv}.
        app.MapPost("/api/stocks/import/csv", async (HttpRequest req, CancellationToken ct) =>
        {
            if (Stocks is null) return Refuse("Stocks is turned off on the kiosk", 404);
            if (req.ContentLength > MaxCsvBytes) return Refuse("That file is over 2 MB");
            using var ms = new MemoryStream();
            var buffer = new byte[65536];
            int n;
            while ((n = await req.Body.ReadAsync(buffer, ct)) > 0)
            {
                ms.Write(buffer, 0, n);
                if (ms.Length > MaxCsvBytes) return Refuse("That file is over 2 MB");
            }
            var text = Encoding.UTF8.GetString(ms.ToArray());
            if ((req.ContentType ?? "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
            {
                try { text = (JsonNode.Parse(text) as JsonObject)?["csv"]?.GetValue<string>() ?? ""; }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException) { return Refuse("That request isn't valid JSON"); }
            }
            if (text.Trim().Length == 0) return Refuse("The file is empty");
            var result = HoldingsCsv.Parse(text);
            return Results.Json(await ReviewJson(result.Format, result.Rows, result.Warnings, ct));
        });

        // A screenshot already uploaded to /api/attachments: {attachment}. Read by the kiosk's Vision, same prompt as the kiosk page.
        app.MapPost("/api/stocks/import/image", async (HttpRequest req, CancellationToken ct) =>
        {
            if (Stocks is null) return Refuse("Stocks is turned off on the kiosk", 404);
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            var att = Str(b, "attachment");
            if (!Attachments.IsValidId(att)) return Refuse("Not an attachment id");
            if (Attachments.Load(att) is not { } image) return Refuse("That picture isn't on the kiosk any more; send it again", 404);
            if (StocksVision?.Invoke() is not { } vision) return Refuse("Reading screenshots needs the assistant set up on the kiosk", 503);
            string reply;
            try { reply = await vision.PromptAsync(image.Data, image.Mime, StocksService.ScreenshotPrompt, ct); }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException or Azure.Identity.AuthenticationFailedException)
            {
                return Refuse($"Couldn't read the screenshot: {ex.Message}", 502);
            }
            var rows = HoldingsCsv.ParseScreenshotReply(reply);
            return Results.Json(await ReviewJson("Screenshot", rows,
                rows.Count == 0 ? ["No holdings could be read from the picture. Try a sharper or tighter screenshot."] : [], ct));
        });
    }
}
