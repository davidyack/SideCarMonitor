using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarDesk.Services;
using SideCarTasks.Retirement;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// Export to Excel (desk only): the plan the desk already fetched (GET /api/retirement) plus the profile
/// (GET /api/retirement/profile) and the last what-if, built into sheets by SideCarTasks' RetirementWorkbook and written
/// with ClosedXML. The workbook carries account totals, so the button works only while the Stocks eye is revealed.
/// </summary>
public sealed partial class RetirementView
{
    private Button? _exportBtn;
    private Border? _exportHost;
    private bool _exporting;

    /// <summary>The button for the top bar (wrapped so its tooltip shows while it's disabled).</summary>
    private FrameworkElement ExportButton()
    {
        _exportBtn = Btn("Export to Excel", Safe(ExportAsync, "Export to Excel"), "");
        _exportHost = new Border { Child = _exportBtn, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        UpdateExport();
        return _exportHost;
    }

    private void UpdateExport()
    {
        if (_exportBtn is null || _exportHost is null) return;
        _exportBtn.IsEnabled = _revealed && _r is not null && !_exporting;
        ToolTipService.SetToolTip(_exportHost, !_revealed ? "Tap the eye to export (the workbook includes account totals)"
            : _r is null ? "The plan isn't loaded yet."
            : "Save the whole plan as an Excel workbook. Private: it includes account totals.");
    }

    private async Task ExportAsync()
    {
        if (!_revealed) { _desk.Say("Tap the eye to export (the workbook includes account totals)."); return; }
        if (_r is not { } r) { _desk.Say("The plan isn't loaded yet.", error: true); return; }
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(_desk.WindowId)
        {
            SuggestedStartLocation = Microsoft.Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
            SuggestedFileName = $"Retirement plan {DateTime.Now:yyyy-MM-dd}",
            DefaultFileExtension = ".xlsx",
        };
        picker.FileTypeChoices.Add("Excel workbook", [".xlsx"]);
        string? path;
        try { path = (await picker.PickSaveFileAsync())?.Path; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { _desk.Say($"Couldn't open the save dialog: {ex.Message}", error: true); return; }
        if (string.IsNullOrEmpty(path)) return;
        if (!path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) path += ".xlsx";
        _exporting = true; UpdateExport();
        try
        {
            // The profile for the Inputs sheet: the one being edited, else the saved copy.
            var profile = _edit;
            if (profile is null)
            {
                try
                {
                    var node = await _desk.Client.GetJsonAsync("/api/retirement/profile");
                    if (node?["profile"] is System.Text.Json.Nodes.JsonObject po) profile = JsonSerializer.Deserialize<RetirementProfile>(po.ToJsonString(), RetirementProfile.Json);
                }
                catch (Exception ex) when (ex is KioskOfflineException or HttpRequestException or JsonException or TaskCanceledException) { profile = null; }
            }
            var model = RetirementWorkbook.Build(r, profile, _wResult, DateTime.Now);
            var target = path;
            await Task.Run(() => XlsxWriter.Save(model, target));
            _desk.Say($"Saved {Path.GetFileName(path)} ({model.Sheets.Count} sheets). It includes account totals: keep it private.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            _desk.Say($"Couldn't save the workbook: {ex.Message}", error: true);
        }
        finally { _exporting = false; UpdateExport(); }
    }
}
