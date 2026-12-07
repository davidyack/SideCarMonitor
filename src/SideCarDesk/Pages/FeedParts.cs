using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>Shared by the LinkedIn and X pages: the top card, post cards, feed health, "Now discussing", and polling while the kiosk works.</summary>
internal static class FeedParts
{
    /// <summary>The player key of a feed's current briefing (saved positions are kept per episode).</summary>
    public static string PodcastKey(string feed, JsonNode? podcast) => $"{(feed == "x" ? "x-podcast" : "li-podcast")}:{Str(podcast, "at")}";

    /// <summary>
    /// "Now discussing", like the kiosk: while this feed's briefing plays, shows the post(s) the current part of the
    /// briefing is about (the episode's segments: start second → post ids), and follows along as it moves on.
    /// </summary>
    public sealed class NowDiscussing
    {
        private readonly Desk _desk;
        private readonly string _feed;
        private readonly Func<JsonNode?, Border> _card;
        private readonly Action _moved;
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;
        private List<(double Start, List<string> Ids)> _segments = [];
        private Dictionary<string, JsonNode?> _posts = [];
        private string _key = "";
        private List<string> _shown = [];

        public StackPanel View { get; } = new() { Spacing = 8 };

        /// <param name="card">Draws a post the same way as the page's list.</param>
        /// <param name="moved">Called when the briefing moves on to other posts (the page scrolls up to show them).</param>
        public NowDiscussing(Desk desk, string feed, Func<JsonNode?, Border> card, Action moved)
        {
            _desk = desk; _feed = feed; _card = card; _moved = moved;
            _timer = desk.Ui.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Tick += (_, _) => Tick(redraw: false);
        }

        /// <summary>New page data: the briefing's segments and the posts to look them up in.</summary>
        public void Update(JsonNode? info, params string[] lists)
        {
            var p = info?["podcast"];
            _key = PodcastKey(_feed, p);
            _segments = Arr(p, "segments").Select(s => (Dbl(s, "start"), Arr(s, "posts").Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList()))
                .OrderBy(s => s.Item1).ToList();
            _posts = [];
            foreach (var list in lists)
                foreach (var post in Arr(info, list))
                    if (Str(post, "id") is { } id) _posts.TryAdd(id, post);
            Tick(redraw: true);
            if (!_timer.IsRunning) _timer.Start();
        }

        public void Stop() => _timer.Stop();

