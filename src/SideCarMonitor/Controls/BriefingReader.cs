using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using SideCarMonitor.Services;

namespace SideCarMonitor.Controls;

/// <summary>
/// View: a written briefing to read instead of hear (LinkedIn and X pages). The text with a small post icon where
/// each paragraph refers to a post; tap one to see that post's full card (the same one shown while it plays) with
/// Tag (saves a "... Followup" to-do) beside the text. Done marks the briefing's posts read, like finishing the audio.
/// It covers the page it's placed on until Close or Done.
/// </summary>
public sealed partial class BriefingReader : UserControl
{
    private static T Res<T>(string key) => (T)Application.Current.Resources[key];

    private readonly StackPanel _text = new() { Spacing = 18, MaxWidth = 1500 };
    private readonly Border _side = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _sideContent = new() { Spacing = 10 };
    private readonly TextBlock _title = new();
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap };
    private Func<string, UIElement?> _card = _ => null;
    private Func<string, Task<string>> _tag = _ => Task.FromResult("");
    private Func<int> _done = () => 0;

    public event Action? Closed;

    public BriefingReader()
    {
        Visibility = Visibility.Collapsed;
        var gap = Res<double>("Gap");
        _title.FontSize = Res<double>("FontTitle");
        _title.FontWeight = FontWeights.SemiBold;
        _note.FontSize = Res<double>("FontCaption");
        _note.Foreground = Res<Brush>("MutedText");

        var root = new Grid { Background = Res<Brush>("KioskBackground"), RowSpacing = gap }; // inside the page's own padding
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { ColumnSpacing = gap };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Btn("", "Close", "PanelBorder", Close));
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(_title);
        titles.Children.Add(_note);
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        var done = Btn("", "Done", "TileEmerald", () =>
        {
            var n = _done();
            Close();
            _ = n;
        });
        Grid.SetColumn(done, 2);
        header.Children.Add(done);
        root.Children.Add(header);

        var body = new Grid { ColumnSpacing = gap };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        var scroll = new ScrollViewer { Content = _text, Padding = new Thickness(0, 0, 16, 0) };
        Grid.SetColumnSpan(scroll, 2);
        body.Children.Add(scroll);
        _side.Child = new ScrollViewer { Content = _sideContent };
        _side.Background = Res<Brush>("PanelBackground");
        _side.CornerRadius = Res<CornerRadius>("SmallCorner");
        _side.Padding = Res<Thickness>("PanelPadding");
        Grid.SetColumn(_side, 1);
        body.Children.Add(_side);
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        Content = root;
        Canvas.SetZIndex(this, 50);
    }

    /// <summary>Shows a briefing. <paramref name="card"/> makes a post's card; <paramref name="tag"/> saves a
    /// follow-up to-do for a post and returns what to show; <paramref name="done"/> marks the posts read.</summary>
    public void Show(string title, DateTime? at, List<List<BriefingText.Part>> paragraphs,
        Func<string, UIElement?> card, Func<string, Task<string>> tag, Func<int> done)
    {
        _card = card; _tag = tag; _done = done;
        _title.Text = title;
        _note.Text = (at is { } t ? $"Written {t:ddd h:mm tt}" : "") + " · tap a post icon to see the post · Done when you've read it";
        _text.Children.Clear();
        CloseSide();
        var number = new Dictionary<string, int>();
        foreach (var para in paragraphs)
        {
            var rich = new RichTextBlock { FontSize = Res<double>("FontBody"), LineHeight = Res<double>("FontBody") * 1.45, TextWrapping = TextWrapping.Wrap };
            var p = new Paragraph();
            foreach (var part in para)
            {
                if (part.Text is { } text) p.Inlines.Add(new Run { Text = text });
                else if (part.PostId is { } id)
                {
                    if (!number.ContainsKey(id)) number[id] = number.Count + 1;
                    p.Inlines.Add(new InlineUIContainer { Child = PostIcon(id, number[id]) });
                }
            }
            rich.Blocks.Add(p);
            _text.Children.Add(rich);
        }
        if (paragraphs.Count == 0)
            _text.Children.Add(new TextBlock { Text = "There's no written briefing yet.", FontSize = Res<double>("FontBody"), Foreground = Res<Brush>("MutedText") });
        Visibility = Visibility.Visible;
    }

    private Button PostIcon(string id, int n)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = $"📄{n}", FontSize = Res<double>("FontCaption") }, // 📄 + number
            Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(4, 0, 4, -6), MinHeight = Res<double>("FontBody") * 1.3,
            CornerRadius = new CornerRadius(8), Background = Res<Brush>("TileCobalt"), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        AutomationProperties.SetName(b, $"Post {n}");
        b.Click += (_, _) => ShowPost(id);
        return b;
    }

    private void ShowPost(string id)
    {
        _sideContent.Children.Clear();
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(new TextBlock { Text = "Post", FontSize = Res<double>("FontBody"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var close = Btn("", "", "PanelBorder", CloseSide);
        Grid.SetColumn(close, 1);
        top.Children.Add(close);
        _sideContent.Children.Add(top);
        _sideContent.Children.Add(_card(id) ?? new TextBlock { Text = "That post isn't here any more.", FontSize = Res<double>("FontBody"), Foreground = Res<Brush>("MutedText") });
        var result = new TextBlock { FontSize = Res<double>("FontCaption"), Foreground = Res<Brush>("MutedText"), TextWrapping = TextWrapping.Wrap };
        Button? tag = null;
        tag = Btn("", "Tag", "TileMauve", async () =>
        {
            tag!.IsEnabled = false;
            result.Text = "Saving a follow-up to-do…";
            try { result.Text = await _tag(id); } catch (Exception ex) { result.Text = ex.Message; tag.IsEnabled = true; }
        });
        _sideContent.Children.Add(tag);
        _sideContent.Children.Add(result);
        _side.Visibility = Visibility.Visible;
        Grid.SetColumnSpan(((ScrollViewer)_text.Parent), 1);
    }

    private void CloseSide()
    {
        _side.Visibility = Visibility.Collapsed;
        if (_text.Parent is ScrollViewer s) Grid.SetColumnSpan(s, 2);
    }

    private void Close()
    {
        Visibility = Visibility.Collapsed;
        Closed?.Invoke();
    }

    private Button Btn(string glyph, string text, string brush, Action onClick)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new FontIcon { Glyph = glyph, FontSize = Res<double>("FontIcon") });
        if (text.Length > 0) content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button
        {
            Content = content, FontSize = Res<double>("FontBody"), Height = Res<double>("TouchTarget"), Padding = Res<Thickness>("PanelPadding"),
            CornerRadius = Res<CornerRadius>("SmallCorner"), Background = Res<Brush>(brush), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        };
        AutomationProperties.SetName(b, text.Length > 0 ? text : "Close post");
        b.Click += (_, _) => onClick();
        return b;
    }
}
