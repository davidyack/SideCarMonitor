using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// The agent's stock and filing tools, answered by the kiosk (the agent never gets the Tradier token, and every
/// Tradier call still goes through <see cref="Tradier"/> / <see cref="TradierPolicy"/>: market data only). All
/// read-only and allowed in background turns, except position_file_update (monitor turns and the user's own chats).
/// Privacy: nothing here hands the agent an account total (or any dollar amount): positions come as shares, cost and price per share,
/// gain %, and weights; CD / bond face values and cash amounts are left out (their weight is given instead).
/// </summary>
public sealed class StockTools
{
    public static readonly string[] Names =
    [
        "stocks_positions", "stocks_quote", "stocks_history", "stocks_options_summary", "stocks_fundamentals",
        "sec_filings", "sec_filing_text", "position_file_get", "position_file_update", "stocks_scenarios", "stocks_risk",
        "stocks_pitches", "stocks_options_ideas",
    ];

    /// <summary>The drill-downs (stocks_scenarios) and insights (stocks_risk), set once stocks start.</summary>
    public Func<StocksDrilldowns?>? Drilldowns { get; set; }
    public Func<StocksInsights?>? Insights { get; set; }
    /// <summary>The weekly pitch and options ideas (stocks_pitches / stocks_options_ideas).</summary>
    public Func<WeeklyPitch?>? Pitches { get; set; }
    public Func<OptionsIdeas?>? OptionIdeas { get; set; }

