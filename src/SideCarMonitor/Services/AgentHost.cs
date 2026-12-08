using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Microsoft.Mxc.Sdk.V1;
using Microsoft.UI.Dispatching;
using SideCarMonitor.Models;

namespace SideCarMonitor.Services;

/// <summary>
/// Runs SideCarAgent.exe and talks to it with JSON lines over stdin/stdout.
/// By default the agent runs in an MXC ProcessContainer sandbox:
///   - files: read/execute its own program folder and the .NET runtime; read/write only its state folder
///   - network: direct egress denied; the only route out is <see cref="AllowlistProxy"/>, which tunnels
///     to the Foundry host and nothing else
///   - UI: clipboard and input injection blocked (basic window-system init is allowed; the runtime needs it)
/// The kiosk owns the Entra login and hands the agent short-lived tokens; the agent never signs in.
/// </summary>
public sealed class AgentHost : IAsyncDisposable
{
    private static readonly string[] Scopes = ["https://cognitiveservices.azure.com/.default"];

    private readonly AssistantSettings _settings;
    private readonly TokenCredential _credential;
    private readonly DispatcherQueue _ui;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private AgentProcess? _process;
    private AllowlistProxy? _proxy;
    private Timer? _tokenTimer;
    private TaskCompletionSource? _ready;

    public event Action<string, string>? Delta;       // id, text chunk
    public event Action<string, string>? Message;     // id, final text
    public event Action<string>? Idle;                // id
    public event Action<string?, string>? Error;      // id (may be null), message
    public event Action<string, string>? ToolStarted; // chat id, tool name

    /// <summary>A tool call from the agent: name, JSON arguments, and the chat turn it belongs to.</summary>
    public sealed record ToolCall(string Name, JsonNode? Args, string Turn);

    /// <summary>
    /// Answers tool calls whose data lives in the kiosk (local weather, the to-do list). Called on the UI thread;
    /// return any JSON-serializable object. The turn id tells the kiosk who's asking (you, or a background review).
    /// </summary>
    public Func<ToolCall, Task<object?>>? ToolHandler { get; set; }

    /// <summary>
    /// Checked (on the UI thread) before <see cref="ToolHandler"/>: return a refusal object to answer the call with it
    /// instead, or null to let it through. Used by the position monitor to vet the follow-ups its turns book.
    /// </summary>
    public Func<ToolCall, object?>? ToolGuard { get; set; }

    /// <summary>A queued turn began running in the agent (raised on the reader thread, not the UI thread).</summary>
    public event Action<string>? TurnStarted;

    /// <summary>Raised on the UI thread when a turn finishes (any turn, including background reviews).</summary>
    public event Action<string>? TurnFinished;

    public bool IsRunning => _process is { Exited.IsCompleted: false };

    /// <summary>True when the running agent is inside the MXC sandbox.</summary>
    public bool IsSandboxed { get; private set; }

    /// <summary>The agent's only writable folder (state, memory, skills).</summary>
    public static string StateDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarAgent");

    /// <summary>The local model chats can switch to (null = Cloud only).</summary>
    public LocalLlm? Local { get; set; }

