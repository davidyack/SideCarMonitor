using SideCarMonitor.Controls;
using SideCarMonitor.Models;
using SideCarMonitor.Services;

namespace SideCarMonitor;

/// <summary>
/// Retirement planner (Services/RetirementService.cs, RetirementAdvisor.cs, RetirementTools.cs; engine in
/// src/SideCarTasks/Retirement). Started after Stocks (it plans from the portfolios). The UI is
/// <see cref="RetirementPanel"/>, a control the Stocks page's Retirement tab hosts:
/// <code>
///   // in the Stocks page's Retirement tab:
///   tabContent = window.RetirementPanel;          // a UserControl; Initialize() is already called here
///   window.RetirementPanel.Revealed = revealed;   // follow the Stocks eye (totals masked until revealed)
///   window.RetirementPanel.Interacted += KeepRevealed; window.RetirementPanel.Show(); // on tab open
/// </code>
/// </summary>
public sealed partial class MainWindow
{
    private RetirementService? _retirement;
    private RetirementAdvisor? _retirementAdvisor;
    private RetirementTools? _retirementTools;

    /// <summary>The retirement dashboard for the Stocks page's Retirement tab.</summary>
    public RetirementView RetirementPanel { get; } = new();

    private void StartRetirement()
    {
        if (_stocks is null) { RetirementPanel.Initialize(null, null); return; }
        _retirement = new RetirementService(_stocks);
        _retirementAdvisor = new RetirementAdvisor(_retirement, _agent)
        {
            WorkStream = () => _workStream,
            AddActivity = (what, detail) => DispatcherQueue.TryEnqueue(() =>
                AddFeedEvent(MotionEvent.House("sidecar", "Retirement planner", what, "", DateTime.Now, detail, alert: false))),
            // Stocks Concerns and the planner skip advice the other already sent to Workstream (AdviceOverlap).
            ConcernSends = () => _stocksInsights?.ConcernSends() ?? new Dictionary<string, DateTime>(),
        };
        _retirementTools = new RetirementTools(_retirement);
        _retirement.Changed += () => DispatcherQueue.TryEnqueue(RetirementPanel.Refresh);
        _retirementAdvisor.ReportChanged += () => DispatcherQueue.TryEnqueue(RetirementPanel.Refresh);
        RetirementPanel.SetImportHelpers(() => _vision, () => WinRT.Interop.WindowNative.GetWindowHandle(this));
        RetirementPanel.Initialize(_retirement, _retirementAdvisor);
        _retirement.Start();
        _retirementAdvisor.Start();
        if (_gateway is not null) { _gateway.Retirement = _retirement; _gateway.RetirementAdvisor = _retirementAdvisor; }
    }

    /// <summary>The agent's retirement_* tools (read-only; the work runs off the UI thread).</summary>
    private Task<object?> RetirementToolAsync(AgentHost.ToolCall call)
    {
        if (_retirementTools is not { } tools)
            return Task.FromResult<object?>(new { error = "The retirement planner isn't available on the kiosk (it needs stocks.enabled)." });
        return Task.Run(() => tools.HandleAsync(call));
    }
}
