using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Services;

namespace SideCarMonitor.Controls;

/// <summary>
/// LinkedIn: Signal and Noise tabs. Each post has Noise / Not noise (that's how it learns), Profile and Open.
/// The right side shows today's digest, or the profile of the person you tapped (their posts over time and
/// an AI summary, with Refresh from LinkedIn).
/// </summary>
public sealed partial class LinkedInPage : UserControl
{
    private LinkedInFeed? _feed;
    private string _tab = "signal";
    private string? _profileUrl;

    public event Action? HomeRequested;

    private readonly BriefingReader _reader = new();

    public LinkedInPage()
    {
        InitializeComponent();
        Grid.SetRowSpan(_reader, 2); // View covers the page
        ((Grid)Content).Children.Add(_reader);
    }

    /// <summary>View: the briefing as text (written first if there's no current one), with its posts one tap away.</summary>
    private async Task ViewAsync()
    {
        if (_feed is null) return;
        if (!_feed.HasBriefingText || _feed.State.PodcastCleared || _feed.PodcastHasNews)
        {
            if (_feed.PodcastCandidates == 0) { _briefingNote = "All caught up: no new signal posts to brief. Run now to check for more."; Render(keepScroll: true); return; }
            var before = _feed.State.PodcastStatus;
            _feed.State.PodcastStatus = "preparing"; RenderBriefingBar();
            var error = await Task.Run(() => _feed.PrepareBriefingTextAsync());
            if (error is not null)
            {
                if (_feed.State.PodcastStatus == "preparing") _feed.State.PodcastStatus = before;
                _briefingNote = error; Render(keepScroll: true); return;
            }
            RenderBriefingBar();
        }
        _reader.Show("LinkedIn briefing", _feed.State.PodcastAt, BriefingText.Paragraphs(_feed.State.PodcastScript, _feed.State.PodcastPostIds),
            id => _feed.State.Posts.TryGetValue(id, out var p) ? PostCard(p) : null,
            id => _feed.TagPostAsync(id, ""),
            () =>
            {
                StopBriefing();
                var n = _feed.ClearPodcastPosts();
                _briefingNote = $"Cleared {n} posts from the feed (still on their profiles)";
                Render(keepScroll: false);
                return n;
            });
    }

    /// <summary>The idea radar (Ideas tab), set by the window.</summary>
    public IdeaRadar? Ideas { get; set; }

    public void Initialize(LinkedInFeed? feed)
    {
        _feed = feed;
        if (feed is null) return;
        feed.Changed += () => DispatcherQueue.TryEnqueue(() => { if (Visibility == Visibility.Visible) Render(keepScroll: true); });
        feed.Progress += text => DispatcherQueue.TryEnqueue(() => { if (text.Length > 0) SubtitleText.Text = text; else UpdateSubtitle(); });
    }

    public void Show() { _profileUrl = null; Render(keepScroll: false); }

    private static T Res<T>(string key) => (T)Application.Current.Resources[key];
    private static double Font(string key) => Res<double>(key);

