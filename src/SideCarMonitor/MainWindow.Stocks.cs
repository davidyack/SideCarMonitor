using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Controls;
using SideCarMonitor.Services;

namespace SideCarMonitor;

/// <summary>
/// Stocks tile: your portfolios with read-only Tradier market data (see Services/StocksService.cs and Tradier.cs).
/// The tile shows today's change in percent only, never dollars (green up, red down, with ▲/▼); the page has insights,
/// portfolio cards, holdings, charts and the CSV / screenshot imports.
/// </summary>
public sealed partial class MainWindow
{
    private StocksService? _stocks;

    private void StartStocks()
    {
        StocksView.HomeRequested += ShowHome;
        if (_settings.Stocks.Enabled)
        {
            _stocks = new StocksService(_settings.Stocks);
            _stocks.Changed += () => DispatcherQueue.TryEnqueue(() =>
            {
                UpdateStocksTile();
                if (StocksView.Visibility == Visibility.Visible) StocksView.Refresh();
            });
            _stocks.Start();
        }
        StocksView.Initialize(_stocks, () => _vision, () => WinRT.Interop.WindowNative.GetWindowHandle(this));
        // The gateway is created earlier (StartAssistant), before this runs: hand it the service now.
        if (_gateway is not null) { _gateway.Stocks = _stocks; _gateway.StocksVision = () => _vision; }
        UpdateStocksTile();
        StartPositionMonitor();
        StartRetirement(); // MainWindow.Retirement.cs
        StocksView.Retirement = _stocks is null ? null : RetirementPanel; // the Retirement tab hosts the planner
    }

    private void StocksTile_Click(object sender, RoutedEventArgs e) => ShowStocks();

    private void ShowStocks()
    {
        HideOverlayPages();
        HomePage.Visibility = Visibility.Collapsed;
        StocksView.Visibility = Visibility.Visible;
        StocksView.Show();
    }

    private void UpdateStocksTile()
    {
        Brush Tile(string key) => (Brush)Application.Current.Resources[key];
        if (_stocks is not { } s) { StocksTileValue.Text = "--"; StocksTileDetail.Text = "Off"; StocksTile.Background = Tile("TileSteel"); return; }
        var snap = s.Snapshot();
        var t = snap.Total;
        if (snap.Portfolios.Count == 0 || t.Priced == 0)
        {
            StocksTileValue.Text = "--";
            StocksTileDetail.Text = !snap.HasToken ? "Add token" : snap.Portfolios.Count == 0 ? "Add a portfolio" : "Waiting";
            StocksTile.Background = Tile("TileSteel");
            return;
        }
        // Privacy: the tile never shows dollar amounts, only today's change in percent and the market or a top mover.
        StocksTileValue.Text = StocksPage.TilePercent(t.DayChangePercent);
        StocksTileDetail.Text = StocksPage.TileDetail(snap);
        // White text on these tile colours stays readable (both well above 4.5:1); the arrow carries the direction too.
        StocksTile.Background = Tile(t.DayChange > 0 ? "TileEmerald" : t.DayChange < 0 ? "TileCrimson" : "TileSteel");
    }
}
