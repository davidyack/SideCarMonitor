using System.Text.Json;
using System.Text.Json.Nodes;
using SideCarTasks;

namespace SideCarMonitor.Services;

/// <summary>
/// The headless check behind <c>--monitor-test &lt;out.json&gt; [symbol]</c>: makes the position monitor's read-only
/// data calls for one symbol and runs the wake-up math on them. It never reads or writes portfolios and never runs an
/// agent turn; the report holds counts and market figures only (no token, no filing text).
/// </summary>
public static class MonitorCheck
{
    public static async Task<JsonObject> RunAsync(string symbol)
    {
        var report = new JsonObject { ["symbol"] = symbol, ["at"] = DateTime.Now.ToString("o") };
        var opts = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        async Task Step(string name, Func<Task<object?>> call)
        {
            try { report[name] = JsonSerializer.SerializeToNode(await call(), opts); }
            catch (Exception ex) { report[name] = $"{ex.GetType().Name}: {ex.Message}"; }
        }

        var t = new Tradier();
        report["hasToken"] = t.HasToken;
        var today = DateOnly.FromDateTime(DateTime.Today);
        IReadOnlyList<Tradier.Bar> bars = [];
        Tradier.Quote? quote = null;
        await Step("history", async () =>
        {
            bars = await t.HistoryAsync(symbol, "daily", today.AddYears(-1), today);
            return new { bars = bars.Count, first = bars.FirstOrDefault()?.Date, last = bars.LastOrDefault()?.Date };
        });
        await Step("quote", async () =>
        {
            quote = (await t.QuotesAsync([symbol])).FirstOrDefault();
            return quote is null ? null : new { quote.Last, quote.ChangePercent, quote.Volume, quote.AverageVolume };
        });
        TimeOnly? close = null; // the day's close on an early-close day (13:00), from the market calendar
        try
        {
            if (t.HasToken && (await t.CalendarDaysAsync(today.Year, today.Month)).FirstOrDefault(d => d.Date == today) is { Status: "open" } day)
                close = MonitorSignals.ParseClose(day.OpenEnd);
        }
        catch (Tradier.TradierException) { }
        await Step("signals", () =>
        {
            var daily = bars.Where(b => b.Date < today).Select(b => new DailyBar(b.Date, b.Open, b.High, b.Low, b.Close, b.Volume)).ToList();
            var closes = daily.Select(b => b.Close).ToList();
            var q = quote;
            var et = TimeZoneInfo.ConvertTime(DateTime.Now, TimeZoneInfo.Local, TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"));
            var fraction = et.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? null : MonitorSignals.SessionFraction(TimeOnly.FromDateTime(et), close);
            var live = new LiveQuote(q?.Last, q?.PrevClose, q?.Open, q?.High, q?.Low, q?.Volume, q?.AverageVolume);
            var normal = MonitorSignals.Evaluate(new MonitorInput(daily, live, fraction), 1.0);
            var sensitive = MonitorSignals.Evaluate(new MonitorInput(daily, live, fraction), 4.0);
            return Task.FromResult<object?>(new
            {
                dailyVolatilityPct = MonitorSignals.Volatility(closes) is { } sd ? Math.Round(sd * 100, 2) : (double?)null,
                atr14 = MonitorSignals.Atr(daily) is { } a ? Math.Round(a, 2) : (double?)null,
                avgVolume20 = MonitorSignals.AverageVolume(daily),
                sessionFraction = fraction, sessionClose = close?.ToString("HH:mm") ?? "16:00",
                atSensitivity1 = normal.Select(s => new { s.Kind, s.Level, s.Threshold, s.Urgent }),
                atSensitivity4 = sensitive.Select(s => new { s.Kind, s.Level, s.Threshold, s.Urgent }),
            });
        });
        await Step("calendar", async () =>
        {
            var days = await t.CalendarAsync(today.Year, today.Month);
            return new { days = days.Count, open = days.Count(d => d.Value == "open"), todayStatus = days.GetValueOrDefault(today) };
        });
        await Step("options", async () =>
        {
            var exps = (await t.OptionExpirationsAsync(symbol)).Where(d => d >= today).ToList();
            if (exps.Count == 0) return new { expirations = 0 };
            var chain = await t.OptionChainAsync(symbol, exps[0]);
            var sum = OptionsMath.Summarize(chain, [], today);
            return new
            {
                expirations = exps.Count, firstExpiration = exps[0], contracts = chain.Count, sum.CallVolume, sum.PutVolume,
                sum.PutCallVolume, sum.PutCallOi, unusual = sum.Unusual.Count,
            };
        });
        foreach (var kind in new[] { "company", "calendars", "dividends", "ratios" })
            await Step("fundamentals_" + kind, async () =>
            {
                var raw = await t.FundamentalsAsync(kind, symbol);
                var summary = Fundamentals.Summarize(kind, raw);
                return new
                {
                    rawChars = raw?.ToJsonString().Length ?? 0,
                    summaryKeys = summary is JsonObject o ? o.Select(kv => kv.Key).ToList() : null,
                    summaryItems = summary is JsonArray arr ? arr.Count : (int?)null,
                    upcoming = kind == "calendars" ? Fundamentals.Events(raw).Where(e => e.Date >= today).OrderBy(e => e.Date).Take(3).Select(e => new { date = e.Date, e.What }) : null,
                    exDividends = kind == "dividends" ? Fundamentals.ExDividends(raw).Count : (int?)null,
                    sample = summary.ToJsonString().Length > 600 ? summary.ToJsonString()[..600] : summary.ToJsonString(),
                };
            });
        report["tradierRefused"] = TradierPolicy.IsAllowed("GET", "accounts/x/orders") ? "ALLOWED (bad)" : "refused";

        var sec = new SecEdgar();
        IReadOnlyList<SecEdgar.Filing> filings = [];
        await Step("secFilings", async () =>
        {
            var (company, list) = await sec.FilingsAsync(symbol, null, today.AddDays(-400), 200);
            filings = list;
            return new
            {
                found = company is not null, cik = company?.Cik, company = company?.Name, count = list.Count,
                byForm = list.GroupBy(f => f.Form).OrderByDescending(g => g.Count()).Take(12).ToDictionary(g => g.Key, g => g.Count()),
                newest = list.FirstOrDefault()?.Filed,
            };
        });
        foreach (var form in new[] { "10-Q", "10-K", "8-K" })
            await Step("secText_" + form, async () =>
            {
                if (filings.FirstOrDefault(f => f.Form == form) is not { } f) return new { found = false };
                var node = JsonSerializer.SerializeToNode(await sec.FilingTextAsync(f.Url, null, 0, symbol), opts) as JsonObject;
                return new
                {
                    found = true, filed = f.Filed, section = node?["section"]?.ToString(), totalChars = node?["totalChars"]?.ToString(),
                    pageChars = node?["text"]?.ToString().Length, more = node?["more"]?.ToString(), error = node?["error"]?.ToString(),
                };
            });
        return report;
    }
}