        private void Tick(bool redraw)
        {
            var ids = _desk.Player.Key == _key && _segments.Count > 0
                ? _segments.LastOrDefault(s => s.Start <= _desk.Player.Position + 0.3).Ids ?? _segments[0].Ids
                : [];
            if (!redraw && ids.SequenceEqual(_shown)) return;
            var moved = !ids.SequenceEqual(_shown) && ids.Count > 0;
            _shown = ids;
            View.Children.Clear();
            if (ids.Count == 0) return;
            View.Children.Add(Fluent.Eyebrow("Now discussing"));
            foreach (var id in ids)
            {
                if (_posts.GetValueOrDefault(id) is not { } post) { View.Children.Add(Muted("A post that's no longer in the list.", 13)); continue; }
                var card = _card(post);
                card.BorderBrush = Fluent.Accent;
                card.BorderThickness = new Thickness(2);
                View.Children.Add(card);
                // Tag this post: a follow-up to-do for it (with an optional note), while the briefing keeps playing.
                var postId = id;
                var result = Fluent.Small("", Fluent.Text2);
                var tag = Fluent.Secondary("Tag · follow-up to-do", async () =>
                {
                    var note = await _desk.AskTextAsync("Follow up on this post", "Add a note (optional)", ok: "Tag");
                    if (note is null) return;
                    result.Text = "Saving a follow-up to-do…";
                    var r = await _desk.Send($"/api/{_feed}/podcast/tag-post", new JsonObject { ["id"] = postId, ["text"] = note }, "Tag");
                    result.Text = r.Ok && r.Error is null ? Str(r.Body, "reply") ?? "Saved a follow-up to-do." : r.Error ?? "Saved; it'll be sent when the kiosk is back.";
                    if (r.Ok && r.Error is null) _desk.Say(result.Text);
                }, "");
                View.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { tag, result } });
            }
            if (moved && !redraw) _moved();
        }
    }

    /// <summary>A post's text, cut to 8 lines; click to show it all (click again to shorten).</summary>
    public static TextBlock PostText(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 15, MaxLines = 8, TextTrimming = TextTrimming.WordEllipsis };
        t.Tapped += (_, _) => { if (t.SelectedText.Length == 0) t.MaxLines = t.MaxLines == 0 ? 8 : 0; };
        return t;
    }

    /// <summary>Header for a list section: a bold label with a count.</summary>
    public static TextBlock Section(string text) => new() { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Res("MutedText"), Margin = new Thickness(0, 6, 0, 0) };

    /// <summary>
    /// The top of LinkedIn and X (same states and words as the phone's FeedHero): it answers "what should I do now?".
    /// Left: "N things worth your attention" and the topics (or Updating / All caught up). Right: the one main action,
    /// Play briefing (resumes; Tag and topic marks in the player bar) or Make my briefing, plus Mark as heard (clears
    /// the episode's posts from the feed). "Done · 12 new, 4 signal" shows for a minute after an update finishes.
    /// </summary>
    public sealed class Hero
    {
        /// <summary>Draws a post the same way as the page's list (for View's post details).</summary>
        public Func<JsonNode?, Border>? Card { get; set; }
        private bool _wasUpdating;
        private DateTime _doneUntil;

        public UIElement Build(Desk desk, string feed, string name, JsonNode? p, string? problem, bool updating, DateTime? lastChecked,
            string lastResult, IReadOnlyList<(string Title, string Who)> topics, Func<Task> reload, Func<Task> onUpdate, string next)
        {
            if (_wasUpdating && !updating) _doneUntil = DateTime.Now.AddMinutes(1);
            _wasUpdating = updating;
            var justDone = !updating && DateTime.Now < _doneUntil;
            var result = LastResultText(lastResult);
            var status = Str(p, "status") ?? "";
            var ready = status == "ready" && !Flag(p, "cleared");
            var readable = Flag(p, "text") && !Flag(p, "cleared");
            var preparing = status == "preparing";
            var candidates = Int(p, "candidates");
            var hasNews = Flag(p, "hasNews");
            var worth = topics.Count > 0 && (ready || candidates > 0 || preparing);

            var (eyebrow, eyebrowBrush) = problem is not null ? ("Needs attention", Fluent.Critical)
                : updating ? ("Updating", Fluent.Accent)
                : justDone ? ($"Done · {(result.Length > 0 ? result : "updated")}", Fluent.Good)
                : preparing ? ("Making your briefing", Fluent.Accent)
                : worth && ready && !hasNews ? ("Today's briefing · ready", Fluent.Accent)
                : worth ? ("New since your last briefing", Fluent.Accent)
                : ("All caught up", Fluent.Good);
            var headline = problem ?? (updating ? "Reading new posts…"
                : worth ? $"{topics.Count} {(topics.Count == 1 ? "thing" : "things")} worth your attention"
                : "Nothing new since your last briefing");
            var footer = problem is not null ? ""
                : updating ? "This usually takes about a minute."
                : string.Join(" · ", new[] { Checked(lastChecked), justDone ? null : result }.Where(s => !string.IsNullOrEmpty(s)));

            var left = new StackPanel { Spacing = 20 };
            left.Children.Add(Stack(6, Fluent.Eyebrow(eyebrow, eyebrowBrush), Fluent.Headline(headline)));
            if (worth && problem is null && !updating)
            {
                var list = new StackPanel { Spacing = 14 };
                for (var n = 0; n < topics.Count; n++)
                {
                    var row = new Grid { ColumnSpacing = 16 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                    row.ColumnDefinitions.Add(new ColumnDefinition());
                    row.Children.Add(new TextBlock { Text = $"{n + 1}", FontFamily = Fluent.Display, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = Fluent.Accent, HorizontalAlignment = HorizontalAlignment.Right });
                    var t = Stack(2, new TextBlock { Text = topics[n].Title, FontSize = 17, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.WordEllipsis, Foreground = Fluent.Text });
                    if (topics[n].Who.Length > 0) t.Children.Add(Fluent.Small(topics[n].Who));
                    Grid.SetColumn(t, 1);
                    row.Children.Add(t);
                    list.Children.Add(row);
                }
                left.Children.Add(list);
            }
            if (footer.Length > 0) left.Children.Add(Fluent.Small(footer));

            // The one main action.
            var right = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center, MinWidth = 220 };
            var api = $"/api/{feed}/podcast";
            var key = PodcastKey(feed, p);
            Task Play()
            {
                var marks = Arr(p, "segments").Select(s => Dbl(s, "start")).Where(s => s > 0).OrderBy(s => s).ToList();
                return desk.Player.PlayAsync(key, $"{name} briefing", () => desk.Client.GetBytesAsync($"{api}/audio"), marks,
                    ("Tag", async (double position) =>
                    {
                        var text = await desk.AskTextAsync("Tag this", "Add a note (optional)", ok: "Tag");
                        if (text is null) return;
                        var r = await desk.Send($"{api}/tag", new JsonObject { ["text"] = text, ["position"] = position }, "Tag");
                        if (r.Ok && r.Error is null) desk.Say(Str(r.Body, "reply") is { Length: > 0 } reply ? reply : "Tagged: saved as a to-do.");
                    }));
            }
            Task View() => ReadBriefingAsync(desk, feed, name, p, Card, reload);
            async Task Make()
            {
                if ((await desk.Send(api, null, "Make my briefing", "Making your briefing; it takes a minute or two.")).Accepted) await reload();
            }
            if (updating)
            {
                right.Children.Add(new ProgressRing { IsActive = true, Width = 32, Height = 32, Foreground = Fluent.Accent });
                right.Children.Add(Centered(Fluent.Small("Updating…", Fluent.Text2)));
            }
            if (problem is null && !updating)
            {
                if (preparing)
                {
                    right.Children.Add(new ProgressRing { IsActive = true, Width = 32, Height = 32, Foreground = Fluent.Accent });
                    right.Children.Add(Centered(Fluent.Small("Ready in about a minute", Fluent.Text2)));
                }
                else if (ready)
                {
                    right.Children.Add(Stretch(Fluent.Primary(desk.Player.Key == key ? "Play / pause" : "Play", Play, "\uE768", 52)));
                    right.Children.Add(Stretch(Fluent.Secondary("View", View, "\uE8A5")));
                    var saved = desk.Player.SavedPosition(key);
                    right.Children.Add(Centered(Fluent.Small($"{Clock(Dbl(p, "seconds"))} · covers {Int(p, "posts")} posts" + (saved > 0 ? $" · left off at {Clock(saved)}" : ""), Fluent.Text2)));
                    var more = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                    if (hasNews && candidates > 0) more.Children.Add(Fluent.Quiet("Make a new one", Make));
                    more.Children.Add(Fluent.Quiet("Mark as heard", async () =>
                    {
                        if (desk.Player.Key == key) desk.Player.Stop();
                        var r = await desk.Send($"{api}/clear", null, "Mark as heard");
                        if (r.Ok && r.Error is null) desk.Say($"Cleared {Int(r.Body, "cleared")} posts from the feed (they stay on profiles).");
                        if (r.Accepted) await reload();
                    }));
                    right.Children.Add(more);
                }
                else if (candidates > 0)
                {
                    right.Children.Add(Stretch(Fluent.Primary("Make my briefing", Make, "\uE768", 52)));
                    right.Children.Add(Stretch(Fluent.Secondary("View", View, "\uE8A5")));
                    right.Children.Add(Centered(Fluent.Small($"{candidates} new posts · about a minute to make" + (readable ? " · View reads it now" : ""), Fluent.Text2)));
                }
                else
                {
                    right.Children.Add(Centered(new Border
                    {
                        Width = 48, Height = 48, CornerRadius = new CornerRadius(24), Background = Fluent.GoodSoft,
                        Child = new FontIcon { Glyph = "", FontSize = 20, Foreground = Fluent.Good },
                    }));
                    right.Children.Add(Centered(Fluent.Small(next, Fluent.Text2)));
                    right.Children.Add(Stretch(Fluent.Secondary("Check now", onUpdate, "")));
                }
                // Update is always here; it's the main action only when there's nothing to hear.
                if (ready || candidates > 0 || preparing) right.Children.Add(Centered(Fluent.Quiet("Check for new posts", onUpdate, "")));
            }

            var grid = new Grid { ColumnSpacing = 32 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(left);
            if (right.Children.Count > 0)
            {
                var rightBox = new Border { BorderBrush = Fluent.Stroke, BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(32, 0, 0, 0), Child = right };
                Grid.SetColumn(rightBox, 1);
                grid.Children.Add(rightBox);
            }
            var stack = new StackPanel();
            if (updating || preparing) stack.Children.Add(new ProgressBar { IsIndeterminate = true, Foreground = Fluent.Accent, Background = Fluent.AccentSoft });
            stack.Children.Add(new Border { Padding = new Thickness(40, 32, 40, 32), Child = grid });
            return Fluent.FCard(stack, 0);
        }

        private static T Centered<T>(T e) where T : FrameworkElement { e.HorizontalAlignment = HorizontalAlignment.Center; return e; }
        private static T Stretch<T>(T e) where T : FrameworkElement { e.HorizontalAlignment = HorizontalAlignment.Stretch; return e; }

        /// <summary>
        /// The kiosk's last-update line, short: "nothing new" or "12 new, 4 signal". LinkedIn says "Read 30 posts: 12 new,
        /// 4 signal", X "Read 12 new posts, 4 signal"; anything else (an error) is shown as is.
        /// </summary>
        private static string LastResultText(string result)
        {
            var m = System.Text.RegularExpressions.Regex.Match(result, @"^Read \d+ posts: (\d+) new, (\d+) signal");
            if (!m.Success) m = System.Text.RegularExpressions.Regex.Match(result, @"^Read (\d+) new posts, (\d+) signal");
            if (!m.Success) return result;
            return m.Groups[1].Value == "0" ? "nothing new" : $"{m.Groups[1].Value} new, {m.Groups[2].Value} signal";
        }

        /// <summary>"Checked 10:42 AM", "Checked yesterday 7:01 AM", "Checked Tue 7:01 AM".</summary>
        private static string? Checked(DateTime? at) => at is not { } a ? null
            : a.Date == DateTime.Today ? $"Checked {a:h:mm tt}"
            : a.Date == DateTime.Today.AddDays(-1) ? $"Checked yesterday {a:h:mm tt}"
            : $"Checked {a:ddd h:mm tt}";
    }

    /// <summary>LinkedIn's digest lines ("- Name (Org): what they said") as topics, best first.</summary>
    /// <summary>
    /// View: the briefing to read instead of hear. Writes the text first when there's no current one (no audio, about
    /// a minute). Paragraphs with numbered post buttons where they refer to posts; a click shows that post's card and
    /// Tag on the right. Done marks the briefing's posts read, like Mark as heard.
    /// </summary>
    public static async Task ReadBriefingAsync(Desk desk, string feed, string name, JsonNode? podcast, Func<JsonNode?, Border>? card, Func<Task> reload)
    {
        var api = $"/api/{feed}/podcast";
        var grid = new Grid { ColumnSpacing = 24, MinHeight = 480, MinWidth = 900 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        var text = new StackPanel { Spacing = 16 };
        var side = new StackPanel { Spacing = 12 };
        side.Children.Add(Fluent.Small("Click a numbered post in the text to see it here.", Fluent.Text2));
        grid.Children.Add(new ScrollViewer { Content = text, MaxHeight = 900, Padding = new Thickness(0, 0, 12, 0) });
        var sideScroll = new ScrollViewer { Content = side, MaxHeight = 900 };
        Grid.SetColumn(sideScroll, 1);
        grid.Children.Add(sideScroll);

        async Task FillAsync()
        {
            var current = Flag(podcast, "text") && !Flag(podcast, "cleared") && !Flag(podcast, "hasNews");
            JsonNode? t = null;
            try
            {
                if (!current)
                {
                    text.Children.Add(Stack(10, new ProgressRing { IsActive = true, Width = 32, Height = 32, Foreground = Fluent.Accent, HorizontalAlignment = HorizontalAlignment.Left },
                        Fluent.Small("Writing your briefing… (about a minute, no audio)", Fluent.Text2)));
                    await desk.Client.SendLiveAsync(HttpMethod.Post, $"{api}/text", () => new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
                    for (var n = 0; n < 90 && t is null; n++)
                    {
                        await Task.Delay(2000);
                        var got = await desk.Client.SendLiveAsync(HttpMethod.Get, $"{api}/text");
                        if (got.Status < 400 && Flag(got.Body, "available") && !Flag(got.Body, "cleared") && !Flag(got.Body, "hasNews")) t = got.Body;
                    }
                }
                else t = (await desk.Client.SendLiveAsync(HttpMethod.Get, $"{api}/text")).Body;
            }
            catch (Services.KioskOfflineException) { }
            text.Children.Clear();
            if (t is null || !Flag(t, "available")) { text.Children.Add(Fluent.Small("The briefing isn't ready (or the kiosk is out of reach). Try View again in a minute.", Fluent.Text2)); return; }
            var posts = t["posts"] as JsonObject;
            var numbers = new Dictionary<string, int>();
            foreach (var para in Arr(t, "paragraphs"))
            {
                var rich = new RichTextBlock { FontSize = 17, LineHeight = 27, TextWrapping = TextWrapping.Wrap, Foreground = Fluent.Text };
                var block = new Microsoft.UI.Xaml.Documents.Paragraph();
                foreach (var part in para?.AsArray() ?? [])
                {
                    if (Str(part, "t") is { } run) block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = run });
                    else if (Str(part, "p") is { } id)
                    {
                        if (!numbers.ContainsKey(id)) numbers[id] = numbers.Count + 1;
                        var number = numbers[id];
                        var b = new Button
                        {
                            Content = new TextBlock { Text = "\U0001F4C4" + number, FontSize = 13 }, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(3, 0, 3, -5),
                            MinHeight = 0, Height = 24, CornerRadius = new CornerRadius(6), Background = Fluent.AccentSoft,
                        };
                        ToolTipService.SetToolTip(b, $"Post {number}");
                        b.Click += (_, _) =>
                        {
                            side.Children.Clear();
                            side.Children.Add(Fluent.Eyebrow($"Post {number}"));
                            var post = posts?[id];
                            side.Children.Add(post is not null && card is not null ? card(post) : Fluent.Small("That post isn't here any more.", Fluent.Text2));
                            var result = Fluent.Small("", Fluent.Text2);
                            Button? tag = null;
                            tag = Fluent.Secondary("Tag", async () =>
                            {
                                tag!.IsEnabled = false;
                                result.Text = "Saving a follow-up to-do…";
                                var r = await desk.Send($"{api}/tag-post", new JsonObject { ["id"] = id, ["text"] = "" }, "Tag");
                                result.Text = r.Ok && r.Error is null ? Str(r.Body, "reply") ?? "Saved a follow-up to-do." : r.Error ?? "Saved; it'll be sent when the kiosk is back.";
                            }, "");
                            side.Children.Add(tag);
                            side.Children.Add(result);
                        };
                        block.Inlines.Add(new Microsoft.UI.Xaml.Documents.InlineUIContainer { Child = b });
                    }
                }
                rich.Blocks.Add(block);
                text.Children.Add(rich);
            }
        }

        _ = FillAsync();
        if (await desk.DialogAsync($"{name} briefing", grid, "Done · I've read it"))
        {
            if (desk.Player.Key == PodcastKey(feed, podcast)) desk.Player.Stop();
            var r = await desk.Send($"{api}/clear", null, "Mark as heard");
            if (r.Ok && r.Error is null) desk.Say($"Cleared {Int(r.Body, "cleared")} posts from the feed.");
        }
        await reload();
    }

    public static List<(string Title, string Who)> DigestTopics(string? digest, int max = 3) =>
        (digest ?? "").Split('\n').Select(l => l.Trim().TrimStart('-', '•').Trim()).Where(l => l.Length > 0).Take(max).Select(l =>
        {
            var colon = l.IndexOf(": ", StringComparison.Ordinal);
            return colon is > 0 and <= 80 && l.Length > colon + 2 ? (char.ToUpper(l[colon + 2]) + l[(colon + 3)..], l[..colon]) : (l, "");
        }).ToList();

    /// <summary>
    /// A post card: what was said first (bold), tags above it, who and when quietly under it; the actions appear when
    /// the pointer is over the card (or a control in it has focus).
    /// </summary>
    public static Border Post(IEnumerable<Border> tags, string text, string author, string meta, IEnumerable<Button> actions, UIElement? extra = null)
    {
        var acts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Opacity = 0, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var a in actions) acts.Children.Add(a);
        var top = new Grid { MinHeight = 32 };
        var tagRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var t in tags) tagRow.Children.Add(t);
        top.Children.Add(tagRow);
        top.Children.Add(acts);

        var body = PostText(text);
        body.FontSize = 17; body.FontWeight = FontWeights.Medium; body.Foreground = Fluent.Hex(0xFFFAFAFA); body.LineHeight = 26;
        var who = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        who.Children.Add(Fluent.Avatar(author));
        who.Children.Add(new TextBlock { Text = author, FontSize = 13, Foreground = Fluent.Hex(0xFFE0E0E0), VerticalAlignment = VerticalAlignment.Center });
        if (meta.Length > 0) who.Children.Add(new TextBlock { Text = "· " + meta, FontSize = 13, Foreground = Fluent.Caption, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(top);
        panel.Children.Add(body);
        if (extra is not null) panel.Children.Add(extra);
        panel.Children.Add(who);
        var card = Fluent.FCard(panel, 0);
        card.Padding = new Thickness(24, 16, 24, 18);
        card.CornerRadius = new CornerRadius(10);
        card.PointerEntered += (_, _) => { acts.Opacity = 1; card.Background = Fluent.CardHover; card.BorderBrush = Fluent.StrokeStrong; };
        card.PointerExited += (_, _) => { acts.Opacity = 0; card.Background = Fluent.Card; card.BorderBrush = Fluent.Stroke; };
        card.GotFocus += (_, _) => acts.Opacity = 1;
        return card;
    }

    /// <summary>"55% signal, last 14 days" and, when there are noisy people, a way to deal with them (same as the phone's FeedHealth).</summary>
    public static Border? Health(string? health, int noisy, Func<Task> review)
    {
        var m = System.Text.RegularExpressions.Regex.Match(health ?? "", @"(\d+)% signal");
        if (!m.Success) return null;
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(new TextBlock { Text = "Your feed, last 14 days", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Fluent.Hex(0xFFE0E0E0) });
        var big = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        big.Children.Add(new TextBlock { Text = $"{m.Groups[1].Value}%", FontFamily = Fluent.Display, FontSize = 40, FontWeight = FontWeights.SemiBold, Foreground = Fluent.Text });
        big.Children.Add(new TextBlock { Text = "signal", FontSize = 15, Foreground = Fluent.Hex(0xFFE0E0E0), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 9) });
        panel.Children.Add(big);
        if (noisy > 0)
        {
            panel.Children.Add(new Border { Height = 1, Background = Fluent.Stroke });
            panel.Children.Add(Stack(2,
                new TextBlock { Text = $"{noisy} {(noisy == 1 ? "person posts" : "people post")} mostly noise", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Fluent.Text, TextWrapping = TextWrapping.Wrap },
                Fluent.Small("Mute them to keep Signal and your briefings clean", Fluent.Text2)));
            var b = Fluent.Secondary("Review", review);
            b.HorizontalAlignment = HorizontalAlignment.Left;
            panel.Children.Add(b);
        }
        return Fluent.FCard(panel, 24);
    }

    /// <summary>Reloads the page every few seconds while the kiosk is busy (reading, preparing a briefing).</summary>
    public sealed class Poller(Desk desk, Func<Task> reload)
    {
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _timer;
        private DateTime _until;

        /// <summary>Keep polling while <paramref name="busy"/>, or for a while after a slow request was sent.</summary>
        public void Update(bool busy, TimeSpan? extra = null)
        {
            if (extra is { } e) _until = DateTime.Now + e;
            if (busy || DateTime.Now < _until)
            {
                if (_timer is null)
                {
                    _timer = desk.Ui.CreateTimer();
                    _timer.Interval = TimeSpan.FromSeconds(5);
                    _timer.Tick += async (_, _) => { try { await reload(); } catch (Exception) { /* next tick or Refresh */ } };
                }
                if (!_timer.IsRunning) _timer.Start();
            }
            else Stop();
        }

        public void Stop() => _timer?.Stop();
    }
}