    private static readonly string OptionsHistoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "options-history.json");

    private readonly StocksService _stocks;
    private readonly SecEdgar _sec;
    private readonly PositionFileStore _files;
    private readonly Lock _optLock = new();

    public StockTools(StocksService stocks, SecEdgar sec, PositionFileStore files)
    {
        _stocks = stocks;
        _sec = sec;
        _files = files;
    }

    public static bool Handles(string name) => Names.Contains(name);

    private static string? S(JsonObject a, string k) => a[k] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
    private static bool B(JsonObject a, string k) => a[k] is JsonValue v && (v.TryGetValue<bool>(out var b) ? b : v.TryGetValue<string>(out var s) && s.Equals("true", StringComparison.OrdinalIgnoreCase));
    private static int I(JsonObject a, string k, int fallback) => a[k] is JsonValue v && (v.TryGetValue<int>(out var i) || (v.TryGetValue<double>(out var d) && (i = (int)d) == i) || (v.TryGetValue<string>(out var s) && int.TryParse(s, out i))) ? i : fallback;
    private static decimal? R(decimal? d, int places = 2) => d is { } v ? Math.Round(v, places) : null;

    /// <summary>Whether a turn may change position files: the position monitor's own turns, or the user's chats.</summary>
    public static bool MayWrite(string turn, string? userText) =>
        turn.StartsWith(PositionMonitor.TurnPrefix, StringComparison.Ordinal) || (userText is not null && !AgentHost.IsBackgroundTurn(turn));

    /// <param name="userText">What the user said in this turn (null for background turns).</param>
    public async Task<object?> HandleAsync(AgentHost.ToolCall call, string? userText)
    {
        var a = call.Args as JsonObject ?? [];
        try
        {
            return call.Name switch
            {
                "stocks_positions" => Positions(B(a, "monitored_only") || B(a, "monitoredOnly")),
                "stocks_quote" => await QuoteAsync(S(a, "symbols") ?? S(a, "symbol") ?? (a["symbols"] is JsonArray arr ? string.Join(',', arr.Select(n => n?.ToString())) : "")),
                "stocks_history" => await HistoryAsync(S(a, "symbol") ?? "", (S(a, "range") ?? "3m").ToLowerInvariant()),
                "stocks_options_summary" => await OptionsAsync(S(a, "symbol") ?? ""),
                "stocks_fundamentals" => await FundamentalsAsync(S(a, "symbol") ?? ""),
                "sec_filings" => await FilingsAsync(S(a, "symbol") ?? "", S(a, "types"), S(a, "since")),
                "sec_filing_text" => await _sec.FilingTextAsync(S(a, "url_or_accession") ?? S(a, "url") ?? S(a, "accession") ?? "", S(a, "section")?.ToLowerInvariant(),
                    Math.Max(0, I(a, "offset", 0)), S(a, "symbol")),
                "position_file_get" => FileGet(S(a, "symbol") ?? ""),
                "position_file_update" => FileUpdate(call.Turn, userText, a),
                "stocks_scenarios" => Drilldowns?.Invoke() is { } d ? await d.ScenariosForAgentAsync(S(a, "symbol") ?? "") : new { error = "Scenarios aren't available on the kiosk." },
                "stocks_risk" => RiskSummary(),
                "stocks_pitches" => Pitches?.Invoke() is { } wp ? ForAgent(wp.ToJson(12), "Weekly stock pitches. No account totals: sizes are % of the account, amounts are per position. The user decides; SideCar never trades.") : new { error = "Weekly pitches aren't running on the kiosk." },
                "stocks_options_ideas" => OptionIdeas?.Invoke() is { } oi ? ForAgent(oi.ToJson(12), "Weekly options ideas. Per-position amounts and collateral only; never account totals. The user places orders; SideCar never trades.") : new { error = "Options ideas aren't running on the kiosk." },
                _ => new { error = $"Unknown stocks tool '{call.Name}'." },
            };
        }
        catch (Tradier.TradierException ex) { return new { error = ex.Message }; }
        catch (SecEdgar.SecException ex) { return new { error = ex.Message }; }
        catch (ArgumentException ex) { return new { error = ex.Message }; }
        // One bad answer (a dropped connection, broken JSON, a timeout) is an error for this call, not a crash.
        catch (Exception ex) when (ex is IOException or JsonException or HttpRequestException or TaskCanceledException
                                       or InvalidOperationException or FormatException)
        {
            return new { error = $"That lookup failed ({ex.GetType().Name}); try again later or use another source." };
        }
    }

    private static JsonObject ForAgent(JsonObject o, string note) { o["note"] = note; return o; }

    // ---- stocks_risk ----

    /// <summary>Risk position by position (percentages only, never totals).</summary>
    private object RiskSummary()
    {
        if (Insights?.Invoke()?.Build().Risk is not { } r || r.Vol <= 0) return new { error = "Not enough price history to measure risk yet." };
        return new
        {
            note = "Percentages only. Reason with both lenses: the stock/bond % treats every stock alike; risk share shows what each position really contributes.",
            volatilityPct = r.Vol, targetBand = new { low = r.Target.Low, high = r.Target.High, source = r.Target.Source, label = r.Target.Label }, r.Beta,
            equityEquivalentPct = r.EquityEquivalentPct, nominalStockPct = r.NominalStockPct, var95Pct = r.Var95, cvar95Pct = r.Cvar95,
            diversificationRatio = r.Diversification, effectiveBets = r.EffectiveBets, lens = r.Lens,
            positions = r.Top.Select(p => new { p.Symbol, weightPct = p.Weight, riskSharePct = p.RiskShare, volPct = p.Vol, p.Beta, equityEquivalentPct = p.EquityEquivalent, marginal = p.Marginal, downsideDevPct = p.DownsideDev, maxDrawdownPct = p.MaxDrawdown, proxy = p.ProxyFor }),
            assetClasses = r.Groups, clusters = r.Clusters, excluded = r.Excluded, method = $"{r.Observations} daily returns, Ledoit-Wolf shrinkage {r.Shrinkage:0.00}",
        };
    }

    // ---- stocks_positions ----

    public object Positions(bool monitoredOnly)
    {
        var snap = _stocks.Snapshot();
        var totalWeights = snap.Total.Holdings.ToDictionary(h => h.Symbol, h => h.Weight, StringComparer.OrdinalIgnoreCase);
        var today = DateOnly.FromDateTime(DateTime.Today);
        return new
        {
            note = "No account totals by design: weights are % of the portfolio and of everything. Never state or work out the account's or a portfolio's total value; gains / losses and today's change in $ are fine.",
            asOf = snap.AsOf?.ToString("yyyy-MM-dd HH:mm"), market = snap.Clock?.Description,
            allocation = new { cashPct = R(snap.Allocation.CashPercent, 1), fixedIncomePct = R(snap.Allocation.FixedPercent, 1) },
            concentration = snap.Concentration.Select(c => new { portfolio = c.Portfolio ?? "all portfolios", symbol = c.Symbol, weightPct = R(c.Weight, 1) }),
            portfolios = snap.Portfolios.Select(v => new
            {
                name = v.Portfolio.Name,
                dayChangePct = R(v.Figures.DayChangePercent), gainPct = R(v.Figures.GainPercent),
                cashPct = R(v.Allocation.CashPercent, 1), fixedIncomePct = R(v.Allocation.FixedPercent, 1),
                holdings = v.Portfolio.Holdings.Where(h => !monitoredOnly || h.Monitored).Select(h =>
                {
                    var f = v.Figures.Holdings.FirstOrDefault(x => x.Symbol == h.Symbol);
                    var kind = h.KindOrStock;
                    var q = h.IsManual ? null : snap.Quotes.GetValueOrDefault(h.Symbol);
                    return new
                    {
                        symbol = h.Symbol, name = q?.Description ?? h.Name, kind, monitored = h.Monitored,
                        shares = kind == HoldingKinds.Stock || kind == HoldingKinds.Other ? h.Shares : (decimal?)null,
                        costPerShare = kind == HoldingKinds.Stock || kind == HoldingKinds.Other ? R(h.CostPerShare, 4) : null,
                        price = kind == HoldingKinds.Cash ? null : R(f?.Price, 4),
                        priceNote = kind == HoldingKinds.Fixed ? "% of par" : null,
                        dayChangePct = R(f?.DayChangePercent), gainPct = R(f?.GainPercent),
                        weightPct = R(f?.Weight, 2), weightOfAllPct = R(totalWeights.GetValueOrDefault(h.Symbol), 2),
                        rate = h.Rate, maturity = h.Maturity?.ToString("yyyy-MM-dd"),
                        // Cash: its interest rate as known ("0.01% stated", "0.5% assumed" for a sweep, "money-market fund",
                        // or "rate unknown": never assume it earns nothing and never invent a rate).
                        interest = kind == HoldingKinds.Cash ? CashRates.Classify(h.Symbol, h.Name, h.Rate).Label : null,
                        rateAsOf = kind == HoldingKinds.Cash ? h.RateAsOf?.ToString("yyyy-MM-dd") : null,
                        daysToMaturity = HoldingKinds.DaysToMaturity(h.Maturity, today),
                        acquired = h.Acquired?.ToString("yyyy-MM-dd"),
                        hasPositionFile = h.Monitored && _files.Get(h.Symbol) is not null,
                    };
                }),
            }).Where(p => p.holdings.Any()),
        };
    }

    // ---- stocks_quote ----

    private async Task<object> QuoteAsync(string symbolsText)
    {
        var symbols = symbolsText.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).Select(StockMath.NormalizeSymbol)
            .Where(StockImportReview.IsValidSymbol).Distinct().Take(20).ToList();
        if (symbols.Count == 0) return new { error = "Pass one or more symbols, e.g. LMT,NOC." };
        var quotes = new Dictionary<string, Tradier.Quote>(StringComparer.OrdinalIgnoreCase);
        var freshCache = (_stocks.Snapshot().AsOf ?? DateTime.MinValue) > DateTime.Now.AddMinutes(-20);
        foreach (var s in symbols) if (freshCache && _stocks.Quote(s) is { } q) quotes[s] = q;
        var missing = symbols.Where(s => !quotes.ContainsKey(s)).ToList();
        if (missing.Count > 0 && await _stocks.CheckSymbolsAsync(missing) is { } fresh)
            foreach (var (k, v) in fresh) quotes[k] = v;
        var list = new List<object>();
        foreach (var s in symbols)
        {
            if (!quotes.TryGetValue(s, out var q)) { list.Add(new { symbol = s, error = "doesn't quote on Tradier" }); continue; }
            IReadOnlyList<DailyBar> bars = [];
            try { bars = await _stocks.EnsureDailyBarsAsync(s); } catch (Tradier.TradierException) { }
            var past = bars.Where(b => b.Date < DateOnly.FromDateTime(DateTime.Today)).ToList();
            var sigma = MonitorSignals.Volatility(past.Select(b => b.Close).ToList());
            var atr = MonitorSignals.Atr(past);
            var z = sigma is { } sd && q.Last is > 0 && q.PrevClose is > 0 ? Math.Log((double)(q.Last.Value / q.PrevClose.Value)) / sd : (double?)null;
            list.Add(new
            {
                symbol = q.Symbol, name = q.Description, type = q.Type, last = q.Last, change = q.Change, changePct = R(q.ChangePercent),
                prevClose = q.PrevClose, open = q.Open, high = q.High, low = q.Low, volume = q.Volume, averageVolume = q.AverageVolume,
                week52High = q.Week52High, week52Low = q.Week52Low, tradeTime = q.TradeTime?.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                ownHistory = new
                {
                    dailyVolatilityPct = sigma is { } s1 ? Math.Round(s1 * 100, 2) : (double?)null,
                    todayInSigma = z is { } zz ? Math.Round(zz, 2) : (double?)null,
                    atr14 = atr is { } at ? Math.Round(at, 2) : (double?)null,
                    avgVolume20 = MonitorSignals.AverageVolume(past) is { } av ? Math.Round(av) : (double?)null,
                },
            });
        }
        return new { market = _stocks.Clock.Clock?.Description, quotes = list };
    }

    // ---- stocks_history ----

    private async Task<object> HistoryAsync(string symbol, string range)
    {
        symbol = StockMath.NormalizeSymbol(symbol);
        if (!StockImportReview.IsValidSymbol(symbol)) return new { error = "That symbol isn't valid." };
        if (range is not ("1m" or "3m" or "6m" or "1y" or "5y")) range = "3m";
        var bars = await _stocks.BarsAsync(symbol, range);
        if (bars.Count == 0) return new { symbol, range, error = "No history (it may not quote on Tradier)." };
        // Keep the answer small: at most ~130 bars (every n-th, always the last).
        var step = Math.Max(1, (int)Math.Ceiling(bars.Count / 130.0));
        var picked = bars.Where((_, i) => i % step == 0 || i == bars.Count - 1).ToList();
        var closes = bars.Select(b => b.Close).ToList();
        var sigma = range == "5y" ? null : MonitorSignals.Volatility(closes);
        return new
        {
            symbol, range, interval = range == "5y" ? "weekly" : "daily", bars = bars.Count, sampledEvery = step,
            first = bars[0].Date.ToString("yyyy-MM-dd"), last = bars[^1].Date.ToString("yyyy-MM-dd"),
            changePct = R(StockMath.PercentChange(bars[0].Close, bars[^1].Close)),
            high = bars.Max(b => b.High), low = bars.Min(b => b.Low),
            dailyVolatilityPct = sigma is { } s ? Math.Round(s * 100, 2) : (double?)null,
            points = picked.Select(b => new { d = b.Date.ToString("yyyy-MM-dd"), o = b.Open, h = b.High, l = b.Low, c = b.Close, v = b.Volume }),
        };
    }

    // ---- stocks_options_summary ----

    private async Task<object> OptionsAsync(string symbol)
    {
        symbol = StockMath.NormalizeSymbol(symbol);
        if (!StockImportReview.IsValidSymbol(symbol)) return new { error = "That symbol isn't valid." };
        var c = _stocks.Client;
        if (!c.HasToken) return new { error = "The kiosk has no Tradier token." };
        var today = DateOnly.FromDateTime(DateTime.Today);
        var exps = (await c.OptionExpirationsAsync(symbol)).Where(d => d >= today).ToList();
        if (exps.Count == 0) return new { symbol, error = "No listed options." };
        // The nearest three expirations within ~45 days (at least the first), where most of the flow is.
        var picked = exps.Where(d => d.DayNumber - today.DayNumber <= 45).Take(3).ToList();
        if (picked.Count == 0) picked = [exps[0]];
        var contracts = new List<OptionContract>();
        foreach (var e in picked) contracts.AddRange(await c.OptionChainAsync(symbol, e));
        var history = LoadOptionsHistory(symbol);
        var sum = OptionsMath.Summarize(contracts, history, today);
        // Remember today's totals (during or after the session) so later summaries compare with the symbol's own days.
        if (_stocks.Clock.Clock is { } clk && (clk.IsOpen || clk.State == "postmarket" || clk.State == "closed") && sum.CallVolume + sum.PutVolume > 0)
            SaveOptionsHistory(symbol, OptionsMath.Remember(history, new OptionsDay(today, sum.CallVolume, sum.PutVolume, sum.CallOi, sum.PutOi)));
        var last = _stocks.Quote(symbol)?.Last;
        return new
        {
            symbol, lastPrice = last, expirations = sum.Expirations.Select(d => d.ToString("yyyy-MM-dd")), contracts = sum.Contracts,
            callVolume = sum.CallVolume, putVolume = sum.PutVolume, callOpenInterest = sum.CallOi, putOpenInterest = sum.PutOi,
            putCallVolumeRatio = sum.PutCallVolume, putCallOpenInterestRatio = sum.PutCallOi,
            volumeVsOwnAverage = sum.VolumeVsAverage, putCallVsOwnAverage = sum.PutCallVsAverage, averageOfDays = sum.AverageDays,
            unusual = sum.Unusual.Select(u => new
            {
                u.Type, u.Strike, expiration = u.Expiration.ToString("yyyy-MM-dd"), u.Volume, openInterest = u.OpenInterest,
                volumeToOpenInterest = u.VolumeToOi, shareOfVolume = u.ShareOfVolume,
                moneyness = last is { } lp && lp > 0 ? $"{(u.Strike / lp - 1) * 100:+0.0;-0.0}% from the price" : null,
            }),
            note = sum.AverageDays < 3 ? "No baseline yet: the comparison with its own average starts after a few days of summaries." : null,
        };
    }

    private List<OptionsDay> LoadOptionsHistory(string symbol)
    {
        lock (_optLock)
        {
            try
            {
                if (!File.Exists(OptionsHistoryPath)) return [];
                var all = JsonSerializer.Deserialize<Dictionary<string, List<OptionsDay>>>(File.ReadAllText(OptionsHistoryPath));
                return all?.GetValueOrDefault(symbol) ?? [];
            }
            catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException) { return []; }
        }
    }

    private void SaveOptionsHistory(string symbol, List<OptionsDay> days)
    {
        lock (_optLock)
        {
            try
            {
                Dictionary<string, List<OptionsDay>> all = [];
                if (File.Exists(OptionsHistoryPath))
                    all = JsonSerializer.Deserialize<Dictionary<string, List<OptionsDay>>>(File.ReadAllText(OptionsHistoryPath)) ?? [];
                all[symbol] = days;
                Directory.CreateDirectory(Path.GetDirectoryName(OptionsHistoryPath)!);
                File.WriteAllText(OptionsHistoryPath + ".tmp", JsonSerializer.Serialize(all));
                File.Move(OptionsHistoryPath + ".tmp", OptionsHistoryPath, overwrite: true);
            }
            catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException) { }
        }
    }

    // ---- stocks_fundamentals ----

    /// <summary>Earnings / corporate calendar, dividends, a few ratios and the company profile (Tradier beta fundamentals).</summary>
    public async Task<object> FundamentalsAsync(string symbol)
    {
        symbol = StockMath.NormalizeSymbol(symbol);
        if (!StockImportReview.IsValidSymbol(symbol)) return new { error = "That symbol isn't valid." };
        if (!_stocks.Client.HasToken) return new { error = "The kiosk has no Tradier token." };
        var result = new JsonObject { ["symbol"] = symbol };
        var problems = new List<string>();
        foreach (var kind in new[] { "company", "calendars", "dividends", "ratios" })
        {
            try { result[kind] = Fundamentals.Summarize(kind, await _stocks.Client.FundamentalsAsync(kind, symbol)); }
            catch (Tradier.TradierException ex) { problems.Add($"{kind}: {ex.Message}"); }
        }
        if (problems.Count > 0) result["problems"] = new JsonArray(problems.Select(p => (JsonNode)p).ToArray());
        result["note"] = "Tradier's fundamentals are a beta feed; check dates that matter (earnings) against the company's IR page or a filing.";
        return result;
    }

    // ---- sec_filings ----

    private async Task<object> FilingsAsync(string symbol, string? types, string? since)
    {
        symbol = StockMath.NormalizeSymbol(symbol);
        if (!StockImportReview.IsValidSymbol(symbol)) return new { error = "That symbol isn't valid." };
        var forms = types?.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        DateOnly? from = since is not null && DateOnly.TryParse(since, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : DateOnly.FromDateTime(DateTime.Today.AddDays(-120));
        var (company, filings) = await _sec.FilingsAsync(symbol, forms, from, 40);
        if (company is null) return new { symbol, error = "No SEC filer for that ticker (ETFs and funds often aren't listed by ticker)." };
        return new
        {
            symbol, company = company.Name, cik = company.Cik, since = from?.ToString("yyyy-MM-dd"),
            filings = filings.Select(f => new
            {
                form = f.Form, filed = f.Filed.ToString("yyyy-MM-dd"), reportDate = f.ReportDate, accession = f.Accession, url = f.Url,
                description = f.Description.Length > 0 ? f.Description : null, items = f.Items.Length > 0 ? f.Items : null,
            }),
            note = "Read one with sec_filing_text(url_or_accession, section): auto, mdna, risk, guidance, items, exhibit (8-K press release) or full.",
        };
    }

    // ---- position files ----

    private object FileGet(string symbol)
    {
        symbol = StockMath.NormalizeSymbol(symbol);
        if (PositionFiles.FileName(symbol) is null) return new { error = "That symbol isn't valid." };
        var f = _files.Get(symbol);
        var monitored = _stocks.IsMonitored(symbol);
        if (f is null) return new { symbol, exists = false, monitored, note = monitored ? "No position file yet: write one with position_file_update." : "Not monitored." };
        return new { symbol, exists = true, monitored, markdown = PositionFiles.Markdown(f, 12), sensitivity = f.Sensitivity, updated = f.Updated };
    }

    private object FileUpdate(string turn, string? userText, JsonObject a)
    {
        if (!MayWrite(turn, userText))
        {
            SystemEvents.Report("Refused a position file change", "only the position monitor or the user can change position files", dedupe: TimeSpan.FromMinutes(30));
            return new { error = "Position files can only be changed by the position monitor or when the user asks in a conversation." };
        }
        var symbol = StockMath.NormalizeSymbol(S(a, "symbol"));
        if (PositionFiles.FileName(symbol) is null) return new { error = "That symbol isn't valid." };
        if (!_stocks.IsMonitored(symbol)) return new { error = $"{symbol} isn't monitored (turn Monitor on for the holding first)." };
        List<PositionFile.KeyDate>? dates = null;
        if (a["keyDates"] is JsonArray kd)
            dates = kd.Select(n => n is JsonObject o ? new PositionFile.KeyDate { Date = S(o, "date") ?? "", What = S(o, "what") ?? S(o, "event") ?? "" }
                : n is JsonValue v && v.TryGetValue<string>(out var t) ? new PositionFile.KeyDate { Date = "", What = t } : null).OfType<PositionFile.KeyDate>().ToList();
        else if (S(a, "keyDates") is { } kds)
            dates = kds.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l =>
            {
                var i = l.IndexOf(':');
                return i is > 0 and < 20 ? new PositionFile.KeyDate { Date = l[..i].Trim(), What = l[(i + 1)..].Trim() } : new PositionFile.KeyDate { What = l };
            }).ToList();
        double? sensitivity = a["sensitivity"] is JsonValue sv && (sv.TryGetValue<double>(out var sd) || (sv.TryGetValue<string>(out var ss) && double.TryParse(ss, CultureInfo.InvariantCulture, out sd))) ? sd : null;
        var user = userText is not null && !turn.StartsWith(PositionMonitor.TurnPrefix, StringComparison.Ordinal);
        // The agent's text never carries an account total (the store masks on read too, as a backstop for older files).
        var sensitive = _files.Sensitive?.Invoke() ?? [];
        string? Masked(string? s) => s is null || sensitive.Count == 0 ? s : MonitorPrivacy.Redact(s, sensitive);
        if (dates is not null && sensitive.Count > 0) foreach (var d in dates) d.What = MonitorPrivacy.Redact(d.What, sensitive);
        var update = new PositionFiles.Update(Masked(S(a, "thesis")), Masked(S(a, "whatMatters")), Masked(S(a, "whatWouldChange")), dates, Masked(S(a, "levels")),
            sensitivity, Masked(S(a, "sensitivityWhy")), Masked(S(a, "reviewed")), Masked(S(a, "nextCheck")), Masked(S(a, "log")), user ? "user chat" : null,
            MarkReviewed: !user);
        List<string> changed = [];
        var file = _files.Edit(symbol, f =>
        {
            changed = PositionFiles.Apply(f, update, DateTime.Now);
            if (user && S(a, "userNote") is { } note) { PositionFiles.AddUserNote(f, note, "chat", DateTime.Now); changed.Add("userNote"); }
        });
        return new { saved = true, symbol, changed, sensitivity = file.Sensitivity };
    }
}

