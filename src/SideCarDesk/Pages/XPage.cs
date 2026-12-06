using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// X, as read and sorted by the kiosk, in the same Fluent layout as LinkedIn: the top card says what's worth your
/// attention (the best signal posts) with Play briefing as the main action; posts show their actions on hover (Not
/// useful / Useful, Save, Analyze the replies, Open, Unfollow); a side card shows how clean the feed is. Update
/// (pay-per-use, so only when asked). Tabs: Signal, Noise, Saved, Accounts, Ideas.
/// </summary>
public sealed class XPage : DeskPage
{
    private readonly ContentControl _hero = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ContentControl _tabs = new();
    private readonly StackPanel _list = new() { Spacing = 12 };
    private readonly StackPanel _rail = new() { Spacing = 16 };
    private readonly Grid _columns = new() { ColumnSpacing = 32, RowSpacing = 24 };
    private readonly FeedParts.NowDiscussing _now;
    private readonly FeedParts.Hero _top = new();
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
        _top.Card = PostCard; // View shows posts the same way
    }

    public override string Title => "X";

    protected override UIElement Build()
    {
        _columns.ColumnDefinitions.Add(new ColumnDefinition());
        _columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        _columns.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _columns.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _columns.Children.Add(new StackPanel { Spacing = 16, Children = { _tabs, _now.View, _list } });
        _columns.Children.Add(_rail);
        Grid.SetColumn(_rail, 1);
        _scroll = new ScrollViewer
        {
            Background = Fluent.Page,
            Content = new StackPanel { Margin = new Thickness(40, 16, 40, 56), MaxWidth = 1200, Spacing = 24, Children = { _hero, _columns } },
        };
        // Narrow window: the side card moves under the posts.
        _scroll.SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width >= 1000;
            _columns.ColumnDefinitions[1].Width = wide ? new GridLength(320) : new GridLength(0);
            Grid.SetColumn(_rail, wide ? 1 : 0);
            Grid.SetRow(_rail, wide ? 0 : 1);
        };
        return _scroll;
    }

    public override async Task LoadAsync()
    {
        _info = await Client.GetJsonAsync("/api/x");
        DrawHeader();
        _now.Update(_info, "signal", "noise", "saved");
        await DrawListAsync();
        _poll.Update(Flag(_info, "busy") || Str(_info?["podcast"], "status") == "preparing");
    }

    public override void Hidden() { _poll.Stop(); _now.Stop(); }

    private async Task UpdateAsync()
    {
        if ((await Desk.Send("/api/x/update", null, "Update", "Pulling new posts from X…")).Accepted) { await LoadAsync(); _poll.Update(true, TimeSpan.FromSeconds(20)); }
    }

    private void DrawHeader()
    {
        var i = _info;
        var busy = Flag(i, "busy");
        var topics = Arr(i, "signal").Take(3).Select(p => (FirstSentence(Str(p, "text") ?? ""), Str(p, "author") ?? "")).ToList();
        _hero.Content = _top.Build(Desk, "x", "X", i?["podcast"], Flag(i, "available") ? null : "X isn't signed in on the kiosk",
            busy, When(i, "lastUpdate"), Str(i, "lastResult") ?? "", topics, LoadAsync, UpdateAsync, "X only updates when you ask");

        _tabs.Content = Fluent.Segmented([("Signal", $"Signal {Arr(i, "signal").Count()}"), ("Noise", $"Noise {Arr(i, "noise").Count()}"),
            ("Saved", $"Saved {Arr(i, "saved").Count()}"), ("Accounts", "Accounts"), ("Ideas", "Ideas")], _tab,
            async key => { _tab = key; DrawHeader(); await DrawListAsync(); });

        _rail.Children.Clear();
        if (FeedParts.Health(Str(i, "health"), Arr(i, "noisy").Count(), async () => { _tab = "Accounts"; DrawHeader(); await DrawListAsync(); }) is { } health) _rail.Children.Add(health);
    }

    /// <summary>The first sentence of a post (for the top card), without links.</summary>
    private static string FirstSentence(string text)
    {
        var clean = System.Text.RegularExpressions.Regex.Replace(text, @"https?://\S+", "");
        clean = System.Text.RegularExpressions.Regex.Replace(clean, @"^RT @\w+:\s*", "").Trim();
        var m = System.Text.RegularExpressions.Regex.Match(clean, @"[.!?](\s|$)");
        return (m.Success && m.Index is >= 20 and <= 160 ? clean[..(m.Index + 1)] : clean).Trim();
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
                if (posts.Count == 0) _list.Children.Add(Fluent.Small(_tab switch { "Saved" => "Nothing saved yet.", "Noise" => "No noise right now.", _ => "No signal right now." }, Fluent.Text2));
                foreach (var p in posts) _list.Children.Add(PostCard(p));
                return;
        }
    }

    private void DrawAccounts(JsonNode? i)
    {
        _list.Children.Add(Stack(4, Fluent.Eyebrow("Noisy accounts", Fluent.Text2), Fluent.Small("Accounts whose posts are never signal. Unfollowing stops paying to read them.", Fluent.Text2)));
        var noisy = Arr(i, "noisy").ToList();
        if (noisy.Count == 0) _list.Children.Add(Fluent.Small("None yet.", Fluent.Text2));
        foreach (var a in noisy)
            _list.Children.Add(AccountCard(Str(a, "name") ?? "", Str(a, "username") ?? "", $"{Int(a, "noise")} of {Int(a, "seen")} posts were noise",
                UnfollowButton(Str(a, "id") ?? "", Str(a, "name") ?? Str(a, "username") ?? "")));

        _list.Children.Add(Stack(4, Fluent.Eyebrow("Accounts worth a list", Fluent.Text2), Fluent.Small("Accounts that post signal most often (for building an X list).", Fluent.Text2)));
        var candidates = Arr(i, "listCandidates").ToList();
        if (candidates.Count == 0) _list.Children.Add(Fluent.Small("None yet.", Fluent.Text2));
        foreach (var a in candidates)
            _list.Children.Add(AccountCard(Str(a, "name") ?? "", Str(a, "username") ?? "", $"{Int(a, "signal")} signal of {Int(a, "seen")} posts seen", null));
    }

    private static Border AccountCard(string name, string username, string detail, Button? action)
    {
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Fluent.Avatar(name, 36));
        var info = Stack(2, new TextBlock { Text = name, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Fluent.Text },
            Fluent.Small($"@{username} · {detail}", Fluent.Text2));
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);
        // Their page on X in the browser (no API call), then the card's own action.
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (username.Length > 0)
            buttons.Children.Add(Fluent.Quiet("Open profile", () => Desk.OpenUrl($"https://x.com/{Uri.EscapeDataString(username.TrimStart('@'))}"), ""));
        if (action is not null) buttons.Children.Add(action);
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(buttons);
        return Fluent.FCard(grid, 16);
    }

    private Button UnfollowButton(string authorId, string name) => Fluent.Secondary("Unfollow", async () =>
    {
        if (authorId.Length == 0) return;
        if (!await Desk.ConfirmAsync("Unfollow", $"Unfollow {name} on X?", "Unfollow")) return;
        if ((await Desk.Send("/api/x/unfollow", new JsonObject { ["authorId"] = authorId }, "Unfollow", $"Unfollowed {name}.", queue: false)).Accepted)
            await LoadAsync();
    });

    private Border PostCard(JsonNode? p)
    {
        var id = Str(p, "id") ?? "";
        var author = Str(p, "author") ?? "";
        var signal = Flag(p, "signal");
        var tags = new List<Border>();
        if (Flag(p, "repost")) tags.Add(Fluent.Tag("Repost"));
        if (Flag(p, "saved")) tags.Add(Fluent.Tag("Saved", Fluent.Accent, Fluent.AccentSoft));
        if (Str(p, "yours") is { } yours) tags.Add(Fluent.Tag(yours == "signal" ? "You marked it useful" : "You marked it noise"));

        var actions = new List<Button>
        {
            Fluent.Quiet(signal ? "Not useful" : "Useful", async () =>
            {
                if ((await Desk.Send("/api/x/label", new JsonObject { ["id"] = id, ["signal"] = !signal }, signal ? "Not useful" : "Useful")).Accepted) await LoadAsync();
            }, signal ? "" : ""),
        };
        if (!Flag(p, "saved"))
            actions.Add(Fluent.Quiet("Save", async () =>
            {
                if ((await Desk.Send("/api/x/save", new JsonObject { ["id"] = id }, "Save", "Saved (bookmarked on X).")).Accepted) await LoadAsync();
            }, ""));
        if (Str(p, "analysis") is null && Int(p, "replies") > 0)
            actions.Add(Fluent.Quiet("Analyze replies", async () =>
            {
                // Reading up to 50 replies and summing them up takes a while; it shows on the post when done.
                if ((await Desk.Send("/api/x/analyze", new JsonObject { ["id"] = id }, "Replies analysis")).Accepted)
                {
                    Desk.Say("Reading the replies; the analysis shows on the post in a minute or so.");
                    _poll.Update(false, TimeSpan.FromMinutes(3));
                }
            }, ""));
        if (Str(p, "link") is { Length: > 0 } link) actions.Add(Fluent.Quiet("Open on X", () => Desk.OpenUrl(link), ""));
        if (Str(p, "authorId") is { Length: > 0 } authorId)
            actions.Add(Fluent.Quiet("Unfollow", async () =>
            {
                if (!await Desk.ConfirmAsync("Unfollow", $"Unfollow {author} on X?", "Unfollow")) return;
                if ((await Desk.Send("/api/x/unfollow", new JsonObject { ["authorId"] = authorId }, "Unfollow", $"Unfollowed {author}.", queue: false)).Accepted) await LoadAsync();
            }));

        UIElement? extra = Str(p, "analysis") is { Length: > 0 } analysis
            ? new Border
            {
                Background = Fluent.Subtle, CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 12, 16, 12),
                Child = Stack(4, Fluent.Eyebrow("What the replies say"), Fluent.Body(analysis, 14, Fluent.Hex(0xFFE0E0E0))),
            }
            : null;
        var meta = string.Join(" · ", new[]
        {
            When(p, "created") is { } at ? Fluent.Ago(at) : null,
            $"{Int(p, "likes")} likes · {Int(p, "replies")} replies",
        }.Where(s => !string.IsNullOrEmpty(s)));
        return FeedParts.Post(tags, Str(p, "text") ?? "", author, meta, actions, extra);
    }
}