    /// <summary>Saved chats; every turn sent with a conversation id is recorded here.</summary>
    public ChatStore Chats { get; } = new();

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Conversation, bool Local)> _turnConversation = new();

    public AgentHost(AssistantSettings settings, TokenCredential credential, DispatcherQueue ui)
    {
        _settings = settings;
        _credential = credential;
        _ui = ui;
    }

    /// <summary>Starts the agent if needed and waits until it reports ready.</summary>
    public async Task EnsureStartedAsync(CancellationToken ct = default)
    {
        if (IsRunning && _ready is not null) { await _ready.Task.WaitAsync(ct); return; }

        var exe = ResolveAgentPath() ?? throw new FileNotFoundException(
            "SideCarAgent.exe not found. Build src/SideCarAgent or set assistant.agentPath in settings.");
        Directory.CreateDirectory(StateDirectory);

        _ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _process = _settings.Sandbox ? await StartSandboxedAsync(exe, ct) : StartUnsandboxed(exe);
        IsSandboxed = _settings.Sandbox;

        SystemEvents.Report(_settings.Sandbox ? "Agent started in its sandbox" : "Agent started WITHOUT the sandbox",
            _settings.Sandbox ? "MXC container: read-only program files, network only to Foundry" : "development mode: full permissions",
            alert: !_settings.Sandbox);
        _ = _process.Exited.ContinueWith(t =>
        {
            if (!_stopping) SystemEvents.Report("Agent stopped unexpectedly", $"exit code {t.Result}; it restarts on the next request", alert: true);
            _ready?.TrySetException(new InvalidOperationException($"The agent exited unexpectedly (code {t.Result})."));
            Post(() => Error?.Invoke(null, "The assistant stopped. It will restart on the next request."));
        }, TaskScheduler.Default);
        var started = _process;
        _ = Task.Run(async () =>
        {
            try { await ReadOutputAsync(started.Stdout); }
            catch (Exception ex) { Debug.WriteLine($"[agent] stdout read failed: {ex.Message}"); }
            await started.OnStdoutEndedAsync();
        });
        _ = Task.Run(() => DrainErrorsAsync(_process.Stderr));

        // Each send schedules the next one from the token's own expiry (see SendTokenAsync).
        _tokenTimer?.Dispose();
        _tokenTimer = new Timer(_ => _ = SendTokenAsync(CancellationToken.None), null, Timeout.Infinite, Timeout.Infinite);
        await SendTokenAsync(ct);

        await _ready.Task.WaitAsync(TimeSpan.FromSeconds(60), ct);
    }

    // ---- Launching --------------------------------------------------------------------

    private Dictionary<string, string> AgentEnvironment() => new()
    {
        ["SIDECAR_FOUNDRY_BASEURL"] = _settings.FoundryBaseUrl!,
        ["SIDECAR_MODEL"] = _settings.Model,
        ["SIDECAR_STATE_DIR"] = StateDirectory,
        ["SIDECAR_PYTHON"] = FindPython() ?? "",
        // Sandboxed, the agent reaches the local model only through the allowlist proxy, by this name.
        ["SIDECAR_LOCAL_BASEURL"] = Local is not { Available: true } l ? "" :
            _settings.Sandbox ? $"http://{LocalLlm.ProxyHost}/v1/" : l.BaseUrl ?? "",
        ["SIDECAR_LOCAL_CONTEXT"] = (Local?.ContextTokens ?? 65536).ToString(),
    };

    /// <summary>python.exe from PATH, so Python skills can run (the sandbox gets read-only access to its folder).</summary>
    private static string? FindPython() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.Combine(d.Trim(), "python.exe"))
            .FirstOrDefault(p => File.Exists(p) && !p.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase));

    private async Task<AgentProcess> StartSandboxedAsync(string exe, CancellationToken ct)
    {
        var support = MxcPlatform.GetPlatformSupport();
        if (!support.IsSupported || !support.AvailableMethods.Contains(ContainmentBackend.ProcessContainer))
            throw new InvalidOperationException(
                $"The MXC sandbox isn't available on this PC ({support.Reason ?? "ProcessContainer unsupported"}). " +
                "The assistant won't run unsandboxed unless assistant.sandbox is set to false.");

        var foundryHost = new Uri(_settings.FoundryBaseUrl!).Host;
        _proxy?.Dispose();
        _proxy = new AllowlistProxy([foundryHost]) { LocalTarget = () => Local?.Upstream };
        _proxy.Start();

        var env = AgentEnvironment();
        env["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        env["LOCALAPPDATA"] = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var request = new ContainerRequest($"\"{exe}\"")
        {
            WorkingDirectory = StateDirectory,
            InheritDefaultEnvironment = true,
            Environment = env,
            Filesystem = new FilesystemPolicy
            {
                ReadonlyPaths = [Path.GetDirectoryName(exe)!, DotnetRoot(), .. PythonFolder()],
                ReadwritePaths = [StateDirectory],
            },
            Network = new NetworkPolicy
            {
                Egress = new NetworkEgressPolicy { Default = NetworkAction.Deny },
                // Required by MXC for proxy mode; tested: the sandbox can reach the proxy port but not other loopback ports.
                Ingress = new NetworkIngressPolicy { Default = NetworkAction.Allow, HostLoopback = NetworkAction.Allow },
                RuntimeConfig = new NetworkRuntimeConfig { NetworkProxy = _proxy.Url },
            },
            Ui = new UiPolicy { Disable = false, Clipboard = ClipboardPolicy.None, AllowInputInjection = false },
            Containment = new Containment.ProcessContainer(),
        };

        var probe = MxcContainer.Probe(request);
        if (!string.IsNullOrEmpty(probe.Error))
            throw new InvalidOperationException($"The MXC sandbox rejected the agent's policy: {probe.Error}");

        var proc = await MxcContainer.SpawnAsync(request, new SpawnOptions(), ct);
        foreach (var w in proc.Warnings) Debug.WriteLine($"[mxc] {w}");
        // Note: MxcProcess.WaitAsync drains the output streams, so only call it after stdout has ended.
        return new AgentProcess(proc.StandardInput!, proc.StandardOutput!, proc.StandardError!,
            async () => (await proc.WaitAsync(CancellationToken.None)).ExitCode, proc.Kill, proc);
    }

    private AgentProcess StartUnsandboxed(string exe)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = StateDirectory,
        };
        foreach (var (k, v) in AgentEnvironment()) psi.Environment[k] = v;
        var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start SideCarAgent.");
        return new AgentProcess(p.StandardInput.BaseStream, p.StandardOutput.BaseStream, p.StandardError.BaseStream,
            async () => { await p.WaitForExitAsync(); return p.ExitCode; }, () => p.Kill(entireProcessTree: true), p);
    }

    private static string[] PythonFolder() =>
        FindPython() is { } py ? [Path.GetDirectoryName(py)!] : [];

    private static string DotnetRoot() =>
        Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root
            ? root
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");

    // ---- Protocol -----------------------------------------------------------------------

    /// <summary>
    /// Tells the agent the conversation is over (panel closed) so it can save episodic and semantic memory
    /// and clear its working memory. Does nothing if the agent isn't running.
    /// </summary>
    public Task EndConversationAsync(string? conversation = null) =>
        IsRunning ? WriteAsync(conversation is null ? new { type = "end_conversation" } : new { type = "end_conversation", conversation },
            CancellationToken.None) : Task.CompletedTask;

    /// <summary>Permanently deletes a saved chat: its file and the agent's session.</summary>
    public async Task<bool> DeleteConversationAsync(string conversation)
    {
        if (!ChatStore.IsValidId(conversation)) return false;
        var deleted = Chats.Delete(conversation);
        if (IsRunning) await WriteAsync(new { type = "delete_conversation", conversation }, CancellationToken.None);
        else if (Directory.Exists(Path.Combine(StateDirectory, "session-state", conversation)))
        {
            // Not running: remove the session folder ourselves (the SDK keeps each session in its own folder).
            try { Directory.Delete(Path.Combine(StateDirectory, "session-state", conversation), recursive: true); } catch (IOException) { }
        }
        return deleted;
    }

    /// <summary>Sends a chat message; replies arrive through the Delta/Message/Idle events with the returned id.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _turnText = new();

    /// <summary>How long an <see cref="AskAsync"/> turn may wait in the agent's queue (turns run one at a time) before
    /// the kiosk gives up on it; the turn's own <c>timeout</c> only starts once the agent reports it started.</summary>
    public static readonly TimeSpan MaxQueueWait = TimeSpan.FromMinutes(30);
    /// <summary>Extra time after a turn's own limit for the agent to report its abort before the kiosk cancels it.</summary>
    private static readonly TimeSpan AbortGrace = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Asks the agent something in the background (not from the user) and returns its final reply.
    /// The turn id starts with <paramref name="idPrefix"/> (e.g. "li-"), so tools treat it as a background turn:
    /// it can't control the home or change tasks.
    /// <paramref name="timeout"/> is the turn's own limit: it's sent to the agent (which aborts the turn at that point)
    /// and counted from when the agent starts the turn, not while it waits behind other turns (up to
    /// <see cref="MaxQueueWait"/>). When the kiosk gives up (queue wait, or no answer after the limit) it tells the agent
    /// to cancel the turn, so a timed-out turn never keeps running behind a retry. Timeouts throw
    /// <see cref="TimeoutException"/> (also when the agent itself aborted the turn); other failures
    /// <see cref="InvalidOperationException"/>.
    /// </summary>
    public async Task<string> AskAsync(string prompt, string idPrefix, TimeSpan timeout, bool fromUser = false, string? userText = null,
        string? conversation = null, List<string>? attachments = null, string? source = null)
    {
        var id = idPrefix + Guid.NewGuid().ToString("N")[..8];
        var last = "";
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnStarted(string i) { if (i == id) started.TrySetResult(); }
        void OnMessage(string i, string t) { if (i == id && !string.IsNullOrWhiteSpace(t)) last = t; }
        void OnIdle(string i) { if (i == id) done.TrySetResult(last); }
        void OnError(string? i, string m)
        {
            if (i != id) return;
            done.TrySetException(m.StartsWith("Timed out", StringComparison.Ordinal) ? new TimeoutException(m) : new InvalidOperationException(m));
        }
        TurnStarted += OnStarted; Message += OnMessage; Idle += OnIdle; Error += OnError;
        try
        {
            await SendChatAsync(prompt, CancellationToken.None, id, fromUser: fromUser, userText: userText, // userText: what you actually said, for the guards
                conversation: conversation, attachments: attachments, limit: timeout, source: source);
            var exited = _process?.Exited ?? Task.FromResult(-1);
            // 1) Wait in the agent's queue; this doesn't count against the turn's own time.
            var first = await Task.WhenAny(started.Task, done.Task, exited, Task.Delay(MaxQueueWait));
            if (!done.Task.IsCompleted)
            {
                if (first == exited) throw new InvalidOperationException("The assistant stopped.");
                if (!started.Task.IsCompleted)
                {
                    await CancelTurnAsync(id);
                    throw new TimeoutException($"The turn waited more than {MaxQueueWait.TotalMinutes:0} minutes for the assistant.");
                }
                // 2) Running: the agent aborts it at the limit and reports that; the grace covers the report.
                var second = await Task.WhenAny(done.Task, exited, Task.Delay(timeout + AbortGrace));
                if (!done.Task.IsCompleted)
                {
                    if (second == exited) throw new InvalidOperationException("The assistant stopped.");
                    await CancelTurnAsync(id);
                    throw new TimeoutException($"No answer within {timeout.TotalMinutes:0.#} minutes.");
                }
            }
            return (await done.Task).Trim();
        }
        finally
        {
            TurnStarted -= OnStarted; Message -= OnMessage; Idle -= OnIdle; Error -= OnError;
        }
    }

    /// <summary>Tells the agent to drop a turn: skipped if it hasn't started, aborted if it's running.</summary>
    public Task CancelTurnAsync(string id) =>
        IsRunning ? WriteAsync(new { type = "cancel", id }, CancellationToken.None) : Task.CompletedTask;

    /// <summary>
    /// Turn id prefixes of the background turns the kiosk starts itself (reviews, briefs, ideas, LinkedIn, X replies,
    /// mail, meeting prep, share analysis, LinkedIn post analysis, scheduled jobs, position monitor, stocks insights, retirement planner). Tools treat these as not the user.
    /// </summary>
    public static readonly string[] BackgroundPrefixes = ["review-", "brief-", "idea-", "li-", "xr-", "mail-", "prep-", "share-", "lp-", "sched-", "mon-", "ins-", "ret-", "scn-", "pitch-", "opt-"];

    public static bool IsBackgroundTurn(string turn) => BackgroundPrefixes.Any(p => turn.StartsWith(p, StringComparison.Ordinal));

    /// <summary>What the user said to start this turn, or null for background turns the kiosk started itself.</summary>
    public string? TurnText(string turn) => !IsBackgroundTurn(turn) && _turnText.TryGetValue(turn, out var t) ? t : null;

    /// <param name="fromUser">False for turns the kiosk starts itself (e.g. to-do reviews).</param>
    /// <param name="userText">What the user actually said, when <paramref name="text"/> carries more (e.g. what an attached
    /// picture shows); the guards (home, calendar, reminders) judge the turn by this.</param>
    /// <param name="conversation">A saved chat (<see cref="ChatStore"/> id): its own session, and the turn is recorded.</param>
    /// <param name="local">For a conversation: answer with the local model (started if needed; throws if it can't be).</param>
    /// <param name="limit">The turn's time limit in the agent, from when it starts (null = the agent's default for its kind).</param>
    /// <param name="source">For a new conversation: where it started ("car", "watch"), shown as a badge in History.</param>
    public async Task<string> SendChatAsync(string text, CancellationToken ct = default, string? id = null, bool fromUser = true, string? userText = null,
        string? conversation = null, bool local = false, List<string>? attachments = null, TimeSpan? limit = null, string? source = null)
    {
        if (conversation is not null && !ChatStore.IsValidId(conversation)) conversation = null;
        if (conversation is null) local = false;
        if (local)
        {
            if (Local is null) throw new InvalidOperationException("Local isn't set up on the kiosk.");
            if (await Local.EnsureReadyAsync(ct) is { } problem) throw new InvalidOperationException(problem);
        }
        await EnsureStartedAsync(ct);
        id ??= Guid.NewGuid().ToString("N")[..8];
        if (conversation is not null)
        {
            Chats.AddUser(conversation, userText ?? text, local, attachments, source);
            if (_turnConversation.Count > 200) _turnConversation.Clear();
            _turnConversation[id] = (conversation, local);
        }
        if (fromUser && !id.StartsWith("review-", StringComparison.Ordinal))
        {
            if (_turnText.Count > 200) _turnText.Clear();
            _turnText[id] = userText ?? text;
        }
        // background: the agent refuses memory / skill writes for turns the kiosk started itself (a prompt injection in
        // a filing or post mustn't persist into later sessions); it also checks the id prefix itself.
        var msg = new JsonObject { ["type"] = "chat", ["id"] = id, ["text"] = text };
        if (!fromUser || IsBackgroundTurn(id)) msg["background"] = true;
        if (limit is { } l && l > TimeSpan.Zero) msg["limitSeconds"] = (int)Math.Ceiling(l.TotalSeconds);
        if (conversation is not null) { msg["conversation"] = conversation; msg["model"] = local ? "local" : "cloud"; }
        await WriteAsync(msg, ct);
        return id;
    }

    private async Task SendTokenAsync(CancellationToken ct)
    {
        // The credential returns its cached token until ~5 minutes before expiry, so a fixed 30-minute timer could
        // hand the agent a token that dies before the next send (401s until then). Instead send again 4 minutes
        // before this one expires (inside that window, so a fresh token comes back), at most every 30 minutes.
        var next = TimeSpan.FromMinutes(1);
        try
        {
            var token = await _credential.GetTokenAsync(new TokenRequestContext(Scopes), ct);
            await WriteAsync(new { type = "token", value = token.Token }, ct);
            var left = token.ExpiresOn - DateTimeOffset.UtcNow - TimeSpan.FromMinutes(4);
            next = left < TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : left > TimeSpan.FromMinutes(30) ? TimeSpan.FromMinutes(30) : left;
            if (Interlocked.Exchange(ref _tokenFailing, 0) == 1 && Volatile.Read(ref _tokenRejected) == 0) ReportSignInRecovered();
        }
        catch (Exception ex)
        {
            Post(() => Error?.Invoke(null, $"Couldn't get an Azure sign-in token: {ex.Message}"));
            Interlocked.Exchange(ref _tokenFailing, 1);
            ReportSignInProblem(SignInReason(ex.Message));
        }
        try { _tokenTimer?.Change(next, Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
    }

    // Getting a token failed (az login broken) / Azure rejected the token in a turn (cleared by the next good turn).
    private int _tokenFailing, _tokenRejected;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _turnErrored = new();

    private static void ReportSignInRecovered() =>
        SystemEvents.Report("Azure sign-in working again", "The assistant signs in to Azure again; chat and background jobs run.");

    /// <summary>The agent's provider error for a rejected token ("Authentication failed with provider ... (HTTP 401)").</summary>
    public static bool IsAuthFailure(string error) =>
        error.Contains("Authentication failed", StringComparison.OrdinalIgnoreCase) || error.Contains("HTTP 401", StringComparison.Ordinal);

    /// <summary>The Azure error code (AADSTS…) and the first line, without tokens or URLs.</summary>
    private static string SignInReason(string message)
    {
        var code = System.Text.RegularExpressions.Regex.Match(message, @"AADSTS\d+[^.\r\n]*").Value;
        if (code.Length > 0) return code.Length > 160 ? code[..160] : code;
        var first = message.Split('\n')[0].Trim();
        return first.Length > 160 ? first[..160] : first;
    }

    /// <summary>
    /// A System alert (so CoWorkStream gets an incident card via WorkStreamPublisher and Activity shows it) saying the
    /// assistant can't sign in to Azure and how to fix it. Once per 6 hours; "working again" follows on the next good token.
    /// </summary>
    private void ReportSignInProblem(string reason)
    {
        SystemEvents.Report("Azure sign-in failed: SideCar's assistant can't run",
            $"{reason} Chat, briefs, calendar adds, mail summaries, insights and the position monitor fail until it's fixed. " +
            "Fix on the kiosk PC: run \"az login\" (if the Windows sign-in pop-up fails or is cancelled, first run " +
            "\"az config set core.enable_broker_on_windows=false\" so it signs in in the browser). No restart needed: " +
            "the kiosk retries every minute and picks up the new sign-in.",
            alert: true, dedupe: TimeSpan.FromHours(6));
        // Make sure the next token send happens soon, so a fixed login is picked up within a minute.
        try { _tokenTimer?.Change(TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
    }

    private async Task WriteAsync(object message, CancellationToken ct)
    {
        var p = _process;
        if (p is null || p.Exited.IsCompleted) return;
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + "\n");
        await _writeLock.WaitAsync(ct);
        try
        {
            await p.Stdin.WriteAsync(bytes, ct);
            await p.Stdin.FlushAsync(ct);
        }
        finally { _writeLock.Release(); }
    }

    private async Task ReadOutputAsync(Stream stdout)
    {
        using var reader = new StreamReader(stdout, Encoding.UTF8);
        while (await reader.ReadLineAsync() is { } line)
        {
            JsonNode? msg;
            try { msg = JsonNode.Parse(line); } catch (JsonException) { continue; }
            var id = (string?)msg?["id"] ?? "";
            var text = (string?)msg?["text"] ?? "";
            switch ((string?)msg?["type"])
            {
                case "ready": _ready?.TrySetResult(); break;
                case "started": TurnStarted?.Invoke(id); break;
                case "delta": Post(() => Delta?.Invoke(id, text)); break;
                case "message":
                    // Saved as "local/<name>" for Local replies, so apps can tag them whatever the model is called.
                    if (_turnConversation.TryGetValue(id, out var turn))
                        Chats.AddAssistant(turn.Conversation, text, turn.Local ? $"local/{(string?)msg?["model"]}" : (string?)msg?["model"]);
                    Post(() => Message?.Invoke(id, text));
                    break;
                case "idle":
                    if (_turnConversation.TryRemove(id, out _)) Local?.Touch();
                    // A turn that finished after a 401 means sign-in works again (an errored turn reports "error" first).
                    if (!_turnErrored.TryRemove(id, out _) && Interlocked.Exchange(ref _tokenRejected, 0) == 1 && Volatile.Read(ref _tokenFailing) == 0)
                        ReportSignInRecovered();
                    Post(() => { Idle?.Invoke(id); TurnFinished?.Invoke(id); });
                    break;
                case "tool": Post(() => ToolStarted?.Invoke(id, (string?)msg?["name"] ?? "")); break;
                case "tool_request":
                    var call = new ToolCall((string?)msg?["name"] ?? "", msg?["args"]?.DeepClone(), (string?)msg?["turn"] ?? "");
                    _ui.TryEnqueue(async () =>
                    {
                        object? result;
                        try
                        {
                            result = ToolGuard?.Invoke(call)
                                     ?? (ToolHandler is null ? new { error = "No tools." } : await ToolHandler(call) ?? new { error = $"Unknown tool '{call.Name}'." });
                        }
                        catch (Exception ex) { result = new { error = ex.Message }; }
                        await WriteAsync(new { type = "tool_result", id, result }, CancellationToken.None);
                    });
                    break;
                case "error":
                    var err = (string?)msg?["message"] ?? "Unknown error";
                    _ready?.TrySetException(new InvalidOperationException(err));
                    if (id.Length > 0) _turnErrored[id] = 0;
                    if (IsAuthFailure(err))
                    {
                        Interlocked.Exchange(ref _tokenRejected, 1);
                        ReportSignInProblem("Azure rejected the assistant's sign-in token (HTTP 401).");
                    }
                    Post(() => Error?.Invoke(id.Length > 0 ? id : null, err));
                    break;
            }
        }
    }

    private static async Task DrainErrorsAsync(Stream stderr)
    {
        using var reader = new StreamReader(stderr, Encoding.UTF8);
        while (await reader.ReadLineAsync() is { } line)
            Debug.WriteLine(line);
    }

    private string? ResolveAgentPath()
    {
        if (!string.IsNullOrWhiteSpace(_settings.AgentPath))
            return File.Exists(_settings.AgentPath) ? _settings.AgentPath : null;

        // Dev layout: walk up from the kiosk's bin folder to src/, then into the agent's build output.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "SideCarAgent", "bin", "Debug", "net10.0", "SideCarAgent.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private void Post(Action action) => _ui.TryEnqueue(() => action());

    private volatile bool _stopping;

    public async ValueTask DisposeAsync()
    {
        _stopping = true;
        _tokenTimer?.Dispose();
        var p = _process;
        _process = null;
        if (p is not null)
        {
            try
            {
                if (!p.Exited.IsCompleted)
                {
                    var bytes = Encoding.UTF8.GetBytes("{\"type\":\"shutdown\"}\n");
                    await p.Stdin.WriteAsync(bytes);
                    await p.Stdin.FlushAsync();
                    p.Stdin.Close();
                    if (await Task.WhenAny(p.Exited, Task.Delay(3000)) != p.Exited) p.Kill();
                }
            }
            catch (Exception) { /* already gone */ }
            p.Owner.Dispose();
        }
        _proxy?.Dispose();
    }

    /// <summary>The agent process, whether sandboxed (MxcProcess) or plain (Process).</summary>
    private sealed record AgentProcess(Stream Stdin, Stream Stdout, Stream Stderr, Func<Task<int>> WaitForExit, Action Kill, IDisposable Owner)
    {
        private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes (with the exit code) once stdout has ended and the process has exited.</summary>
        public Task<int> Exited => _exited.Task;

        public async Task OnStdoutEndedAsync()
        {
            int code;
            try { code = await WaitForExit(); } catch (Exception) { code = -1; }
            _exited.TrySetResult(code);
        }
    }
}