/// <summary>
/// The idea radar list (Ideas tile, and the Ideas tab on LinkedIn and X): All / PMCollab / Wild ideas, best first,
/// with Make to-do, Not useful and Send to PMCollab. <paramref name="source"/> keeps only ideas with evidence from
/// that feed ("linkedin" or "x"); null shows all.
/// </summary>
internal sealed class IdeasList(Desk desk, string? source)
{
    private readonly StackPanel _root = new() { Spacing = 10 };
    private readonly StackPanel _list = new() { Spacing = 10 };
    private string _filter = "all";
    private bool _built;

    public UIElement View
    {
        get
        {
            if (!_built)
            {
                _built = true;
                var names = new[] { ("all", "All"), ("pmcollab", "PMCollab"), ("revenue", "Revenue"), ("wild", "Wild ideas"), ("deferred", "Deferred"), ("sent", "Sent") };
                _root.Children.Add(Tabs(names.Select(n => n.Item2), "All", label =>
                {
                    _filter = names.First(n => n.Item2 == label).Item1;
                    _ = LoadAsync();
                }));
                _root.Children.Add(_list);
            }
            return _root;
        }
    }

    public async Task LoadAsync()
    {
        JsonNode? info;
        try { info = await desk.Client.GetJsonAsync($"/api/ideas?filter={_filter}"); }
        catch (Exception ex) when (ex is Services.KioskOfflineException or InvalidOperationException or System.Text.Json.JsonException)
        {
            _list.Children.Clear();
            _list.Children.Add(Muted($"Couldn't load ideas: {ex.Message}"));
            return;
        }
        Draw(info);
    }

