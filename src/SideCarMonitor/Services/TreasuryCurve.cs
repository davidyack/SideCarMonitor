using System.Globalization;
using System.Text.Json;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// Treasury par yields by maturity for the CD ladder planner, read-only from the U.S. Treasury's public daily par
/// yield curve (home.treasury.gov, no key). Only GETs to that host, no redirects; cached 12 hours in
/// %LOCALAPPDATA%\SideCarMonitor\treasury-curve.json (the last good curve is kept when a fetch fails); each fetch is
/// logged to %APPDATA%\SideCarMonitor\treasury.log (time, ok/error, no content); failures are System events (once per
/// 6 hours). Early in January the previous year's file is read when this year's has no rows yet.
/// </summary>
public sealed class TreasuryCurve
{
    public const string Host = "home.treasury.gov";
    private static readonly string CachePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "treasury-curve.json");
    private static readonly string LogPath = Path.Combine(Models.AppSettings.SettingsDirectory, "treasury.log");
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public sealed class Cached
    {
        public DateOnly Date { get; set; }
        public List<CurvePoint> Points { get; set; } = [];
        public DateTime Fetched { get; set; }
        public DateTime? FailedAt { get; set; }
    }

    private Cached? _cache = Load();

    private static Cached? Load()
    {
        try { return File.Exists(CachePath) ? JsonSerializer.Deserialize<Cached>(File.ReadAllText(CachePath)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or NotSupportedException) { return null; }
    }

    /// <summary>The curve's URL for a year (only home.treasury.gov is ever asked).</summary>
    public static Uri UrlFor(int year) => new($"https://{Host}/resource-center/data-chart-center/interest-rates/daily-treasury-rates.csv/{year}/all?type=daily_treasury_yield_curve&field_tdr_date_value={year}&page&_format=csv");

    /// <summary>The latest curve (cached; refetched after 12 hours, at most every 30 minutes after a failure). Null when
    /// it has never been read.</summary>
    public async Task<Cached?> GetAsync(bool readOnly = false)
    {
        var c = _cache;
        if (c is { Points.Count: > 0 } && DateTime.Now - c.Fetched < TimeSpan.FromHours(12)) return c;
        if (c?.FailedAt is { } f && DateTime.Now - f < TimeSpan.FromMinutes(30)) return c is { Points.Count: > 0 } ? c : null;
        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(25))) return c;
        try
        {
            foreach (var year in new[] { DateTime.Today.Year, DateTime.Today.Year - 1 })
            {
                var url = UrlFor(year);
                if (url.Host != Host || url.Scheme != "https") throw new InvalidOperationException("Treasury URL refused");
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.UserAgent.ParseAdd("SideCar/1.0");
                using var res = await Http.SendAsync(req);
                if (!res.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)res.StatusCode}");
                var text = await res.Content.ReadAsStringAsync();
                if (LadderPlanner.ParseTreasuryCsv(text) is { } parsed)
                {
                    _cache = new Cached { Date = parsed.Date, Points = parsed.Points, Fetched = DateTime.Now };
                    if (!readOnly) Log("ok " + parsed.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    if (!readOnly) Save(_cache);
                    return _cache;
                }
            }
            throw new FormatException("no curve rows");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or FormatException or InvalidOperationException)
        {
            if (!readOnly) Log("error " + ex.GetType().Name);
            if (!readOnly) SystemEvents.Report("Treasury yield curve unavailable", ex.GetType().Name, dedupe: TimeSpan.FromHours(6));
            var keep = _cache ?? new Cached();
            keep.FailedAt = DateTime.Now;
            _cache = keep;
            return keep.Points.Count > 0 ? keep : null;
        }
        finally { _gate.Release(); }
    }

    private static void Save(Cached c)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            File.WriteAllText(CachePath, JsonSerializer.Serialize(c));
        }
        catch (IOException) { }
    }

    private static void Log(string what)
    {
        try { File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {what}{Environment.NewLine}"); }
        catch (IOException) { }
    }
}
