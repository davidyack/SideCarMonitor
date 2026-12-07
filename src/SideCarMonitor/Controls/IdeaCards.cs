using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Services;

namespace SideCarMonitor.Controls;

/// <summary>
/// The idea list (Ideas page, and the Ideas tab on the LinkedIn and X pages): best first, with the week's trend, the
/// "matured" note, every source post, and Ask / Make to-do / Send to PMCollab / Defer / Not useful. Deferred ideas sit
/// behind a "Deferred (N)" button with Undo defer; ideas sent to PMCollab leave the list and sit behind "Sent (N)".
/// Ask opens a touch-sized panel with the idea's Q&amp;A, a box (touch keyboard), Speak and quick questions.
/// </summary>
public static class IdeaCards
{
    private static T Res<T>(string key) => (T)Application.Current.Resources[key];
    private static double Font(string key) => Res<double>(key);

    public static string Filter { get; set; } = "all";
    /// <summary>The kiosk's voice input for Ask's Speak button (null: no Speak button). Set by the window.</summary>
    public static VoiceService? Voice { get; set; }
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Status = new();
    /// <summary>Ideas whose Source posts list is open, and whether the deferred and sent ideas are showing.</summary>
    private static readonly HashSet<string> OpenSources = [];
    private static bool _showDeferred, _showSent;
    /// <summary>"Sent ... to your PMCollab Brain" after a send (the card leaves the list), shown for a couple of minutes.</summary>
    private static (string Text, DateTime At)? _sentNote;

    /// <summary>Accent for revenue plays (PMCollab ideas are blue, wild ideas amber).</summary>
    private static SolidColorBrush? _revenueBrush;
    private static SolidColorBrush RevenueBrush => _revenueBrush ??= new(Windows.UI.Color.FromArgb(0xFF, 0x7F, 0xD4, 0x5B));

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

        if (_sentNote is { } sn && DateTime.Now - sn.At < TimeSpan.FromMinutes(2))
            panel.Children.Add(new TextBlock { Text = sn.Text, FontSize = Font("FontCaption"), Foreground = Res<Brush>("AccentText"), TextWrapping = TextWrapping.Wrap });

        var ideas = radar.Ranked().Take(40).ToList();
        if (ideas.Count == 0 && !radar.Busy) panel.Children.Add(Note("No ideas yet."));
        var rank = 0;
        foreach (var idea in ideas) panel.Children.Add(Card(radar, idea, ++rank, rerender));

        var deferred = radar.Ranked("deferred").ToList();
        if (deferred.Count > 0)
        {
            panel.Children.Add(Button(_showDeferred ? $"Hide deferred ({deferred.Count})" : $"Deferred ({deferred.Count}): still maturing", "PanelBorder",
                () => { _showDeferred = !_showDeferred; rerender(); }));
            if (_showDeferred)
            {
                panel.Children.Add(Note("These come back on their own once they've substantially improved (score up 15, or 3 new voices)."));
                foreach (var idea in deferred) panel.Children.Add(Card(radar, idea, 0, rerender));
            }
        }

