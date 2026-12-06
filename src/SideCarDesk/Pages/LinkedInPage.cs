using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// LinkedIn as read and sorted by the kiosk, in the Fluent layout shared with X and the phone: the top card says what's
/// worth your attention (the digest's topics) with Play briefing as the main action; posts lead with what was said and
/// show their actions on hover (Not useful / Useful is how it learns); a side card shows how clean the feed is and
/// who to mute. Tabs: Signal, Noise, Digest, Sources, Ideas.
/// </summary>
public sealed class LinkedInPage : DeskPage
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

    public LinkedInPage(Desk desk) : base(desk)
    {
        _ideas = new IdeasList(desk, "linkedin");
        _poll = new FeedParts.Poller(desk, LoadAsync);
        _now = new FeedParts.NowDiscussing(desk, "linkedin", PostCard, () => _scroll.ChangeView(null, 0, null));
        _top.Card = PostCard; // View shows posts the same way
    }

    public override string Title => "LinkedIn";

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
        _info = await Client.GetJsonAsync("/api/linkedin");
        DrawHeader();
        _now.Update(_info, "signal", "noise");
        await DrawListAsync();
        _poll.Update(Flag(_info, "running") || Str(_info?["podcast"], "status") == "preparing");
    }

    public override void Hidden() { _poll.Stop(); _now.Stop(); }

    private async Task UpdateAsync()
    {
        if ((await Desk.Send("/api/linkedin/run", null, "Update", "Reading your LinkedIn feed…")).Accepted) { await LoadAsync(); _poll.Update(true, TimeSpan.FromSeconds(20)); }
    }

    private void DrawHeader()
    {
        var i = _info;
        var running = Flag(i, "running");
        _hero.Content = _top.Build(Desk, "linkedin", "LinkedIn", i?["podcast"],
            !Flag(i, "available") ? "LinkedIn isn't set up on the kiosk" : Flag(i, "needsAttention") ? "LinkedIn needs a sign-in on the kiosk" : null,
            running, When(i, "lastRun"), Str(i, "lastRunResult") ?? "", FeedParts.DigestTopics(Str(i, "digest")), LoadAsync, UpdateAsync, "Next read tomorrow around 7:00 AM");

        var sources = Arr(i, "sources").Count(s => !Flag(s, "suppressed"));
        _tabs.Content = Fluent.Segmented([("Signal", $"Signal {Arr(i, "signal").Count()}"), ("Noise", $"Noise {Arr(i, "noise").Count()}"), ("Digest", "Digest"),
            ("Sources", $"Sources {sources}"), ("Ideas", "Ideas")], _tab, async key => { _tab = key; DrawHeader(); await DrawListAsync(); });

        _rail.Children.Clear();
        if (FeedParts.Health(Str(i, "health"), sources, async () => { _tab = "Sources"; DrawHeader(); await DrawListAsync(); }) is { } health) _rail.Children.Add(health);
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
                    _list.Children.Add(Fluent.FCard(Stack(10, Fluent.Small(When(i, "digestAt") is { } at ? $"Written {at:ddd h:mm tt}" : ""), Fluent.Body(digest, 16)), 24));
                else _list.Children.Add(Fluent.Small("No digest yet: it's written after each read.", Fluent.Text2));
                return;
            case "Sources":
                _list.Children.Add(Fluent.Small("People whose posts are mostly noise (last 30 days). Muting keeps them out of Signal and every briefing; their posts stay under Noise.", Fluent.Text2));
                var any = false;
                foreach (var s in Arr(i, "sources")) { _list.Children.Add(SourceCard(s)); any = true; }
                if (!any) _list.Children.Add(Fluent.Small("No noisy people yet.", Fluent.Text2));
                return;
            default:
                var posts = Arr(i, _tab == "Signal" ? "signal" : "noise").ToList();
                if (posts.Count == 0) _list.Children.Add(Fluent.Small(_tab == "Signal" ? "No signal right now." : "No noise right now.", Fluent.Text2));
                foreach (var p in posts) _list.Children.Add(PostCard(p));
                return;
        }
    }

    private Border PostCard(JsonNode? p)
    {
        var id = Str(p, "id") ?? "";
        var author = Str(p, "author") ?? "";
        var signal = Flag(p, "signal");
        var tags = new List<Border>();
        if (Flag(p, "shared")) tags.Add(Fluent.Tag("Shared by you"));
        if (Flag(p, "promoted")) tags.Add(Fluent.Tag("Promoted", Fluent.Caution, Fluent.Hex(0x1AFCE100)));
        if (Str(p, "context") is { Length: > 0 } context) tags.Add(Fluent.Tag(context));
        if (Str(p, "yours") is { } yours) tags.Add(Fluent.Tag(yours == "signal" ? "You marked it useful" : "You marked it noise"));

        var actions = new List<Button>
        {
            Fluent.Quiet(signal ? "Not useful" : "Useful", async () =>
            {
                if ((await Desk.Send("/api/linkedin/label", new JsonObject { ["id"] = id, ["signal"] = !signal }, signal ? "Not useful" : "Useful")).Accepted) await LoadAsync();
            }, signal ? "" : ""),
        };
        if (Str(p, "authorUrl") is { Length: > 0 } url) actions.Add(Fluent.Quiet("See profile", async () => await ShowPersonAsync(url, author), ""));
        if (Str(p, "link") is { Length: > 0 } link) actions.Add(Fluent.Quiet("Open on LinkedIn", () => Desk.OpenUrl(link), ""));
        // Analyze comments (posts with their own link): the kiosk reads the comments, the assistant sums them up (kept).
        if (Str(p, "analysis") is { Length: > 0 } analysis)
            actions.Add(Fluent.Quiet("Comments analysis", async () => await Desk.ShowAsync("Post and comments", AnalysisView(analysis))));
        else if (Flag(p, "postLink"))
            actions.Add(Fluent.Quiet("Analyze comments", async () => await AnalyzeAsync(id)));

        var meta = string.Join(" · ", new[] { Str(p, "age"), Str(p, "headline") }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return FeedParts.Post(tags, Str(p, "text") ?? "", author, meta, actions);
    }

    private static UIElement AnalysisView(string analysis) =>
        new ScrollViewer { Content = IdeasList.Markdown(analysis), MaxHeight = 600, Width = 720 };

    private bool _analyzing;

    /// <summary>POST /api/linkedin/analyze-post for a kept post: sent once (never queued), can take a few minutes.</summary>
    private async Task AnalyzeAsync(string id)
    {
        if (_analyzing) return;
        _analyzing = true;
        string? error = null, analysis = null;
        try
        {
            var (code, body) = await Client.PostOnceAsync("/api/linkedin/analyze-post", new JsonObject { ["id"] = id }, TimeSpan.FromMinutes(7));
            if (code < 400 && Str(body, "analysis") is { Length: > 0 } a) analysis = a;
            else error = Str(body, "error") ?? (code == 404 ? "The kiosk doesn't know this yet (update it)." : $"The kiosk returned HTTP {code}.");
        }
        catch (Exception ex) when (ex is Services.KioskOfflineException or TimeoutException or UnauthorizedAccessException)
        {
            error = ex is TimeoutException ? "No analysis yet; the kiosk may still be working on it. Try again in a minute." : ex.Message;
        }
        finally { _analyzing = false; }
        if (analysis is not null) { await Desk.ShowAsync("Post and comments", AnalysisView(analysis)); await LoadAsync(); }
        else await Desk.ShowAsync("Analyze comments", new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, Width = 520 });
    }

    private Border SourceCard(JsonNode? s)
    {
        var author = Str(s, "author") ?? "";
        var suppressed = Flag(s, "suppressed");
        var posts = Int(s, "posts");
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Fluent.Avatar(author, 36));
        var info = Stack(2,
            new TextBlock { Text = author, FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = Fluent.Text },
            Fluent.Small(suppressed ? "Muted" : posts == 0 ? "No posts lately" : $"{Int(s, "signal")} of {posts} posts were signal" + (Int(s, "ads") > 0 ? $" · {Int(s, "ads")} ads" : ""), Fluent.Text2));
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);
        var b = Fluent.Secondary(suppressed ? "Unmute" : "Mute", async () =>
        {
            if ((await Desk.Send("/api/linkedin/suppress", new JsonObject { ["author"] = author, ["suppressed"] = !suppressed }, suppressed ? "Unmute" : "Mute")).Accepted)
                await LoadAsync();
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (Str(s, "authorUrl") is { Length: > 0 } url && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            buttons.Children.Add(Fluent.Quiet("Open profile", () => Desk.OpenUrl(url), ""));
        buttons.Children.Add(b);
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(buttons);
        return Fluent.FCard(grid, 16);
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
