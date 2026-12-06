using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Services;

namespace SideCarMonitor.Controls;

/// <summary>
/// The idea list (Ideas page, and the Ideas tab on the LinkedIn and X pages): best first, with the week's trend, the
/// "matured" note, every source post, and Make to-do / Send to PMCollab / Defer / Not useful. Deferred ideas sit behind
/// a "Deferred (N)" button with Undo defer.
/// </summary>
public static class IdeaCards
{
    private static T Res<T>(string key) => (T)Application.Current.Resources[key];
    private static double Font(string key) => Res<double>(key);

    public static string Filter { get; set; } = "all";
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Status = new();
    /// <summary>Ideas whose Source posts list is open, and whether the deferred ideas are showing.</summary>
    private static readonly HashSet<string> OpenSources = [];
    private static bool _showDeferred;

    public static int Count(IdeaRadar? radar) => radar?.Ranked().Count(i => i.Status == "new") ?? 0;

    public static void Render(StackPanel panel, IdeaRadar? radar, Action rerender)
    {
        if (radar is null)
        {
            panel.Children.Add(Note("The idea radar is off: set assistant.pmcollabProfile in settings."));
            return;
        }
        panel.Children.Add(Note(radar.Busy ? "Reading your feeds for ideas…"
            : radar.Data.LastRun is { } at ? $"Last looked {at:ddd h:mm tt} · {radar.Data.LastResult}. New feed reads are checked automatically."
            : "Looking through your stored posts for the first time…"));

        var ideas = radar.Ranked().Take(40).ToList();
        if (ideas.Count == 0 && !radar.Busy) panel.Children.Add(Note("No ideas yet."));
        var rank = 0;
        foreach (var idea in ideas) panel.Children.Add(Card(radar, idea, ++rank, rerender));

        var deferred = radar.Ranked("deferred").ToList();
        if (deferred.Count == 0) return;
        panel.Children.Add(Button(_showDeferred ? $"Hide deferred ({deferred.Count})" : $"Deferred ({deferred.Count}): still maturing", "PanelBorder",
            () => { _showDeferred = !_showDeferred; rerender(); }));
        if (!_showDeferred) return;
        panel.Children.Add(Note("These come back on their own once they've substantially improved (score up 15, or 3 new voices)."));
        foreach (var idea in deferred) panel.Children.Add(Card(radar, idea, 0, rerender));
    }

