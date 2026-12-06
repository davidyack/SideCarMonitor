using System.Text.Json.Nodes;

namespace SideCarDesk;

/// <summary>Stocks home tile: total value and today's change from the kiosk (/api/summary), green up, red down, ▲/▼.</summary>
public sealed partial class MainWindow
{
    private void DrawStocksTile()
    {
        if (_summary is null) return;
        if (_summary["stocks"] is not { } st)
        {
            // An older kiosk, or stocks turned off there.
            StocksValue.Text = "--";
            StocksDetail.Text = "Not set up";
            StocksTile.Background = Res("TileSteel");
            return;
        }
        double? Num(string k) => st[k] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
        var value = Num("value");
        var change = Num("dayChange") ?? 0;
        var priced = Int(st, "priced") > 0 && value is not null;
        StocksValue.Text = priced ? Pages.StocksPage.Short(value) : "--";
        StocksDetail.Text = priced ? Pages.StocksPage.Change(change, Num("dayChangePct"))
            : Int(st, "portfolios") == 0 ? "Add a portfolio"
            : !Flag(st, "connected") ? Str(st, "problem") ?? "No market data"
            : "Waiting";
        StocksTile.Background = Res(!priced || change == 0 ? "TileSteel" : change > 0 ? "TileEmerald" : "TileCrimson");
    }
}