    private void Draw(JsonNode? info)
    {
        _list.Children.Clear();
        if (!Flag(info, "available")) { _list.Children.Add(Muted("The idea radar isn't set up on the kiosk (add pmcollab-profile.md).")); return; }
        _list.Children.Add(Muted(Flag(info, "busy") ? "Reading your feeds for ideas…" : Str(info, "lastResult") ?? ""));
        var ideas = Arr(info, "ideas").Where(i => source is null || Arr(i, "evidence").Any(e => (Str(e, "source") == "x") == (source == "x"))).ToList();
        if (_filter == "deferred")
            _list.Children.Add(Muted("Deferred ideas keep gathering evidence and being re-scored; they come back on their own once they've substantially improved (score up 15, or 3 new voices)."));
        else if (_filter == "sent")
            _list.Children.Add(Muted("Sent to your PMCollab Brain, newest first: off the list for good (no more re-scoring). You can still ask about them."));
        else
        {
            var notes = new List<string>();
            if (Int(info, "deferredCount") is var dc and > 0) notes.Add($"{dc} deferred idea{(dc == 1 ? "" : "s")} still maturing (Deferred tab)");
            if (Int(info, "sentCount") is var sc and > 0) notes.Add($"{sc} sent to PMCollab (Sent tab)");
            if (notes.Count > 0) _list.Children.Add(Muted(string.Join(" · ", notes) + "."));
        }
        if (ideas.Count == 0) _list.Children.Add(Muted(_filter == "sent" ? "Nothing sent to PMCollab yet." : "No ideas here yet."));
        var canSend = Flag(info, "pmcollab");
        var n = 0;
        foreach (var idea in ideas) _list.Children.Add(IdeaCard(idea, _filter is "sent" or "deferred" ? 0 : ++n, canSend));
    }