        var sent = radar.Ranked("sent").ToList();
        if (sent.Count > 0)
        {
            panel.Children.Add(Button(_showSent ? $"Hide sent ({sent.Count})" : $"Sent to PMCollab ({sent.Count})", "PanelBorder",
                () => { _showSent = !_showSent; rerender(); }));
            if (_showSent)
            {
                panel.Children.Add(Note("In your PMCollab Brain: they're off the list for good (no more re-scoring). You can still ask about them."));
                foreach (var idea in sent) panel.Children.Add(Card(radar, idea, 0, rerender));
            }
        }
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
            Foreground = idea.IsRevenue ? RevenueBrush : Res<Brush>(idea.IsPmCollab ? "AccentText" : "TileAmber"),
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
        Line(idea.WhyLabel, idea.Why);
        Line("Who'd pay", idea.WhoPays);
        Line("Smallest version", idea.Smallest);
        Line("Makes money", idea.RevenueModel);
        Line("First revenue", idea.FirstRevenue);
        Line("Human effort", idea.HumanEffort);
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
        buttons.Children.Add(Button(idea.Qa.Count > 0 ? $"Ask ({idea.Qa.Count})" : "Ask", "TileTeal", () => _ = AskPanelAsync(body, radar, idea, rerender)));
        if (idea.Status != "todo")
            buttons.Children.Add(Button("Make to-do", "TileEmerald", () => { radar.MakeTask(idea.Id); rerender(); }));
        if (idea.IsSent)
            body.Children.Add(new TextBlock
            {
                Text = idea.SignalId == "unknown" ? $"Sent to PMCollab {idea.SignalAt:MMM d h:mm tt}, but not sure it arrived: check your Brain"
                    : $"In your PMCollab Brain \u2713  sent {idea.SignalAt:MMM d h:mm tt}" + (idea.SignalId is { Length: > 0 } sid && sid != "sent" ? $"  \u00b7  signal {sid}" : ""),
                FontSize = Font("FontCaption"), Foreground = Res<Brush>("AccentText"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
            });
        else if (radar.PmCollab is not null)
        {
            if (idea.SignalId is null)
                buttons.Children.Add(Button("Send to PMCollab", "TileCobalt", () =>
                {
                    Status[idea.Id] = "Sending\u2026"; rerender();
                    var title = idea.Title;
                    _ = Task.Run(async () =>
                    {
                        var error = await radar.SendToPmCollabAsync(idea.Id);
                        Status[idea.Id] = error ?? "In your PMCollab Brain";
                        if (error is null) _sentNote = ($"Sent \u201c{title}\u201d to your PMCollab Brain \u2713 It's under Sent at the bottom.", DateTime.Now);
                    });
                }));
            else
                body.Children.Add(new TextBlock { Text = "Sending to PMCollab\u2026", FontSize = Font("FontCaption"), Foreground = Res<Brush>("AccentText") });
        }
        if (Status.TryGetValue(idea.Id, out var status) && idea.SignalId is null)
            body.Children.Add(new TextBlock { Text = status, FontSize = Font("FontCaption"), Foreground = Res<Brush>("AlertBrush"), TextWrapping = TextWrapping.Wrap });
        if (!idea.IsSent)
        {
            if (deferred)
                buttons2.Children.Add(Button("Undo defer", "TileMauve", () => { radar.Undefer(idea.Id); rerender(); }));
            else
                buttons2.Children.Add(Button("Defer", "TileMauve", () => { radar.Defer(idea.Id); rerender(); }));
            buttons2.Children.Add(Button("Not useful", "PanelBorder", () => { radar.Dismiss(idea.Id); rerender(); }));
        }
        if (buttons.Children.Count > 0) body.Children.Add(buttons);
        if (buttons2.Children.Count > 0) body.Children.Add(buttons2);

        return new Border
        {
            Child = body, Padding = Res<Thickness>("PanelPadding"), CornerRadius = Res<CornerRadius>("SmallCorner"),
            Background = Res<Brush>("PanelBackground"),
        };
    }

    private static readonly string[] QuickQuestions = ["Who would pay for this?", "What's the smallest test?", "Who else is doing this?"];
    private static bool _askOpen;

