using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>Tap-a-ticker's Open in Stocks and Scenarios (the card's buttons; the window opens the Stocks page after).</summary>
public sealed partial class StocksPage
{
    /// <summary>Shows a symbol: its holding page in <paramref name="portfolioId"/>, or (not held) the quote and chart
    /// view under the first account. Takes effect on the next load (the window shows Stocks right after).</summary>
    public bool OpenSymbol(string symbol, string? portfolioId)
    {
        var pid = portfolioId ?? Arr(_data, "portfolios").Select(p => Str(p, "id")).FirstOrDefault(id => id is not null);
        if (pid is null) return false;
        _drillPath = null;
        _drillDoc = null;
        _drillBack.Clear();
        OpenPortfolio(pid);
        _symbol = symbol;
        return true;
    }

    /// <summary>Workstream's "Open in SideCar": a drill-down (the year-end tax plan, ladder, Scenarios…), Insights (a
    /// concern), the Retirement tab or a holding. The window shows Stocks right after.</summary>
    public void OpenTarget(string kind, string value)
    {
        _drillBack.Clear();
        _drillPath = null;
        _drillDoc = null;
        switch (kind)
        {
            case "holding":
                if (!OpenSymbol(value, null)) SetTab(StocksTab.Insights);
                return;
            case "retirement":
                OpenPortfolio(null);
                SetTab(StocksTab.Retirement);
                return;
            case "drill":
                OpenPortfolio(null);
                SetTab(StocksTab.Insights);
                OpenDrill(value);
                return;
            default:
                OpenPortfolio(null);
                SetTab(StocksTab.Insights);
                return;
        }
    }

    /// <summary>Opens Scenarios for a held symbol.</summary>
    public void OpenScenarios(string symbol, string portfolioId)
    {
        _drillBack.Clear();
        OpenPortfolio(portfolioId);
        _symbol = symbol;
        _drillPath = null;
        OpenDrill($"/api/stocks/scenarios/{Uri.EscapeDataString(symbol)}?portfolio={Uri.EscapeDataString(portfolioId)}");
    }
}
