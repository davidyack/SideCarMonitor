using System.Text.Json.Nodes;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>Shared by the LinkedIn and X pages: the briefing panel, post text, and polling while the kiosk works.</summary>
internal static class FeedParts
{
    /// <summary>
    /// The briefing ("podcast") panel: what's ready, Play (resumes where it was left; topic marks for Next/Previous,
    /// Tag in the player bar), Make briefing when there's something new, and Done (clears its posts from the feed).
    /// </summary>
    /// <param name="feed">"linkedin" or "x" (the API path).</param>
    public static Border Briefing(Desk desk, JsonNode? p, string feed, string name, Func<Task> reload)
    {
        var api = $"/api/{feed}/podcast";
        var key = PodcastKey(feed, p);
        var status = Str(p, "status") ?? "";
        var ready = status == "ready" && !Flag(p, "cleared");
        var preparing = status == "preparing";
        var candidates = Int(p, "candidates");

        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(Heading($"{name} briefing", 17));
        string line;
        if (preparing) line = "Preparing the briefing…";
        else if (ready)
        {
            line = $"{Clock(Dbl(p, "seconds"))} · {Int(p, "posts")} posts" + (When(p, "at") is { } at ? $" · made {at:ddd h:mm tt}" : "");
            var saved = desk.Player.SavedPosition(key);
            if (saved > 0) line += $" · left off at {Clock(saved)}";
        }
        else line = candidates > 0 ? $"{candidates} posts to brief" : "Nothing new to brief";
        panel.Children.Add(Muted(line));
        if (ready && Flag(p, "hasNews")) panel.Children.Add(new TextBlock { Text = "New posts arrived after this briefing.", Foreground = Res("AccentText"), FontSize = 13 });

        var buttons = new List<UIElement>();
        if (ready)
        {
            var marks = Arr(p, "segments").Select(s => Dbl(s, "start")).Where(s => s > 0).OrderBy(s => s).ToList();
            buttons.Add(Btn(desk.Player.Key == key ? "Play / pause" : "Play", () => desk.Player.PlayAsync(key, $"{name} briefing",
                () => desk.Client.GetBytesAsync($"{api}/audio"), marks,
                ("Tag", async (double position) =>
                {
                    var text = await desk.AskTextAsync("Tag this", "Add a note (optional)", ok: "Tag");
                    if (text is null) return;
                    var r = await desk.Send($"{api}/tag", new JsonObject { ["text"] = text, ["position"] = position }, "Tag");
                    if (r.Ok && r.Error is null) desk.Say(Str(r.Body, "reply") is { Length: > 0 } reply ? reply : "Tagged: saved as a to-do.");
                })), glyph: "", background: feed == "x" ? "TileInk" : "TileSky"));
        }
        if (!preparing && candidates > 0)
            buttons.Add(Btn(ready ? "Make a new briefing" : "Make briefing", async () =>
            {
                if ((await desk.Send(api, null, "Make briefing", "Making the briefing; it takes a minute or two.")).Accepted) await reload();
            }, glyph: ""));
        if (ready)
            buttons.Add(Btn("Done", async () =>
            {
                if (desk.Player.Key == key) desk.Player.Stop();
                var r = await desk.Send($"{api}/clear", null, "Done");
                if (r.Ok && r.Error is null) desk.Say($"Cleared {Int(r.Body, "cleared")} posts from the feed (they stay on profiles).");
                if (r.Accepted) await reload();
            }, glyph: "", background: "TileEmerald"));
        if (buttons.Count > 0) panel.Children.Add(Actions(buttons.ToArray()));
        return Card(panel);
    }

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
            View.Children.Add(new TextBlock { Text = "▶  Now discussing", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Res("TileAmber") });
            foreach (var id in ids)
            {
                if (_posts.GetValueOrDefault(id) is not { } post) { View.Children.Add(Muted("A post that's no longer in the list.", 13)); continue; }
                var card = _card(post);
                card.BorderBrush = Res("TileAmber");
                card.BorderThickness = new Thickness(2);
                View.Children.Add(card);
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
                var names = new[] { ("all", "All"), ("pmcollab", "PMCollab"), ("wild", "Wild ideas") };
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
        if (ideas.Count == 0) _list.Children.Add(Muted("No ideas here yet."));
        var canSend = Flag(info, "pmcollab");
        var n = 0;
        foreach (var idea in ideas) _list.Children.Add(IdeaCard(idea, ++n, canSend));
    }

