using System.Diagnostics;
using SideCarMonitor.Models;

namespace SideCarMonitor.Services;

/// <summary>
/// The local model for chats switched to Local. In "managed" mode the kiosk runs llama.cpp's llama-server
/// (%LOCALAPPDATA%\SideCarMonitor\llm\llama-*\llama-server.exe, no install) on 127.0.0.1 with the model in
/// llm\models, starts it when a Local chat needs it, and stops it after <see cref="LocalLlmSettings.IdleMinutes"/>
/// without use so the GPU memory comes back. In "external" mode it only checks a server you run (LM Studio, Ollama).
/// The sandboxed agent reaches it through <see cref="AllowlistProxy"/> as http://sidecar-llm/v1 (see <see cref="ProxyHost"/>).
/// </summary>
public sealed class LocalLlm : IDisposable
{
    /// <summary>The name the agent uses for the local server; the allowlist proxy forwards it to <see cref="Upstream"/>.</summary>
    public const string ProxyHost = "sidecar-llm";

    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "llm");

    private readonly LocalLlmSettings _settings;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Timer _idle;
    private Process? _process;
    private DateTime _lastUse = DateTime.MinValue;

    public LocalLlm(LocalLlmSettings settings)
    {
        _settings = settings;
        _idle = new Timer(_ => StopIfIdle(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public bool Managed => string.Equals(_settings.Mode, "managed", StringComparison.OrdinalIgnoreCase);
    public bool External => string.Equals(_settings.Mode, "external", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(_settings.Url);

    /// <summary>Whether a Local option exists at all (managed with a server and model present, or an external URL).</summary>
    public bool Available => External || (Managed && ServerExe() is not null && ModelFile() is not null);

    public int ContextTokens => _settings.ContextTokens;

    /// <summary>The OpenAI-compatible base URL on this PC (for the kiosk itself and the unsandboxed agent).</summary>
    public string? BaseUrl => External ? _settings.Url!.TrimEnd('/') + "/" : Available ? $"http://127.0.0.1:{_settings.Port}/v1/" : null;

    /// <summary>host:port the proxy forwards <see cref="ProxyHost"/> to.</summary>
    public (string Host, int Port)? Upstream =>
        BaseUrl is { } u && Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.IsLoopback ? (uri.Host, uri.Port) : null;

    /// <summary>A short line for the chat header: what Local is, or why it's unavailable.</summary>
    public string Describe() =>
        External ? "your local server" :
        !Managed ? "off" :
        ServerExe() is null ? "llama.cpp isn't installed" :
        ModelFile() is not { } m ? "no model downloaded" :
        Path.GetFileNameWithoutExtension(m).Split("-000")[0];

    public bool Running => _process is { HasExited: false };

    /// <summary>Makes sure the server is up and has loaded the model (first start takes a while). Returns an error or null.</summary>
    public async Task<string?> EnsureReadyAsync(CancellationToken ct)
    {
        _lastUse = DateTime.Now;
        if (!Available) return $"Local isn't available: {Describe()}.";
        if (await HealthyAsync(ct)) return null;
        if (External) return "Your local model server isn't answering.";

        await _gate.WaitAsync(ct);
        try
        {
            if (await HealthyAsync(ct)) return null;
            if (!Running) Start();
            // Loading ~35 GB from disk the first time can take a minute or two.
            var until = DateTime.Now.AddMinutes(4);
            while (DateTime.Now < until)
            {
                ct.ThrowIfCancellationRequested();
                if (!Running) return "The local model stopped while loading (see System events).";
                if (await HealthyAsync(ct)) { SystemEvents.Report("Local model started", Describe()); return null; }
                await Task.Delay(1000, ct);
            }
            return "The local model is taking too long to load.";
        }
        finally { _gate.Release(); }
    }

    /// <summary>Notes a use (a Local reply), so the idle timer starts over.</summary>
    public void Touch() => _lastUse = DateTime.Now;

    private async Task<bool> HealthyAsync(CancellationToken ct)
    {
        if (BaseUrl is not { } u) return false;
        try
        {
            // llama-server: /health is 200 once the model is loaded (503 while loading). Others: /v1/models.
            var root = new Uri(new Uri(u), "/");
            using var r = await _http.GetAsync(new Uri(root, External ? new Uri(u).AbsolutePath.TrimEnd('/') + "/models" : "health"), ct);
            return r.IsSuccessStatusCode;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return false; }
    }

    private void Start()
    {
        var exe = ServerExe()!;
        var model = ModelFile()!;
        var args = $"-m \"{model}\" --host 127.0.0.1 --port {_settings.Port} -c {_settings.ContextTokens} --jinja " +
                   $"--no-webui --parallel 1 {_settings.ExtraArgs}";
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var tail = new Queue<string>();
        void Keep(string? line)
        {
            if (line is null) return;
            lock (tail) { tail.Enqueue(line); while (tail.Count > 20) tail.Dequeue(); }
        }
        p.OutputDataReceived += (_, e) => Keep(e.Data);
        p.ErrorDataReceived += (_, e) => Keep(e.Data);
        p.Exited += (_, _) =>
        {
            if (_stopping) return;
            string last;
            lock (tail) last = string.Join(" | ", tail.TakeLast(3));
            SystemEvents.Report("Local model stopped unexpectedly", $"exit {p.ExitCode}: {last}", alert: true, dedupe: TimeSpan.FromMinutes(10));
        };
        _stopping = false;
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        _process = p;
    }

    private volatile bool _stopping;

    private void StopIfIdle()
    {
        if (Running && DateTime.Now - _lastUse > TimeSpan.FromMinutes(Math.Max(1, _settings.IdleMinutes)))
        {
            Stop();
            SystemEvents.Report("Local model stopped", $"idle {_settings.IdleMinutes} min; GPU memory freed");
        }
    }

    public void Stop()
    {
        _stopping = true;
        try { if (Running) _process!.Kill(entireProcessTree: true); } catch (Exception) { }
        _process = null;
    }

    private string? ServerExe()
    {
        if (!string.IsNullOrWhiteSpace(_settings.ServerFolder))
        {
            var exe = Path.Combine(_settings.ServerFolder, "llama-server.exe");
            return File.Exists(exe) ? exe : null;
        }
        if (!Directory.Exists(Root)) return null;
        return Directory.GetDirectories(Root, "llama-*")
            .Select(d => Path.Combine(d, "llama-server.exe"))
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    private string? _modelCache;
    private DateTime _modelCheckedAt = DateTime.MinValue;

    // Checked at most every 30 s (it scans the folder and checks no part is still downloading).
    private string? ModelFile()
    {
        if (DateTime.Now - _modelCheckedAt < TimeSpan.FromSeconds(30)) return _modelCache;
        _modelCache = FindModelFile();
        _modelCheckedAt = DateTime.Now;
        return _modelCache;
    }

    private string? FindModelFile()
    {
        if (!string.IsNullOrWhiteSpace(_settings.ModelPath)) return File.Exists(_settings.ModelPath) ? _settings.ModelPath : null;
        var models = Path.Combine(Root, "models");
        if (!Directory.Exists(models)) return null;
        // A split model is loaded from its first part, and only once every part has finished downloading.
        foreach (var f in Directory.GetFiles(models, "*.gguf", SearchOption.AllDirectories).Order())
        {
            var name = Path.GetFileName(f);
            if (name.StartsWith("mmproj", StringComparison.OrdinalIgnoreCase)) continue;
            var split = System.Text.RegularExpressions.Regex.Match(name, @"-(\d{5})-of-(\d{5})\.gguf$");
            if (!split.Success) return f;
            if (split.Groups[1].Value != "00001") continue;
            var parts = int.Parse(split.Groups[2].Value);
            var stem = name[..split.Index];
            var dir = Path.GetDirectoryName(f)!;
            if (Enumerable.Range(1, parts).All(i => File.Exists(Path.Combine(dir, $"{stem}-{i:00000}-of-{parts:00000}.gguf")))
                && !_downloading(dir)) return f;
        }
        return null;
    }

    // A part still being written (curl keeps it open) means the download isn't finished.
    private static bool _downloading(string dir)
    {
        foreach (var f in Directory.GetFiles(dir, "*.gguf"))
        {
            try { using var _ = File.Open(f, FileMode.Open, FileAccess.Read, FileShare.Read); }
            catch (IOException) { return true; }
        }
        return false;
    }

    public void Dispose()
    {
        _idle.Dispose();
        Stop();
        _http.Dispose();
    }
}