/// <summary>
/// Pulls the useful bits out of Tradier's beta fundamentals (nested result sets of "tables"), keeping answers small.
/// Tolerant of shape changes: anything unexpected just gives fewer fields.
/// </summary>
public static class Fundamentals
{
    /// <summary>Every table with this name across the result sets (object rows; a single object counts as one row).</summary>
    public static List<JsonObject> Tables(JsonNode? root, string name)
    {
        var rows = new List<JsonObject>();
        foreach (var set in Tradier.Items(root))
            foreach (var r in Tradier.Items(set?["results"]))
            {
                var t = r?["tables"]?[name];
                if (t is JsonArray arr) rows.AddRange(arr.OfType<JsonObject>());
                else if (t is JsonObject o)
                {
                    // Sometimes keyed by period ("period_1y": {...}) or a plain object.
                    if (o.All(kv => kv.Value is JsonObject)) rows.AddRange(o.Select(kv => kv.Value).OfType<JsonObject>());
                    else rows.Add(o);
                }
            }
        return rows;
    }

    private static JsonObject Pick(JsonObject row, int max = 30)
    {
        var o = new JsonObject();
        foreach (var (k, v) in row)
        {
            if (v is not JsonValue) continue;
            if (k.EndsWith("_id", StringComparison.Ordinal) || k is "company_id" or "share_class_id" or "id") continue;
            o[k] = v.DeepClone();
            if (o.Count >= max) break;
        }
        return o;
    }

