using System.Text.Json;
using System.Text.Json.Serialization;

namespace SideCarMonitor.Models;

public sealed class AppSettings
{
    public DisplaySettings Display { get; set; } = new();
    public double MotionPollSeconds { get; set; } = 1.0;
    public int MaxEvents { get; set; } = 200;
    public WeatherSettings Weather { get; set; } = new();
    public AssistantSettings Assistant { get; set; } = new();
    public GatewaySettings Gateway { get; set; } = new();
    public NotesSettings Notes { get; set; } = new();
    public CoWorkStreamSettings CoWorkStream { get; set; } = new();
    public StocksSettings Stocks { get; set; } = new();
    public List<CameraConfig> Cameras { get; set; } = [];

    public static string SettingsDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SideCarMonitor");

    public static string SettingsPath { get; } = Path.Combine(SettingsDirectory, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    /// <summary>
    /// Loads settings from %APPDATA%\SideCarMonitor\settings.json, creating it from the sample on first run.
    /// </summary>
    public static (AppSettings Settings, bool CreatedNew) Load()
    {
        Directory.CreateDirectory(SettingsDirectory);
        if (!File.Exists(SettingsPath))
        {
            var sample = Path.Combine(AppContext.BaseDirectory, "settings.sample.json");
            if (File.Exists(sample))
                File.Copy(sample, SettingsPath);
            else
                File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new AppSettings(), JsonOptions));
            return (Parse(File.ReadAllText(SettingsPath)), true);
        }
        return (Parse(File.ReadAllText(SettingsPath)), false);
    }

    private static AppSettings Parse(string json) =>
        JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
}

/// <summary>Voice assistant: the SideCarAgent (Copilot SDK + Foundry model router) plus Azure Speech.</summary>
public sealed class AssistantSettings
{
    /// <summary>Foundry OpenAI v1 endpoint the agent sends model calls to, e.g. https://name.openai.azure.com/openai/v1/</summary>
    public string? FoundryBaseUrl { get; set; }
    /// <summary>Deployment name for the agent's model.</summary>
    public string Model { get; set; } = "model-router";
    /// <summary>Custom-domain Speech endpoint, e.g. https://name.cognitiveservices.azure.com/</summary>
    public string? SpeechEndpoint { get; set; }
    public string TranscribeModel { get; set; } = "mai-transcribe-2-streaming";
    public string Voice { get; set; } = "en-US-Harper:MAI-Voice-2.1-Flash";
    /// <summary>PMCollab's MCP server (ideas are sent there as Brain signals; sign in with --pmcollab-login).</summary>
    public string PmCollabMcp { get; set; } = "https://dev1.pmcollab.ai/mcp/pmc";

    /// <summary>
    /// Lets the agent use Context.dev's MCP server (web search, crawl, company/brand/people data) through the kiosk:
    /// tools context_tools and context_call. On by default (set false to turn it off). Key: %APPDATA%\SideCarMonitor\context-dev-key.txt.
    /// </summary>
    public bool ContextDev { get; set; } = true;

    /// <summary>Context.dev's MCP endpoint.</summary>
    public string ContextDevMcp { get; set; } = "https://mcp.context.dev/mcp";

    /// <summary>Minutes before a meeting that the prep heads-up arrives (0 turns it off).</summary>
    public int MeetingPrepMinutes { get; set; } = 30;

    /// <summary>Whether meeting prep may web-search outside people and companies in the meeting (sends their names to Bing).</summary>
    public bool MeetingPrepWebSearch { get; set; } = true;

    /// <summary>Whether the idea radar's maturing pass may use research tools (web_search, later Context.dev) to check ideas.</summary>
    public bool IdeaResearch { get; set; } = true;

    /// <summary>Whether camera event pictures get a written description (Vision, one sentence per person, animal or vehicle).</summary>
    public bool DescribeMotion { get; set; } = true;

