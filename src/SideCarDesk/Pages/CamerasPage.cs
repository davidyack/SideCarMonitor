using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using static SideCarDesk.Pages.Ui;

namespace SideCarDesk.Pages;

/// <summary>
/// The kiosk's cameras as still pictures (the live RTSP streams stay on the home network): a grid of
/// snapshots refreshed every 10 seconds while the page is open; click one for a large view.
/// </summary>
public sealed class CamerasPage(Desk desk) : DeskPage(desk)
{
    private readonly Grid _grid = new() { Margin = new Thickness(16, 8, 16, 16), RowSpacing = 12, ColumnSpacing = 12 };
    private readonly Dictionary<int, (Image Image, TextBlock Caption)> _cells = [];
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _timer;
    private List<(int Index, string Name, bool Live)> _cameras = [];
    private int? _large;
    private bool _refreshing;

    public override string Title => "Cameras";

    protected override UIElement Build() => new ScrollViewer { Content = _grid };

    public override async Task LoadAsync()
    {
        var status = await Client.GetJsonAsync("/api/status");
        var cams = Arr(status, "cameras").Select(c => (Int(c, "index"), Str(c, "name") ?? $"Camera {Int(c, "index") + 1}", Flag(c, "live"))).ToList();
        if (!cams.SequenceEqual(_cameras) || _cells.Count == 0)
        {
            _cameras = cams;
            Layout();
        }
        if (_timer is null)
        {
            _timer = Desk.Ui.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(10);
            _timer.Tick += async (_, _) => await RefreshPicturesAsync();
        }
        _timer.Start();
        await RefreshPicturesAsync();
    }

    public override void Hidden() => _timer?.Stop();

    private void Layout()
    {
        _grid.Children.Clear();
        _grid.RowDefinitions.Clear();
        _grid.ColumnDefinitions.Clear();
        _cells.Clear();
        if (_cameras.Count == 0) { _grid.Children.Add(Muted("No cameras are set up on the kiosk.")); return; }

        var shown = _large is { } l ? _cameras.Where(c => c.Index == l).ToList() : _cameras;
        if (shown.Count == 0) { _large = null; shown = _cameras; }
        var columns = shown.Count == 1 ? 1 : shown.Count <= 4 ? 2 : 3;
        for (var c = 0; c < columns; c++) _grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < shown.Count; i++)
        {
            if (i % columns == 0) _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var cam = shown[i];
            var image = new Image { Stretch = Stretch.Uniform };
            var caption = new TextBlock { Text = cam.Name, Foreground = White, FontSize = 14 };
            var frame = new Grid { Background = Res("PanelBackground"), MinHeight = _large is null ? 200 : 480 };
            frame.Children.Add(image);
            frame.Children.Add(new Border
            {
                Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(150, 0, 0, 0)), Padding = new Thickness(10, 4, 10, 4),
                VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Child = caption,
            });
            if (!cam.Live)
                frame.Children.Add(new Border
                {
                    Background = Res("AlertBrush"), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(8),
                    VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right,
                    Child = new TextBlock { Text = "Not live on the kiosk", Foreground = White, FontSize = 12 },
                });
            var button = new Button
            {
                Content = frame, Padding = new Thickness(0), BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
            };
            ToolTipService.SetToolTip(button, _large is null ? "Click for a large view" : "Click to go back to all cameras");
            var index = cam.Index;
            button.Click += async (_, _) =>
            {
                _large = _large is null ? index : null;
                Layout();
                await RefreshPicturesAsync();
            };
            Grid.SetRow(button, i / columns);
            Grid.SetColumn(button, i % columns);
            _grid.Children.Add(button);
            _cells[index] = (image, caption);
        }
    }

    private async Task RefreshPicturesAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            await Task.WhenAll(_cells.ToList().Select(async kv =>
            {
                var name = _cameras.FirstOrDefault(c => c.Index == kv.Key).Name;
                try
                {
                    var bytes = await Client.GetBytesAsync($"/api/cameras/{kv.Key}/snapshot");
                    kv.Value.Image.Source = await ImageFrom(bytes);
                    kv.Value.Caption.Text = $"{name} · {DateTime.Now:h:mm:ss tt}";
                }
                catch (Exception ex) when (ex is Services.KioskOfflineException or InvalidOperationException or HttpRequestException)
                {
                    kv.Value.Caption.Text = $"{name} · no picture ({ex.Message})";
                }
            }));
        }
        finally { _refreshing = false; }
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
