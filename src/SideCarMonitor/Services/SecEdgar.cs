using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// Read-only SEC EDGAR access for the position monitor: ticker → CIK (SEC's company_tickers.json, cached a week),
/// each company's submissions (recent filings, cached), and filing documents from the sec.gov archives as text cut to
/// the parts that matter (<see cref="SecText"/>).
///
/// SEC fair-access rules: every request carries the honest User-Agent <see cref="UserAgent"/> (the user chose this
/// address; it's used ONLY for sec.gov requests, never anywhere else, and never a browser User-Agent), and requests
/// are spaced to stay under ~5 a second (SEC allows 10). Only www.sec.gov and data.sec.gov are ever asked.
/// Cache: %LOCALAPPDATA%\SideCarMonitor\sec\.
/// </summary>
public sealed class SecEdgar
{
    public const string UserAgent = "SideCar/1.0 evadrm+sec@gmail.com";
    private static readonly TimeSpan MinSpacing = TimeSpan.FromMilliseconds(220);
    private const long MaxDocumentBytes = 15 * 1024 * 1024;
    private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "sec");
    private static readonly string TickersPath = Path.Combine(Dir, "company_tickers.json");

    public sealed record Filing(string Form, DateOnly Filed, string? ReportDate, string Accession, string Url, string Description, string Items, long Cik, string Company);
    public sealed record Company(long Cik, string Ticker, string Name);

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _last = DateTime.MinValue;
    private Dictionary<string, Company>? _tickers;
    private DateTime _tickersAt;
    private readonly Dictionary<long, (DateTime At, JsonNode Json)> _submissions = [];
    private readonly LinkedList<(string Url, string Text)> _docs = new(); // a few recent documents, for paging

    public SecEdgar()
    {
        var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate, AllowAutoRedirect = false };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(40) };
        _http.DefaultRequestHeaders.UserAgent.Clear();
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent); // gzip/deflate Accept-Encoding comes from the handler
    }

    public sealed class SecException(string message) : Exception(message);

    // ---- Transport (sec.gov only, spaced, honest User-Agent) ----

    private async Task<byte[]> GetAsync(string url, CancellationToken ct, long max = MaxDocumentBytes)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Host is not ("www.sec.gov" or "data.sec.gov"))
            throw new SecException("Only sec.gov is fetched");
        await _gate.WaitAsync(ct);
        try
        {
            var wait = _last + MinSpacing - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            _last = DateTime.UtcNow;
            using var res = await _http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, ct);
            if (res.StatusCode == HttpStatusCode.NotFound) throw new SecException("SEC: not found");
            if ((int)res.StatusCode == 429 || res.StatusCode == HttpStatusCode.Forbidden)
            {
                SystemEvents.Report("SEC EDGAR refused a request", $"{(int)res.StatusCode}: slowing down", dedupe: TimeSpan.FromHours(1));
                _last = DateTime.UtcNow.AddSeconds(10);
                throw new SecException($"SEC refused the request ({(int)res.StatusCode})");
            }
            if (!res.IsSuccessStatusCode) throw new SecException($"SEC error ({(int)res.StatusCode})");
            if (res.Content.Headers.ContentLength > max) throw new SecException("That filing document is too large to read");
            await using var stream = await res.Content.ReadAsStreamAsync(ct);
            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            int n;
            while ((n = await stream.ReadAsync(buffer, ct)) > 0)
            {
                ms.Write(buffer, 0, n);
                if (ms.Length > max) throw new SecException("That filing document is too large to read");
            }
            return ms.ToArray();
        }
        catch (HttpRequestException) { throw new SecException("Can't reach sec.gov"); }
        // A connection dropped mid-body (HttpIOException is an IOException) or a broken stream.
        catch (IOException) { throw new SecException("The connection to sec.gov broke off"); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new SecException("sec.gov didn't answer in time"); }
        finally { _gate.Release(); }
    }

    /// <summary>Parses SEC JSON; a broken or truncated answer is a <see cref="SecException"/>, not a crash.</summary>
    private static JsonNode? ParseJson(byte[] bytes)
    {
        try { return JsonNode.Parse(bytes); }
        catch (JsonException) { throw new SecException("SEC sent an unreadable answer"); }
    }

    private static JsonNode? ParseJson(string text)
    {
        try { return JsonNode.Parse(text); }
        catch (JsonException) { throw new SecException("SEC sent an unreadable answer"); }
    }

    // ---- Ticker → CIK ----

    /// <summary>SEC writes class shares with a dash (BRK-B); Tradier with a dot (BRK.B).</summary>
    public static string SecTicker(string symbol) => StockMath.NormalizeSymbol(symbol).Replace('.', '-').Replace('/', '-');

    public async Task<Company?> CompanyAsync(string symbol, CancellationToken ct = default)
    {
        await EnsureTickersAsync(ct);
        return _tickers!.GetValueOrDefault(SecTicker(symbol));
    }

    private async Task EnsureTickersAsync(CancellationToken ct)
    {
        if (_tickers is not null && DateTime.Now - _tickersAt < TimeSpan.FromDays(7)) return;
        JsonNode? parsed = null;
        var fresh = File.Exists(TickersPath) && DateTime.Now - File.GetLastWriteTime(TickersPath) < TimeSpan.FromDays(7);
        if (fresh) parsed = TryReadCache(TickersPath);
        if (parsed is null)
        {
            try
            {
                var text = Encoding.UTF8.GetString(await GetAsync("https://www.sec.gov/files/company_tickers.json", ct, 20 * 1024 * 1024));
                parsed = ParseJson(text); // parsed before it replaces a good cache
                try
                {
                    Directory.CreateDirectory(Dir);
                    await File.WriteAllTextAsync(TickersPath + ".tmp", text, ct);
                    File.Move(TickersPath + ".tmp", TickersPath, overwrite: true);
                }
                catch (IOException) { } // just not cached
            }
            catch (SecException) when (File.Exists(TickersPath) && TryReadCache(TickersPath) is { } old) { parsed = old; }
        }
        var map = new Dictionary<string, Company>(StringComparer.OrdinalIgnoreCase);
        if (parsed is JsonObject o)
            foreach (var (_, v) in o)
            {
                var t = Str(v?["ticker"]);
                if (t is null || v?["cik_str"] is not JsonValue cv || !cv.TryGetValue<long>(out var cik)) continue;
                map.TryAdd(t.ToUpperInvariant(), new Company(cik, t.ToUpperInvariant(), Str(v?["title"]) ?? t));
            }
        if (map.Count == 0) throw new SecException("SEC's ticker list was empty or unreadable");
        _tickers = map;
        _tickersAt = DateTime.Now;
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>A cached JSON file, or null when it's missing, unreadable or broken (then it's fetched again).</summary>
    private static JsonNode? TryReadCache(string path)
    {
        try { return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- Submissions ----

    private static string SubmissionsPath(long cik) => Path.Combine(Dir, "submissions", $"CIK{cik:D10}.json");

    /// <summary>A company's submissions JSON, from memory / disk when younger than <paramref name="maxAge"/>.</summary>
    private async Task<JsonNode> SubmissionsAsync(long cik, TimeSpan maxAge, CancellationToken ct)
    {
        lock (_submissions)
            if (_submissions.TryGetValue(cik, out var m) && DateTime.Now - m.At < maxAge) return m.Json;
        var path = SubmissionsPath(cik);
        if (File.Exists(path) && DateTime.Now - File.GetLastWriteTime(path) < maxAge && TryReadCache(path) is { } cached)
        {
            lock (_submissions) _submissions[cik] = (File.GetLastWriteTime(path), cached);
            return cached;
        }
        var bytes = await GetAsync($"https://data.sec.gov/submissions/CIK{cik:D10}.json", ct, 30 * 1024 * 1024);
        var json = ParseJson(bytes) as JsonObject ?? throw new SecException("SEC sent an unreadable answer");
        // Keep only what's used (the recent filings) so the cache stays small.
        var slim = new JsonObject
        {
            ["cik"] = cik, ["name"] = Str(json["name"]), ["sic"] = Str(json["sic"]) ?? "",
            ["filings"] = new JsonObject { ["recent"] = json["filings"]?["recent"]?.DeepClone() },
        };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path + ".tmp", slim.ToJsonString(), ct);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (IOException) { } // just not cached on disk
        lock (_submissions) _submissions[cik] = (DateTime.Now, slim);
        return slim;
    }

    /// <summary>A company's SEC industry code (SIC), from its submissions (cached a month; an older cache without it is
    /// read again once).</summary>
    public async Task<int?> SicAsync(string symbol, CancellationToken ct = default)
    {
        if (await CompanyAsync(symbol, ct) is not { } co) return null;
        var sub = await SubmissionsAsync(co.Cik, TimeSpan.FromDays(30), ct);
        if (sub["sic"] is null) sub = await SubmissionsAsync(co.Cik, TimeSpan.Zero, ct);
        return int.TryParse(Str(sub["sic"]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sic) ? sic : null;
    }

    /// <summary>One XBRL frame: a single concept's value for every filer in one period (data.sec.gov/api/xbrl/frames;
    /// e.g. us-gaap / Revenues / USD / CY2025, or StockholdersEquity / USD / CY2025Q4I for a year-end balance). A missing
    /// frame (no filer reported it) is empty, not an error.</summary>
    public async Task<List<(long Cik, decimal Value, string? Name)>> FrameAsync(string tag, string unit, string period, CancellationToken ct = default)
    {
        byte[] bytes;
        try { bytes = await GetAsync($"https://data.sec.gov/api/xbrl/frames/us-gaap/{tag}/{unit}/{period}.json", ct, 40 * 1024 * 1024); }
        catch (SecException ex) when (ex.Message == "SEC: not found") { return []; }
        var list = new List<(long, decimal, string?)>();
        if (ParseJson(bytes)?["data"] is JsonArray data)
            foreach (var row in data)
                if (row?["cik"] is JsonValue c && c.TryGetValue<long>(out var cik) && row["val"] is JsonValue v && v.TryGetValue<decimal>(out var val))
                    list.Add((cik, val, row["entityName"] is JsonValue nv && nv.TryGetValue<string>(out var nm) ? nm : null));
        return list;
    }

    private static List<Filing> Parse(JsonNode sub, long cik)
    {
        var r = sub["filings"]?["recent"];
        var company = Str(sub["name"]) ?? "";
        string At(string key, int i) => r?[key] is JsonArray a && i < a.Count && a[i] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        var count = (r?["accessionNumber"] as JsonArray)?.Count ?? 0;
        var list = new List<Filing>(count);
        for (var i = 0; i < count; i++)
        {
            var acc = At("accessionNumber", i);
            if (!DateOnly.TryParseExact(At("filingDate", i), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var filed)) continue;
            var doc = At("primaryDocument", i);
            var url = $"https://www.sec.gov/Archives/edgar/data/{cik}/{acc.Replace("-", "")}/{doc}";
            list.Add(new Filing(At("form", i), filed, At("reportDate", i) is { Length: > 0 } rd ? rd : null, acc, url,
                At("primaryDocDescription", i), At("items", i), cik, company));
        }
        return list;
    }

    /// <summary>
    /// Recent filings for a symbol, newest first: optionally only these forms ("8-K", "10-Q", "4"...; an "/A" amendment
    /// counts as its form) and only since a date. <paramref name="maxAge"/> is how old the cached list may be.
    /// </summary>
    public async Task<(Company? Company, IReadOnlyList<Filing> Filings)> FilingsAsync(string symbol, IReadOnlyCollection<string>? forms = null,
        DateOnly? since = null, int max = 40, TimeSpan? maxAge = null, CancellationToken ct = default)
    {
        var company = await CompanyAsync(symbol, ct);
        if (company is null) return (null, []);
        var sub = await SubmissionsAsync(company.Cik, maxAge ?? TimeSpan.FromHours(6), ct);
        var wanted = forms?.Select(f => f.Trim().ToUpperInvariant()).Where(f => f.Length > 0).ToHashSet();
        var list = Parse(sub, company.Cik)
            .Where(f => since is null || f.Filed >= since)
            .Where(f => wanted is null || wanted.Count == 0 || wanted.Contains(f.Form.ToUpperInvariant()) || wanted.Contains(f.Form.ToUpperInvariant().Replace("/A", "")))
            .OrderByDescending(f => f.Filed).Take(Math.Clamp(max, 1, 200)).ToList();
        return (company, list);
    }

    // ---- Filing text ----

    /// <summary>
    /// A filing's text: by sec.gov archive URL, or by accession number (found in the cached submissions of the symbol,
    /// or of any company looked up before). Cut to <paramref name="section"/> (auto, mdna, risk, guidance, items,
    /// exhibit, full) and paged from <paramref name="offset"/>, at most <paramref name="maxChars"/> per call.
    /// For an 8-K, "auto" adds the start of its EX-99 press release.
    /// </summary>
    public async Task<object> FilingTextAsync(string urlOrAccession, string? section, int offset, string? symbol, int maxChars = SecText.DefaultMaxChars, CancellationToken ct = default)
    {
        Filing? filing = null;
        string url;
        var acc = SecText.NormalizeAccession(urlOrAccession);
        if (acc is not null)
        {
            if (symbol is { Length: > 0 }) filing = (await FilingsAsync(symbol, max: 200, ct: ct)).Filings.FirstOrDefault(f => f.Accession == acc);
            filing ??= FindCached(acc);
            if (filing is null) return new { error = "Couldn't find that accession number. Pass the symbol too, or the filing's sec.gov URL from sec_filings." };
            url = filing.Url;
        }
        else if (SecText.CanonicalSecUrl(urlOrAccession) is { } canonical)
        {
            url = canonical; // bare sec.gov becomes www.sec.gov, the host the fetcher allows
            var m = System.Text.RegularExpressions.Regex.Match(url, @"/data/\d+/(\d{18})/");
            if (m.Success && SecText.NormalizeAccession(m.Groups[1].Value) is { } a2) filing = FindCached(a2);
        }
        else return new { error = "Pass a filing's sec.gov archive URL (https://www.sec.gov/Archives/edgar/data/...) or its accession number." };

        var form = filing?.Form ?? "";
        var key = url + "|" + (section ?? "auto");
        string? text = Cached(key);
        string usedSection;
        if (text is null)
        {
            var raw = await DocumentTextAsync(url, ct);
            (text, usedSection) = SecText.Extract(raw, form, section is "exhibit" ? "full" : section);
            var isCurrent = form.StartsWith("8-K", StringComparison.OrdinalIgnoreCase) || form.StartsWith("6-K", StringComparison.OrdinalIgnoreCase);
            if (filing is not null && isCurrent && section is null or "auto" or "exhibit")
            {
                var exhibit = await Exhibit99Async(filing, ct);
                if (exhibit is not null)
                {
                    text = section == "exhibit" ? exhibit : text + "\n\n---- EX-99 (press release) ----\n\n" + exhibit;
                    usedSection = section == "exhibit" ? "exhibit" : usedSection + "+exhibit";
                }
            }
            Remember(key, text);
            Remember(key + "|section", usedSection);
        }
        usedSection = Cached(key + "|section") ?? "full";
        var (page, more, next) = SecText.Page(text, offset, maxChars);
        return new
        {
            url, form = form.Length > 0 ? form : null, filed = filing?.Filed.ToString("yyyy-MM-dd"), company = filing?.Company,
            accession = filing?.Accession, section = usedSection, totalChars = text.Length, offset, text = page,
            more, nextOffset = more ? next : (int?)null,
            note = more ? "Cut to fit; call again with offset = nextOffset for more, or pick a section (mdna, risk, guidance, items, exhibit)." : null,
        };
    }

    private Filing? FindCached(string accession)
    {
        lock (_submissions)
            foreach (var (cik, (_, json)) in _submissions)
                if (Parse(json, cik).FirstOrDefault(f => f.Accession == accession) is { } f) return f;
        return null;
    }

    private async Task<string> DocumentTextAsync(string url, CancellationToken ct)
    {
        var bytes = await GetAsync(url, ct);
        var text = Encoding.UTF8.GetString(bytes);
        return SecText.HtmlToText(text);
    }

    /// <summary>The first EX-99 exhibit (the earnings / news press release) of an 8-K, cut to 12K characters.</summary>
    private async Task<string?> Exhibit99Async(Filing f, CancellationToken ct)
    {
        try
        {
            var folder = $"https://www.sec.gov/Archives/edgar/data/{f.Cik}/{f.Accession.Replace("-", "")}/";
            var index = JsonNode.Parse(await GetAsync(folder + "index.json", ct, 2 * 1024 * 1024));
            var name = (index?["directory"]?["item"] as JsonArray ?? [])
                .Select(i => i?["name"]?.GetValue<string>() ?? "")
                .FirstOrDefault(n => (n.Contains("ex99", StringComparison.OrdinalIgnoreCase) || n.Contains("ex-99", StringComparison.OrdinalIgnoreCase)
                                      || n.Contains("exhibit99", StringComparison.OrdinalIgnoreCase))
                                     && (n.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)));
            if (name is null || name.Contains('/') || name.Contains("..")) return null;
            var text = await DocumentTextAsync(folder + name, ct);
            return SecText.Page(text, 0, 12_000).Text;
        }
        catch (Exception ex) when (ex is SecException or JsonException or InvalidOperationException) { return null; }
    }

    private string? Cached(string key)
    {
        lock (_docs) return _docs.FirstOrDefault(d => d.Url == key).Text;
    }

    private void Remember(string key, string text)
    {
        lock (_docs)
        {
            var node = _docs.First;
            while (node is not null) { var next = node.Next; if (node.Value.Url == key) _docs.Remove(node); node = next; }
            _docs.AddFirst((key, text));
            while (_docs.Count > 16) _docs.RemoveLast();
        }
    }
}