    /// <summary>
    /// The household's own vehicles, e.g. "a Range Rover Evoque and a red Tesla Model Y". Parked on the driveway they're
    /// left out of camera descriptions and never make an event worth a look; someone at, in or touching one still is.
    /// </summary>
    public string? OurVehicles { get; set; }

    /// <summary>The local model chats can switch to (Local / Cloud at the top of chat).</summary>
    public LocalLlmSettings LocalLlm { get; set; } = new();

    /// <summary>Seconds of silence after you stop talking before listening ends (pauses shorter than this are kept).</summary>
    public double EndSilenceSeconds { get; set; } = 2.5;

    /// <summary>In a voice conversation, how long the mic stays open after a reply before the conversation ends.</summary>
    public double FollowUpSeconds { get; set; } = 8;

    /// <summary>Part of the microphone's name, e.g. "RODECaster Duo Main"; null = Windows default mic.</summary>
    public string? Microphone { get; set; }

    /// <summary>Microsoft-Decision deployment that labels camera event pictures; null or empty turns it off.</summary>
    public string? DecisionDeployment { get; set; } = "decision-dz";
    /// <summary>Foundry project name (for the web search tool), e.g. "sidecardemo"; empty turns web search off.</summary>
    public string? FoundryProject { get; set; }

    /// <summary>What you care about in your feeds (LinkedIn, X): used to sort Signal from Noise and to frame briefings.</summary>
    public string Interests { get; set; } = "startups and founders, AI (models, agents, AI products), Microsoft (Power Platform, Copilot, Azure, Dynamics), product management";

    /// <summary>Home Assistant base URL; the token is in %APPDATA%\SideCarMonitor\ha-token.txt (no file = off).</summary>
    public string? HomeAssistantUrl { get; set; } = "http://homeassistant.local:8123/";
    /// <summary>Foundry endpoint for the decision model, e.g. https://name.services.ai.azure.com/; null = derived from FoundryBaseUrl.</summary>
    public string? DecisionEndpoint { get; set; }
    /// <summary>
    /// Run the agent inside the MXC ProcessContainer sandbox (default). Set false only for development:
    /// the agent then runs with your full permissions.
    /// </summary>
    public bool Sandbox { get; set; } = true;

    /// <summary>Path to SideCarAgent.exe; null = look for the dev build next to this repo.</summary>
    public string? AgentPath { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(FoundryBaseUrl) && !string.IsNullOrWhiteSpace(SpeechEndpoint);
}

/// <summary>HTTPS API for the SideCar phone and watch apps (paired with a QR code).</summary>
public sealed class GatewaySettings
{
    public bool Enabled { get; set; } = true;
    public int Port { get; set; } = 8443;
}

/// <summary>
/// CoWorkStream Personal, the local triage queue agents publish into (decisions, drafts, signals, prepared context,
/// incidents). Runs on this PC (`coworkstream`, 127.0.0.1:7100); the Workstream tile shows it on the kiosk, phone and desk.
/// </summary>
public sealed class CoWorkStreamSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>The server's address; must be on this PC.</summary>
    public string Url { get; set; } = "http://127.0.0.1:7100/";
    /// <summary>The server's bearer token file; empty = %USERPROFILE%\.coworkstream\token (where coworkstream writes it).</summary>
    public string? TokenPath { get; set; }
    /// <summary>Re-read every this many seconds behind the event stream.</summary>
    public int PollSeconds { get; set; } = 60;
    /// <summary>Popup on the kiosk for decisions, incidents and error/critical signals (all cards go to Activity).</summary>
    public bool Popup { get; set; } = true;
    /// <summary>Say those out loud, except during quiet hours.</summary>
    public bool Speak { get; set; } = true;
    /// <summary>Quiet hours (24-hour clock): no voice or chime.</summary>
    public int QuietFrom { get; set; } = 22;
    public int QuietUntil { get; set; } = 7;
    /// <summary>SideCar publishes its own cards: incidents from System alerts, decisions for to-do review questions.</summary>
    /// <summary>Also publish to-do review questions as decision cards (off: answer them in To-do).</summary>
    public bool PublishReviewQuestions { get; set; }
    public bool Publish { get; set; } = true;
}

