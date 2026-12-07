using System.Runtime.InteropServices.WindowsRuntime;
using SideCarMonitor.Models;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace SideCarMonitor.Services;

/// <summary>
/// Writes a short description of a camera event picture, one sentence per person, animal and vehicle
/// ("Man in a grey hoodie carrying a package toward the front door. White SUV parked at the curb."), using
/// <see cref="Vision"/> (model-router). The decision model's labels (<see cref="EventJudge"/>) still decide what's
/// worth a look; this only adds words. Every camera event picture is described; when nobody is in it the line is a short
/// "Nothing visible — branches moving in the wind." style note. One call at a time, 30 s timeout; a failure just leaves no description.
/// Turned off with assistant.describeMotion.
/// </summary>
public sealed class EventDescriber(Vision vision)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FailureReportEvery = TimeSpan.FromMinutes(30);
    private const uint MaxSide = 1280;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _lastFailureReport = DateTime.MinValue;

    /// <summary>Only animals, on a camera that watches pets (the dogs in the dog yard): one short sentence is enough.</summary>
    public static bool BriefOnly(EventVerdict? verdict, DetectionKind kinds, string? watches)
    {
        if (!SideCarTasks.ActivityRules.AnimalsExpected(watches)) return false;
        if ((kinds & (DetectionKind.Person | DetectionKind.Vehicle)) != 0) return false;
        return verdict is null || verdict.Reasons.All(r => r == SideCarTasks.ActivityRules.AnimalReason);
    }

    /// <summary>Most motion events show nobody (wind, shadows, light): a short "Nothing visible — ..." line then.</summary>
    private const string NothingVisible =
        "If no person, animal or vehicle is visible, answer with one short sentence starting \"Nothing visible\": " +
        "if something in the scene seems to have moved or changed, add a brief note of what " +
        "(e.g. \"Nothing visible — branches moving in the wind.\", \"Nothing visible — shadows shifting across the patio.\", " +
        "\"Nothing visible — headlights sweeping the wall.\"), otherwise just \"Nothing visible.\" Keep it under 12 words.";

    /// <summary>The household's own vehicles (settings: assistant.ourVehicles); parked ones aren't mentioned.</summary>
    public string? OurVehicles { get; set; }

    /// <summary>The prompt line about the household's own cars, or "" when none are set.</summary>
    public static string OurVehiclesNote(string? ourVehicles) =>
        string.IsNullOrWhiteSpace(ourVehicles) ? "" :
        $"Our own vehicles are {ourVehicles.Trim().TrimEnd('.')}. When one of them is just parked with nobody at it, don't mention it at all " +
        "and treat it as not visible; mention it only if someone is at, in, touching or looking into it, or it's arriving or leaving. ";

    public static string Prompt(string cameraName, string? watches, bool brief, string? ourVehicles = null) =>
        $"This is a still from the home security camera \"{cameraName}\"" +
        (string.IsNullOrWhiteSpace(watches) ? "" : $", which watches {watches}") +
        ", taken when it detected activity. " + OurVehiclesNote(ourVehicles) +
        (brief
            ? "In one short sentence, say what animals are visible and what they're doing (type and colour). " +
              "If a person or vehicle is also visible, mention it in the same sentence. " + NothingVisible
            : "Describe each person, animal and vehicle you can see, one sentence per subject, at most 3 sentences, most important first. " +
              "Give distinguishing details: for people, clothing and colours, what they're carrying, and what they're doing or which way " +
              "they're heading (e.g. toward the front door, along the driveway); for vehicles, colour and type and whether parked, " +
              "arriving or leaving; for animals, type and colour. " + NothingVisible) +
        " Don't guess who anyone is, don't speculate about intent, no preamble, no lists or markdown: just the sentences.";

    /// <summary>The description, or null when it failed or timed out (reported as a System event at most every 30 min).</summary>
    public async Task<string?> DescribeAsync(byte[] jpeg, string cameraName, string? watches, bool brief, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            var small = await ShrinkAsync(jpeg);
            var text = await vision.PromptAsync(small, "image/jpeg", Prompt(cameraName, watches, brief, OurVehicles), cts.Token);
            text = text.Replace("\r", "").Replace("\n", " ").Trim();
            return text.Length == 0 ? null : text.Length > 600 ? text[..600].TrimEnd() + "…" : text;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[describe] failed: {ex.Message}");
            if (DateTime.Now - _lastFailureReport > FailureReportEvery)
            {
                _lastFailureReport = DateTime.Now;
                var why = ex is OperationCanceledException ? "Timed out" : ex.Message;
                SystemEvents.Report("Camera picture descriptions unavailable", why.Length > 160 ? why[..160] : why);
            }
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Scales the picture so its long side is at most 1280 px (JPEG 80%) to keep the vision call small.</summary>
    private static async Task<byte[]> ShrinkAsync(byte[] jpeg)
    {
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(jpeg.AsBuffer());
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        uint w = decoder.PixelWidth, h = decoder.PixelHeight;
        if (Math.Max(w, h) <= MaxSide) return jpeg;
        var scale = (double)MaxSide / Math.Max(w, h);
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(1, Math.Round(w * scale)),
            ScaledHeight = (uint)Math.Max(1, Math.Round(h * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var pixels = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        using var output = new InMemoryRandomAccessStream();
        var quality = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.8, Windows.Foundation.PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, quality);
        encoder.SetSoftwareBitmap(pixels);
        await encoder.FlushAsync();
        var bytes = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }
}
