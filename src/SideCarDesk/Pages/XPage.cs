using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// X, as read and sorted by the kiosk (like the phone's screen): Signal / Noise / Saved / Accounts / Ideas, Update
/// (pay-per-use, so only when asked), and per post Noise / Not noise, Save, Replies analysis, Open, Unfollow.
/// </summary>
public sealed class XPage : DeskPage
{
    private readonly StackPanel _header = new() { Spacing = 10 };
    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly FeedParts.NowDiscussing _now;
    private ScrollViewer _scroll = null!;
    private readonly IdeasList _ideas;
    private readonly FeedParts.Poller _poll;
    private JsonNode? _info;
    private string _tab = "Signal";

    public XPage(Desk desk) : base(desk)
    {
        _ideas = new IdeasList(desk, "x");
        _poll = new FeedParts.Poller(desk, LoadAsync);
        _now = new FeedParts.NowDiscussing(desk, "x", PostCard, () => _scroll.ChangeView(null, 0, null));
    }

    public override string Title => "X";

    protected override UIElement Build() => _scroll = new ScrollViewer
    {
        Content = new StackPanel { Margin = new Thickness(24, 8, 24, 24), MaxWidth = 1100, Spacing = 12, Children = { _header, _now.View, _list } },
    };

    public override async Task LoadAsync()
    {
        _info = await Client.GetJsonAsync("/api/x");
        DrawHeader();
        _now.Update(_info, "signal", "noise", "saved");
        await DrawListAsync();
        _poll.Update(Flag(_info, "busy") || Str(_info?["podcast"], "status") == "preparing");
    }

    public override void Hidden() { _poll.Stop(); _now.Stop(); }

    private void DrawHeader()
    {
        _header.Children.Clear();
        var i = _info;
        if (!Flag(i, "available")) { _header.Children.Add(Muted("X isn't signed in on the kiosk (SideCarMonitor.exe --x-login).")); return; }

        var busy = Flag(i, "busy");
        var top = new Grid { ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var lines = Stack(2,
            new TextBlock
            {
                Text = busy ? "Updating…" : Str(i, "lastResult") is { Length: > 0 } r ? r : "Not updated yet: Update pulls new posts (about $0.005 each)",
                TextWrapping = TextWrapping.Wrap, Foreground = Res("AccentText"),
            },
            Muted((When(i, "lastUpdate") is { } at ? $"Last update {at:ddd h:mm tt}" : "") + (Int(i, "postsRead") > 0 ? $" · {Int(i, "postsRead")} posts read" : ""), 13));
        if (Str(i, "health") is { Length: > 0 } health) lines.Children.Add(Muted(health, 13));
        top.Children.Add(lines);
        var update = Btn(busy ? "Updating…" : "Update", async () =>
        {
            if ((await Desk.Send("/api/x/update", null, "Update", "Pulling new posts from X…")).Accepted) await LoadAsync();
        }, glyph: "", background: "TileInk");
        update.IsEnabled = !busy;
        update.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(update, 1);
        top.Children.Add(update);
        _header.Children.Add(top);

        _header.Children.Add(FeedParts.Briefing(Desk, i?["podcast"], "x", "X", LoadAsync));

        var labels = new[]
        {
            $"Signal {Arr(i, "signal").Count()}", $"Noise {Arr(i, "noise").Count()}", $"Saved {Arr(i, "saved").Count()}",
            "Accounts", "Ideas",
        };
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
            case "Accounts":
                DrawAccounts(i);
                return;
            default:
                var key = _tab switch { "Noise" => "noise", "Saved" => "saved", _ => "signal" };
                var posts = Arr(i, key).ToList();
                if (posts.Count == 0) _list.Children.Add(Muted(_tab switch { "Saved" => "Nothing saved yet.", "Noise" => "No noise right now.", _ => "No signal right now." }));
                foreach (var p in posts) _list.Children.Add(PostCard(p));
                return;
        }
    }