    private Border IdeaCard(JsonNode? i, int rank, bool canSend)
    {
        var id = Str(i, "id") ?? "";
        var pm = Flag(i, "pmcollab");
        var panel = new StackPanel { Spacing = 4 };
        var meta = $"#{rank}  {Str(i, "kindLabel")}  ·  score {Str(i, "score") ?? Dbl(i, "score").ToString("0.#")}"
                   + (Str(i, "effort") is { Length: > 0 } effort ? $"  ·  effort {effort}" : "")
                   + $"  ·  {Int(i, "sources")} source{(Int(i, "sources") == 1 ? "" : "s")}"
                   + (Str(i, "status") == "todo" ? "  ·  on your to-do list" : Str(i, "status") == "new" ? "  ·  new" : "");
        panel.Children.Add(new TextBlock { Text = meta, FontSize = 12, Foreground = Res(pm ? "AccentText" : "WarnBrush") });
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
        Labeled(pm ? "The pain" : "Why now", Str(i, "why"));
        Labeled("Who'd pay", Str(i, "whoPays"));
        Labeled("Smallest version", Str(i, "smallest"));
        foreach (var e in Arr(i, "evidence").Take(4))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = $"“{Str(e, "quote")}” — {Str(e, "author")} ({(Str(e, "source") == "x" ? "X" : "LinkedIn")})",
                FontSize = 12, Foreground = Res("MutedText"), TextWrapping = TextWrapping.Wrap, MaxWidth = 900,
            });
            if (Str(e, "link") is { Length: > 0 } link) row.Children.Add(Link("Post", link));
            panel.Children.Add(row);
        }
        switch (Str(i, "signal"))
        {
            case null: break;
            case "unknown": panel.Children.Add(new TextBlock { Text = "PMCollab: not sure it arrived; check your Brain", FontSize = 13, Foreground = Res("WarnBrush") }); break;
            default: panel.Children.Add(new TextBlock { Text = "In your PMCollab Brain ✓", FontSize = 13, Foreground = Res("AccentText") }); break;
        }

        var actions = new List<UIElement>();
        if (Str(i, "status") != "todo")
            actions.Add(Btn("Make to-do", async () =>
            {
                if ((await desk.Send($"/api/ideas/{id}/action", new JsonObject { ["action"] = "todo" }, "Make to-do", "Added to your to-dos.")).Accepted) await LoadAsync();
            }, glyph: "", background: "TileEmerald"));
        actions.Add(Btn("Not useful", async () =>
        {
            if ((await desk.Send($"/api/ideas/{id}/action", new JsonObject { ["action"] = "dismiss" }, "Not useful")).Accepted) await LoadAsync();
        }, background: "TileSteel"));
        if (canSend && Str(i, "signal") is null)
            actions.Add(Btn("Send to PMCollab", async () =>
            {
                if (!await desk.ConfirmAsync("Send to PMCollab", $"Send “{Str(i, "title")}” to your PMCollab Brain as an agent-found signal? It's sent once and can't be undone.", "Send")) return;
                // Not retry-safe on the PMCollab side, so never queued: if it can't go now, it isn't sent.
                await desk.Send($"/api/ideas/{id}/action", new JsonObject { ["action"] = "pmcollab" }, "Send to PMCollab", "Sent to your PMCollab Brain.", queue: false);
                await LoadAsync();
            }, glyph: "", background: "TileCobalt"));
        if (Arr(i, "evidence").Select(e => Str(e, "link")).FirstOrDefault(l => !string.IsNullOrEmpty(l)) is { } src)
            actions.Add(Btn("Source", () => Desk.OpenUrl(src), glyph: ""));
        panel.Children.Add(Actions(actions.ToArray()));
        return Card(panel);
    }
}
