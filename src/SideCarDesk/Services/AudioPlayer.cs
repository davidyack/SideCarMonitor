using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace SideCarDesk.Services;

/// <summary>
/// Plays briefings, mail digests and spoken replies (WAV from the kiosk). Remembers where each briefing was
/// left (by key, in %LOCALAPPDATA%\SideCarDesk\playback.json) and resumes there, like the phone and kiosk.
/// Optional topic marks (seconds) let Next/Previous jump between topics.
/// </summary>
public sealed class AudioPlayer : IDisposable
{
    private static readonly string MemoryPath = Path.Combine(PairingStore.Folder, "playback.json");
    private readonly MediaPlayer _player = new() { AudioCategory = MediaPlayerAudioCategory.Speech };
    private readonly Dictionary<string, double> _memory;
    private DateTime _lastSave;

    /// <summary>Fires (on a background thread) when what's playing, play/pause, or the position changes.</summary>
    public event Action? Changed;

    public string? Key { get; private set; }
    public string Title { get; private set; } = "";
    public bool Loading { get; private set; }
    public IReadOnlyList<double> Marks { get; private set; } = [];

    /// <summary>An extra button for what's playing (e.g. Tag), or null.</summary>
    public (string Label, Func<double, Task> Run)? Extra { get; private set; }

    public bool IsPlaying => _player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing;
    public double Position => _player.PlaybackSession.Position.TotalSeconds;
    public double Duration => _player.PlaybackSession.NaturalDuration.TotalSeconds;

    public AudioPlayer()
    {
        try { _memory = File.Exists(MemoryPath) ? JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(MemoryPath)) ?? [] : []; }
        catch (JsonException) { _memory = []; }
        _player.PlaybackSession.PlaybackStateChanged += (_, _) => { Remember(); Changed?.Invoke(); };
        _player.PlaybackSession.PositionChanged += (_, _) =>
        {
            if (DateTime.Now - _lastSave > TimeSpan.FromSeconds(5)) Remember();
            Changed?.Invoke();
        };
        _player.MediaEnded += (_, _) =>
        {
            if (Key is { } k) { lock (_memory) _memory.Remove(k); SaveMemory(); }
            Changed?.Invoke();
        };
    }

    /// <summary>Where a briefing was left, in seconds (0 if not started or finished).</summary>
    public double SavedPosition(string key) { lock (_memory) return _memory.GetValueOrDefault(key); }

    /// <summary>
    /// Loads and plays. <paramref name="key"/> names the episode for resume (null = don't remember, e.g. spoken replies).
    /// The same key while already loaded just toggles play/pause.
    /// </summary>
    public async Task PlayAsync(string? key, string title, Func<Task<byte[]>> load, IReadOnlyList<double>? marks = null,
        (string Label, Func<double, Task> Run)? extra = null)
    {
        if (key is not null && key == Key && _player.Source is not null) { Toggle(); return; }
        Remember();
        _player.Pause();
        Key = key;
        Title = title;
        Marks = marks ?? [];
        Extra = extra;
        Loading = true;
        Changed?.Invoke();
        try
        {
            var bytes = await load();
            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            _player.Source = MediaSource.CreateFromStream(stream, "audio/wav");
            var start = key is null ? 0 : SavedPosition(key);
            if (start > 1) _player.PlaybackSession.Position = TimeSpan.FromSeconds(start);
            _player.Play();
        }
        finally
        {
            Loading = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Plays without remembering and waits until it ends (spoken chat replies).</summary>
    public async Task SpeakAsync(byte[] wav, CancellationToken ct = default)
    {
        var done = new TaskCompletionSource();
        void Ended(MediaPlayer p, object o) => done.TrySetResult();
        _player.MediaEnded += Ended;
        try
        {
            await PlayAsync(null, "SideCar", () => Task.FromResult(wav));
            using (ct.Register(() => { _player.Pause(); done.TrySetResult(); }))
                await done.Task;
        }
        finally
        {
            _player.MediaEnded -= Ended;
            if (Key is null) Stop(); // a spoken reply doesn't stay in the player bar
        }
    }

    public void Toggle()
    {
        if (_player.Source is null) return;
        if (IsPlaying) _player.Pause(); else _player.Play();
    }

    public void Pause() { if (IsPlaying) _player.Pause(); }

    public void Seek(double seconds) =>
        _player.PlaybackSession.Position = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, Math.Max(0, Duration - 0.5)));

    public void Skip(double delta) => Seek(Position + delta);

    /// <summary>Next topic (or previous with -1), using the marks.</summary>
    public void Topic(int direction)
    {
        if (Marks.Count == 0) { Skip(direction * 30); return; }
        var pos = Position;
        var target = direction > 0
            ? Marks.Where(m => m > pos + 1).DefaultIfEmpty(Duration).First()
            : Marks.Where(m => m < pos - 3).DefaultIfEmpty(0).Last();
        Seek(target);
    }

    public void Stop()
    {
        Remember();
        _player.Pause();
        _player.Source = null;
        Key = null;
        Title = "";
        Extra = null;
        Changed?.Invoke();
    }

    private void Remember()
    {
        if (Key is null || _player.Source is null || Duration <= 0) return;
        var pos = Position;
        lock (_memory)
        {
            if (pos > 2 && pos < Duration - 2) _memory[Key] = pos; else _memory.Remove(Key);
        }
        SaveMemory();
    }

    private void SaveMemory()
    {
        _lastSave = DateTime.Now;
        try
        {
            Directory.CreateDirectory(PairingStore.Folder);
            lock (_memory) File.WriteAllText(MemoryPath, JsonSerializer.Serialize(_memory));
        }
        catch (IOException) { /* next save catches up */ }
    }

    public void Dispose()
    {
        Remember();
        _player.Dispose();
    }
}