    /// <summary>
    /// Ask: a touch-sized panel with the idea's earlier Q&amp;A, quick questions, a box (the touch keyboard opens on tap),
    /// Speak (the kiosk's voice input) and Send. Each question is a user agent turn with the idea's context
    /// (<see cref="IdeaRadar.AskAsync"/>); the answer shows with light markdown and is saved on the idea.
    /// </summary>
    private static async Task AskPanelAsync(FrameworkElement anchor, IdeaRadar radar, IdeaRadar.Idea idea, Action rerender)
    {
        if (_askOpen || anchor.XamlRoot is null) return;
        _askOpen = true;
        var touch = Res<double>("TouchTarget");
        var caption = Font("FontCaption");
        var thread = new StackPanel { Spacing = 14 };
        var scroll = new ScrollViewer { Content = thread, Height = touch * 4.6, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        void ScrollToEnd() { thread.UpdateLayout(); scroll.ChangeView(null, scroll.ScrollableHeight, null, disableAnimation: true); }
        void AddQuestion(string q, DateTime at) => thread.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = touch * 11, Padding = new Thickness(18, 10, 18, 10),
            CornerRadius = Res<CornerRadius>("SmallCorner"), Background = Res<Brush>("TileCobalt"),
            Child = new TextBlock { Text = q + (at == default ? "" : $"   ({at:MMM d})"), FontSize = caption, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) },
        });
        void AddAnswer(string a) => thread.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(18, 10, 18, 10),
            CornerRadius = Res<CornerRadius>("SmallCorner"), Background = Res<Brush>("PanelBackground"), Child = Markdown(a, caption),
        });
        foreach (var qa in idea.Qa.ToList()) { AddQuestion(qa.Question, qa.At); AddAnswer(qa.Answer); }
        if (idea.Qa.Count == 0)
            thread.Children.Add(Note("Ask anything about this idea: SideCar has its pitch, score history, research and every source post, and can look things up on the web."));

        var box = new TextBox
        {
            PlaceholderText = "Type a question (tap for the keyboard)", FontSize = Font("FontBody"), TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = false, MinHeight = touch, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var status = new TextBlock { FontSize = caption, Foreground = Res<Brush>("MutedText"), TextWrapping = TextWrapping.Wrap };
        var busy = false;
        CancellationTokenSource? listening = null;
        async Task SendAsync(string question)
        {
            question = question.Trim();
            if (busy || question.Length == 0) return;
            listening?.Cancel();
            busy = true;
            box.Text = "";
            AddQuestion(question, default);
            status.Text = "SideCar is thinking (it may look things up)…";
            ScrollToEnd();
            var (reply, error) = await radar.AskAsync(idea.Id, question);
            busy = false;
            if (reply is not null) { AddAnswer(reply); status.Text = ""; }
            else { status.Text = error ?? "Something went wrong."; box.Text = question; }
            ScrollToEnd();
        }
        box.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; _ = SendAsync(box.Text); } };

        var quick = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var q in QuickQuestions) quick.Children.Add(Button(q, "PanelBorder", () => _ = SendAsync(q)));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (Voice is { } voice)
            actions.Children.Add(Button("\U0001F3A4 Speak", "TileMauve", () =>
            {
                if (busy) return;
                listening?.Cancel();
                var cts = listening = new CancellationTokenSource();
                var before = box.Text.TrimEnd();
                status.Text = "Listening… (stops when you pause)";
                var ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var said = await voice.ListenOnceAsync(p => ui.TryEnqueue(() => { if (!cts.IsCancellationRequested) box.Text = (before.Length > 0 ? before + " " : "") + p; }), cts.Token);
                        ui.TryEnqueue(() =>
                        {
                            if (cts.IsCancellationRequested) return;
                            box.Text = (before.Length > 0 ? before + " " : "") + said;
                            status.Text = said.Length == 0 ? "Didn't catch that. Tap Speak again." : "";
                            if (said.Length > 0) _ = SendAsync(box.Text);
                        });
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { ui.TryEnqueue(() => status.Text = $"Couldn't listen: {ex.Message}"); }
                });
            }));
        actions.Children.Add(Button("Send", "TileCobalt", () => _ = SendAsync(box.Text)));
        ContentDialog? dialog = null;
        actions.Children.Add(Button("Close", "PanelBorder", () => dialog?.Hide()));

        // No dialog button row (Close sits next to Send), so the thread gets most of the screen's height.
        scroll.Height = Math.Max(touch * 2.5, anchor.XamlRoot.Size.Height - touch * 5.2);
        var boxRow = new Grid { ColumnSpacing = 8 };
        boxRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        boxRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        boxRow.Children.Add(box);
        Grid.SetColumn(actions, 1);
        boxRow.Children.Add(actions);
        var content = new StackPanel { Spacing = 10, Width = Math.Min(touch * 14, anchor.XamlRoot.Size.Width - touch * 1.5) };
        content.Children.Add(scroll);
        content.Children.Add(new ScrollViewer { Content = quick, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollMode = ScrollMode.Disabled, HorizontalScrollMode = ScrollMode.Enabled });
        content.Children.Add(boxRow);
        content.Children.Add(status);

        dialog = new ContentDialog
        {
            Title = new TextBlock { Text = "Ask about: " + idea.Title, FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis },
            Content = content, DefaultButton = ContentDialogButton.None, XamlRoot = anchor.XamlRoot,
        };
        dialog.Resources["ContentDialogMaxWidth"] = touch * 16;
        dialog.Resources["ContentDialogMaxHeight"] = anchor.XamlRoot.Size.Height;
        dialog.Opened += (_, _) => ScrollToEnd();
        try { await dialog.ShowAsync(); }
        catch (Exception) { /* another dialog is open */ }
        finally { listening?.Cancel(); _askOpen = false; rerender(); }
    }

    /// <summary>Light markdown for answers: paragraphs, # headings, - and 1. lists, **bold**, *italic* / _italic_, `code`, [links](https://...), bare links and --- dividers (inline rules in <see cref="SideCarTasks.LightMarkdown"/>).</summary>
    internal static StackPanel Markdown(string text, double size)
    {
        var panel = new StackPanel { Spacing = 6 };
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Trim().Length == 0) continue;
            if (SideCarTasks.LightMarkdown.IsRule(line))
            {
                panel.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle { Height = 1, Opacity = 0.35, Margin = new Thickness(0, 4, 0, 4), Fill = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Gray) });
                continue;
            }
            var t = new TextBlock { FontSize = size, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            var heading = line.TrimStart().StartsWith('#');
            var bullet = System.Text.RegularExpressions.Regex.Match(line, @"^\s*[-*•]\s+");
            var number = System.Text.RegularExpressions.Regex.Match(line, @"^\s*(\d+)[.)]\s+");
            if (heading) { line = line.TrimStart().TrimStart('#').Trim(); t.FontWeight = FontWeights.SemiBold; }
            else if (bullet.Success) { line = line[bullet.Length..]; t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "•  " }); t.Margin = new Thickness(12, 0, 0, 0); }
            else if (number.Success) { line = line[number.Length..]; t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = number.Groups[1].Value + ".  " }); t.Margin = new Thickness(12, 0, 0, 0); }
            var at = 0;
            foreach (System.Text.RegularExpressions.Match m in SideCarTasks.LightMarkdown.Inline().Matches(line))
            {
                if (m.Index > at) TickerText.AddText(t, t.Inlines, line[at..m.Index]);
                if (m.Groups[1].Success) { var bold = new Microsoft.UI.Xaml.Documents.Span { FontWeight = FontWeights.SemiBold }; TickerText.AddText(t, bold.Inlines, m.Groups[1].Value); t.Inlines.Add(bold); }
                else if (m.Groups[6].Success || m.Groups[7].Success) { var it = new Microsoft.UI.Xaml.Documents.Span { FontStyle = Windows.UI.Text.FontStyle.Italic }; TickerText.AddText(t, it.Inlines, m.Groups[6].Success ? m.Groups[6].Value : m.Groups[7].Value); t.Inlines.Add(it); }
                else if (m.Groups[2].Success) t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = m.Groups[2].Value, FontFamily = new FontFamily("Consolas") });
                else
                {
                    var label = m.Groups[3].Success ? m.Groups[3].Value : m.Groups[5].Value;
                    var url = m.Groups[3].Success ? m.Groups[4].Value : m.Groups[5].Value;
                    var link = new Microsoft.UI.Xaml.Documents.Hyperlink();
                    if (Uri.TryCreate(url, UriKind.Absolute, out var uri)) link.NavigateUri = uri;
                    link.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = label });
                    t.Inlines.Add(link);
                }
                at = m.Index + m.Length;
            }
            if (at < line.Length) TickerText.AddText(t, t.Inlines, line[at..]);
            panel.Children.Add(t);
        }
        return panel;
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
