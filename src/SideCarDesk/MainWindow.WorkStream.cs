using Microsoft.UI.Xaml;

namespace SideCarDesk;

/// <summary>Workstream home tile: cards waiting in CoWorkStream on the kiosk PC (from /api/summary), red while a decision or incident waits.</summary>
public sealed partial class MainWindow
{
    private void DrawWorkStreamTile()
    {
        if (_summary is null) return;
        if (_summary["workstream"] is not { } ws)
        {
            // An older kiosk, or coWorkStream turned off there: hidden, like the phone (X takes the whole column).
            ShowStackedTile(WorkStreamTile, "Workstream", false);
            return;
        }
        ShowStackedTile(WorkStreamTile, "Workstream", true);
        var waiting = Int(ws, "waiting");
        var needs = Int(ws, "needsYou");
        var connected = Flag(ws, "connected");
        WorkStreamValue.Text = waiting.ToString();
        WorkStreamDetail.Text = !connected && waiting == 0 ? Str(ws, "problem") ?? "Offline"
            : Str(ws, "top") is { Length: > 0 } top ? (connected ? "" : "Offline · ") + (needs > 0 ? $"{needs} need you · " : "") + top
            : connected ? "All clear" : "Offline";
        WorkStreamTile.Background = Res(Flag(ws, "alert") ? "AlertBrush" : "TileCrimson");
    }
}
