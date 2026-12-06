using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.AspNetCore.Http;
using SideCarMonitor.Models;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SideCarMonitor.Services;

/// <summary>
/// Camera pictures and live video for the phone and desk apps, through the gateway (the hub's login stays here).
/// <list type="bullet">
/// <item>Pictures are cached and shared by every viewer, with a ~640 px thumbnail for grids. Wired cameras are
/// refreshed at most every 5 s however many devices watch. Battery cameras (<c>liveMode: onMotion</c>) are never
/// woken by a page left open: viewers get the last picture (a wake on request, or a motion event's picture) and
/// its time, and a fresh one only when they ask (<c>fresh</c>), at most once per 10 s.</item>
/// <item>Live video passes the hub's HTTP-FLV stream straight through (no re-encoding; the phone's player reads
/// FLV). It stops when the viewer leaves, and after 10 minutes on a battery camera (30 on a wired one) so a
/// forgotten screen can't drain a battery.</item>
/// </list>
/// Pictures are kept in %LOCALAPPDATA%\SideCarMonitor\snapshots so they survive a restart.
/// </summary>
public sealed class CameraFeed
{
    public sealed record Shot(byte[] Full, byte[] Thumb, DateTime At);

    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "snapshots");

    private readonly Func<IReadOnlyList<CameraConfig>> _list; // read each time: the kiosk loads cameras after the gateway starts
    private IReadOnlyList<CameraConfig> _cameras => _list();
    private readonly HashSet<int> _loaded = [];
    private readonly Dictionary<int, Shot> _shots = [];
    private readonly Dictionary<int, Task<Shot?>> _fetching = [];
    private readonly object _gate = new();
    private readonly HttpClient _video;

    public CameraFeed(Func<IReadOnlyList<CameraConfig>> cameras)
    {
        _list = cameras;
        Directory.CreateDirectory(Folder);
        _video = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator, // Reolink's self-signed cert
        }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public int Count => _cameras.Count;

    /// <summary>The cameras' names, in index order.</summary>
    public IReadOnlyList<string> Names => _cameras.Select(c => c.Name).ToList();

    public bool IsBattery(int index) => index >= 0 && index < _cameras.Count && _cameras[index].StreamOnMotionOnly;

    /// <summary>The camera's picture: cached, refreshed per the rules above. Null if there's none and none can be had.</summary>
    public async Task<Shot?> GetAsync(int index, bool fresh, CancellationToken ct)
    {
        if (index < 0 || index >= _cameras.Count) return null;
        Shot? have;
        lock (_gate)
        {
            if (_loaded.Add(index)) LoadSaved(index); // the picture saved before a restart
            _shots.TryGetValue(index, out have);
        }
        var age = have is null ? TimeSpan.MaxValue : DateTime.Now - have.At;
        var wanted = IsBattery(index) ? fresh && age > TimeSpan.FromSeconds(10) : age > TimeSpan.FromSeconds(5);
        if (!wanted) return have;
        return await FetchAsync(index, ct) ?? have;
    }

    /// <summary>A picture taken for a motion event: becomes the camera's latest (no extra wake needed).</summary>
    public void Offer(int index, byte[] jpeg) => _ = StoreAsync(index, jpeg);

    // One fetch per camera at a time; others asking meanwhile share it.
    private Task<Shot?> FetchAsync(int index, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_fetching.TryGetValue(index, out var running)) return running;
            var task = Task.Run(async () =>
            {
                try
                {
                    using var client = new ReolinkClient(_cameras[index]);
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)); // battery cameras take ~10 s to wake
                    var jpeg = await client.GetSnapshotAsync(cts.Token);
                    return jpeg is { Length: > 0 } ? await StoreAsync(index, jpeg) : null;
                }
                catch (Exception) { return null; }
                finally { lock (_gate) _fetching.Remove(index); }
            }, CancellationToken.None);
            _fetching[index] = task;
            return task;
        }
    }

    private async Task<Shot?> StoreAsync(int index, byte[] jpeg)
    {
        try
        {
            var shot = new Shot(jpeg, await ThumbnailAsync(jpeg, 640), DateTime.Now);
            lock (_gate) _shots[index] = shot;
            await File.WriteAllBytesAsync(Path.Combine(Folder, $"{index}.jpg"), jpeg);
            await File.WriteAllBytesAsync(Path.Combine(Folder, $"{index}-thumb.jpg"), shot.Thumb);
            return shot;
        }
        catch (Exception) { return null; }
    }

    private void LoadSaved(int index)
    {
        try
        {
            var full = Path.Combine(Folder, $"{index}.jpg");
            var thumb = Path.Combine(Folder, $"{index}-thumb.jpg");
            if (File.Exists(full) && File.Exists(thumb))
                _shots[index] = new Shot(File.ReadAllBytes(full), File.ReadAllBytes(thumb), File.GetLastWriteTime(full));
        }
        catch (IOException) { }
    }

    private static async Task<byte[]> ThumbnailAsync(byte[] jpeg, uint width)
    {
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(jpeg.AsBuffer());
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        if (decoder.PixelWidth <= width) return jpeg;
        var transform = new BitmapTransform
        {
            ScaledWidth = width,
            ScaledHeight = (uint)Math.Max(1, decoder.PixelHeight * width / decoder.PixelWidth),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var pixels = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        using var output = new InMemoryRandomAccessStream();
        var quality = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.75, Windows.Foundation.PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, quality);
        encoder.SetSoftwareBitmap(pixels);
        await encoder.FlushAsync();
        var bytes = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    // ---- Live video ----

    /// <summary>
    /// Streams the camera's live video (FLV) to <paramref name="response"/> until the viewer leaves or the time
    /// limit passes. <paramref name="hd"/> picks the main stream instead of the smaller sub stream.
    /// </summary>
    public async Task StreamLiveAsync(int index, bool hd, HttpResponse response, CancellationToken viewerGone)
    {
        var cam = _cameras[index];
        var limit = IsBattery(index) ? TimeSpan.FromMinutes(10) : TimeSpan.FromMinutes(30);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(viewerGone);
        cts.CancelAfter(limit);
        var url = new Uri(cam.GetApiBaseUri(),
            $"flv?port=1935&app=bcs&stream=channel{cam.Channel}_{(hd ? "main" : "sub")}.bcs" +
            $"&user={Uri.EscapeDataString(cam.Username)}&password={Uri.EscapeDataString(cam.Password)}");
        using var upstream = await _video.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token); // never log this URL
        if (!upstream.IsSuccessStatusCode)
        {
            response.StatusCode = 502;
            await response.WriteAsJsonAsync(new { error = $"The camera didn't start its video (HTTP {(int)upstream.StatusCode})." }, CancellationToken.None);
            return;
        }
        response.ContentType = "video/x-flv";
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Accel-Buffering"] = "no";
        await using var source = await upstream.Content.ReadAsStreamAsync(cts.Token);
        var buffer = new byte[64 * 1024];
        try
        {
            // The hub's FLV header claims neither audio nor video (flags byte 0), though the stream carries both
            // (H.264 and AAC). Players that trust the header (the phone's ExoPlayer) then set up no tracks and wait
            // forever, so set the flags right: byte 4 = 0x05 (audio + video).
            var head = 0;
            while (head < 9)
            {
                var r = await source.ReadAsync(buffer.AsMemory(head, 9 - head), cts.Token);
                if (r == 0) return;
                head += r;
            }
            if (buffer[0] == 'F' && buffer[1] == 'L' && buffer[2] == 'V') buffer[4] |= 0x05;
            await response.Body.WriteAsync(buffer.AsMemory(0, head), cts.Token);

            int n;
            while ((n = await source.ReadAsync(buffer, cts.Token)) > 0)
            {
                await response.Body.WriteAsync(buffer.AsMemory(0, n), cts.Token);
                await response.Body.FlushAsync(cts.Token);
            }
        }
        catch (OperationCanceledException) { /* viewer left, or the time limit */ }
        catch (IOException) { /* viewer's connection dropped */ }
    }
}