    private static Border Card(IdeaRadar radar, IdeaRadar.Idea idea, int rank, Action rerender)
    {
        var deferred = idea.Status == "deferred";
        var body = new StackPanel { Spacing = 4 };
        var meta = new TextBlock { FontSize = Font("FontCaption"), TextWrapping = TextWrapping.Wrap };
        meta.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
        {
            Text = (rank > 0 ? $"#{rank}  " : "") + $"{idea.KindLabel}  ·  score {idea.Score}" + (idea.Effort.Length > 0 ? $"  ·  effort {idea.Effort}" : "") +
                   $"  ·  {idea.Authors} voice{(idea.Authors == 1 ? "" : "s")}" + (idea.BothFeeds ? " (LinkedIn + X)" : "") +
                   (idea.Status == "todo" ? "  ·  on your to-do list" : "") + (deferred ? $"  ·  deferred {idea.DeferredAt:MMM d} at {idea.DeferScore}" : ""),
            Foreground = Res<Brush>(idea.IsPmCollab ? "AccentText" : "TileAmber"),
        });
        if (idea.Trend != 0)
            meta.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
            {
                Text = $"   {(idea.Trend > 0 ? "↑" : "↓")}{Math.Abs(idea.Trend)} this week",
                Foreground = Res<Brush>(idea.Trend > 0 ? "OkBrush" : "AlertBrush"), FontWeight = FontWeights.SemiBold,
            });
        body.Children.Add(meta);
        if (idea.RecentlyMatured)
            body.Children.Add(new TextBlock { Text = "✨ " + idea.MaturedNote, FontSize = Font("FontCaption"), Foreground = Res<Brush>("OkBrush"), TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = idea.Title, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = idea.Pitch, FontSize = Font("FontCaption"), TextWrapping = TextWrapping.Wrap });
        void Line(string label, string text)
        {
            if (text.Length == 0) return;
            var t = new TextBlock { FontSize = Font("FontCaption"), TextWrapping = TextWrapping.Wrap };
            t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = label + ": ", Foreground = Res<Brush>("MutedText") });
            t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text });
            body.Children.Add(t);
        }
        Line(idea.IsPmCollab ? "The pain" : "Why now", idea.Why);
        Line("Who'd pay", idea.WhoPays);
        Line("Smallest version", idea.Smallest);
        Line("What changed", idea.LastChange);
        Line("Research", idea.LastResearch);

        // Source posts: every post backing the idea, newest first; tap one to open it.
        var posts = idea.Evidence.OrderByDescending(e => e.At).ToList();
        if (posts.Count > 0)
        {
            var open = OpenSources.Contains(idea.Id);
            body.Children.Add(Button((open ? "Hide source posts" : "Source posts") + $" ({posts.Count})", "PanelBorder", () =>
            {
                if (!OpenSources.Remove(idea.Id)) OpenSources.Add(idea.Id);
                rerender();
            }, stretch: true));
            if (open)
                foreach (var e in posts)
                {
                    var row = new Button
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                        MinHeight = Res<double>("TouchTarget"), Padding = new Thickness(14, 6, 14, 6), CornerRadius = Res<CornerRadius>("SmallCorner"),
                        IsEnabled = e.Link.Length > 0,
                        Content = new TextBlock
                        {
                            Text = $"“{e.Quote}” — {e.Author} ({(e.Source == "x" ? "X" : "LinkedIn")}, {e.At:MMM d})" + (e.Link.Length > 0 ? "  ↗" : ""),
                            FontSize = Font("FontCaption"), TextWrapping = TextWrapping.Wrap,
                        },
                    };
                    var link = e.Link;
                    row.Click += (_, _) =>
                    {
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(link) { UseShellExecute = true }); } catch { }
                    };
                    body.Children.Add(row);
                }
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };
        var buttons2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (idea.Status != "todo")
            buttons.Children.Add(Button("Make to-do", "TileEmerald", () => { radar.MakeTask(idea.Id); rerender(); }));
        if (radar.PmCollab is not null)
        {
            if (idea.SignalId is null)
                buttons.Children.Add(Button("Send to PMCollab", "TileCobalt", () =>
                {
                    Status[idea.Id] = "Sending\u2026"; rerender();
                    _ = Task.Run(async () =>
                    {
                        var error = await radar.SendToPmCollabAsync(idea.Id);
                        Status[idea.Id] = error ?? "In your PMCollab Brain";
                    });
                }));
            else
                body.Children.Add(new TextBlock
                {
                    Text = idea.SignalId == "unknown" ? "PMCollab: not sure it arrived; check your Brain" : idea.SignalId == "sending" ? "Sending to PMCollab\u2026" : $"In your PMCollab Brain \u2713 ({idea.SignalAt:MMM d})",
                    FontSize = Font("FontCaption"), Foreground = Res<Brush>("AccentText"),
                });
        }
        if (Status.TryGetValue(idea.Id, out var status) && idea.SignalId is null)
            body.Children.Add(new TextBlock { Text = status, FontSize = Font("FontCaption"), Foreground = Res<Brush>("AlertBrush"), TextWrapping = TextWrapping.Wrap });
        if (deferred)
            buttons2.Children.Add(Button("Undo defer", "TileMauve", () => { radar.Undefer(idea.Id); rerender(); }));
        else
            buttons2.Children.Add(Button("Defer", "TileMauve", () => { radar.Defer(idea.Id); rerender(); }));
        buttons2.Children.Add(Button("Not useful", "PanelBorder", () => { radar.Dismiss(idea.Id); rerender(); }));
        if (buttons.Children.Count > 0) body.Children.Add(buttons);
        body.Children.Add(buttons2);

        return new Border
        {
            Child = body, Padding = Res<Thickness>("PanelPadding"), CornerRadius = Res<CornerRadius>("SmallCorner"),
            Background = Res<Brush>("PanelBackground"),
        };
    }

    private static TextBlock Note(string text) =>
        new() { Text = text, FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), TextWrapping = TextWrapping.Wrap };

    private static Button Button(string text, string brush, Action onClick, bool stretch = false)
    {
        var b = new Button
        {
            HorizontalAlignment = stretch ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
            Content = text, FontSize = Font("FontCaption"), MinHeight = Res<double>("TouchTarget"), Padding = new Thickness(18, 6, 18, 6),
            CornerRadius = Res<CornerRadius>("SmallCorner"), Background = Res<Brush>(brush), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        b.Click += (_, _) => onClick();
        return b;
    }
}