    private void DrawAccounts(JsonNode? i)
    {
        _list.Children.Add(FeedParts.Section("Accounts worth a list"));
        _list.Children.Add(Muted("Accounts that post signal most often (for building an X list)."));
        var candidates = Arr(i, "listCandidates").ToList();
        if (candidates.Count == 0) _list.Children.Add(Muted("None yet."));
        foreach (var a in candidates)
            _list.Children.Add(Card(Line($"{Str(a, "name")}  @{Str(a, "username")}", $"{Int(a, "signal")} signal of {Int(a, "seen")} posts seen", "AccentText")));

        _list.Children.Add(FeedParts.Section("Noisy accounts"));
        _list.Children.Add(Muted("Accounts whose posts are never signal. Unfollowing stops paying to read them."));
        var noisy = Arr(i, "noisy").ToList();
        if (noisy.Count == 0) _list.Children.Add(Muted("None yet."));
        foreach (var a in noisy)
        {
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(Line($"{Str(a, "name")}  @{Str(a, "username")}", $"{Int(a, "noise")} noise of {Int(a, "seen")} posts seen", "AlertBrush"));
            var b = UnfollowButton(Str(a, "id") ?? "", Str(a, "name") ?? Str(a, "username") ?? "");
            b.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(b, 1);
            grid.Children.Add(b);
            _list.Children.Add(Card(grid));
        }
    }

    private Button UnfollowButton(string authorId, string name) => Btn("Unfollow", async () =>
    {
        if (authorId.Length == 0) return;
        if (!await Desk.ConfirmAsync("Unfollow", $"Unfollow {name} on X?", "Unfollow")) return;
        if ((await Desk.Send("/api/x/unfollow", new JsonObject { ["authorId"] = authorId }, "Unfollow", $"Unfollowed {name}.", queue: false)).Accepted)
            await LoadAsync();
    }, glyph: "", background: "TileCrimson");

    private Border PostCard(JsonNode? p)
    {
        var id = Str(p, "id") ?? "";
        var panel = new StackPanel { Spacing = 4 };
        var head = $"{Str(p, "author")}  @{Str(p, "username")}";
        panel.Children.Add(Heading(head, 16));
        var meta = string.Join(" · ", new[]
        {
            When(p, "created") is { } at ? at.ToString("ddd MMM d h:mm tt") : null,
            Flag(p, "repost") ? "repost" : null,
            $"{Int(p, "likes")} likes · {Int(p, "reposts")} reposts · {Int(p, "replies")} replies",
            Flag(p, "saved") ? "saved" : null,
        }.Where(s => !string.IsNullOrEmpty(s)));
        panel.Children.Add(Muted(meta, 12));
        panel.Children.Add(FeedParts.PostText(Str(p, "text") ?? ""));
        if (Str(p, "analysis") is { Length: > 0 } analysis)
            panel.Children.Add(new Border
            {
                Background = Res("DeskBackground"), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 4, 0, 0),
                Child = Stack(2, new TextBlock { Text = "What the replies say", FontSize = 12, Foreground = Res("AccentText") }, Body(analysis, 14)),
            });

        var signal = Flag(p, "signal");
        var yours = Str(p, "yours");
        var actions = new List<UIElement>
        {
            Btn(signal ? "Noise" : "Not noise", async () =>
            {
                if ((await Desk.Send("/api/x/label", new JsonObject { ["id"] = id, ["signal"] = !signal }, signal ? "Noise" : "Not noise")).Accepted) await LoadAsync();
            }, glyph: signal ? "" : "", background: signal ? "TileSteel" : "TileEmerald"),
        };
        if (!Flag(p, "saved"))
            actions.Add(Btn("Save", async () =>
            {
                if ((await Desk.Send("/api/x/save", new JsonObject { ["id"] = id }, "Save", "Saved (bookmarked on X).")).Accepted) await LoadAsync();
            }, glyph: ""));
        if (Str(p, "analysis") is null && Int(p, "replies") > 0)
            actions.Add(Btn("Replies", async () =>
            {
                // Reading up to 50 replies and summing them up takes a while; it shows on the post when done.
                if ((await Desk.Send("/api/x/analyze", new JsonObject { ["id"] = id }, "Replies analysis")).Accepted)
                {
                    Desk.Say("Reading the replies; the analysis shows on the post in a minute or so.");
                    _poll.Update(false, TimeSpan.FromMinutes(3));
                }
            }, glyph: ""));
        if (Str(p, "link") is { Length: > 0 } link) actions.Add(Btn("Open", () => Desk.OpenUrl(link), glyph: ""));
        if (Str(p, "authorId") is { Length: > 0 } authorId) actions.Add(UnfollowButton(authorId, Str(p, "author") ?? ""));
        if (yours is not null)
            actions.Add(new TextBlock { Text = $"you marked it {(yours == "signal" ? "Not noise" : "Noise")}", FontSize = 12, Foreground = Res("MutedText"), VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(Actions(actions.ToArray()));
        return Card(panel);
    }
}
