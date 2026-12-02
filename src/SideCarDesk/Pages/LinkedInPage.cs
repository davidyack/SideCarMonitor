using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// LinkedIn as read and sorted by the kiosk (like the phone's screen): Signal / Noise / Digest / Sources / Ideas,
/// Noise / Not noise on each post (that's how it learns), people's profiles, Run now, and the briefing.
/// </summary>
public sealed class LinkedInPage : DeskPage
{
    private readonly StackPanel _header = new() { Spacing = 10 };
    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly FeedParts.NowDiscussing _now;
    private ScrollViewer _scroll = null!;
    private readonly IdeasList _ideas;
    private readonly FeedParts.Poller _poll;
    private JsonNode? _info;
    private string _tab = "Signal";

    public LinkedInPage(Desk desk) : base(desk)
    {
        _ideas = new IdeasList(desk, "linkedin");
        _poll = new FeedParts.Poller(desk, LoadAsync);
        _now = new FeedParts.NowDiscussing(desk, "linkedin", PostCard, () => _scroll.ChangeView(null, 0, null));
    }

    public override string Title => "LinkedIn";

    protected override UIElement Build() => _scroll = new ScrollViewer
    {
        Content = new StackPanel { Margin = new Thickness(24, 8, 24, 24), MaxWidth = 1100, Spacing = 12, Children = { _header, _now.View, _list } },
    };

    public override async Task LoadAsync()
    {
        _info = await Client.GetJsonAsync("/api/linkedin");
        DrawHeader();
        _now.Update(_info, "signal", "noise");
        await DrawListAsync();
        _poll.Update(Flag(_info, "running") || Str(_info?["podcast"], "status") == "preparing");
    }

    public override void Hidden() { _poll.Stop(); _now.Stop(); }

