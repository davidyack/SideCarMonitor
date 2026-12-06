using Microsoft.UI.Xaml;
using SideCarMonitor.Models;
using SideCarMonitor.Services;

namespace SideCarMonitor;

/// <summary>
/// Scheduled jobs (Services/ScheduledJobs.cs): work the assistant scheduled for itself. Checked from the clock tick
/// about every 30 seconds; results go to Workstream (or Activity when it's down), the phone and the kiosk's voice.
/// The Scheduled page (Settings menu) lists them with Cancel.
/// </summary>
public sealed partial class MainWindow
{
    private ScheduledJobs? _scheduled;
    private DateTime _lastScheduledCheck;

    private void StartScheduledJobs()
    {
        if (_agent is null) return;
        _scheduled = new ScheduledJobs(_agent)
        {
            WorkStream = () => _workStream,
            AddActivity = (what, detail) => DispatcherQueue.TryEnqueue(() =>
                AddFeedEvent(MotionEvent.House("sidecar", "Scheduled job", what, "", DateTime.Now, detail, alert: true))),
            Speak = SpeakScheduledResult,
        };
        _scheduled.Changed += () => DispatcherQueue.TryEnqueue(() =>
        {
            if (ScheduledView.Visibility == Visibility.Visible) ScheduledView.Refresh();
        });
        ScheduledView.Initialize(_scheduled);
        ScheduledView.HomeRequested += ShowHome;
    }

    private void CheckScheduledJobs()
    {
        if (_scheduled is not { } s || DateTime.Now - _lastScheduledCheck < TimeSpan.FromSeconds(30)) return;
        _lastScheduledCheck = DateTime.Now;
        _ = Task.Run(s.RunDueAsync);
    }

    /// <summary>Called from a background thread. Quiet hours are CoWorkStream's (coWorkStream.quietFrom/quietUntil, 22–7).</summary>
    private bool SpeakScheduledResult(string text)
    {
        var cfg = _settings.CoWorkStream;
        var hour = DateTime.Now.Hour;
        var quiet = cfg.QuietFrom > cfg.QuietUntil
            ? hour >= cfg.QuietFrom || hour < cfg.QuietUntil
            : hour >= cfg.QuietFrom && hour < cfg.QuietUntil;
        if (quiet || _voice is null) return false;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!Assistant.IsBusy && _briefSpeech is null) _ = SayAsync(text);
            else PlayChime();
        });
        return true;
    }

    private void ScheduledMenu_Click(object sender, RoutedEventArgs e)
    {
        MenuFlyout.Hide();
        HideOverlayPages();
        HomePage.Visibility = Visibility.Collapsed;
        ScheduledView.Visibility = Visibility.Visible;
        ScheduledView.Show();
    }
}