/// <summary>
/// The Stocks tile: portfolios with read-only Tradier market data (token in %APPDATA%\SideCarMonitor\tradier-token.txt).
/// </summary>
public sealed class StocksSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>Quote refresh while the market is open (pre/post sessions: 5 minutes; closed: 15 minutes).</summary>
    public int RefreshSeconds { get; set; } = 60;
    /// <summary>A day move this big (percent) will be called out (used from milestone 2).</summary>
    public double BigMovePercent { get; set; } = 5;

    // ---- Position monitoring (Services/PositionMonitor.cs): holdings with Monitor on ----
    /// <summary>Watch monitored holdings (wake-ups, daily sweep, weekly reviews, SEC filings).</summary>
    public bool MonitorEnabled { get; set; } = true;
    /// <summary>One overall budget of monitor agent turns a day (no per-position caps); when it runs out, non-urgent
    /// work waits for tomorrow and a Workstream note says so.</summary>
    public int MonitorDailyTurns { get; set; } = 40;
    /// <summary>The daily light sweep (one turn over every monitored name) on trading days, Eastern time, after the close.</summary>
    public string MonitorSweepTime { get; set; } = "16:45";
    /// <summary>Days the weekly per-position reviews are spread over (the portfolio note runs on the last one).</summary>
    public string MonitorWeeklyDays { get; set; } = "mon,tue,wed,thu,fri";
    /// <summary>When the weekly reviews start on their day, Eastern time.</summary>
    public string MonitorWeeklyTime { get; set; } = "17:30";
    /// <summary>Starting sensitivity for a new position file (1 = wake on ~2σ moves; the agent tunes it per name).</summary>
    public double MonitorSensitivity { get; set; } = 1.0;

    // ---- Insights (Services/StocksInsights.cs): the Stocks landing's portfolio-manager view ----
    /// <summary>Have the assistant write "Today's story" (the computed panels work either way).</summary>
    public bool InsightsEnabled { get; set; } = true;
    /// <summary>Insight story turns a day (scheduled + Refresh), separate from the monitor's budget.</summary>
    public int InsightsDailyTurns { get; set; } = 20;
    /// <summary>When the story is rewritten on trading days, Eastern time: after the open, midday, after the close.</summary>
    public string InsightsTimes { get; set; } = "10:00,12:30,16:30";
    /// <summary>Position Scenarios analyst turns (scn-) a day, its own small budget; each symbol's analysis is cached for hours.</summary>
    public int ScenariosDailyTurns { get; set; } = 8;
    /// <summary>Hours an analyst view on a holding is reused before Scenarios researches it again.</summary>
    public double ScenariosCacheHours { get; set; } = 4;
    /// <summary>Risk tolerance when there's no retirement plan: conservative (6–8% volatility), moderate (9–11%) or growth (12–15%).</summary>
    public string RiskTolerance { get; set; } = "moderate";

    // ---- Weekly stock pitch (Services/WeeklyPitch.cs) and weekly options ideas (Services/OptionsIdeas.cs) ----
    /// <summary>One stock pitch per eligible (tagged, non-401(k)) account a week, as a Workstream decision.</summary>
    public bool PitchesEnabled { get; set; } = true;
    /// <summary>The pitches' own weekly budget of agent turns (pitch-; two per pitch: propose, then write).</summary>
    public int PitchTurnsPerWeek { get; set; } = 12;
    /// <summary>Weekdays the accounts' pitches are spread over.</summary>
    public string PitchDays { get; set; } = "mon,tue,wed,thu,fri";
    /// <summary>When a day's pitch runs, Eastern time (after the close).</summary>
    public string PitchTime { get; set; } = "17:05";
    /// <summary>Options ideas for option-enabled accounts, as Workstream decisions.</summary>
    public bool OptionsIdeasEnabled { get; set; } = true;
    /// <summary>Ideas a week across the option-enabled accounts.</summary>
    public int OptionsIdeasPerWeek { get; set; } = 3;
    /// <summary>The options ideas' own weekly budget of agent turns (opt-).</summary>
    public int OptionsTurnsPerWeek { get; set; } = 3;
    /// <summary>Day and time (Eastern) the week's options ideas are built.</summary>
    public string OptionsIdeasDay { get; set; } = "tue";
    public string OptionsIdeasTime { get; set; } = "17:20";
}