    private void DrawHeader()
    {
        _header.Children.Clear();
        var i = _info;
        if (!Flag(i, "available")) { _header.Children.Add(Muted("LinkedIn isn't set up on the kiosk.")); return; }

        var status = Flag(i, "needsAttention") ? "LinkedIn needs a sign-in on the kiosk"
            : Flag(i, "running") ? "Reading your feed…"
            : Str(i, "lastRunResult") is { Length: > 0 } r ? r : "Not read yet: Run now";
        var top = new Grid { ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var lines = Stack(2,
            new TextBlock { Text = status, TextWrapping = TextWrapping.Wrap, Foreground = Res(Flag(i, "needsAttention") ? "AlertBrush" : "AccentText") },
            Muted(When(i, "lastRun") is { } at ? $"Last read {at:ddd h:mm tt}" : "", 13));
        if (Str(i, "health") is { Length: > 0 } health) lines.Children.Add(Muted(health, 13));
        top.Children.Add(lines);
        var run = Btn(Flag(i, "running") ? "Reading…" : "Run now", async () =>
        {
            if ((await Desk.Send("/api/linkedin/run", null, "Run now", "Reading your LinkedIn feed…")).Accepted) await LoadAsync();
        }, glyph: "", background: "TileSky");
        run.IsEnabled = !Flag(i, "running");
        run.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(run, 1);
        top.Children.Add(run);
        _header.Children.Add(top);

        _header.Children.Add(FeedParts.Briefing(Desk, i?["podcast"], "linkedin", "LinkedIn", LoadAsync));

        var signal = Arr(i, "signal").Count();
        var noise = Arr(i, "noise").Count();
        var sources = Arr(i, "sources").Count(s => !Flag(s, "suppressed"));
        var labels = new[] { $"Signal {signal}", $"Noise {noise}", "Digest", $"Sources {sources}", "Ideas" };
        _header.Children.Add(Tabs(labels, labels.First(l => l.StartsWith(_tab)), async label =>
        {
            _tab = label.Split(' ')[0];
            await DrawListAsync();
        }));
    }

    private async Task DrawListAsync()
    {
        _list.Children.Clear();
        var i = _info;
        if (!Flag(i, "available")) return;
        switch (_tab)
        {
            case "Ideas":
                _list.Children.Add(_ideas.View);
                await _ideas.LoadAsync();
                return;
            case "Digest":
                if (Str(i, "digest") is { Length: > 0 } digest)
                {
                    _list.Children.Add(Muted(When(i, "digestAt") is { } at ? $"Written {at:ddd h:mm tt}" : ""));
                    _list.Children.Add(Card(Body(digest)));
                }
                else _list.Children.Add(Muted("No digest yet: it's written after each read."));
                return;
            case "Sources":
                _list.Children.Add(Muted("People whose posts are mostly noise (last 30 days). Suppressing someone keeps them out of Signal and every briefing; their posts still show under Noise."));
                var any = false;
                foreach (var s in Arr(i, "sources")) { _list.Children.Add(SourceCard(s)); any = true; }
                if (!any) _list.Children.Add(Muted("No noisy sources yet."));
                return;
            default:
                var posts = Arr(i, _tab == "Signal" ? "signal" : "noise").ToList();
                if (_tab == "Signal" && Str(i, "digest") is { Length: > 0 } d)
                    _list.Children.Add(Card(new TextBlock { Text = d, TextWrapping = TextWrapping.Wrap, Foreground = Res("AccentText"), MaxLines = 6, TextTrimming = TextTrimming.WordEllipsis }));
                if (posts.Count == 0) _list.Children.Add(Muted(_tab == "Signal" ? "No signal right now." : "No noise right now."));
                foreach (var p in posts) _list.Children.Add(PostCard(p));
                return;
        }
    }

    private Border PostCard(JsonNode? p)
    {
        var id = Str(p, "id") ?? "";
        var panel = new StackPanel { Spacing = 4 };

        var who = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var author = Str(p, "author") ?? "";
        if (Str(p, "authorUrl") is { Length: > 0 } url)
        {
            var b = new HyperlinkButton { Content = author, Padding = new Thickness(0), FontSize = 16 };
            b.Click += async (_, _) => await ShowPersonAsync(url, author);
            who.Children.Add(b);
        }
        else who.Children.Add(Heading(author, 16));
        if (Flag(p, "promoted")) who.Children.Add(new TextBlock { Text = "Promoted", FontSize = 12, Foreground = Res("WarnBrush"), VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(who);

        var meta = string.Join(" · ", new[] { Str(p, "headline"), Str(p, "age"), Str(p, "context") }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (meta.Length > 0) panel.Children.Add(new TextBlock { Text = meta, FontSize = 12, Foreground = Res("MutedText"), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(FeedParts.PostText(Str(p, "text") ?? ""));

        var yours = Str(p, "yours");
        var signal = Flag(p, "signal");
        var label = yours is null ? $"score {Dbl(p, "score"):0.00}" : $"you marked it {(yours == "signal" ? "Not noise" : "Noise")}";
        var actions = new List<UIElement>
        {
            Btn(signal ? "Noise" : "Not noise", async () =>
            {
                if ((await Desk.Send("/api/linkedin/label", new JsonObject { ["id"] = id, ["signal"] = !signal }, signal ? "Noise" : "Not noise")).Accepted) await LoadAsync();
            }, glyph: signal ? "" : "", background: signal ? "TileSteel" : "TileEmerald"),
        };
        if (Str(p, "link") is { Length: > 0 } link) actions.Add(Btn("Open", () => Desk.OpenUrl(link), glyph: ""));
        actions.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Res("MutedText"), VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(Actions(actions.ToArray()));
        return Card(panel);
    }

    private Border SourceCard(JsonNode? s)
    {
        var author = Str(s, "author") ?? "";
        var suppressed = Flag(s, "suppressed");
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var posts = Int(s, "posts");
        var info = Stack(2,
            Heading(author + (suppressed ? "  ·  suppressed" : ""), 16),
            Muted(Str(s, "headline") ?? "", 12),
            new TextBlock
            {
                Text = posts == 0 ? "No posts lately" : $"{Int(s, "signal")} of {posts} posts were signal" + (Int(s, "ads") > 0 ? $" · {Int(s, "ads")} ads" : ""),
                FontSize = 13, Foreground = Res(Int(s, "signal") == 0 ? "AlertBrush" : "AccentText"),
            });
        grid.Children.Add(info);
        var b = Btn(suppressed ? "Unsuppress" : "Suppress", async () =>
        {
            if ((await Desk.Send("/api/linkedin/suppress", new JsonObject { ["author"] = author, ["suppressed"] = !suppressed }, suppressed ? "Unsuppress" : "Suppress")).Accepted)
                await LoadAsync();
        }, background: suppressed ? "TileEmerald" : "TileCrimson");
        b.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(b, 1);
        grid.Children.Add(b);
        return Card(grid);
    }

    /// <summary>A person's profile: who they are (summarized by the assistant on the kiosk) and their recent posts.</summary>
    private async Task ShowPersonAsync(string url, string name)
    {
        var content = new StackPanel { Spacing = 10, MinWidth = 640 };
        content.Children.Add(Muted("Loading the profile (the summary can take a moment)…"));

        async Task Fill()
        {
            try
            {
                var person = await Client.GetJsonAsync($"/api/linkedin/person?url={Uri.EscapeDataString(url)}");
                content.Children.Clear();
                if (Str(person, "headline") is { Length: > 0 } h) content.Children.Add(Muted(h));
                if (Str(person, "summary") is { Length: > 0 } summary) content.Children.Add(Card(Body(summary)));
                content.Children.Add(Actions(
                    Btn("Open profile", () => Desk.OpenUrl(url), glyph: ""),
                    Btn("Refresh posts", async () =>
                    {
                        var r = await Desk.Send("/api/linkedin/person/refresh", new JsonObject { ["url"] = url }, "Refresh posts", queue: false);
                        if (r.Ok && r.Error is null) { Desk.Say($"{Int(r.Body, "added")} new posts."); await Fill(); }
                    }, glyph: "")));
                var posts = Arr(person, "posts").ToList();
                content.Children.Add(FeedParts.Section(posts.Count == 0 ? "No posts kept yet" : $"Recent posts ({posts.Count})"));
                foreach (var p in posts)
                {
                    var panel = Stack(4,
                        Muted(string.Join(" · ", new[] { Str(p, "age"), Flag(p, "signal") ? "signal" : "noise" }.Where(x => !string.IsNullOrEmpty(x))), 12),
                        FeedParts.PostText(Str(p, "text") ?? ""));
                    if (Str(p, "link") is { Length: > 0 } link) panel.Children.Add(Link("Open post", link));
                    content.Children.Add(Card(panel));
                }
            }
            catch (Exception ex) when (ex is Services.KioskOfflineException or InvalidOperationException or System.Text.Json.JsonException)
            {
                content.Children.Clear();
                content.Children.Add(Muted($"Couldn't load the profile: {ex.Message}"));
            }
        }

        var loading = Fill();
        await Desk.ShowAsync(name, content);
        await loading;
    }
}