    private void Home_Click(object sender, RoutedEventArgs e) => HomeRequested?.Invoke();
    private void Tab_Click(object sender, RoutedEventArgs e) { _tab = (string)((Button)sender).Tag; Render(keepScroll: false); }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_feed is null) return;
        RunButton.IsEnabled = false;
        var result = await Task.Run(() => _feed.RunAsync(manual: true));
        RunButton.IsEnabled = true;
        SubtitleText.Text = result;
        Render(keepScroll: false);
    }

    private void UpdateSubtitle()
    {
        var s = _feed?.State;
        SubtitleText.Text = s?.NeedsAttention == true ? "LinkedIn needs you to sign in again (run SideCarMonitor.exe --linkedin-login)"
            : s?.LastRun is { } at ? $"Last read {at:ddd h:mm tt} · {s.LastRunResult}" : "Not read yet: tap Run now";
    }

    private void Render(bool keepScroll)
    {
        if (_feed is null) { SubtitleText.Text = "LinkedIn isn't set up."; return; }
        var offset = ListScroll.VerticalOffset;
        UpdateSubtitle();
        var signal = _feed.Signal.ToList();
        var noise = _feed.Noise.ToList();
        var sources = _feed.NoisySources();
        SignalTab.Content = $"Signal {signal.Count}";
        NoiseTab.Content = $"Noise {noise.Count}";
        SourcesTab.Content = $"Sources {sources.Count(s => !s.Suppressed)}";
        IdeasTab.Content = $"Ideas {IdeaCards.Count(Ideas)}";
        IdeasTab.Background = Res<Brush>(_tab == "ideas" ? "TileCobalt" : "PanelBackground");
        SignalTab.Background = Res<Brush>(_tab == "signal" ? "TileCobalt" : "PanelBackground");
        NoiseTab.Background = Res<Brush>(_tab == "noise" ? "TileCobalt" : "PanelBackground");
        SourcesTab.Background = Res<Brush>(_tab == "sources" ? "TileCobalt" : "PanelBackground");
        HealthText.Text = _feed.Health().ToString();

        PostsPanel.Children.Clear();
        if (_tab is "sources" or "ideas")
        {
            if (_tab == "ideas") IdeaCards.Render(PostsPanel, Ideas, () => Render(keepScroll: true)); else RenderSources(sources);
            if (keepScroll) ListScroll.ChangeView(null, offset, null, disableAnimation: true);
            if (_profileUrl is not null) RenderProfile(_profileUrl); else RenderDigest();
            RenderBriefingBar();
            UpdateSubtitleNote();
            return;
        }
        // While a briefing plays: the post(s) it's talking about right now, pinned at the top.
        if (_nowIds.Count > 0 && _tab is "signal" or "noise")
        {
            PostsPanel.Children.Add(new TextBlock { Text = "\u25B6  Now discussing", FontSize = Font("FontCaption"), FontWeight = FontWeights.SemiBold, Foreground = Res<Brush>("TileAmber") });
            foreach (var id in _nowIds)
                if (_feed.State.Posts.TryGetValue(id, out var np)) PostsPanel.Children.Add(PostCard(np, compact: true));
            PostsPanel.Children.Add(new Border { Height = 2, Background = Res<Brush>("PanelBorder"), Margin = new Thickness(0, 4, 0, 4) });
        }
        var list = _tab == "signal" ? signal : noise;
        foreach (var p in list.Take(60)) PostsPanel.Children.Add(PostCard(p));
        if (list.Count == 0)
            PostsPanel.Children.Add(new TextBlock { Text = _tab == "signal" ? "Nothing here yet. Tap Run now." : "No noise. Nice.", FontSize = Font("FontBody"), Foreground = Res<Brush>("MutedText") });
        if (keepScroll) ListScroll.ChangeView(null, offset, null, disableAnimation: true);

        if (_profileUrl is not null) RenderProfile(_profileUrl); else RenderDigest();
        RenderBriefingBar();
        UpdateSubtitleNote();
    }

    private Border PostCard(LiPost p, bool compact = false)
    {
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(new TextBlock
        {
            Text = p.Author + (p.Age.Length > 0 ? $"  ·  {p.Age}" : "") + (p.Promoted ? "  ·  Promoted" : "") + (p.SharedByYou ? "  ·  Shared by you" : ""),
            FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (!compact && p.Headline.Length > 0)
            body.Children.Add(new TextBlock { Text = p.Headline, FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), TextTrimming = TextTrimming.CharacterEllipsis });
        if (!compact && p.Context.Length > 0)
            body.Children.Add(new TextBlock { Text = p.Context, FontSize = Font("FontCaption"), Foreground = Res<Brush>("AccentText"), TextTrimming = TextTrimming.CharacterEllipsis });
        body.Children.Add(new TextBlock { Text = p.Text, FontSize = Font("FontCaption"), TextWrapping = TextWrapping.Wrap, MaxLines = compact ? 3 : 5, TextTrimming = TextTrimming.WordEllipsis });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        if (!p.FromProfile)
        {
            var toNoise = p.IsSignal;
            buttons.Children.Add(Action(toNoise ? "Noise" : "Not noise", toNoise ? "AlertBrush" : "TileEmerald", () => { _feed!.Label(p.Id, signal: !toNoise); }));
        }
        if (!compact && !p.FromProfile && !p.Promoted && !p.IsSignal && p.Author.Length > 0 && !LinkedInFeed.IsSuppressed(p.Author))
            buttons.Children.Add(Action("Suppress", "PanelBorder", () => _feed!.SetSuppressed(p.Author, true)));
        if (!compact && p.AuthorUrl.Length > 0)
            buttons.Children.Add(Action("Profile", "TileMauve", () => { _profileUrl = p.AuthorUrl; RenderProfile(p.AuthorUrl); }));
        if (p.Link.Length > 0)
            buttons.Children.Add(Action("Open", "PanelBorder", () => OpenInBrowser(p.Link)));
        // Analyze comments: reads the post's comments and has the assistant sum them up (shown on the card, kept).
        if (!compact && p.HasPostLink && p.Analysis.Length == 0)
            buttons.Children.Add(_analyzing.Contains(p.Id)
                ? Action("Analyzing comments…", "PanelBorder", () => { })
                : Action("Analyze comments", "TileCobalt", () => _ = AnalyzeCommentsAsync(p)));
        body.Children.Add(buttons);
        if (!compact && (p.Analysis.Length > 0 || _analysisErrors.ContainsKey(p.Id)))
        {
            body.Children.Add(new TextBlock
            {
                Text = p.Analysis.Length > 0 ? $"Post and {p.AnalysisComments} comments analyzed {p.AnalysisAt:ddd h:mm tt}" : "Couldn't analyze the comments",
                FontSize = Font("FontCaption"), FontWeight = FontWeights.SemiBold, Foreground = Res<Brush>("AccentText"), Margin = new Thickness(0, 6, 0, 0),
            });
            body.Children.Add(new TextBlock
            {
                Text = p.Analysis.Length > 0 ? p.Analysis.Replace("**", "") : _analysisErrors[p.Id],
                FontSize = Font("FontCaption"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
            });
        }

        var now = _nowIds.Contains(p.Id);
        return new Border
        {
            Child = body, Padding = Res<Thickness>("PanelPadding"), CornerRadius = Res<CornerRadius>("SmallCorner"),
            Background = Res<Brush>("PanelBackground"),
            BorderBrush = now ? Res<Brush>("TileAmber") : null, BorderThickness = new Thickness(now ? 3 : 0),
        };
    }

    private readonly HashSet<string> _analyzing = [];
    private readonly Dictionary<string, string> _analysisErrors = [];

    private async Task AnalyzeCommentsAsync(LiPost p)
    {
        if (!_analyzing.Add(p.Id)) return;
        _analysisErrors.Remove(p.Id);
        Render(keepScroll: true);
        try { await Task.Run(() => _feed!.AnalyzePostAsync(p.Link, default, p.Id)); }
        catch (Exception ex) { _analysisErrors[p.Id] = ex.Message; }
        finally { _analyzing.Remove(p.Id); }
        Render(keepScroll: true);
    }

    /// <summary>Sources tab: who's mostly noise (last 30 days), with Suppress / Unsuppress.</summary>
    private void RenderSources(List<LinkedInFeed.Source> sources)
    {
        PostsPanel.Children.Add(new TextBlock
        {
            Text = "People whose posts are mostly noise (last 30 days). Suppressing someone keeps them out of Signal and out of every briefing, " +
                   "and stops spending model time on them. Their posts still show under Noise; Unsuppress any time.",
            FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), TextWrapping = TextWrapping.Wrap,
        });
        if (sources.Count == 0)
            PostsPanel.Children.Add(new TextBlock { Text = "No noisy sources yet. Nice.", FontSize = Font("FontBody"), Foreground = Res<Brush>("MutedText") });
        foreach (var s in sources)
        {
            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock { Text = s.Author + (s.Suppressed ? "  \u00B7  suppressed" : ""), FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            if (s.Headline.Length > 0)
                info.Children.Add(new TextBlock { Text = s.Headline, FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), TextTrimming = TextTrimming.CharacterEllipsis });
            info.Children.Add(new TextBlock
            {
                Text = s.Posts == 0 ? "No posts in the last 30 days" : $"{s.Signal} of {s.Posts} posts were signal" + (s.Ads > 0 ? $" \u00B7 {s.Ads} ads" : ""),
                FontSize = Font("FontCaption"), Foreground = Res<Brush>(s.Signal == 0 ? "AlertBrush" : "AccentText"),
            });
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(info);
            var button = s.Suppressed
                ? Action("Unsuppress", "TileEmerald", () => _feed!.SetSuppressed(s.Author, false))
                : Action("Suppress", "AlertBrush", () => _feed!.SetSuppressed(s.Author, true));
            button.MinHeight = Res<double>("TouchTarget");
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            if (s.AuthorUrl.Length > 0)
            {
                var url = s.AuthorUrl;
                var open = Action("Open profile", "PanelBorder", () => OpenInBrowser(url));
                open.MinHeight = Res<double>("TouchTarget");
                buttons.Children.Add(open);
            }
            buttons.Children.Add(button);
            Grid.SetColumn(buttons, 1);
            row.Children.Add(buttons);
            PostsPanel.Children.Add(new Border
            {
                Child = row, Padding = Res<Thickness>("PanelPadding"), CornerRadius = Res<CornerRadius>("SmallCorner"),
                Background = Res<Brush>("PanelBackground"),
            });
        }
    }

    private static Button Action(string text, string brush, Action onClick)
    {
        var b = new Button
        {
            Content = text, FontSize = Font("FontCaption"), MinHeight = Res<double>("ActivityThumbHeight"),
            Padding = new Thickness(16, 6, 16, 6), CornerRadius = Res<CornerRadius>("SmallCorner"),
            Background = Res<Brush>(brush), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static void OpenInBrowser(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* no browser */ }
    }

    private TextBlock Heading(string text) =>
        new() { Text = text, FontSize = Font("FontTitle"), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };

    // ---- Briefing (audio): one big Play in the header; while playing, Pause / Tag / Done ----
    private Windows.Media.Playback.MediaPlayer? _player;
    private DateTime? _playerEpisode;
    private DispatcherTimer? _clock;
    private string _briefingNote = "";
    private bool _listening;

    private Button BarButton(string glyph, string text, string brush, Action onClick)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = Font("FontIcon") });
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button
        {
            Content = content, FontSize = Font("FontBody"), Height = Res<double>("TouchTarget"), Padding = Res<Thickness>("PanelPadding"),
            CornerRadius = Res<CornerRadius>("SmallCorner"), Background = Res<Brush>(brush), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        AutomationProperties.SetName(b, text);
        b.Click += (_, _) => onClick();
        return b;
    }

    private bool EpisodeReady => _feed?.State is { PodcastStatus: "ready", PodcastCleared: false } && File.Exists(_feed!.PodcastPath);
    private bool Playing => _player?.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing;

    private void RenderBriefingBar()
    {
        BriefingBar.Children.Clear();
        if (_feed is null) return;
        var s = _feed.State;
        var active = _player is not null && _playerEpisode == s.PodcastAt && EpisodeReady;
        if (!active)
        {
            if (s.PodcastStatus == "preparing")
                BriefingBar.Children.Add(BarButton("\uE916", "Preparing briefing\u2026", "PanelBorder", () => { }));
            else if (s.PodcastStatus.StartsWith("failed"))
            {
                BriefingBar.Children.Add(BarButton("\uE7BA", "Retry briefing", "AlertBrush", () => _ = PlayBriefingAsync()));
                SubtitleText.Text = $"Couldn't make the briefing: {s.PodcastStatus[7..].Trim()}";
            }
            else
                BriefingBar.Children.Add(BarButton("\uE768", "Play", "TileCobalt", () => _ = PlayBriefingAsync()));
            if (s.PodcastStatus != "preparing") BriefingBar.Children.Add(BarButton("\uE8A5", "View", "PanelBorder", () => _ = ViewAsync()));
            return;
        }
        BriefingBar.Children.Add(Playing ? BarButton("\uE769", "Pause", "TileCobalt", () => { _player!.Pause(); RenderBriefingBar(); })
                                         : BarButton("\uE768", "Play", "TileCobalt", () => { _player!.Play(); RenderBriefingBar(); }));
        BriefingBar.Children.Add(BarButton("", _listening ? "Listening\u2026" : "Tag", "TileAmber", () => _ = TagAsync()));
        BriefingBar.Children.Add(BarButton("\uE73E", "Done", "TileEmerald", () =>
        {
            StopBriefing();
            var n = _feed.ClearPodcastPosts();
            _briefingNote = $"Cleared {n} posts from the feed (still on their profiles)";
            Render(keepScroll: false);
        }));
        var pos = _player!.PlaybackSession.Position;
        var len = _player.PlaybackSession.NaturalDuration;
        BriefingBar.Children.Add(new TextBlock
        {
            Text = $"{(int)pos.TotalMinutes}:{pos.Seconds:00} / {(int)len.TotalMinutes}:{len.Seconds:00}",
            FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), VerticalAlignment = VerticalAlignment.Center,
        });
    }

    /// <summary>Play: the ready episode, or prepare a new one first and then play it.</summary>
    private async Task PlayBriefingAsync()
    {
        if (_feed is null) return;
        // Anything new since the last episode? Make a fresh one first, then play it.
        // (An episode you were partway through, even before a restart, is finished first.)
        var midway = PlaybackMemory.Get($"linkedin:{_feed.State.PodcastAt:o}") is not null;
        if (!EpisodeReady || (_feed.PodcastHasNews && !midway && !(Playing || _player is not null && _playerEpisode == _feed.State.PodcastAt && _player.PlaybackSession.Position > TimeSpan.Zero)))
        {
            if (_feed.PodcastCandidates == 0) { _briefingNote = "All caught up: no new signal posts to brief. Run now to check for more."; Render(keepScroll: true); return; }
            var before = _feed.State.PodcastStatus;
            RenderBriefingBarPreparing();
            var error = await Task.Run(() => _feed.PreparePodcastAsync());
            if (error is not null)
            {
                if (_feed.State.PodcastStatus == "preparing") _feed.State.PodcastStatus = before; // it never started: don't stay stuck on "Preparing"
                _briefingNote = error; Render(keepScroll: true); return;
            }
        }
        if (_player is null || _playerEpisode != _feed.State.PodcastAt)
        {
            _player?.Dispose();
            _player = new Windows.Media.Playback.MediaPlayer
            {
                Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(_feed.PodcastPath)),
            };
            _player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(RenderBriefingBar);
            _playerEpisode = _feed.State.PodcastAt;
            PlaybackMemory.Track(_player, $"linkedin:{_feed.State.PodcastAt:o}");
            if (PlaybackMemory.Get($"linkedin:{_feed.State.PodcastAt:o}") is { } at) _briefingNote = $"Picking up where you left off ({(int)at.TotalMinutes}:{at.Seconds:00})";
        }
        _player.Play();
        _clock ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick -= Clock_Tick;
        _clock.Tick += Clock_Tick;
        _clock.Start();
        Render(keepScroll: true);
    }

    private void RenderBriefingBarPreparing()
    {
        _feed!.State.PodcastStatus = "preparing";
        RenderBriefingBar();
    }

    private IReadOnlyList<string> _nowIds = [];

    private void Clock_Tick(object? sender, object e)
    {
        if (Visibility != Visibility.Visible) return;
        RenderBriefingBar();
        // Follow the briefing: when it moves to another post, show and outline that post.
        var ids = _player is { } pl && _feed is { } f ? f.PostsAt(pl.PlaybackSession.Position.TotalSeconds) : [];
        if (ids.SequenceEqual(_nowIds)) return;
        _nowIds = ids;
        Render(keepScroll: false);
        ListScroll.ChangeView(null, 0, null, disableAnimation: false);
    }

    private void StopBriefing()
    {
        _player?.Pause();
        _player?.Dispose(); // let go of the file
        _player = null;
        _nowIds = [];
        _clock?.Stop();
    }

    /// <summary>Tag: pause, save a "LinkedIn Followup: ..." to-do linked to the post playing, add what you say as a note, resume.</summary>
    private async Task TagAsync()
    {
        if (_player is null || _feed?.Voice is null || _listening) return;
        var position = _player.PlaybackSession.Position.TotalSeconds;
        _player.Pause();
        _listening = true;
        _briefingNote = "Tagged \u2014 add a note, or stay quiet";
        Render(keepScroll: true);
        try
        {
            var said = await _feed.Voice.ListenOnceAsync(partial => DispatcherQueue.TryEnqueue(() => { _briefingNote = $"\u201C{partial}\u201D"; UpdateSubtitleNote(); }), CancellationToken.None);
            _briefingNote = await _feed.TagAsync(said ?? "", position);
        }
        catch (Exception ex) { _briefingNote = $"Couldn't save that: {ex.Message}"; }
        _listening = false;
        _player.Play(); // resume right away
        Render(keepScroll: true);
    }

    private void UpdateSubtitleNote() { if (_briefingNote.Length > 0) SubtitleText.Text = _briefingNote; }

    /// <summary>Side card: what the next or current briefing covers, and a new one when there's news.</summary>
    private Border PodcastCard()
    {
        var s = _feed!.State;
        var card = new StackPanel { Spacing = 6 };
        card.Children.Add(new TextBlock { Text = "Briefing", FontSize = Font("FontTitle"), FontWeight = FontWeights.SemiBold });
        // Informational only: the single Play briefing button at the top does everything.
        var fresh = _feed.Signal.Count(p => !s.PodcastPostIds.Contains(p.Id));
        string info = s.PodcastStatus switch
        {
            "preparing" => "Preparing your briefing\u2026 (about a minute)",
            _ when s.PodcastStatus.StartsWith("failed") => $"Couldn't make it: {s.PodcastStatus[7..].Trim()}",
            _ when fresh > 0 => $"{fresh} new signal post{(fresh == 1 ? "" : "s")}. Play briefing at the top makes a fresh briefing that covers them.",
            "ready" when !s.PodcastCleared => $"Ready: {Math.Max(1, (int)Math.Round(s.PodcastSeconds / 60))} min, {s.PodcastPostIds.Count} posts, made {s.PodcastAt:ddd h:mm tt}. Tap Play briefing at the top.",
            _ => "Nothing new to brief. Tap \u21BB to read LinkedIn.",
        };
        card.Children.Add(new TextBlock { Text = info, FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), TextWrapping = TextWrapping.Wrap });
        return new Border { Child = card, Padding = Res<Thickness>("PanelPadding"), CornerRadius = Res<CornerRadius>("SmallCorner"), Background = Res<Brush>("KioskBackground"), Margin = new Thickness(0, 0, 0, 8) };
    }

    private void RenderDigest()
    {
        SidePanel.Children.Clear();
        SidePanel.Children.Add(PodcastCard());
        var s = _feed!.State;
        SidePanel.Children.Add(Heading("Today's digest"));
        SidePanel.Children.Add(new TextBlock
        {
            Text = s.Digest.Length > 0 ? s.Digest : "No digest yet. It's written after each read.",
            FontSize = Font("FontBody"), TextWrapping = TextWrapping.Wrap,
        });
        if (s.DigestAt is { } at)
            SidePanel.Children.Add(new TextBlock { Text = $"Written {at:ddd h:mm tt} from your signal posts", FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText") });
        SidePanel.Children.Add(new TextBlock
        {
            Text = "Tap Noise or Not noise on any post: SideCar uses your choices to sort the next read.",
            FontSize = Font("FontCaption"), Foreground = Res<Brush>("MutedText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0),
        });
    }

    private async void RenderProfile(string url)
    {
        if (_feed is null || !_feed.EnsurePerson(url) || !_feed.State.People.TryGetValue(url, out var person)) return;
        SidePanel.Children.Clear();
        var back = new Button { Content = "← Digest", FontSize = Font("FontCaption"), Padding = new Thickness(12, 6, 12, 6) };
        back.Click += (_, _) => { _profileUrl = null; RenderDigest(); };
        SidePanel.Children.Add(back);
        SidePanel.Children.Add(Heading(person.Name));
        if (person.Headline.Length > 0)
            SidePanel.Children.Add(new TextBlock { Text = person.Headline, FontSize = Font("FontBody"), Foreground = Res<Brush>("MutedText"), TextWrapping = TextWrapping.Wrap });

        var summary = new TextBlock { Text = person.Summary.Length > 0 ? person.Summary : "Summarizing…", FontSize = Font("FontBody"), TextWrapping = TextWrapping.Wrap, Foreground = Res<Brush>("AccentText") };
        SidePanel.Children.Add(summary);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var refresh = Action("Refresh from LinkedIn", "TileCobalt", () => { });
        refresh.Click += async (_, _) =>
        {
            refresh.IsEnabled = false; summary.Text = "Reading their recent activity…";
            var added = await Task.Run(() => _feed.RefreshPersonAsync(url));
            summary.Text = $"Added {added} post{(added == 1 ? "" : "s")}. Summarizing…";
            RenderProfile(url);
        };
        actions.Children.Add(refresh);
        actions.Children.Add(Action("Open profile", "PanelBorder", () => OpenInBrowser(url)));
        SidePanel.Children.Add(actions);

        SidePanel.Children.Add(new TextBlock { Text = $"Their posts ({person.PostIds.Count})", FontSize = Font("FontBody"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
        foreach (var id in person.PostIds.Take(20))
            if (_feed.State.Posts.TryGetValue(id, out var p)) SidePanel.Children.Add(PostCard(p, compact: true));

        try
        {
            var text = await Task.Run(() => _feed.SummarizePersonAsync(url));
            if (_profileUrl == url) summary.Text = text.Length > 0 ? text : "No summary yet.";
        }
        catch (Exception ex)
        {
            if (_profileUrl == url) summary.Text = $"Couldn't summarize: {ex.Message}";
        }
    }
}
