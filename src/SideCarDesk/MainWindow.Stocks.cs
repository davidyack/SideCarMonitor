using System.Globalization;
using System.Text.Json.Nodes;

namespace SideCarDesk;

/// <summary>
/// Stocks home tile: today's change in percent from the kiosk (/api/summary), green up, red down, ▲/▼, plus the top
/// mover and the market state. Privacy: never a dollar amount (the summary doesn't carry any).
/// </summary>
public sealed partial class MainWindow
{
    private bool _stocksPrivacyHooked;

    /// <summary>
    /// Privacy: revealed Stocks totals hide when the window is minimized or loses focus (another app in front, a
    /// file picker), not only on leaving the page or after 5 idle minutes. Hooked once, the first time the home tiles
    /// are drawn (that's right after start, before Stocks can be opened).
    /// </summary>
    private void HookStocksPrivacy()
    {
        if (_stocksPrivacyHooked) return;
        _stocksPrivacyHooked = true;
        Activated += (_, e) => { if (e.WindowActivationState == Microsoft.UI.Xaml.WindowActivationState.Deactivated) ConcealStocks(); };
        AppWindow.Changed += (_, _) =>
        {
            if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } || !AppWindow.IsVisible)
                ConcealStocks();
        };
    }

    private void ConcealStocks()
    {
        if (_pages.TryGetValue("Stocks", out var page) && page is Pages.StocksPage stocks) stocks.Conceal();
    }

    private void DrawStocksTile()
    {
        HookStocksPrivacy();
        if (_summary is null) return;
        if (_summary["stocks"] is not { } st)
        {
            // An older kiosk, or stocks turned off there: hidden, like the phone (LinkedIn takes the whole column).
            ShowStackedTile(StocksTile, "Stocks", false);
            return;
        }
        ShowStackedTile(StocksTile, "Stocks", true);
        static double? Num(JsonNode? n, string k) => n?[k] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
        var us = CultureInfo.GetCultureInfo("en-US");
        var pct = Num(st, "dayChangePct");
        var priced = Int(st, "priced") > 0 && pct is not null;
        static string Arrow(double v) => v > 0 ? "▲" : v < 0 ? "▼" : "–";
        StocksValue.Text = priced ? $"{Arrow(pct!.Value)} {Math.Abs(pct.Value).ToString("0.00", us)}%" : "--";
        var top = st["topMover"];
        var mover = Num(top, "changePct") is { } mp ? $"{Str(top, "symbol")} {Arrow(mp)}{Math.Abs(mp).ToString("0.0", us)}%" : null;
        var market = Str(st, "market") switch { "open" => "Open", "premarket" => "Pre-market", "postmarket" => "After hours", null => null, _ => "Closed" };
        StocksDetail.Text = priced ? string.Join(" · ", new[] { mover, market }.Where(s => !string.IsNullOrEmpty(s)))
            : Int(st, "portfolios") == 0 ? "Add a portfolio"
            : !Flag(st, "connected") ? Str(st, "problem") ?? "No market data"
            : "Waiting";
        StocksTile.Background = Res(!priced || pct == 0 ? "TileSteel" : pct > 0 ? "TileEmerald" : "TileCrimson");
    }

    /// <summary>
    /// Shows or hides a tile that shares a home column with another one (Stocks under LinkedIn, Workstream over X),
    /// giving the other tile the whole column when hidden (both stacked tiles sit in a 1* row), and its rail icon with it.
    /// </summary>
    private void ShowStackedTile(Microsoft.UI.Xaml.Controls.Button tile, string page, bool shown)
    {
        var vis = shown ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        if (tile.Visibility != vis)
        {
            tile.Visibility = vis;
            if (tile.Parent is Microsoft.UI.Xaml.Controls.Grid g)
            {
                var row = Microsoft.UI.Xaml.Controls.Grid.GetRow(tile);
                if (row < g.RowDefinitions.Count)
                    g.RowDefinitions[row].Height = shown ? new Microsoft.UI.Xaml.GridLength(1, Microsoft.UI.Xaml.GridUnitType.Star) : new Microsoft.UI.Xaml.GridLength(0);
                g.RowSpacing = shown ? 12 : 0;
            }
        }
        foreach (var (t, frame) in _railButtons)
            if (t.Page == page) frame.Visibility = vis;
    }
}
