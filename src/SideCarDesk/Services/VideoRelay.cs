using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace SideCarDesk.Services;

/// <summary>
/// A tiny HTTP server on 127.0.0.1 that lets the WebView2 video page play a kiosk camera's live stream: the page
/// (<c>Assets/camera-live.html</c> with mpegts.js) and the stream are served from the same local address, and the
/// stream itself comes from the kiosk over the app's pinned, authenticated connection (<see cref="KioskClient"/>),
/// so neither the pairing key nor the kiosk certificate reaches the browser. Paths start with a random token, so
/// other programs on this PC can't use it. A stream ends when the page stops reading (or the kiosk ends it).
/// </summary>
public sealed class VideoRelay : IDisposable
{
    private readonly KioskClient _client;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly string _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    public VideoRelay(KioskClient client)
    {
        _client = client;
        _listener.Start();
        _ = Task.Run(AcceptLoopAsync);
    }

    /// <summary>The page that plays camera <paramref name="index"/> live.</summary>
    public string PageUrl(int index, bool hd, bool battery) =>
        $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/{_token}/camera-live.html" +
        $"?src={Uri.EscapeDataString($"live/{index}{(hd ? "?hd=1" : "")}")}&waking={(battery ? 1 : 0)}";

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch (Exception) { return; }
            _ = Task.Run(() => ServeAsync(tcp));
        }
    }

    private async Task ServeAsync(TcpClient tcp)
    {
        using var _ = tcp;
        var net = tcp.GetStream();
        try
        {
            // Just the request line; headers are read and ignored.
            var head = await ReadHeadAsync(net);
            var parts = head.Split(' ');
            if (parts.Length < 2 || parts[0] != "GET") { await RespondAsync(net, 405, "text/plain", "GET only"u8.ToArray()); return; }
            var target = parts[1];
            var prefix = $"/{_token}/";
            if (!target.StartsWith(prefix)) { await RespondAsync(net, 404, "text/plain", "Not found"u8.ToArray()); return; }
            var rest = target[prefix.Length..];
            var path = rest.Split('?')[0];
            if (path is "camera-live.html" or "mpegts.js")
            {
                var file = Path.Combine(AppContext.BaseDirectory, "Assets", path);
                await RespondAsync(net, 200, path.EndsWith(".js") ? "text/javascript" : "text/html; charset=utf-8", await File.ReadAllBytesAsync(file));
                return;
            }
            if (path.StartsWith("live/") && int.TryParse(path[5..], out var index))
            {
                var hd = rest.Contains("hd=1");
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                using var kiosk = await _client.OpenStreamAsync($"/api/cameras/{index}/live{(hd ? "?hd=1" : "")}", cts.Token);
                if (!kiosk.IsSuccessStatusCode) { await RespondAsync(net, 502, "text/plain", "The camera's video couldn't be started."u8.ToArray()); return; }
                await net.WriteAsync(Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Type: video/x-flv\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"), cts.Token);
                await using var video = await kiosk.Content.ReadAsStreamAsync(cts.Token);
                await video.CopyToAsync(net, 64 * 1024, cts.Token); // ends when the page closes the connection
                return;
            }
            await RespondAsync(net, 404, "text/plain", "Not found"u8.ToArray());
        }
        catch (Exception) { /* the page went away, or the kiosk is out of reach */ }
    }

    private static async Task<string> ReadHeadAsync(NetworkStream net)
    {
        var buf = new byte[8192];
        var sb = new StringBuilder();
        while (sb.Length < 16384)
        {
            var n = await net.ReadAsync(buf);
            if (n == 0) break;
            sb.Append(Encoding.ASCII.GetString(buf, 0, n));
            if (sb.ToString().Contains("\r\n\r\n")) break;
        }
        var text = sb.ToString();
        var end = text.IndexOf("\r\n", StringComparison.Ordinal);
        return end < 0 ? text : text[..end];
    }

    private static async Task RespondAsync(NetworkStream net, int status, string type, byte[] body)
    {
        var reason = status switch { 200 => "OK", 404 => "Not Found", 405 => "Method Not Allowed", _ => "Bad Gateway" };
        await net.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"));
        await net.WriteAsync(body);
    }
}