    private Border IdeaCard(JsonNode? i, int rank, bool canSend)
    {
        var id = Str(i, "id") ?? "";
        var pm = Flag(i, "pmcollab");
        var panel = new StackPanel { Spacing = 4 };
        var deferred = Flag(i, "deferred");
        var sent = Flag(i, "sent");
        var meta = (rank > 0 ? $"#{rank}  " : "") + $"{Str(i, "kindLabel")}  ·  score {Int(i, "score")}"
                   + (Str(i, "effort") is { Length: > 0 } effort ? $"  ·  effort {effort}" : "")
                   + $"  ·  {Int(i, "sources")} voice{(Int(i, "sources") == 1 ? "" : "s")}" + (Flag(i, "bothFeeds") ? " (LinkedIn + X)" : "")
                   + (Str(i, "status") == "todo" ? "  ·  on your to-do list" : Str(i, "status") == "new" ? "  ·  new" : "")
                   + (deferred && When(i, "deferredAt") is { } da ? $"  ·  deferred {da:MMM d} at {Int(i, "deferScore")}" : "");
        var metaText = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        var revenue = Flag(i, "revenue") || Str(i, "kind") == "pmcollab-revenue";
        metaText.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
        {
            Text = meta,
            // Revenue plays get their own green accent (PMCollab ideas blue, wild ideas amber).
            Foreground = revenue ? new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x3F, 0xA8, 0x4A)) : Res(pm ? "AccentText" : "WarnBrush"),
        });
        var trend = Int(i, "trend");
        if (trend != 0)
            metaText.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
            {
                Text = $"   {(trend > 0 ? "↑" : "↓")}{Math.Abs(trend)} this week", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = Res(trend > 0 ? "OkBrush" : "AlertBrush"),
            });
        panel.Children.Add(metaText);
        if (Str(i, "matured") is { Length: > 0 } matured)
            panel.Children.Add(new TextBlock { Text = "✨ " + matured, FontSize = 13, Foreground = Res("OkBrush"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(Heading(Str(i, "title") ?? "", 18));
        if (Str(i, "pitch") is { Length: > 0 } pitch) panel.Children.Add(Body(pitch));
        void Labeled(string label, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var t = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, IsTextSelectionEnabled = true };
            t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"{label}: ", Foreground = Res("MutedText") });
            t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text });
            panel.Children.Add(t);
        }
        Labeled(Str(i, "whyLabel") ?? (pm ? "The pain" : "Why now"), Str(i, "why"));
        Labeled("Who'd pay", Str(i, "whoPays"));
        Labeled("Smallest version", Str(i, "smallest"));
        Labeled("Makes money", Str(i, "revenueModel"));
        Labeled("First revenue", Str(i, "firstRevenue"));
        Labeled("Human effort", Str(i, "humanEffort"));
        Labeled("What changed", Str(i, "lastChange"));
        Labeled("Research", Str(i, "research"));
        var history = Arr(i, "history").ToList();
        if (history.Count > 1)
            Labeled("Score history", string.Join("  →  ", history.Select(h => $"{When(h, "at"):MMM d} {Int(h, "score")}")));

        // Source posts: every post backing the idea, newest first.
        var posts = Arr(i, "evidence").ToList();
        if (posts.Count > 0)
        {
            var list = new StackPanel { Spacing = 6 };
            foreach (var e in posts)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(new TextBlock
                {
                    Text = $"“{Str(e, "quote")}” — {Str(e, "author")} ({(Str(e, "source") == "x" ? "X" : "LinkedIn")}{(When(e, "at") is { } at ? $", {at:MMM d}" : "")})",
                    FontSize = 12, Foreground = Res("MutedText"), TextWrapping = TextWrapping.Wrap, MaxWidth = 900, IsTextSelectionEnabled = true,
                });
                if (Str(e, "link") is { Length: > 0 } link) row.Children.Add(Link("Open post", link));
                list.Children.Add(row);
            }
            panel.Children.Add(new Expander
            {
                Header = $"Source posts ({posts.Count})", Content = list, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, IsExpanded = posts.Count <= 3,
            });
        }
        var sentAt = When(i, "sentAt") is { } sa ? $" {sa:MMM d, h:mm tt}" : "";
        switch (Str(i, "signal"))
        {
            case null: break;
            case "sending": panel.Children.Add(new TextBlock { Text = "Sending to PMCollab…", FontSize = 13, Foreground = Res("AccentText") }); break;
            case "unknown": panel.Children.Add(new TextBlock { Text = $"Sent to PMCollab{sentAt}, but not sure it arrived: check your Brain", FontSize = 13, Foreground = Res("WarnBrush"), TextWrapping = TextWrapping.Wrap }); break;
            case var sid:
                panel.Children.Add(new TextBlock
                {
                    Text = $"In your PMCollab Brain ✓  sent{sentAt}" + (sid is { Length: > 0 } && sid != "sent" ? $"  ·  signal {sid}" : ""),
                    FontSize = 13, Foreground = Res("AccentText"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                });
                break;
        }

        var qaCount = Arr(i, "qa").Count();
        var actions = new List<UIElement>
        {
            Btn(qaCount > 0 ? $"Ask ({qaCount})" : "Ask", async () => { await AskDialogAsync(i); await LoadAsync(); }, glyph: "", background: "TileTeal"),
        };
        if (Str(i, "status") != "todo")
            actions.Add(Btn("Make to-do", async () =>
            {
                if ((await desk.Send($"/api/ideas/{id}/action", new JsonObject { ["action"] = "todo" }, "Make to-do", "Added to your to-dos.")).Accepted) await LoadAsync();
            }, glyph: "", background: "TileEmerald"));
        if (sent) { panel.Children.Add(Actions(actions.ToArray())); return Card(panel); }
        if (deferred)
            actions.Add(Btn("Undo defer", async () =>
            {
                if ((await desk.Send($"/api/ideas/{id}/action", new JsonObject { ["action"] = "undefer" }, "Undo defer", "Back on your list.")).Accepted) await LoadAsync();
            }, background: "TileMauve"));
        else
            actions.Add(Btn("Defer", async () =>
            {
                if ((await desk.Send($"/api/ideas/{id}/action", new JsonObject { ["action"] = "defer" }, "Defer",
                        "Deferred: it keeps maturing and comes back once it's substantially better.")).Accepted) await LoadAsync();
            }, background: "TileMauve"));
        actions.Add(Btn("Not useful", async () =>
        {
            if ((await desk.Send($"/api/ideas/{id}/action", new JsonObject { ["action"] = "dismiss" }, "Not useful")).Accepted) await LoadAsync();
        }, background: "TileSteel"));
        if (canSend && Str(i, "signal") is null)
            actions.Add(Btn("Send to PMCollab", async () =>
            {
                if (!await desk.ConfirmAsync("Send to PMCollab", $"Send “{Str(i, "title")}” to your PMCollab Brain as an agent-found signal? It's sent once and can't be undone, and the idea moves to Sent.", "Send")) return;
                // Not retry-safe on the PMCollab side, so never queued: if it can't go now, it isn't sent.
                await desk.Send($"/api/ideas/{id}/action", new JsonObject { ["action"] = "pmcollab" }, "Send to PMCollab", "Sent to your PMCollab Brain; it's under Sent now.", queue: false);
                await LoadAsync();
            }, glyph: "", background: "TileCobalt"));
        panel.Children.Add(Actions(actions.ToArray()));
        return Card(panel);
    }

    private static readonly string[] QuickQuestions = ["Who would pay for this?", "What's the smallest test?", "Who else is doing this?"];

    /// <summary>
    /// Ask: a per-idea Q&amp;A dialog (earlier questions and answers, quick questions, a box and Send). Each question goes
    /// to POST /api/ideas/{id}/ask, a user agent turn with the idea's full context that may research; sent once, never
    /// queued or retried (the answer is the point, and a retry would ask twice).
    /// </summary>
    private async Task AskDialogAsync(JsonNode? i)
    {
        var id = Str(i, "id") ?? "";
        var thread = new StackPanel { Spacing = 10 };
        var scroll = new ScrollViewer { Content = thread, Height = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        void ScrollToEnd() { thread.UpdateLayout(); scroll.ChangeView(null, scroll.ScrollableHeight, null, disableAnimation: true); }
        void AddQuestion(string q, DateTime? at) => thread.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 640, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(8),
            Background = Res("UserBubble"),
            Child = new TextBlock { Text = q + (at is { } d ? $"   ({d:MMM d})" : ""), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 14 },
        });
        void AddAnswer(string a) => thread.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(8),
            Background = Res("DeskBackground"), Child = Markdown(a),
        });
        var earlier = Arr(i, "qa").ToList();
        foreach (var qa in earlier) { AddQuestion(Str(qa, "question") ?? "", When(qa, "at")); AddAnswer(Str(qa, "answer") ?? ""); }
        if (earlier.Count == 0)
            thread.Children.Add(Muted("Ask anything about this idea: SideCar has its pitch, score history, research and every source post, and can look things up on the web."));

        var box = new TextBox { PlaceholderText = "Ask a follow-up (Enter to send)", TextWrapping = TextWrapping.Wrap, MinWidth = 520 };
        var status = Muted("", 13);
        var busy = false;
        async Task SendAsync(string question)
        {
            question = question.Trim();
            if (busy || question.Length == 0) return;
            busy = true;
            box.Text = "";
            AddQuestion(question, null);
            status.Text = "SideCar is thinking (it may look things up)…";
            ScrollToEnd();
            try
            {
                var (code, body) = await desk.Client.PostOnceAsync($"/api/ideas/{Uri.EscapeDataString(id)}/ask", new JsonObject { ["question"] = question }, TimeSpan.FromMinutes(7));
                if (code < 400 && Str(body, "reply") is { Length: > 0 } reply) { AddAnswer(reply); status.Text = ""; }
                else
                {
                    status.Text = Str(body, "error") ?? (code == 404 ? "The kiosk doesn't know Ask yet (update it)." : $"The kiosk returned HTTP {code}.");
                    box.Text = question;
                }
            }
            catch (Exception ex) when (ex is Services.KioskOfflineException or TimeoutException or UnauthorizedAccessException)
            {
                status.Text = ex is TimeoutException ? "No answer yet; it may still arrive: reopen Ask in a minute." : ex.Message;
                box.Text = question;
            }
            finally { busy = false; ScrollToEnd(); }
        }
        box.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; _ = SendAsync(box.Text); } };
        var quick = Actions(QuickQuestions.Select(q => (UIElement)Btn(q, () => { _ = SendAsync(q); })).ToArray());
        var input = new Grid { ColumnSpacing = 8 };
        input.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        input.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var send = Btn("Send", () => { _ = SendAsync(box.Text); }, accent: true);
        Grid.SetColumn(send, 1);
        input.Children.Add(box);
        input.Children.Add(send);
        var content = new StackPanel { Spacing = 10, Width = 820 };
        if (Str(i, "pitch") is { Length: > 0 } pitch) content.Children.Add(Muted(pitch, 13));
        content.Children.Add(scroll);
        content.Children.Add(quick);
        content.Children.Add(input);
        content.Children.Add(status);
        scroll.Loaded += (_, _) => ScrollToEnd();
        await desk.ShowAsync("Ask about: " + (Str(i, "title") ?? "this idea"), content);
    }

    /// <summary>Light markdown for answers: paragraphs, # headings, - and 1. lists, **bold**, *italic* / _italic_, `code`, [links](https://...), bare links and --- dividers (inline rules in <see cref="SideCarTasks.LightMarkdown"/>).</summary>
    internal static StackPanel Markdown(string text)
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
            var t = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            var bullet = System.Text.RegularExpressions.Regex.Match(line, @"^\s*[-*•]\s+");
            var number = System.Text.RegularExpressions.Regex.Match(line, @"^\s*(\d+)[.)]\s+");
            if (line.TrimStart().StartsWith('#')) { line = line.TrimStart().TrimStart('#').Trim(); t.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; t.FontSize = 15; }
            else if (bullet.Success) { line = line[bullet.Length..]; t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "•  " }); t.Margin = new Thickness(10, 0, 0, 0); }
            else if (number.Success) { line = line[number.Length..]; t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = number.Groups[1].Value + ".  " }); t.Margin = new Thickness(10, 0, 0, 0); }
            var at = 0;
            foreach (System.Text.RegularExpressions.Match m in SideCarTasks.LightMarkdown.Inline().Matches(line))
            {
                if (m.Index > at) TickerText.AddText(t, t.Inlines, line[at..m.Index]);
                if (m.Groups[1].Success) { var bold = new Microsoft.UI.Xaml.Documents.Span { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }; TickerText.AddText(t, bold.Inlines, m.Groups[1].Value); t.Inlines.Add(bold); }
                else if (m.Groups[6].Success || m.Groups[7].Success) { var it = new Microsoft.UI.Xaml.Documents.Span { FontStyle = Windows.UI.Text.FontStyle.Italic }; TickerText.AddText(t, it.Inlines, m.Groups[6].Success ? m.Groups[6].Value : m.Groups[7].Value); t.Inlines.Add(it); }
                else if (m.Groups[2].Success) t.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = m.Groups[2].Value, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas") });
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
}
