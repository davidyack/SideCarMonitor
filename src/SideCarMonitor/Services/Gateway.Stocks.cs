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

    /// <summary>Position files for monitored holdings (null when stocks is off).</summary>
    public PositionFileStore? PositionFiles { get; set; }

    /// <summary>The position monitor (null without the assistant).</summary>
    public PositionMonitor? Monitor { get; set; }

    /// <summary>The Insights tab's computed panels and story (null when stocks is off).</summary>
    public StocksInsights? Insights { get; set; }

    private const int MaxCsvBytes = 2 * 1024 * 1024;

    /// <summary>A request's "monitor" field: true / false, or null when it's not there.</summary>
    private static bool? MonitorFlag(JsonObject b) => b["monitor"] is JsonValue v && v.TryGetValue<bool>(out var m) ? m : null;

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

    /// <summary>For /api/summary: today's change ($ and %), the market state, the top mover and whether the kiosk has
    /// market data. Privacy: never the total value, so a home tile can never show an account total.</summary>
    private object? StocksSummary()
    {
        if (Stocks is not { } s) return null;
        var snap = s.Snapshot();
        var t = snap.Total;
        var top = snap.Gainers.Concat(snap.Losers).OrderByDescending(h => Math.Abs(h.DayChangePercent ?? 0)).FirstOrDefault();
        return new
        {
            dayChangePct = R(t.DayChangePercent), dayChange = R(t.DayChange),
            connected = snap.HasToken && snap.Problem is null, problem = snap.Problem,
            portfolios = snap.Portfolios.Count, priced = t.Priced, asOf = snap.AsOf,
            market = snap.Clock?.State,
            topMover = top is null ? null : new { symbol = top.Symbol, changePct = R(top.DayChangePercent) },
        };
    }

    private object StocksSnapshotJson()
    {
        if (Stocks is not { } s)
            return new { available = false, connected = false, problem = "Stocks is turned off on the kiosk", portfolios = Array.Empty<object>() };
        var snap = s.Snapshot();
        var t = snap.Total;
        var iv = Insights?.Build();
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
                // Individual stocks over 20% only (never cash, CDs, bond funds or diversified funds); largeFunds: a softer
                // "large fund position" note for a diversified fund over 50%.
                concentration = snap.Concentration.Select(c => new { portfolio = c.Portfolio, symbol = c.Symbol, weight = R(c.Weight, 1) }),
                largeFunds = (snap.LargeFunds ?? []).Select(c => new { portfolio = c.Portfolio, symbol = c.Symbol, weight = R(c.Weight, 1) }),
                allocation = AllocationJson(snap.Allocation),
                maturities = snap.Maturities.Select(MaturityJson),
                // The portfolio-manager view (StocksInsights): percentages for totals, $ only for moves, gains and income.
                story = iv?.Story, market = iv?.Market, attribution = iv?.Attribution, exposure = iv?.Exposure, income = iv?.Income,
                calendar = iv?.Calendar, monitor = iv?.Monitor, performance = iv?.Performance, source = iv?.Source, builtAt = iv?.BuiltAt,
                maturitySummary = iv?.Maturities,
                // Concerns & recommended actions: rule findings (masked, by severity), the advisor's verdict and changes.
                concerns = iv?.Concerns,
                // Risk, position by position: percentages; riskBlocks is the panel as a drill-down document's blocks.
                risk = iv?.Risk, riskBlocks = Drilldowns?.RiskBlocks(),
                // The weekly stock pitch and options ideas (panels "Pitches" and "Options ideas"; full lists at /api/stocks/pitches and /options-ideas).
                pitches = Pitches?.ToJson(8), optionsIdeas = OptionIdeas?.ToJson(8),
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
                account = AccountSettingsJson(v.Portfolio, Retirement),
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
            concentration = StockMath.Concentrated(v.Figures, classify: StocksService.Classifier(v.Portfolio.Holdings, snap.Quotes)).Where(c => !c.Fund).Select(c => new { symbol = c.Symbol, weight = R(c.Weight, 1) }),
            largeFunds = StockMath.Concentrated(v.Figures, classify: StocksService.Classifier(v.Portfolio.Holdings, snap.Quotes)).Where(c => c.Fund).Select(c => new { symbol = c.Symbol, weight = R(c.Weight, 1) }),
            allocation = AllocationJson(v.Allocation),
            insights = Insights?.ForPortfolio(id),
            account = AccountSettingsJson(v.Portfolio, Retirement),
            holdings = v.Figures.Holdings.Select(h =>
            {
                var held = bySymbol.GetValueOrDefault(h.Symbol);
                var manual = held?.IsManual == true;
                var q = manual ? null : snap.Quotes.GetValueOrDefault(h.Symbol);
                var kind = held?.KindOrStock ?? HoldingKinds.Stock;
                return new
                {
                    symbol = h.Symbol, description = q?.Description ?? held?.Name, type = q?.Type,
                    // last is the price per unit as shown: other per share, fixed % of par, cash 1.
                    last = manual ? (kind == HoldingKinds.Cash ? 1m : held!.Price) : h.Price, prevClose = h.PrevClose,
                    change = manual ? 0m : h.Price is { } p && h.PrevClose is { } pc ? p - pc : (decimal?)null, changePct = R(h.DayChangePercent),
                    dayChange = R(h.DayChange), value = R(h.Value), gain = R(h.Gain), gainPct = R(h.GainPercent), weight = R(h.Weight, 1),
                    shares = h.Shares, costPerShare = h.CostPerShare, costBasis = R(h.Cost),
                    acquired = held?.Acquired?.ToString("yyyy-MM-dd"), note = held?.Note,
                    kind, manual, name = held?.Name, price = manual ? held!.Price : null,
                    asOf = manual ? held!.AsOf?.ToString("yyyy-MM-dd") : null,
                    faceValue = kind == HoldingKinds.Fixed ? h.Shares : (decimal?)null,
                    maturity = held?.Maturity?.ToString("yyyy-MM-dd"), rate = held?.Rate,
                    // Cash: when its rate was set, and where the yield comes from (stated / money-market fund / assumed sweep / unknown).
                    rateAsOf = kind == HoldingKinds.Cash ? held?.RateAsOf?.ToString("yyyy-MM-dd") : null,
                    rateNote = kind == HoldingKinds.Cash ? CashRates.Classify(h.Symbol, held?.Name, held?.Rate).Label : null,
                    daysToMaturity = HoldingKinds.DaysToMaturity(held?.Maturity, DateOnly.FromDateTime(DateTime.Today)),
                    maturityNote = HoldingKinds.MaturityNote(held?.Maturity, DateOnly.FromDateTime(DateTime.Today)),
                    monitor = held?.Monitored == true, canMonitor = StocksService.CanMonitor(kind),
                    riskShare = Insights?.RiskShareOf(h.Symbol),
                    couponFrequency = kind == HoldingKinds.Fixed ? held?.CouponFrequency : null,
                    pays = kind == HoldingKinds.Fixed ? CouponFrequency.Label(CouponFrequency.Effective(held?.CouponFrequency, held?.Maturity)) : null,
                    lots = held?.Lots?.Count,
                    // The SideCar Rating (stocks / ETFs; re-rated daily after the close).
                    rating = manual ? null : Ratings?.Summary(h.Symbol) is { } rt && SideCarTasks.StockRating.Rank(rt.Rating) >= 0
                        ? new { rating = rt.Rating, score = rt.Score, why = rt.Why, previous = rt.Previous, changedOn = rt.ChangedOn?.ToString("yyyy-MM-dd"), grades = rt.Grades }
                        : null,
                };
            }),
        };
    }

    private static object AllocationJson(Allocation a) => new { cashPct = R(a.CashPercent, 1), fixedPct = R(a.FixedPercent, 1), cash = R(a.Cash), @fixed = R(a.Fixed) };

    private static object MaturityJson(Maturity m) => new
    {
        symbol = m.Symbol, name = m.Name, date = m.Date.ToString("yyyy-MM-dd"), days = m.Days, value = R(m.Value),
        note = HoldingKinds.MaturityNote(m.Date, DateOnly.FromDateTime(DateTime.Today)),
    };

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
    /// <remarks>
    /// Kinds (<c>kind</c>: stock (default) | cash | fixed | other): cash takes <c>amount</c> (or <c>value</c> / <c>shares</c>)
    /// and optionally <c>rate</c> (APY %, 0-25; null clears it) with <c>rateAsOf</c> (default today when the rate changes);
    /// fixed takes <c>faceValue</c> (or <c>shares</c>), <c>price</c> (% of par) or <c>value</c>, <c>maturity</c>, <c>rate</c>;
    /// other takes <c>shares</c> and <c>price</c> (or <c>value</c>). <c>name</c> describes them, and without a symbol the
    /// key comes from it (<see cref="HoldingKinds.KeyFor"/>). A new price or value is "as of" <c>asOf</c> or today.
    /// </remarks>
    private static (StocksService.Holding? Holding, string? Error) HoldingFrom(JsonObject b, StocksService.Holding? existing = null)
    {
        var kind = b.ContainsKey("kind") ? HoldingKinds.Normalize(Str(b, "kind")) : existing?.KindOrStock ?? HoldingKinds.Stock;
        var manual = HoldingKinds.IsManual(kind);
        string? Cut(string k, int max) => Str(b, k) is { } t ? (t.Length > max ? t[..max] : t) : null;
        var name = b.ContainsKey("name") ? Cut("name", 120) : b.ContainsKey("description") && manual ? Cut("description", 120) : existing?.Name;
        var rawSymbol = Str(b, "symbol") ?? existing?.Symbol;
        var symbol = manual ? HoldingKinds.KeyFor(kind, existing is not null && Str(b, "symbol") is null ? existing.Symbol : rawSymbol, name) : StockMath.NormalizeSymbol(rawSymbol);
        if (!StockImportReview.IsValidSymbol(symbol)) return (null, manual ? "Give it a name or a symbol" : "That symbol isn't valid");

        var value = Dec(b, "value") ?? Dec(b, "currentValue");
        var shares = kind switch
        {
            HoldingKinds.Cash => Dec(b, "amount") ?? value ?? Dec(b, "shares"),
            HoldingKinds.Fixed => Dec(b, "faceValue") ?? Dec(b, "shares"),
            _ => Dec(b, "shares"),
        } ?? existing?.Shares;
        if (shares is not > 0 || shares > 1_000_000_000m)
            return (null, kind switch { HoldingKinds.Cash => "The amount must be more than 0", HoldingKinds.Fixed => "Face value must be more than 0", _ => "Shares must be more than 0" });

        decimal? price = existing?.Price;
        var asOf = existing?.AsOf;
        var newPrice = kind switch
        {
            HoldingKinds.Fixed or HoldingKinds.Other => Dec(b, "price") ?? HoldingKinds.PriceFromValue(kind, value, shares),
            _ => null,
        };
        if (newPrice is not null) { price = newPrice; asOf = Date(b, "asOf") ?? DateOnly.FromDateTime(DateTime.Today); }
        else if (b.ContainsKey("asOf")) asOf = Date(b, "asOf") ?? asOf;
        if (!manual || kind == HoldingKinds.Cash) price = null;
        if (kind == HoldingKinds.Cash && (Dec(b, "amount") ?? value ?? Dec(b, "shares")) is not null && newPrice is null)
            asOf = Date(b, "asOf") ?? DateOnly.FromDateTime(DateTime.Today);
        if (price is < 0 or > 100_000_000m) return (null, "The price isn't valid");
        if (manual && asOf is null) asOf = DateOnly.FromDateTime(DateTime.Today);

        decimal? cost;
        if (b.ContainsKey("costPerShare") || b.ContainsKey("costBasisPerShare") || b.ContainsKey("totalCost"))
        {
            cost = Dec(b, "costPerShare") ?? Dec(b, "costBasisPerShare");
            var total = Dec(b, "totalCost");
            if (kind == HoldingKinds.Fixed) cost = StockImportReview.FixedUnitCost(total, cost, shares);
            else if (cost is null && total is { } t) cost = Math.Round(t / shares.Value, 6);
        }
        else cost = existing?.CostPerShare;
        if (kind == HoldingKinds.Cash) cost = null;
        if (cost is < 0 or > 100_000_000m) return (null, "Cost per share isn't valid");
        var note = b.ContainsKey("note") ? Str(b, "note") : existing?.Note;
        if (note is { Length: > 200 }) note = note[..200];
        var rate = b.ContainsKey("rate") ? Dec(b, "rate") : existing?.Rate;
        if (rate is < 0 or > 100) return (null, "The rate isn't valid");
        if (kind == HoldingKinds.Cash && rate is > 25) return (null, "The interest rate isn't valid (APY in percent, e.g. 4.1)");
        // A cash rate changes over time: when it was set ("as of") is kept beside it.
        var rateAsOf = kind != HoldingKinds.Cash || rate is null ? null
            : b.ContainsKey("rate") && rate != existing?.Rate ? Date(b, "rateAsOf") ?? DateOnly.FromDateTime(DateTime.Today)
            : b.ContainsKey("rateAsOf") ? Date(b, "rateAsOf") : existing?.RateAsOf ?? (b.ContainsKey("rate") ? DateOnly.FromDateTime(DateTime.Today) : null);
        var maturity = b.ContainsKey("maturity") ? Date(b, "maturity") : existing?.Maturity;
        if (kind == HoldingKinds.Fixed && (maturity is null || rate is null) && HoldingKinds.ParseTerms(name) is var terms)
        {
            maturity ??= terms.Maturity;
            rate ??= terms.Rate;
        }
        return (new StocksService.Holding
        {
            Symbol = symbol, Shares = shares.Value, CostPerShare = cost,
            Acquired = b.ContainsKey("acquired") ? Date(b, "acquired") : existing?.Acquired, Note = note,
            Kind = manual ? kind : null, Name = name, Price = price, AsOf = manual ? asOf : null,
            Maturity = kind == HoldingKinds.Fixed ? maturity : null, Rate = kind is HoldingKinds.Fixed or HoldingKinds.Cash ? rate : null, RateAsOf = rateAsOf,
            CouponFrequency = kind != HoldingKinds.Fixed ? null : b.ContainsKey("couponFrequency") ? CouponFrequency.Normalize(Str(b, "couponFrequency")) : existing?.CouponFrequency,
            Lots = existing?.Lots,
        }, null);
    }

    /// <summary>Tax lots from a row ({lots: [{acquired, shares, cost}]}), at most 200; null without any.</summary>
    private static List<TaxLot>? LotsFrom(JsonObject o)
    {
        if (o["lots"] is not JsonArray a || a.Count == 0) return null;
        var lots = a.OfType<JsonObject>().Take(200).Select(l => (Shares: Dec(l, "shares"), Cost: Dec(l, "cost"), Date: Date(l, "acquired")))
            .Where(l => l.Shares is > 0 && l.Cost is >= 0).Select(l => new TaxLot(l.Date, l.Shares!.Value, l.Cost!.Value)).ToList();
        return lots.Count > 0 ? lots : null;
    }

    private static bool PositionFiles_IsBad(string symbol) => SideCarTasks.PositionFiles.FileName(symbol) is null;

    private static string Unescape(string s)
    {
        try { return Uri.UnescapeDataString(s); } catch (UriFormatException) { return s; }
    }

    /// <summary>Rows for review: symbols checked against Tradier (quotes only) when the kiosk has a token.</summary>
    private async Task<object> ReviewJson(string format, IReadOnlyList<ImportedHolding> rows, IReadOnlyList<string> warnings, CancellationToken ct)
    {
        var (reviewed, isChecked, problem) = await ReviewRows(rows, ct);
        return ReviewBody(format, reviewed, problem is null ? warnings : warnings.Append(problem).ToList(), isChecked);
    }

    private async Task<(IReadOnlyList<ReviewedHolding> Rows, bool Checked, string? Problem)> ReviewRows(IReadOnlyList<ImportedHolding> rows, CancellationToken ct)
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
        return (StockImportReview.Review(rows, known, s.HasToken), known is not null, checkProblem);
    }

    private static object ReviewBody(string format, IReadOnlyList<ReviewedHolding> reviewed, IReadOnlyList<string> warnings, bool isChecked, object? pictures = null) => new
    {
        ok = true, format, warnings, @checked = isChecked,
        rows = reviewed.Select(r => new
        {
            symbol = r.Symbol, description = r.Description, shares = r.Shares, costPerShare = r.CostPerShare, totalCost = r.TotalCost,
            isCash = r.IsCash, account = r.Account, known = r.Known, include = r.Include, flag = r.Flag, picture = r.Picture,
            kind = r.Kind, price = r.Price, value = R(r.Value), maturity = r.Maturity?.ToString("yyyy-MM-dd"), rate = r.Rate,
            acquired = r.Acquired?.ToString("yyyy-MM-dd"), lots = r.Lots?.Select(l => new { acquired = l.Acquired?.ToString("yyyy-MM-dd"), shares = l.Shares, cost = l.Cost }),
        }),
        pictures,
    };

    /// <summary>A review row the device sends back (its current, possibly edited review) to merge more pictures into.</summary>
    private static ReviewedHolding? ReviewedFrom(JsonNode? n)
    {
        if (n is not JsonObject o) return null;
        bool? B(string k) => o[k] is JsonValue v && v.TryGetValue<bool>(out var x) ? x : null;
        var picture = o["picture"] is JsonValue pv && pv.TryGetValue<int>(out var pi) && pi is >= 0 and <= 1000 ? pi : 0;
        var sym = StockMath.NormalizeSymbol(Str(o, "symbol"));
        if (sym.Length > 15) sym = sym[..15];
        string? Cut(string k, int max) => Str(o, k) is { } t ? (t.Length > max ? t[..max] : t) : null;
        var kind = Str(o, "kind") is { } k ? HoldingKinds.Normalize(k) : (B("isCash") ?? false) ? HoldingKinds.Cash : HoldingKinds.Stock;
        return new ReviewedHolding(sym, Cut("description", 200), Dec(o, "shares"), Dec(o, "costPerShare"), Dec(o, "totalCost"),
            kind == HoldingKinds.Cash, Cut("account", 100), B("known"), B("include") ?? false, Cut("flag", 120), picture,
            kind, Dec(o, "price"), Dec(o, "value"), Date(o, "maturity"), Dec(o, "rate"), Date(o, "acquired"), LotsFrom(o));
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

        // Key stats for a holding page (market cap, P/E, yield, beta, sector, next earnings / ex-dividend, 52-week range).
        app.MapGet("/api/stocks/stats/{symbol}", async (string symbol) =>
        {
            if (Stocks is null || Insights is not { } ins) return Refuse("Stocks is turned off on the kiosk", 404);
            symbol = StockMath.NormalizeSymbol(Unescape(symbol));
            if (!StockImportReview.IsValidSymbol(symbol)) return Refuse("That symbol isn't valid");
            return Results.Json(await ins.StatsAsync(symbol));
        });

        // Refresh insights: rewrite Today's story now (rate-limited, within stocks.insightsDailyTurns). Live only.
        app.MapPost("/api/stocks/insights/refresh", () =>
        {
            if (Stocks is null || Insights is not { } ins) return Refuse("Stocks is turned off on the kiosk", 404);
            return ins.RequestRefresh() is { } why ? Refuse(why, 409) : Results.Json(new { ok = true });
        });

        // A concern: dismiss (hidden 30 days unless its numbers change materially; outbox, an already-dismissed one is ok)
        // or send to Workstream (one record_decision, never resent for the same numbers; live). Neither touches an account.
        app.MapPost("/api/stocks/insights/concerns/{id}/dismiss", (string id) =>
        {
            if (Stocks is null || Insights is not { } ins) return Refuse("Stocks is turned off on the kiosk", 404);
            id = Unescape(id);
            return ins.DismissConcern(id) is { } why ? Refuse(why, 404) : Results.Json(new { ok = true });
        });

        app.MapPost("/api/stocks/insights/concerns/{id}/send", async (string id) =>
        {
            if (Stocks is null || Insights is not { } ins) return Refuse("Stocks is turned off on the kiosk", 404);
            id = Unescape(id);
            var r = await ins.SendConcernAsync(id);
            if (r.Error is { } why) return Refuse(why, why.Contains("no longer shown") || why.Contains("isn't a concern") ? 404 : 409);
            return Results.Json(new { ok = true, alreadySent = r.AlreadySent, uncertain = r.Uncertain, sentAt = r.SentAt });
        });

        // Chart points: 1d (5-minute, latest session), 1m, 6m, ytd and 1y (daily), 5y (weekly). Cached on the kiosk.
        app.MapGet("/api/stocks/chart/{symbol}", async (string symbol, string? range, CancellationToken ct) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            symbol = StockMath.NormalizeSymbol(Unescape(symbol));
            if (!StockImportReview.IsValidSymbol(symbol)) return Refuse("That symbol isn't valid");
            var r = (range ?? "1m").ToUpperInvariant();
            if (r is not ("1D" or "1M" or "6M" or "YTD" or "1Y" or "5Y")) return Refuse("range must be 1d, 1m, 6m, ytd, 1y or 5y");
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
            if (!h.IsManual)
                try
                {
                    if (await s.CheckSymbolsAsync([h.Symbol], ct) is { } q && !q.ContainsKey(h.Symbol))
                        return Refuse($"{h.Symbol} doesn't quote on Tradier. Add it as Other with a price per share (mutual funds aren't covered).");
                }
                catch (Tradier.TradierException) { /* can't check now: keep it, it shows as unpriced */ }
            s.AddHoldings(id, [h]);
            if (MonitorFlag(b) is { } mon) s.SetMonitor(id, h.Symbol, mon);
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
            if (MonitorFlag(b) is { } mon && s.SetMonitor(id, h.Symbol, mon) is { } why) return Refuse(why);
            return Results.Json(new { ok = true, symbol = h.Symbol });
        });

        app.MapPost("/api/stocks/portfolios/{id}/holdings/{symbol}/delete", (string id, string symbol) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            s.RemoveHolding(id, StockMath.NormalizeSymbol(Unescape(symbol))); // already gone is fine
            return Results.Json(new { ok = true });
        });

        // Save reviewed import rows: {rows: [{symbol, shares, costPerShare?, totalCost?, acquired?, note?, kind?, name?, price?,
        // value?, faceValue?, amount?, maturity?, rate?, asOf?}], name?, mode?: "add" | "replace"}.
        // id "new" (or an unknown device-made id) creates the portfolio first, named `name`.
        app.MapPost("/api/stocks/portfolios/{id}/holdings/bulk", async (string id, HttpRequest req) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            if (b["rows"] is not JsonArray rows || rows.Count == 0) return Refuse("No rows to save");
            if (rows.Count > 500) return Refuse("That's more than 500 rows");
            // mode "basis" ("Update cost basis only"): sets cost basis / acquired / lots on holdings already in the
            // portfolio (matched like replace mode); never changes shares, never adds or removes holdings.
            if (string.Equals(Str(b, "mode"), "basis", StringComparison.OrdinalIgnoreCase))
            {
                if (s.Find(id) is null) return Refuse("That portfolio doesn't exist", 404);
                var basisRows = rows.OfType<JsonObject>().Where(o => o["include"] is not JsonValue iv || !iv.TryGetValue<bool>(out var inc) || inc)
                    .Select(o => new StocksService.BasisRow(Str(o, "symbol") ?? "", Str(o, "kind"), Str(o, "name") ?? Str(o, "description"),
                        Dec(o, "shares") ?? Dec(o, "faceValue"), Date(o, "maturity"), Dec(o, "totalCost"), Dec(o, "costPerShare") ?? Dec(o, "costBasisPerShare"), Date(o, "acquired"), LotsFrom(o)))
                    .ToList();
                var outcome = s.UpdateBasis(id, basisRows);
                return Results.Json(new { ok = true, id, updated = outcome.Updated, unchanged = outcome.Unchanged, notHeld = outcome.NotHeld, saved = outcome.Updated });
            }
            var holdings = new List<StocksService.Holding>();
            var skipped = new List<string>();
            var monitorFlags = new List<(string Symbol, bool On)>();
            foreach (var row in rows)
            {
                if (row is not JsonObject o) continue;
                var (h, error) = HoldingFrom(o);
                if (h is null) { skipped.Add($"{Str(o, "symbol") ?? "?"}: {error}"); continue; }
                if (LotsFrom(o) is { } lots) h.Lots = lots;
                holdings.Add(h);
                if (MonitorFlag(o) is { } mon) monitorFlags.Add((h.Symbol, mon));
            }
            if (holdings.Count == 0) return Refuse("Nothing to save: every row needs a symbol and shares");
            if (s.Find(id) is null)
            {
                if (id != "new" && !StocksService.IsValidPortfolioId(id)) return Refuse("That portfolio doesn't exist", 404);
                id = s.AddPortfolio(Str(b, "name") ?? "Imported", id == "new" ? null : id).Id;
            }
            // mode "replace": a holding already in the portfolio is updated to the imported amount (re-importing the same
            // account doesn't double it; cash / CDs keyed differently, CUSIP vs a name hash, still match); "add" (the
            // default, older clients) adds the shares. remove: held symbols the import left out that you ticked to remove
            // ("Not in this import"), replace mode only.
            var replace = string.Equals(Str(b, "mode"), "replace", StringComparison.OrdinalIgnoreCase);
            var remove = replace && b["remove"] is JsonArray ra
                ? ra.Take(500).Select(n => n is JsonValue v && v.TryGetValue<string>(out var x) ? StockMath.NormalizeSymbol(Unescape(x)) : "").Where(StockImportReview.IsValidSymbol).ToList()
                : [];
            s.ImportHoldings(id, holdings, replace, remove);
            foreach (var (sym, on) in monitorFlags) s.SetMonitor(id, sym, on);
            return Results.Json(new { ok = true, id, saved = holdings.Count, skipped, removed = remove.Count });
        });

        // Before a replace-mode save: the holdings of the portfolio this import leaves out ({rows} as for holdings/bulk),
        // for the review's "Not in this import: X, Y — remove?" (unticked by default). Read-only, live only.
        app.MapPost("/api/stocks/portfolios/{id}/import/missing", async (string id, HttpRequest req) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            if (s.Find(id) is null) return Results.Json(new { ok = true, missing = Array.Empty<object>() }); // a new portfolio: nothing held
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            if (b["rows"] is not JsonArray rows) return Refuse("No rows");
            var holdings = rows.Take(500).OfType<JsonObject>().Select(o => HoldingFrom(o).Holding).OfType<StocksService.Holding>().ToList();
            var snap = s.Snapshot();
            var figures = snap.Portfolios.FirstOrDefault(v => v.Portfolio.Id == id)?.Figures.Holdings ?? [];
            return Results.Json(new
            {
                ok = true,
                missing = s.NotInImport(id, holdings).Select(h => new
                {
                    symbol = h.Symbol, name = h.Name ?? snap.Quotes.GetValueOrDefault(h.Symbol)?.Description, kind = h.KindOrStock, shares = h.Shares,
                    value = R(figures.FirstOrDefault(f => f.Symbol == h.Symbol)?.Value),
                }),
            });
        });

        // ---- Position monitoring ----

        // Monitor on / off for one holding: {monitor: true | false}. Stocks, ETFs and CDs / bonds only.
        app.MapPost("/api/stocks/portfolios/{id}/holdings/{symbol}/monitor", async (string id, string symbol, HttpRequest req) =>
        {
            if (Stocks is not { } s) return Refuse("Stocks is turned off on the kiosk", 404);
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            if (MonitorFlag(b) is not { } on) return Refuse("Send {monitor: true} or {monitor: false}");
            symbol = StockMath.NormalizeSymbol(Unescape(symbol));
            if (s.Find(id) is null) return Refuse("That portfolio doesn't exist", 404);
            return s.SetMonitor(id, symbol, on) is { } why ? Refuse(why) : Results.Json(new { ok = true, symbol, monitor = on });
        });

        // A monitored symbol's position file (thesis, what matters, key dates, sensitivity, the user's notes, log) plus
        // the monitor's recent runs on it. No dollar amounts are ever in it.
        app.MapGet("/api/stocks/position/{symbol}", (string symbol) =>
        {
            if (Stocks is not { } s || PositionFiles is not { } files) return Refuse("Stocks is turned off on the kiosk", 404);
            symbol = StockMath.NormalizeSymbol(Unescape(symbol));
            if (PositionFiles_IsBad(symbol)) return Refuse("That symbol isn't valid");
            var json = System.Text.Json.JsonSerializer.SerializeToNode(PositionFileStore.ToJson(files.Get(symbol), symbol, s.IsMonitored(symbol))) as JsonObject ?? [];
            json["runs"] = System.Text.Json.JsonSerializer.SerializeToNode((Monitor?.RunsFor(symbol) ?? []).Select(r => new
            {
                at = r.At, kind = r.Kind, result = r.Result, card = r.Card, title = r.Title,
            }));
            json["monitorRunning"] = Monitor?.Enabled == true;
            return Results.Json(json);
        });

        // The user's correction to a position file ("I hold WES for the distribution"): {text, device?}. The agent must
        // respect these and can't remove them.
        app.MapPost("/api/stocks/position/{symbol}/note", async (string symbol, HttpRequest req) =>
        {
            if (Stocks is not { } s || PositionFiles is not { } files) return Refuse("Stocks is turned off on the kiosk", 404);
            symbol = StockMath.NormalizeSymbol(Unescape(symbol));
            if (PositionFiles_IsBad(symbol)) return Refuse("That symbol isn't valid");
            if (!s.IsMonitored(symbol)) return Refuse("Turn Monitor on for this holding first");
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            if (Str(b, "text") is not { } text) return Refuse("Write the note first");
            var device = (Str(b, "device") ?? req.Headers["X-SideCar-Device"].ToString()) is { Length: > 0 } d && d is "phone" or "desk" or "kiosk" ? d : "device";
            files.Edit(symbol, f => SideCarTasks.PositionFiles.AddUserNote(f, text, device, DateTime.Now));
            return Results.Json(new { ok = true });
        });

        // Budget, queue and the last runs (no content).
        app.MapGet("/api/stocks/monitor", () => Monitor is { } m ? Results.Json(m.Status()) : Results.Json(new { enabled = false }));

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
            // ?basis=1: a cost-basis / lot-detail export for "Update cost basis only".
            var result = req.Query["basis"] == "1" ? HoldingsCsv.ParseBasis(text) : HoldingsCsv.Parse(text);
            return Results.Json(await ReviewJson(result.Format, result.Rows, result.Warnings, ct));
        });

        // Screenshots already uploaded to /api/attachments: {attachment} (one, the original form) or {attachments: [..]} (up to
        // 10, read one at a time by the kiosk's Vision with the kiosk page's prompt). `existing` is the device's current
        // review (rows as shown, possibly edited, each with its `picture`); the new pictures are merged into it by
        // StockImportReview (repeats from overlapping screenshots dropped, the same symbol with different shares kept and
        // flagged), numbered from `firstPicture` (default: one after the highest picture in `existing`). Phone and desk
        // send one picture per request so they can show "Reading picture 2 of 4"; each answer is the whole merged review
        // plus `pictures: [{attachment, picture, read, added, duplicates, error?}]`, so one bad picture doesn't fail the rest.
        app.MapPost("/api/stocks/import/image", async (HttpRequest req, CancellationToken ct) =>
        {
            if (Stocks is null) return Refuse("Stocks is turned off on the kiosk", 404);
            var (b, err) = await ReadBody(req);
            if (b is null) return err!;
            var legacy = b["attachments"] is null;
            var ids = legacy
                ? [Str(b, "attachment") ?? ""]
                : (b["attachments"] as JsonArray ?? []).Select(n => n is JsonValue v && v.TryGetValue<string>(out var x) ? x.Trim() : "").ToList();
            if (ids.Count == 0) return Refuse("No pictures to read");
            if (ids.Count > 10) return Refuse("That's more than 10 pictures; send them in smaller groups");
            if (ids.Any(id => !Attachments.IsValidId(id))) return Refuse("Not an attachment id");
            if (legacy && Attachments.Load(ids[0]) is null) return Refuse("That picture isn't on the kiosk any more; send it again", 404);
            if (StocksVision?.Invoke() is not { } vision) return Refuse("Reading screenshots needs the assistant set up on the kiosk", 503);

            IReadOnlyList<ReviewedHolding> merged = b["existing"] is JsonArray ex
                ? ex.Take(500).Select(ReviewedFrom).OfType<ReviewedHolding>().ToList()
                : [];
            var picture = b["firstPicture"] is JsonValue fv && fv.TryGetValue<int>(out var fp) && fp is >= 1 and <= 1000
                ? fp : merged.Select(r => r.Picture).DefaultIfEmpty(0).Max() + 1;
            var warnings = new List<string>();
            var results = new List<object>();
            var isChecked = merged.Count == 0 || merged.Any(r => r.Known is not null);
            string? firstError = null;
            var multi = !legacy || merged.Count > 0;
            foreach (var id in ids)
            {
                var label = multi ? $"Picture {picture}" : "The picture";
                string? error = null;
                IReadOnlyList<ReviewedHolding> read = [];
                if (Attachments.Load(id) is not { } image) error = "it isn't on the kiosk any more; send it again";
                else
                {
                    try
                    {
                        var reply = await vision.PromptAsync(image.Data, image.Mime, StocksService.ScreenshotPrompt, ct);
                        var (rows, chk, problem) = await ReviewRows(HoldingsCsv.ParseScreenshotReply(reply), ct);
                        read = rows;
                        if (rows.Count > 0) isChecked = merged.Count == 0 ? chk : isChecked && chk;
                        if (problem is not null && !warnings.Contains(problem)) warnings.Add(problem);
                        if (rows.Count == 0) warnings.Add(multi ? $"{label}: no holdings could be read. Try a sharper or tighter screenshot."
                            : "No holdings could be read from the picture. Try a sharper or tighter screenshot.");
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception e) when (e is InvalidOperationException or HttpRequestException or TaskCanceledException or Azure.Identity.AuthenticationFailedException)
                    {
                        error = e.Message;
                    }
                }
                if (error is not null)
                {
                    firstError ??= error;
                    warnings.Add($"{label} couldn't be read: {error}");
                    results.Add(new { attachment = id, picture, read = 0, added = 0, duplicates = 0, error });
                }
                else
                {
                    var before = merged.Count;
                    merged = StockImportReview.MergePicture(merged, read, multi ? picture : 0, out var dups);
                    results.Add(new { attachment = id, picture, read = read.Count, added = merged.Count - before, duplicates = dups, error = (string?)null });
                }
                picture++;
            }
            // The original single-picture form keeps its old answer: a picture that couldn't be read is a refusal.
            if (legacy && firstError is not null) return Refuse($"Couldn't read the screenshot: {firstError}", 502);
            var pictureCount = merged.Select(r => r.Picture).Where(p => p > 0).Distinct().Count();
            return Results.Json(ReviewBody(pictureCount > 1 ? $"Screenshots ({pictureCount})" : "Screenshot", merged, warnings, isChecked, results));
        });
    }
}
