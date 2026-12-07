using Microsoft.UI.Xaml.Controls;

namespace SideCarMonitor.Controls;

/// <summary>Tap-a-ticker on Stocks: Open in Stocks (the holding's page in the portfolio holding it) and ticker-aware text
/// for the Insights / pitch / options texts (story, verdict, "What I'd change", concerns, monitor findings).</summary>
public sealed partial class StocksPage
{
    public void OpenSymbol(string symbol, string portfolioId)
    {
        if (_svc?.Find(portfolioId) is null) return;
        _tab = Tab.Accounts;
        _pid = portfolioId;
        _symbol = symbol;
        _range = "1M";
        Go(View.Holding);
    }

    /// <summary>"Open in SideCar" on a Workstream card SideCar published: a drill-down (the year-end tax plan, ladder,
    /// Scenarios…), Insights (a concern), the Retirement tab, or a holding (in the first account holding it). Call after
    /// <see cref="Show"/>.</summary>
    public void OpenTarget(SideCarTasks.SideCarTarget target)
    {
        _drillBack.Clear();
        switch (target.Kind)
        {
            case "drill": OpenDrill(target.Value); break;
            case "retirement": _tab = Tab.Retirement; Go(View.Overview); break;
            case "holding":
                var pid = _svc?.Portfolios.FirstOrDefault(p => p.Holdings.Any(h => h.Symbol.Equals(target.Value, StringComparison.OrdinalIgnoreCase)))?.Id;
                if (pid is not null) OpenSymbol(target.Value, pid);
                else { _tab = Tab.Insights; Go(View.Overview); }
                break;
            default: _tab = Tab.Insights; Go(View.Overview); break;
        }
    }

    /// <summary><see cref="Text"/> with tickers as links.</summary>
    private static TextBlock TText(string text, string font, string brush, bool bold = false) => Tick(Text(text, font, brush, bold));

    /// <summary><see cref="Caption"/> with tickers as links.</summary>
    private static TextBlock TCaption(string text, string brush) => Tick(Caption(text, brush));

    /// <summary>Rebuilds a TextBlock's text with tickers as links (keeps its font, colour and wrapping).</summary>
    private static TextBlock Tick(TextBlock tb)
    {
        TickerText.Set(tb, tb.Text);
        return tb;
    }
}
