using System.Text.Json.Nodes;
using SideCarMonitor.Services;
using SideCarTasks;

namespace SideCarMonitor;

/// <summary>
/// The brief's Workstream, Stocks, Retirement and Scheduled sections (UI thread, from GatherBriefFacts). The services'
/// state goes into plain inputs and SideCarTasks.BriefFacts builds the facts (unit tested): percentages and per-holding
/// amounts only, never an account, portfolio or wealth total, and every text masked with MonitorPrivacy.
/// </summary>
public sealed partial class MainWindow
{
    private void AddMoneyBriefFacts(JsonObject facts, bool morning)
    {
        var now = DateTime.Now;
        var last = _briefs?.Latest;
        var marks = new JsonObject();

        try
        {
            if (_workStream is { } ws)
            {
                var cards = ws.Cards.Select(c => new BriefCard(c.Id, c.Title, c.Group, c.Alert, c.Created)).ToList();
                var prev = last?.Marks?.GetValueOrDefault(BriefFacts.WorkstreamMark);
                facts["workstream"] = BriefFacts.Workstream(cards, last?.At, ws.Connected ? prev : null);
                // Only a live list counts for "resolved since" next time (the cached one while CoWorkStream is down may be stale).
                var keep = ws.Connected ? cards.Select(c => c.Id).ToList() : prev;
                if (keep is not null) marks[BriefFacts.WorkstreamMark] = new JsonArray(keep.Select(id => (JsonNode)id).ToArray());
            }
        }
        catch (Exception) { }

        List<decimal> sensitive = [];
        try { sensitive = _retirement?.SensitiveAmounts() ?? (_stocks is { } st ? PositionMonitor.SensitiveAmounts(st) : []); } catch (Exception) { }

        try
        {
            if (_stocks is { } stocks && (stocks.HasToken || stocks.Portfolios.Count > 0))
            {
                var snap = stocks.Snapshot();
                InsightsView? view = null;
                try { view = _stocksInsights?.Build(); } catch (Exception) { }
                var input = new StocksBriefInput
                {
                    Morning = morning, Now = now, LastBrief = last?.At, Problem = snap.Problem,
                    MarketState = snap.Clock?.State, MarketDescription = snap.Clock?.Description,
                    NextState = snap.Clock?.NextState, NextChange = snap.Clock?.NextChange,
                    QuotesAt = snap.AsOf,
                    PortfolioPct = view?.Market.PortfolioPct ?? (snap.Total.Priced > 0 ? snap.Total.DayChangePercent : null),
                    SpyPct = view?.Market.SpyPct, VsSpyPts = view?.Market.VsSpyPts, VsSpyVerdict = view?.Market.Verdict,
                    Gainers = snap.Gainers.Select(h => new BriefMover(h.Symbol, h.DayChangePercent)).ToList(),
                    Losers = snap.Losers.Select(h => new BriefMover(h.Symbol, h.DayChangePercent)).ToList(),
                    Concerns = view?.Concerns?.Items.Select(c => new BriefConcern(c.Title, c.Severity)).ToList() ?? [],
                    InsightsVerdict = view?.Concerns?.Verdict,
                    Findings = _positionMonitor?.RecentFindings(10, 2).Select(f => new BriefFinding(f.At, f.Title, f.Symbols)).ToList() ?? [],
                    Maturities = snap.Maturities.Select(m => new BriefMaturity(m.Symbol, m.Name, m.Date, m.Value)).ToList(),
                    Earnings = view?.Calendar.Where(c => c.Kind == "earnings" && c.Symbol is not null)
                        .Select(c => new BriefEarnings(c.Symbol!, c.Date)).ToList() ?? [],
                    Sensitive = sensitive,
                };
                facts["stocks"] = BriefFacts.Stocks(input);
            }
        }
        catch (Exception) { }

        try
        {
            if (_retirement is { } ret)
                facts["retirement"] = BriefFacts.Retirement(ret.State, ret.Results, DateOnly.FromDateTime(now), sensitive);
        }
        catch (Exception) { }

        try
        {
            if (_scheduled is { } sj)
            {
                var day = DateOnly.FromDateTime(morning ? now : now.AddDays(1));
                var due = BriefFacts.ScheduledOn(sj.List(), day, morning ? now : null);
                facts["scheduled"] = due is null ? null : new JsonObject { [morning ? "dueToday" : "dueTomorrow"] = due };
            }
        }
        catch (Exception) { }

        if (marks.Count > 0) facts[BriefFacts.MarksKey] = marks;
    }
}
