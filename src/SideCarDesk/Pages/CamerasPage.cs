using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using SideCarDesk.Services;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The kiosk's cameras: a grid of small pictures from the kiosk's shared cache (wired cameras refresh every 10 s;
/// battery cameras show their last picture and are never woken by this page). Click a camera for live video
/// (WebView2 + mpegts.js through <see cref="VideoRelay"/>); battery cameras wake for it in a few seconds.
/// </summary>
public sealed class CamerasPage(Desk desk) : DeskPage(desk)
{
    private readonly Grid _root = new();
    private readonly Grid _grid = new() { Margin = new Thickness(16, 8, 16, 16), RowSpacing = 12, ColumnSpacing = 12 };
    private readonly Dictionary<int, (Image Image, TextBlock Caption)> _cells = [];
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _timer;
    private List<(int Index, string Name, bool Live, bool Battery)> _cameras = [];
    private bool _refreshing, _visible;
    private VideoRelay? _relay;

    // Live view
    private readonly Grid _live = new() { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Microsoft.UI.Colors.Black) };
    private readonly TextBlock _liveTitle = new() { FontSize = 20, Foreground = White, VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleButton _hd = new() { Content = "HD", VerticalAlignment = VerticalAlignment.Center };
    private WebView2? _web;
    private int? _watching;

    public override string Title => "Cameras";

    protected override UIElement Build()
    {
        _root.Children.Add(new ScrollViewer { Content = _grid });

        _live.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _live.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Padding = new Thickness(12, 8, 12, 8) };
        bar.Children.Add(Btn("All cameras", CloseLive, ""));
        bar.Children.Add(_liveTitle);
        bar.Children.Add(_hd);
        _hd.Click += (_, _) => { if (_watching is { } i) StartLive(i); };
        _live.Children.Add(bar);
        _root.Children.Add(_live);
        return _root;
    }

    public override async Task LoadAsync()
    {
        _visible = true;
        var status = await Client.GetJsonAsync("/api/status");
        var cams = Arr(status, "cameras").Select(c => (Int(c, "index"), Str(c, "name") ?? $"Camera {Int(c, "index") + 1}", Flag(c, "live"), Flag(c, "battery"))).ToList();
        if (!cams.SequenceEqual(_cameras) || _cells.Count == 0)
        {
            _cameras = cams;
            Layout();
            await RefreshPicturesAsync(includeBattery: true);
        }
        if (_timer is null)
        {
            _timer = Desk.Ui.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(10);
            _timer.Tick += async (_, _) => await RefreshPicturesAsync(includeBattery: false);
        }
        _timer.Start();
    }

    public override void Hidden()
    {
        _visible = false;
        _timer?.Stop();
        CloseLive(); // never leave a stream (or a woken battery camera) running behind another page
    }

    private void Layout()
    {
        _grid.Children.Clear();
        _grid.RowDefinitions.Clear();
        _grid.ColumnDefinitions.Clear();
        _cells.Clear();
        if (_cameras.Count == 0) { _grid.Children.Add(Muted("No cameras are set up on the kiosk.")); return; }

        var columns = _cameras.Count <= 4 ? 2 : 3;
        for (var c = 0; c < columns; c++) _grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < _cameras.Count; i++)
        {
            if (i % columns == 0) _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var cam = _cameras[i];
            var image = new Image { Stretch = Stretch.Uniform };
            var caption = new TextBlock { Text = cam.Name, Foreground = White, FontSize = 14 };
            var frame = new Grid { Background = Res("PanelBackground"), MinHeight = 200 };
            frame.Children.Add(image);
            frame.Children.Add(new Border
            {
                Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(150, 0, 0, 0)), Padding = new Thickness(10, 4, 10, 4),
                VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Child = caption,
            });
            frame.Children.Add(new FontIcon
            {
                Glyph = "", FontSize = 36, Foreground = White, Opacity = 0.8,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
            var button = new Button
            {
                Content = frame, Padding = new Thickness(0), BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
            };
            ToolTipService.SetToolTip(button, cam.Battery ? "Click for live video (the camera wakes in a few seconds)" : "Click for live video");
            var index = cam.Index;
            button.Click += (_, _) => StartLive(index);
            Grid.SetRow(button, i / columns);
            Grid.SetColumn(button, i % columns);
            _grid.Children.Add(button);
            _cells[index] = (image, caption);
        }
    }

    private async Task RefreshPicturesAsync(bool includeBattery)
    {
        if (_refreshing || _watching is not null) return;
        _refreshing = true;
        try
        {
            await Task.WhenAll(_cells.ToList().Select(async kv =>
            {
                var cam = _cameras.FirstOrDefault(c => c.Index == kv.Key);
                if (cam.Battery && !includeBattery) return; // battery cameras: loaded once, never woken from here
                var label = cam.Name + (cam.Battery ? " · battery" : "");
                try
                {
                    using var r = await Client.OpenStreamAsync($"/api/cameras/{kv.Key}/snapshot?size=thumb", CancellationToken.None);
                    if (!r.IsSuccessStatusCode) { kv.Value.Caption.Text = $"{label} · no picture yet, click to watch live"; return; }
                    kv.Value.Image.Source = await ImageFrom(await r.Content.ReadAsByteArrayAsync());
                    var at = r.Headers.TryGetValues("X-Snapshot-At", out var v) && DateTimeOffset.TryParse(v.First(), out var t) ? t.ToLocalTime() : (DateTimeOffset?)null;
                    kv.Value.Caption.Text = at is null ? label
                        : cam.Battery ? $"{label} · picture from {(at.Value.Date == DateTime.Today ? at.Value.ToString("h:mm tt") : at.Value.ToString("MMM d h:mm tt"))}"
                        : $"{label} · {at.Value:h:mm:ss tt}";
                }
                catch (Exception ex) when (ex is KioskOfflineException or InvalidOperationException or HttpRequestException)
                {
                    kv.Value.Caption.Text = $"{label} · no picture ({ex.Message})";
                }
            }));
        }
        finally { _refreshing = false; }
    }

    // ---- Live video ----

    private async void StartLive(int index)
    {
        var cam = _cameras.FirstOrDefault(c => c.Index == index);
        _watching = index;
        _liveTitle.Text = cam.Name;
        _live.Visibility = Visibility.Visible;
        _timer?.Stop();
        try
        {
            _relay ??= new VideoRelay(Client);
            if (_web is null)
            {
                Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER",
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarDesk", "WebView2"));
                _web = new WebView2 { DefaultBackgroundColor = Microsoft.UI.Colors.Black };
                Grid.SetRow(_web, 1);
                _live.Children.Add(_web);
                await _web.EnsureCoreWebView2Async();
                _web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                _web.CoreWebView2.Settings.IsStatusBarEnabled = false;
            }
            if (_watching != index) return; // closed or switched while starting
            _web.CoreWebView2.Navigate(_relay.PageUrl(index, _hd.IsChecked == true, cam.Battery));
        }
        catch (Exception ex)
        {
            Desk.Say($"Cameras: live video couldn't start ({ex.Message}). Is the WebView2 runtime installed?", error: true);
        }
    }

    private void CloseLive()
    {
        if (_watching is not { } index) return;
        _watching = null;
        _web?.CoreWebView2?.Navigate("about:blank"); // ends the stream
        _live.Visibility = Visibility.Collapsed;
        if (!_visible) return;
        _timer?.Start();
        // A battery camera is awake right after watching it: take a fresh picture for the grid.
        if (_cameras.FirstOrDefault(c => c.Index == index).Battery && _cells.TryGetValue(index, out var cell))
            _ = Task.Run(async () =>
            {
                try
                {
                    var bytes = await Client.GetBytesAsync($"/api/cameras/{index}/snapshot?size=thumb&fresh=1");
                    Desk.Ui.TryEnqueue(async () =>
                    {
                        cell.Image.Source = await ImageFrom(bytes);
                        var name = _cameras.FirstOrDefault(c => c.Index == index).Name;
                        cell.Caption.Text = $"{name} · battery · picture from {DateTime.Now:h:mm tt}";
                    });
                }
                catch (Exception) { }
            });
    }

    private static async Task<BitmapImage> ImageFrom(byte[] bytes)
    {
        var bmp = new BitmapImage();
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);
        await bmp.SetSourceAsync(stream);
        return bmp;
    }
}