    public static JsonNode Summarize(string kind, JsonNode? root)
    {
        switch (kind)
        {
            case "company":
            {
                var o = new JsonObject();
                if (Tables(root, "company_profile").FirstOrDefault() is { } p) foreach (var (k, v) in Pick(p, 12)) o[k] = v?.DeepClone();
                if (Tables(root, "asset_classification").FirstOrDefault() is { } ac) o["classification"] = Pick(ac, 12);
                // long_descriptions may be a plain string rather than a table.
                foreach (var set in Tradier.Items(root))
                    foreach (var r in Tradier.Items(set?["results"]))
                        if (r?["tables"]?["long_descriptions"] is JsonValue dv && dv.TryGetValue<string>(out var desc) && !o.ContainsKey("description"))
                            o["description"] = desc.Length > 800 ? desc[..800] + "…" : desc;
                return o;
            }
            case "calendars":
            {
                var today = DateOnly.FromDateTime(DateTime.Today);
                var rows = Tables(root, "corporate_calendars").Select(r => Pick(r, 12)).ToList();
                // Upcoming first (soonest), then the most recent past ones.
                DateOnly? D(JsonObject r) => (r["begin_date_time"] ?? r["event_date"] ?? r["date"]) is JsonValue v && v.TryGetValue<string>(out var s)
                    && DateOnly.TryParse(s.Length >= 10 ? s[..10] : s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
                var upcoming = rows.Where(r => D(r) >= today).OrderBy(r => D(r)).Take(6);
                var past = rows.Where(r => D(r) < today).OrderByDescending(r => D(r)).Take(6);
                return new JsonObject
                {
                    ["upcoming"] = new JsonArray(upcoming.Select(r => (JsonNode)r.DeepClone()).ToArray()),
                    ["recent"] = new JsonArray(past.Select(r => (JsonNode)r.DeepClone()).ToArray()),
                };
            }
            case "dividends":
            {
                var rows = Tables(root, "cash_dividends").Select(r => Pick(r, 10))
                    .OrderByDescending(r => r["ex_date"]?.ToString() ?? "").Take(8).ToList();
                return new JsonArray(rows.Select(r => (JsonNode)r).ToArray());
            }
            case "ratios":
            {
                var o = new JsonObject();
                foreach (var name in new[] { "valuation_ratios", "operation_ratios", "earnings_ratios", "alpha_beta" })
                    if (Tables(root, name).FirstOrDefault() is { } t) o[name] = Pick(t, 25);
                return o;
            }
            default:
                return new JsonObject();
        }
    }

    /// <summary>Upcoming earnings-like events (date, text) from a calendars answer, for the monitor's event wake-ups.</summary>
    public static List<(DateOnly Date, string What)> Events(JsonNode? calendars)
    {
        var list = new List<(DateOnly, string)>();
        foreach (var r in Tables(calendars, "corporate_calendars"))
        {
            var ds = (r["begin_date_time"] ?? r["event_date"] ?? r["date"])?.ToString();
            if (ds is null || !DateOnly.TryParse(ds.Length >= 10 ? ds[..10] : ds, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) continue;
            var what = (r["event"] ?? r["event_type"])?.ToString() ?? "event";
            list.Add((d, what));
        }
        return list;
    }

    /// <summary>Upcoming ex-dividend dates from a dividends answer.</summary>
    public static List<(DateOnly ExDate, string What)> ExDividends(JsonNode? dividends)
    {
        var list = new List<(DateOnly, string)>();
        foreach (var r in Tables(dividends, "cash_dividends"))
            if (r["ex_date"]?.ToString() is { } s && DateOnly.TryParse(s.Length >= 10 ? s[..10] : s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                list.Add((d, $"ex-dividend {r["cash_amount"]?.ToString() ?? ""}/share".Replace(" /", " ")));
        return list;
    }
}