/// <summary>The master copy of the notes the desk and phone apps sync with (see NoteStore).</summary>
public sealed class NotesSettings
{
    /// <summary>Folder of Markdown notes; in Dropbox so it's backed up.</summary>
    public string Folder { get; set; } = @"D:\Dropbox\SideCar\Notes";
}

public sealed class WeatherSettings
{
    /// <summary>Listen for a WeatherFlow Tempest hub's local UDP broadcasts.</summary>
    public bool TempestEnabled { get; set; } = true;
    /// <summary>"imperial" (F, mph, in, inHg) or "metric".</summary>
    public string Units { get; set; } = "imperial";
    public bool Imperial => !Units.Equals("metric", StringComparison.OrdinalIgnoreCase);
    /// <summary>WeatherFlow personal access token (tempestwx.com > Settings > Data Authorizations) for the
    /// hourly/daily forecast and the station's history. Empty = local broadcasts only.</summary>
    public string TempestToken { get; set; } = "";
    /// <summary>Which station to use when the account has several; null = the first one.</summary>
    public int? TempestStationId { get; set; }
    /// <summary>Weather alerts (Activity feed, popup, voice).</summary>
    public WeatherAlertSettings Alerts { get; set; } = new();
}

/// <summary>Thresholds for weather alerts, in °F, mph and miles whatever the display units. 0 turns a rule off.</summary>
public sealed class WeatherAlertSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>Gusts at or above this (live), or forecast within <see cref="WindComingHours"/>.</summary>
    public double GustMph { get; set; } = 20;
    /// <summary>A drop of this many degrees within <see cref="TempDropMinutes"/>.</summary>
    public double TempDropF { get; set; } = 8;
    public int TempDropMinutes { get; set; } = 30;
    /// <summary>This many degrees colder than the forecast for the hour.</summary>
    public double ColderThanForecastF { get; set; } = 10;
    /// <summary>Rain, snow or hail has started (after at least <see cref="DryMinutesBeforeStart"/> dry).</summary>
    public bool PrecipStarted { get; set; } = true;
    public int DryMinutesBeforeStart { get; set; } = 60;
    /// <summary>Rain or snow likely (at least <see cref="PrecipChancePercent"/>) within <see cref="PrecipComingHours"/>.</summary>
    public bool PrecipComing { get; set; } = true;
    public int PrecipChancePercent { get; set; } = 50;
    public int PrecipComingHours { get; set; } = 2;
    /// <summary>Heads-up for forecast gusts over <see cref="GustMph"/> within this many hours.</summary>
    public int WindComingHours { get; set; } = 6;
    /// <summary>Lightning within this many miles.</summary>
    public double LightningMiles { get; set; } = 10;
    /// <summary>Hours before the same kind of alert repeats (sooner if it gets markedly worse).</summary>
    public double CooldownHours { get; set; } = 3;
    /// <summary>Show the popup on the kiosk (all alerts go to Activity regardless).</summary>
    public bool Popup { get; set; } = true;
    /// <summary>Say alerts out loud, except during quiet hours.</summary>
    public bool Speak { get; set; } = true;
    /// <summary>Quiet hours (24-hour clock), from QuietFrom until QuietUntil: no voice or chime; alerts still go to Activity and the popup.</summary>
    public int QuietFrom { get; set; } = 22;
    public int QuietUntil { get; set; } = 7;
}

