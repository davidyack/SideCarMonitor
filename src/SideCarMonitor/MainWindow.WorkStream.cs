using Microsoft.UI.Xaml;
using SideCarMonitor.Models;
using SideCarMonitor.Services;

namespace SideCarMonitor;

/// <summary>
/// Workstream tile: CoWorkStream Personal (see Services/CoWorkStream.cs). The tile counts the waiting cards and shows
/// the most urgent title; the page lists them with their verbs. Every new card goes to Activity (Source "workstream");
/// decisions, incidents and error/critical signals are worth a look, pop up (unless someone is using the kiosk) and are
/// spoken outside quiet hours (except scheduled-job cards: the job speaks those itself when it's "+speak").
/// </summary>
public sealed partial class MainWindow
{
    private CoWorkStream? _workStream;
    private WorkStreamPublisher? _workStreamPublisher;
    /// <summary>The card the popup is about (its button opens the Workstream page on it).</summary>
    private string? _popupWorkstream;

    private void StartWorkStream()
    {
        var cfg = _settings.CoWorkStream;
        WorkStreamView.HomeRequested += ShowHome;
        WorkStreamView.OpenInSideCar = target => { ShowStocks(); StocksView.OpenTarget(target); };
        if (cfg.Enabled)
        {
            try { _workStream = new CoWorkStream(cfg); }
            catch (InvalidOperationException ex) { SystemEvents.Report("CoWorkStream not started", ex.Message, alert: true); }
        }
        WorkStreamView.Initialize(_workStream);
        // The gateway is created earlier (StartAssistant), before this runs: hand it the client now.
        if (_gateway is not null) _gateway.WorkStream = _workStream;
        if (_workStream is { } ws)
        {
            ws.Changed += () => DispatcherQueue.TryEnqueue(() =>
            {
                UpdateWorkStreamTile();
                if (WorkStreamView.Visibility == Visibility.Visible) WorkStreamView.Refresh();
            });
            ws.Arrived += c => DispatcherQueue.TryEnqueue(() => OnWorkStreamCard(c));
            ws.Start();
            // SideCar's own cards: incidents from System alerts, decisions for to-do review questions.
            if (cfg.Publish) _workStreamPublisher = new WorkStreamPublisher(ws, _taskService) { ReviewQuestions = cfg.PublishReviewQuestions };
        }
        UpdateWorkStreamTile();
    }

    private void WorkStreamTile_Click(object sender, RoutedEventArgs e) => ShowWorkStream();

    private void ShowWorkStream(string? focus = null)
    {
        HideOverlayPages();
        HomePage.Visibility = Visibility.Collapsed;
        WorkStreamView.Visibility = Visibility.Visible;
        WorkStreamView.Show(focus);
    }

    /// <summary>Count of waiting cards; the detail is the most urgent one (decisions and incidents first), or why it's stale.</summary>
    private void UpdateWorkStreamTile()
    {
        if (_workStream is not { } ws) { WorkStreamTileValue.Text = "--"; WorkStreamTileDetail.Text = "Turned off"; return; }
        var cards = ws.Cards;
        WorkStreamTileValue.Text = cards.Count == 0 && !ws.Connected && ws.LastRead is null ? "--" : cards.Count.ToString();
        var top = cards.OrderByDescending(c => c.Alert).ThenByDescending(c => c.Group == "needs-you").ThenByDescending(c => c.Created).FirstOrDefault();
        WorkStreamTileDetail.Text = !ws.Connected && ws.LastRead is null ? ws.Problem
            : top is not null ? (ws.Connected ? "" : "Offline · ") + top.Title
            : ws.Connected ? "All clear" : "Offline";
    }

    private void OnWorkStreamCard(CoWorkStream.Card c)
    {
        var detail = string.Join(" · ", new[] { c.Attribution, c.Level is { Length: > 0 } l && l != "medium" && l != "info" ? l : "" }.Where(s => s.Length > 0));
        AddFeedEvent(MotionEvent.House("workstream", "Workstream", $"{c.CategoryLabel}: {c.Title}", c.Glyph, DateTime.Now, detail, alert: c.Alert));
        if (!c.Alert) return;

        var cfg = _settings.CoWorkStream;
        var hour = DateTime.Now.Hour;
        var quiet = cfg.QuietFrom > cfg.QuietUntil
            ? hour >= cfg.QuietFrom || hour < cfg.QuietUntil
            : hour >= cfg.QuietFrom && hour < cfg.QuietUntil;

        var shown = false;
        if (cfg.Popup && PairingPage.Visibility != Visibility.Visible && (EventPopup.Visibility == Visibility.Visible || !KioskIsBusy))
        {
            _popupEvent = null;
            _popupJoinUrl = null;
            _popupWeather = false;
            _popupWorkstream = c.Id;
            EventPopupTitle.Text = c.Title;
            EventPopupWhen.Text = $"{c.CategoryLabel} · {DateTime.Now:h:mm tt}" + (c.Attribution.Length > 0 ? $" · {c.Attribution}" : "");
            EventPopupAi.Text = VoiceService.PlainText(c.Body);
            EventPopupImage.Source = null;
            EventPopupImage.Visibility = Visibility.Collapsed;
            EventPopupAction.Visibility = Visibility.Visible;
            EventPopupActionText.Text = "Open";
            EventPopupActionIcon.Glyph = c.Glyph;
            EventPopup.Visibility = Visibility.Visible;
            StartPopupCountdown(c.Category == "incident" ? 180 : 90);
            shown = true;
        }
        if (quiet) return;
        // Scheduled jobs speak their own results when they're "+speak" (and stay silent when they aren't): announcing the
        // card here too would say a decision twice. The position monitor and retirement planner don't speak themselves.
        if (c.Attribution == ScheduledJobs.Attribution)
        {
            if (shown && _scheduled?.SpeaksItself(c.Title) != true) PlayChime();
            return;
        }
        var spoken = c.Category switch
        {
            "decision" => $"A decision is waiting for you: {c.Title}",
            "incident" => $"Incident: {c.Title}",
            _ => c.Title,
        };
        if (cfg.Speak && _voice is not null && !Assistant.IsBusy && _briefSpeech is null) _ = SayAsync(spoken);
        else if (shown) PlayChime();
    }
}
