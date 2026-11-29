using System.Runtime.InteropServices;
using Windows.Media.Audio;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Media.Render;
using WinRT;

namespace SideCarDesk.Services;

/// <summary>
/// Records from the default microphone until a pause, like the phone and kiosk: it keeps going through short
/// pauses and stops after <c>endSilence</c> seconds of quiet once you've spoken (or when cancelled, or at the
/// maximum). Returns 16 kHz, 16-bit mono PCM WAV for the kiosk's /api/listen, or null if nobody spoke.
/// </summary>
public static class MicRecorder
{
    [ComImport, Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private unsafe interface IMemoryBufferByteAccess
    {
        void GetBuffer(out byte* buffer, out uint capacity);
    }

    private const double SpeechLevel = 0.02; // RMS of float samples that counts as speaking

    /// <param name="level">Called (on an audio thread) with the input level 0..1, for a meter.</param>
    /// <param name="waitForSpeech">Give up if nobody speaks this long (follow-ups use the 8 s follow-up window).</param>
    public static async Task<byte[]?> RecordAsync(Action<double>? level, CancellationToken stop,
        double endSilence = 2.5, double waitForSpeech = 10, double maxSeconds = 90)
    {
        var settings = new AudioGraphSettings(AudioRenderCategory.Speech);
        var created = await AudioGraph.CreateAsync(settings);
        if (created.Status != AudioGraphCreationStatus.Success) throw new InvalidOperationException($"Can't open audio ({created.Status}).");
        using var graph = created.Graph;
        var input = await graph.CreateDeviceInputNodeAsync(MediaCategory.Speech);
        if (input.Status != AudioDeviceNodeCreationStatus.Success)
            throw new InvalidOperationException(input.Status == AudioDeviceNodeCreationStatus.AccessDenied
                ? "Microphone access is off for desktop apps (Windows Settings → Privacy → Microphone)."
                : $"No microphone ({input.Status}).");
        var output = graph.CreateFrameOutputNode();
        input.DeviceInputNode.AddOutgoingConnection(output);

        var rate = (int)graph.EncodingProperties.SampleRate;
        var channels = (int)graph.EncodingProperties.ChannelCount;
        var samples = new List<float>(rate * 30);
        var done = new TaskCompletionSource();
        double heard = 0, quiet = 0, total = 0;
        var spoke = false;

        graph.QuantumStarted += (g, _) =>
        {
            using var frame = output.GetFrame();
            using var buffer = frame.LockBuffer(Windows.Media.AudioBufferAccessMode.Read);
            using var reference = buffer.CreateReference();
            var mono = ReadMono(reference, channels);
            if (mono.Length == 0) return;
            samples.AddRange(mono);
            var rms = Math.Sqrt(mono.Average(s => (double)s * s));
            level?.Invoke(Math.Min(1, rms * 8));
            var seconds = (double)mono.Length / rate;
            total += seconds;
            if (rms >= SpeechLevel) { heard += seconds; quiet = 0; if (heard > 0.25) spoke = true; }
            else quiet += seconds;
            if ((spoke && quiet >= endSilence) || (!spoke && total >= waitForSpeech) || total >= maxSeconds) done.TrySetResult();
        };

        using (stop.Register(() => done.TrySetResult()))
        {
            graph.Start();
            await done.Task;
            graph.Stop();
        }
        if (!spoke && !stop.IsCancellationRequested) return null;
        if (samples.Count < rate / 2) return null;
        return Wav(Resample(samples, rate, 16000), 16000);
    }

    private static unsafe float[] ReadMono(Windows.Foundation.IMemoryBufferReference reference, int channels)
    {
        reference.As<IMemoryBufferByteAccess>().GetBuffer(out var data, out var capacity);
        var floats = (float*)data;
        var count = (int)(capacity / sizeof(float)) / Math.Max(1, channels);
        var mono = new float[count];
        for (var i = 0; i < count; i++)
        {
            float sum = 0;
            for (var c = 0; c < channels; c++) sum += floats[i * channels + c];
            mono[i] = sum / channels;
        }
        return mono;
    }

    private static float[] Resample(List<float> input, int from, int to)
    {
        if (from == to) return input.ToArray();
        var outLength = (int)((long)input.Count * to / from);
        var result = new float[outLength];
        var step = (double)from / to;
        for (var i = 0; i < outLength; i++)
        {
            var pos = i * step;
            var j = (int)pos;
            var frac = pos - j;
            var a = input[Math.Min(j, input.Count - 1)];
            var b = input[Math.Min(j + 1, input.Count - 1)];
            result[i] = (float)(a + (b - a) * frac);
        }
        return result;
    }

    private static byte[] Wav(float[] samples, int rate)
    {
        using var ms = new MemoryStream(44 + samples.Length * 2);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + samples.Length * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(samples.Length * 2);
        foreach (var s in samples) w.Write((short)Math.Clamp(s * 32767f, short.MinValue, short.MaxValue));
        w.Flush();
        return ms.ToArray();
    }
}