public sealed class DisplaySettings
{
    public int? MonitorIndex { get; set; }
    public bool FullScreen { get; set; } = true;

    /// <summary>Multiplier applied to every text and touch size (see UiScale.cs).
    /// 2.5 suits a ~7 inch 1080p touchscreen running at 100% Windows scaling.</summary>
    public double UiScale { get; set; } = 2.5;
}

public sealed class CameraConfig
{
    public string Name { get; set; } = "Camera";
    public string Host { get; set; } = "";
    public string Username { get; set; } = "admin";
    public string Password { get; set; } = "";
    public int Channel { get; set; }
    public string Stream { get; set; } = "sub";
    public int RtspPort { get; set; } = 554;
    public int HttpPort { get; set; } = 80;
    public bool UseHttps { get; set; }
    public string? RtspUrl { get; set; }

    /// <summary>What this camera looks at, for the AI labels, e.g. "the fenced dog yard behind the house".</summary>
    public string? Watches { get; set; }

    /// <summary>"always" streams continuously; "onMotion" only streams while a detection is active
    /// (use for battery cameras so they can sleep).</summary>
    public string LiveMode { get; set; } = "always";

    public bool StreamOnMotionOnly => LiveMode.Equals("onMotion", StringComparison.OrdinalIgnoreCase);

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) || !string.IsNullOrWhiteSpace(RtspUrl);

    /// <summary>Reolink RTSP path: /h264Preview_01_sub (channel is 1-based in the URL).</summary>
    public string GetRtspUrl()
    {
        if (!string.IsNullOrWhiteSpace(RtspUrl))
            return RtspUrl;
        var user = Uri.EscapeDataString(Username);
        var pass = Uri.EscapeDataString(Password);
        var stream = Stream.Equals("main", StringComparison.OrdinalIgnoreCase) ? "main" : "sub";
        return $"rtsp://{user}:{pass}@{Host}:{RtspPort}/h264Preview_{Channel + 1:00}_{stream}";
    }

    public Uri GetApiBaseUri()
    {
        var scheme = UseHttps ? "https" : "http";
        return new Uri($"{scheme}://{Host}:{HttpPort}/");
    }
}

/// <summary>
/// The local LLM for chats switched to Local. "managed": the kiosk runs llama.cpp's llama-server itself (started on
/// demand, stopped after <see cref="IdleMinutes"/>); "external": use a server you run (LM Studio, Ollama) at <see cref="Url"/>;
/// "off": no Local option.
/// </summary>
public sealed class LocalLlmSettings
{
    public string Mode { get; set; } = "managed";
    /// <summary>Folder holding llama-server.exe; empty = the newest %LOCALAPPDATA%\SideCarMonitor\llm\llama-* folder.</summary>
    public string? ServerFolder { get; set; }
    /// <summary>The model's .gguf (the first part of a split model); empty = the first .gguf under %LOCALAPPDATA%\SideCarMonitor\llm\models.</summary>
    public string? ModelPath { get; set; }
    /// <summary>Port for the managed server (127.0.0.1 only).</summary>
    public int Port { get; set; } = 8089;
    /// <summary>For "external": the OpenAI-compatible base URL, e.g. http://127.0.0.1:1234/v1 (LM Studio).</summary>
    public string? Url { get; set; }
    /// <summary>Context window in tokens.</summary>
    public int ContextTokens { get; set; } = 65536;
    /// <summary>Minutes without a local chat before the managed server stops and frees the GPU.</summary>
    public int IdleMinutes { get; set; } = 15;
    /// <summary>Extra llama-server arguments, e.g. "--n-cpu-moe 20".</summary>
    public string? ExtraArgs { get; set; }
}
