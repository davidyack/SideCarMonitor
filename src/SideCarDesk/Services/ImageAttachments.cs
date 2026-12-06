using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace SideCarDesk.Services;

/// <summary>A picture waiting to go with a chat message or share action: the downscaled JPEG on disk and its bytes.</summary>
public sealed record PendingImage(string File, byte[] Jpeg);

/// <summary>
/// Pictures for the chat: every picture added (pasted, dropped, picked) is downscaled right away to at most
/// 1600 px on the long side as an ~85% JPEG and kept in %LOCALAPPDATA%\SideCarDesk\attachments, so a message
/// queued while the kiosk is out of reach can still upload them later (the outbox refers to these files).
/// </summary>
public static class ImageAttachments
{
    public static string Folder { get; } = Path.Combine(PairingStore.Folder, "attachments");
    private const uint LongSide = 1600;
    private const long MaxInput = 60L * 1024 * 1024;
    private static readonly HttpClient Web = new() { Timeout = TimeSpan.FromSeconds(20) };

    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".heic"];

    public static bool IsImageFile(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    /// <summary>An http(s) address that points straight at a picture (e.g. an image dragged out of a browser).</summary>
    public static bool IsImageUrl(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && IsImageFile(u.AbsolutePath);

    public static async Task<PendingImage> FromFileAsync(string path)
    {
        if (new FileInfo(path).Length > MaxInput) throw new InvalidOperationException($"{Path.GetFileName(path)} is too big.");
        using var s = await FileRandomAccessStream.OpenAsync(path, FileAccessMode.Read);
        return await FromStreamAsync(s);
    }

    public static async Task<PendingImage> FromBytesAsync(byte[] bytes)
    {
        using var s = new InMemoryRandomAccessStream();
        await s.WriteAsync(bytes.AsBuffer());
        s.Seek(0);
        return await FromStreamAsync(s);
    }

    /// <summary>Downloads a picture from the web (a browser image dropped on the chat). 15 MB at most.</summary>
    public static async Task<PendingImage> FromUrlAsync(string url)
    {
        using var r = await Web.GetAsync(url.Trim(), HttpCompletionOption.ResponseHeadersRead);
        r.EnsureSuccessStatusCode();
        if (r.Content.Headers.ContentLength > 15 * 1024 * 1024) throw new InvalidOperationException("That picture is too big.");
        if (r.Content.Headers.ContentType?.MediaType is { } type && !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("That link isn't a picture.");
        return await FromBytesAsync(await r.Content.ReadAsByteArrayAsync());
    }

    public static async Task<PendingImage> FromStreamAsync(IRandomAccessStream input)
    {
        BitmapDecoder decoder;
        try { decoder = await BitmapDecoder.CreateAsync(input); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException("Windows can't read that picture (WebP and HEIC need their Store image extensions).");
        }

        // Scale on the stored size (the scale is the same both ways, so EXIF rotation after it is fine).
        var w = decoder.PixelWidth;
        var h = decoder.PixelHeight;
        var scale = Math.Min(1.0, (double)LongSide / Math.Max(w, h));
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)Math.Round(w * scale)),
            ScaledHeight = Math.Max(1, (uint)Math.Round(h * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var decoded = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);

        // JPEG has no transparency: put see-through parts (PNG screenshots, logos) on white instead of black.
        var pw = decoded.PixelWidth;
        var ph = decoded.PixelHeight;
        var buffer = new Windows.Storage.Streams.Buffer((uint)(pw * ph * 4));
        decoded.CopyToBuffer(buffer);
        var px = buffer.ToArray();
        for (var i = 0; i < px.Length; i += 4)
        {
            var add = 255 - px[i + 3];
            if (add == 0) continue;
            px[i] = (byte)Math.Min(255, px[i] + add);
            px[i + 1] = (byte)Math.Min(255, px[i + 1] + add);
            px[i + 2] = (byte)Math.Min(255, px[i + 2] + add);
            px[i + 3] = 255;
        }
        using var flat = SoftwareBitmap.CreateCopyFromBuffer(px.AsBuffer(), BitmapPixelFormat.Bgra8, pw, ph, BitmapAlphaMode.Ignore);

        using var output = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.85, PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetSoftwareBitmap(flat);
        await encoder.FlushAsync();

        var jpeg = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(jpeg.AsBuffer(), (uint)jpeg.Length, InputStreamOptions.None);

        Directory.CreateDirectory(Folder);
        var file = Path.Combine(Folder, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..12]}.jpg");
        await File.WriteAllBytesAsync(file, jpeg);
        return new PendingImage(file, jpeg);
    }

    /// <summary>Removes pictures once they're sent (or dropped from the message).</summary>
    public static void Delete(IEnumerable<string>? files)
    {
        foreach (var f in files ?? [])
        {
            try { if (f.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)) File.Delete(f); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>At start: clears pictures left over from earlier runs that no queued message still needs.</summary>
    public static void Cleanup(IEnumerable<string> keep)
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            var needed = new HashSet<string>(keep, StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.EnumerateFiles(Folder))
                if (!needed.Contains(f) && File.GetLastWriteTime(f) < DateTime.Now.AddHours(-12)) Delete([f]);
        }
        catch (IOException) { }
    }
}
