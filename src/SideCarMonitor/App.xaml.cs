using Microsoft.UI.Xaml;
using SideCarMonitor.Models;

namespace SideCarMonitor;

public partial class App : Application
{
    private Window? _window;

    /// <summary>True once the kiosk window is up (not one of the headless --flag modes).</summary>
    private static volatile bool _windowed;

    public App()
    {
        InitializeComponent();
        // Log anything that would otherwise end the app silently (WinUI only reports 0xc000027b). With the kiosk window
        // up, a UI-thread exception from a tap or a draw is logged and the kiosk keeps running; in the headless --flag
        // modes it isn't swallowed, so a broken run ends instead of hanging on with no window.
        UnhandledException += (_, e) =>
        {
            LogCrash(_windowed ? "UI" : "UI (headless)", e.Exception);
            if (_windowed) e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash("AppDomain", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { LogCrash("Task", e.Exception); e.SetObserved(); };
        LibVLCSharp.Shared.Core.Initialize();
    }

    /// <summary>Appends the exception to %LOCALAPPDATA%\SideCarMonitor\crash.log (newest last, kept under ~1 MB).</summary>
    internal static void LogCrash(string where, Exception? ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "crash.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Delete(path);
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}: {ex}" + Environment.NewLine + Environment.NewLine);
        }
        catch (Exception) { }
    }

    public static string TasksPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SideCarMonitor", "tasks.json");

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Headless daily jobs (Windows Task Scheduler runs "SideCarMonitor.exe --jobs"): rollover + brief, then exit.
        if (Environment.GetCommandLineArgs().Contains("--jobs", StringComparer.OrdinalIgnoreCase))
        {
            var log = Path.Combine(Path.GetDirectoryName(TasksPath)!, "jobs.log");
            try
            {
                var service = new SideCarTasks.TaskService(new SideCarTasks.TaskStore(TasksPath));
                var report = new SideCarTasks.TaskJobs(service).RunDue();
                File.AppendAllText(log, $"{DateTimeOffset.Now:u} jobs ok: moved {report.Moved}, brief {(report.Brief is null ? "none" : "written")}\n");
            }
            catch (Exception ex)
            {
                File.AppendAllText(log, $"{DateTimeOffset.Now:u} jobs failed: {ex.Message}\n");
            }
            Exit();
            return;
        }

        // One-time Notion import: "--import-notion <zip> [--dry-run] [--out <report.txt>] [--target <notesFolder>]" puts a
        // Notion "Markdown & CSV" export under the private folder Notion in the notes folder (default notes.folder),
        // writes a report (to --out, else stdout and %TEMP%\notion-import-report.txt) and exits.
        var argv = Environment.GetCommandLineArgs();
        if (argv.Contains("--import-notion", StringComparer.OrdinalIgnoreCase))
        {
            string? Arg(string name) => argv.SkipWhile(a => !a.Equals(name, StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault();
            _ = Task.Run(() =>
            {
                var outPath = Arg("--out");
                string report;
                var ok = false;
                try
                {
                    var zip = Arg("--import-notion") ?? throw new ArgumentException("Usage: --import-notion <zip> [--dry-run] [--out <report.txt>] [--target <notesFolder>]");
                    if (!File.Exists(zip)) throw new FileNotFoundException($"No such file: {zip}");
                    var target = Arg("--target") ?? AppSettings.Load().Settings.Notes.Folder;
                    (report, ok) = Services.NotionImporter.Run(zip, target, argv.Contains("--dry-run", StringComparer.OrdinalIgnoreCase));
                }
                catch (Exception ex) { report = $"Notion import failed: {ex.GetType().Name}: {ex.Message}"; }
                try { Console.Out.Write(report); Console.Out.Flush(); } catch { }
                File.WriteAllText(outPath ?? Path.Combine(Path.GetTempPath(), "notion-import-report.txt"), report);
                Environment.Exit(ok ? 0 : 1);
            });
            return;
        }

        // LinkedIn setup: "--linkedin-login" opens the dedicated Chrome profile for you to sign in once;
        // "--linkedin-test <out.json>" reads the feed once and writes what it found (for checking the reader), plus a
        // structure probe (no post text) in linkedin-feed-diag.json in the kiosk's LocalAppData folder.
        // "--linkedin-post-test <url> <out.json>" reads one post and its comments (page summary in linkedin-post-diag.*).
        var cl = Environment.GetCommandLineArgs();
        if (cl.Contains("--linkedin-post-test", StringComparer.OrdinalIgnoreCase))
        {
            var rest = cl.SkipWhile(a => !a.Equals("--linkedin-post-test", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
            _ = Task.Run(async () =>
            {
                var log = Path.Combine(Path.GetDirectoryName(TasksPath)!, "linkedin.log");
                try
                {
                    var detail = await Services.LinkedInReader.ReadPostAsync(rest.ElementAtOrDefault(0) ?? "", 50, default, diagnose: true);
                    File.WriteAllText(rest.ElementAtOrDefault(1) ?? Path.Combine(Path.GetTempPath(), "linkedin-post-test.json"),
                        System.Text.Json.JsonSerializer.Serialize(detail, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                    File.AppendAllText(log, $"{DateTimeOffset.Now:u} post test: {detail.Comments.Count} comments, text {detail.Text.Length} chars\n");
                }
                catch (Exception ex)
                {
                    File.AppendAllText(log, $"{DateTimeOffset.Now:u} post test {ex.GetType().Name}: {ex.Message}\n");
                }
                Environment.Exit(0);
            });
            return;
        }
        if (cl.Contains("--linkedin-login", StringComparer.OrdinalIgnoreCase) || cl.Contains("--linkedin-test", StringComparer.OrdinalIgnoreCase))
        {
            _ = Task.Run(async () =>
            {
                var log = Path.Combine(Path.GetDirectoryName(TasksPath)!, "linkedin.log");
                try
                {
                    if (cl.Contains("--linkedin-login", StringComparer.OrdinalIgnoreCase))
                        File.AppendAllText(log, $"{DateTimeOffset.Now:u} login {(await Services.LinkedInReader.LoginAsync() ? "ok" : "not completed")}\n");
                    else
                    {
                        var posts = await Services.LinkedInReader.ReadFeedAsync(diagnose: true);
                        var outPath = cl.SkipWhile(a => !a.Equals("--linkedin-test", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault()
                                      ?? Path.Combine(Path.GetTempPath(), "linkedin-test.json");
                        File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(posts, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                        File.AppendAllText(log, $"{DateTimeOffset.Now:u} test read {posts.Count} posts\n");
                    }
                }
                catch (Exception ex)
                {
                    File.AppendAllText(log, $"{DateTimeOffset.Now:u} {ex.GetType().Name}: {ex.Message}\n");
                }
                Environment.Exit(0);
            });
            return;
        }

        // X sign-in ("--x-login") and a one-off read for checking ("--x-test <out.json>", 20 posts, about $0.10).
        if (cl.Contains("--x-login", StringComparer.OrdinalIgnoreCase) || cl.Contains("--x-test", StringComparer.OrdinalIgnoreCase) || cl.Contains("--x-following-count", StringComparer.OrdinalIgnoreCase))
        {
            _ = Task.Run(async () =>
            {
                var log = Path.Combine(Path.GetDirectoryName(TasksPath)!, "x.log");
                try
                {
                    var x = Services.XClient.Create() ?? throw new InvalidOperationException("No x-client-id.txt");
                    if (cl.Contains("--x-following-count", StringComparer.OrdinalIgnoreCase))
                        File.AppendAllText(log, $"{DateTimeOffset.Now:u} following count {await x.FollowingCountAsync()}\n");
                    else if (cl.Contains("--x-login", StringComparer.OrdinalIgnoreCase))
                        File.AppendAllText(log, $"{DateTimeOffset.Now:u} signed in as {await x.SignInAsync()}\n");
                    else
                    {
                        var posts = await x.TimelineAsync(20);
                        var outPath = cl.SkipWhile(a => !a.Equals("--x-test", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault()
                                      ?? Path.Combine(Path.GetTempPath(), "x-test.json");
                        File.WriteAllText(outPath, System.Text.Json.JsonSerializer.Serialize(posts, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                        File.AppendAllText(log, $"{DateTimeOffset.Now:u} test read {posts.Count} posts\n");
                    }
                }
                catch (Exception ex) { File.AppendAllText(log, $"{DateTimeOffset.Now:u} {ex.GetType().Name}: {ex.Message}\n"); }
                Environment.Exit(0);
            });
            return;
        }

        // PMCollab MCP sign-in ("--pmcollab-login") and a tool listing for checking ("--pmcollab-tools <out.json>").
        // "--pmcollab-call <tool> <args.json> <out.json>": one tool call, for checking.
        if (cl.Contains("--pmcollab-call", StringComparer.OrdinalIgnoreCase))
        {
            var rest = cl.SkipWhile(x => !x.Equals("--pmcollab-call", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
            _ = Task.Run(async () =>
            {
                var log = Path.Combine(Path.GetDirectoryName(TasksPath)!, "pmcollab.log");
                try
                {
                    var mcp = new Services.PmCollabMcp("https://dev1.pmcollab.ai/mcp/pmc");
                    var args = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(rest[1]))!.AsObject();
                    var result = await mcp.CallToolAsync(rest[0], args);
                    File.WriteAllText(rest[2], result?.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) ?? "null");
                    File.AppendAllText(log, $"{DateTimeOffset.Now:u} called {rest[0]}\n");
                }
                catch (Exception ex) { File.AppendAllText(log, $"{DateTimeOffset.Now:u} {ex.GetType().Name}: {ex.Message}\n"); }
                Environment.Exit(0);
            });
            return;
        }

        // "--stocks-test <out.json> [symbol ...]": read-only Tradier market-data calls (clock, quotes, history, time and
        // sales, lookup) with the parsed results written out, for checking the client. The token is never written.
        if (cl.Contains("--stocks-test", StringComparer.OrdinalIgnoreCase))
        {
            var rest = cl.SkipWhile(x => !x.Equals("--stocks-test", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
            _ = Task.Run(async () =>
            {
                var outPath = rest.Count > 0 ? rest[0] : Path.Combine(Path.GetTempPath(), "stocks-test.json");
                var symbols = rest.Count > 1 ? rest.Skip(1).ToList() : ["AAPL", "MSFT", "SPY", "VTSAX", "NOSUCHSYMBOLX"];
                var report = new System.Text.Json.Nodes.JsonObject();
                var json = new System.Text.Json.JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase };
                async Task Step(string name, Func<Task<object?>> call)
                {
                    try { report[name] = System.Text.Json.JsonSerializer.SerializeToNode(await call(), json); }
                    catch (Exception ex) { report[name] = $"{ex.GetType().Name}: {ex.Message}"; }
                }
                var t = new Services.Tradier();
                report["hasToken"] = t.HasToken;
                report["sandbox"] = t.Sandbox;
                report["problem"] = t.Problem;
                Services.Tradier.MarketClock? clock = null;
                await Step("clock", async () => clock = await t.ClockAsync());
                await Step("quotes", async () => await t.QuotesAsync(symbols));
                await Step("quoteSingle", async () => await t.QuotesAsync([symbols[0]]));
                var today = DateOnly.FromDateTime(DateTime.Today);
                await Step("historyDaily1M", async () => await t.HistoryAsync(symbols[0], "daily", today.AddMonths(-1), today));
                await Step("historyWeekly5YCount", async () => (await t.HistoryAsync(symbols[0], "weekly", today.AddYears(-5), today)).Count);
                await Step("historySingleDay", async () => await t.HistoryAsync(symbols[0], "daily", today.AddDays(-6), today.AddDays(-6)));
                await Step("timesales5min", async () =>
                {
                    var day = clock is { } c && DateOnly.TryParse(c.Date, out var d) ? d : today;
                    for (var back = 0; back < 6; back++)
                    {
                        var date = day.AddDays(-back);
                        if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
                        var pts = await t.TimeSalesAsync(symbols[0], "5min", date.ToDateTime(new TimeOnly(9, 30)), date.ToDateTime(new TimeOnly(16, 0)));
                        if (pts.Count > 0) return new { date, count = pts.Count, first = pts[0], last = pts[^1] };
                    }
                    return null;
                });
                await Step("lookupAAP", async () => (await t.LookupAsync("AAP")).Take(5).ToList());
                Services.Tradier.LookupTypes = "stock,etf,index";
                await Step("lookupAAPNoFunds", async () => (await t.LookupAsync("AAP")).Take(5).ToList());
                Services.Tradier.LookupTypes = "stock,etf,index,mutual_fund";
                await Step("lookupVTSA", async () => (await t.LookupAsync("VTSA")).Take(5).ToList());
                await Step("searchApple", async () => (await t.SearchAsync("apple")).Take(5).ToList());
                await Step("findApple", async () => await t.FindAsync("apple", 5));
                await Step("findMsft", async () => await t.FindAsync("MSFT", 5));
                await Step("lookupNone", async () => await t.LookupAsync("zzqqxxnotathing"));
                await Step("refusedPath", () => Task.FromResult<object?>(SideCarTasks.TradierPolicy.IsAllowed("GET", "accounts/x/orders") ? "ALLOWED (bad)" : "refused"));
                File.WriteAllText(outPath, report.ToJsonString(json));
                Environment.Exit(0);
            });
            return;
        }

        // "--monitor-test <out.json> [symbol]": the position monitor's read-only data calls for one symbol (Tradier history,
        // quote, options chains, fundamentals, market calendar; SEC EDGAR ticker map, submissions and filing text) and the
        // wake-up math on them. Writes counts and market figures only: no portfolio data, no token, no filing text.
        if (cl.Contains("--monitor-test", StringComparer.OrdinalIgnoreCase))
        {
            var rest = cl.SkipWhile(x => !x.Equals("--monitor-test", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
            _ = Task.Run(async () =>
            {
                var outPath = rest.Count > 0 ? rest[0] : Path.Combine(Path.GetTempPath(), "monitor-test.json");
                var symbol = rest.Count > 1 ? rest[1].ToUpperInvariant() : "LMT";
                File.WriteAllText(outPath, (await Services.MonitorCheck.RunAsync(symbol)).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                Environment.Exit(0);
            });
            return;
        }

        // "--insights-test <out.json>": the Stocks Insights panels against the real portfolios, read-only (nothing saved),
        // without the story. Writes structure and percentages only: no dollar amounts, no portfolio names, no token.
        if (cl.Contains("--insights-test", StringComparer.OrdinalIgnoreCase))
        {
            var rest = cl.SkipWhile(x => !x.Equals("--insights-test", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
            _ = Task.Run(async () =>
            {
                var outPath = rest.Count > 0 ? rest[0] : Path.Combine(Path.GetTempPath(), "insights-test.json");
                try { File.WriteAllText(outPath, (rest.Count > 2 && rest[1] == "keys" ? await Services.InsightsCheck.KeysAsync(rest[2].ToUpperInvariant()) : await Services.InsightsCheck.RunAsync()).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })); }
                catch (Exception ex) { File.WriteAllText(outPath, "{\"error\":\"" + ex.GetType().Name + "\"}"); }
                Environment.Exit(0);
            });
            return;
        }

        // "--pitch-test <out.json> [SYMBOL]" / "--options-test <out.json> [SYMBOL]": the weekly pitch's and options ideas'
        // quant against the real portfolios, read-only (no agent turn, nothing saved, accounts as "account N", no $ totals).
        foreach (var flag in new[] { "--pitch-test", "--options-test" })
            if (cl.Contains(flag, StringComparer.OrdinalIgnoreCase))
            {
                var rest = cl.SkipWhile(x => !x.Equals(flag, StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
                _ = Task.Run(async () =>
                {
                    var outPath = rest.Count > 0 ? rest[0] : Path.Combine(Path.GetTempPath(), flag.TrimStart('-') + ".json");
                    var sym = rest.Count > 1 ? rest[1].ToUpperInvariant() : null;
                    try
                    {
                        var report = flag == "--pitch-test" ? await Services.PitchCheck.PitchAsync(sym) : await Services.PitchCheck.OptionsAsync(sym);
                        File.WriteAllText(outPath, report.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                    }
                    catch (Exception ex) { File.WriteAllText(outPath, new System.Text.Json.Nodes.JsonObject { ["error"] = ex.GetType().Name, ["at"] = ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim() }.ToJsonString()); }
                    Environment.Exit(0);
                });
                return;
            }

        // "--scenarios-test <out.json> [SYMBOL]": the Stocks drill-downs (risk, scenarios, ladder, year-end tax) against the
        // real portfolios, read-only (nothing saved, no agent turn). Percentages, prices, years and counts only.
        if (cl.Contains("--scenarios-test", StringComparer.OrdinalIgnoreCase))
        {
            var rest = cl.SkipWhile(x => !x.Equals("--scenarios-test", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
            _ = Task.Run(async () =>
            {
                var outPath = rest.Count > 0 ? rest[0] : Path.Combine(Path.GetTempPath(), "scenarios-test.json");
                try { File.WriteAllText(outPath, (await Services.DrilldownCheck.RunAsync(rest.Count > 1 ? rest[1].ToUpperInvariant() : null)).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })); }
                catch (Exception ex) { File.WriteAllText(outPath, new System.Text.Json.Nodes.JsonObject { ["error"] = ex.GetType().Name, ["at"] = ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim() }.ToJsonString()); }
                Environment.Exit(0);
            });
            return;
        }

        // "--rating-test <out.json> [SYMBOL ...]": the SideCar Rating from SEC filings and prices, read-only (market figures only).
        if (cl.Contains("--rating-test", StringComparer.OrdinalIgnoreCase))
        {
            var rest = cl.SkipWhile(x => !x.Equals("--rating-test", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
            _ = Task.Run(async () =>
            {
                var outPath = rest.Count > 0 ? rest[0] : Path.Combine(Path.GetTempPath(), "rating-test.json");
                try { File.WriteAllText(outPath, (await Services.RatingCheck.RunAsync(rest.Skip(1).Select(x => x.ToUpperInvariant()).ToList())).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })); }
                catch (Exception ex) { File.WriteAllText(outPath, new System.Text.Json.Nodes.JsonObject { ["error"] = ex.GetType().Name, ["message"] = ex.Message, ["at"] = ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim() }.ToJsonString()); }
                Environment.Exit(0);
            });
            return;
        }

        // "--decide-test <out.json> <question> <text> [label ...]": one call of the agent's decide tool, for checking.
        if (cl.Contains("--decide-test", StringComparer.OrdinalIgnoreCase))
        {
            var rest = cl.SkipWhile(x => !x.Equals("--decide-test", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
            _ = Task.Run(async () =>
            {
                var outPath = rest.Count > 0 ? rest[0] : Path.Combine(Path.GetTempPath(), "decide-test.json");
                string result;
                try
                {
                    var (settings, _) = AppSettings.Load();
                    var credential = new Azure.Identity.ChainedTokenCredential(
                        new Azure.Identity.AzureCliCredential(), new Azure.Identity.InteractiveBrowserCredential());
                    var tool = Services.DecisionTool.Create(Services.EventJudge.Create(settings.Assistant, credential))
                               ?? throw new InvalidOperationException("No decision deployment in settings.");
                    var answer = await tool.DecideAsync(rest.ElementAtOrDefault(1) ?? "", rest.ElementAtOrDefault(2) ?? "", rest.Skip(3).ToList());
                    result = System.Text.Json.JsonSerializer.Serialize(answer, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                }
                catch (Exception ex) { result = $"{ex.GetType().Name}: {ex.Message}"; }
                File.WriteAllText(outPath, result);
                Environment.Exit(0);
            });
            return;
        }

        // "--vision-test <image> <out.txt> [question]": looks at one picture the way the assistant will, for checking.
        if (cl.Contains("--vision-test", StringComparer.OrdinalIgnoreCase))
        {
            var rest = cl.SkipWhile(x => !x.Equals("--vision-test", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
            _ = Task.Run(async () =>
            {
                string result;
                try
                {
                    var (settings, _) = AppSettings.Load();
                    var credential = new Azure.Identity.ChainedTokenCredential(
                        new Azure.Identity.AzureCliCredential(), new Azure.Identity.InteractiveBrowserCredential());
                    var vision = Services.Vision.Create(settings.Assistant, credential) ?? throw new InvalidOperationException("No Foundry project in settings.");
                    var bytes = File.ReadAllBytes(rest[0]);
                    var started = DateTime.Now;
                    result = await vision.LookAsync(bytes, rest[0].EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg", rest.ElementAtOrDefault(2));
                    result += $"\n\n[{(DateTime.Now - started).TotalSeconds:0.0}s]";
                }
                catch (Exception ex) { result = $"{ex.GetType().Name}: {ex.Message}"; }
                File.WriteAllText(rest.ElementAtOrDefault(1) ?? Path.Combine(Path.GetTempPath(), "vision-test.txt"), result);
                Environment.Exit(0);
            });
            return;
        }

        // "--describe-test <out.txt> <image.jpg> [cameraName] [brief]": writes the camera event description the way a motion
        // event gets it (EventDescriber: same prompt, downscale and timeout), for checking the wording.
        if (cl.Contains("--describe-test", StringComparer.OrdinalIgnoreCase))
        {
            var rest = cl.SkipWhile(x => !x.Equals("--describe-test", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
            _ = Task.Run(async () =>
            {
                string result;
                try
                {
                    var (settings, _) = AppSettings.Load();
                    var credential = new Azure.Identity.ChainedTokenCredential(
                        new Azure.Identity.AzureCliCredential(), new Azure.Identity.InteractiveBrowserCredential());
                    var vision = Services.Vision.Create(settings.Assistant, credential) ?? throw new InvalidOperationException("No Foundry project in settings.");
                    var camera = rest.ElementAtOrDefault(2) ?? "Camera";
                    var watches = settings.Cameras.FirstOrDefault(c => c.Name.Equals(camera, StringComparison.OrdinalIgnoreCase))?.Watches;
                    var brief = string.Equals(rest.ElementAtOrDefault(3), "brief", StringComparison.OrdinalIgnoreCase);
                    var started = DateTime.Now;
                    result = await new Services.EventDescriber(vision) { OurVehicles = settings.Assistant.OurVehicles }.DescribeAsync(File.ReadAllBytes(rest[1]), camera, watches, brief)
                             ?? "(no description: the call failed or timed out)";
                    result += $"\n\n[{(DateTime.Now - started).TotalSeconds:0.0}s, camera {camera}{(brief ? ", brief" : "")}]";
                }
                catch (Exception ex) { result = $"{ex.GetType().Name}: {ex.Message}"; }
                File.WriteAllText(rest.ElementAtOrDefault(0) ?? Path.Combine(Path.GetTempPath(), "describe-test.txt"), result);
                Environment.Exit(0);
            });
            return;
        }

        // "--share-test <out.txt> <url-or-text> [image]": the Share fallback rules (no agent in the CLI) and, with an image,
        // the attachment path: stored like POST /api/attachments, then looked at the way a chat turn with it would be.
        if (cl.Contains("--share-test", StringComparer.OrdinalIgnoreCase))
        {
            var rest = cl.SkipWhile(x => !x.Equals("--share-test", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
            _ = Task.Run(async () =>
            {
                var sb = new System.Text.StringBuilder();
                try
                {
                    var input = rest.ElementAtOrDefault(1) ?? "";
                    var image = rest.ElementAtOrDefault(2);
                    var fb = Services.ShareService.Fallback(input, Services.ShareService.FirstUrl(input), image is not null, null);
                    sb.AppendLine($"Fallback: kind={fb.Kind} title={fb.Title} suggested={string.Join(",", fb.Suggested)} url={fb.Url}");
                    if (image is not null)
                    {
                        var (settings, _) = AppSettings.Load();
                        var credential = new Azure.Identity.ChainedTokenCredential(
                            new Azure.Identity.AzureCliCredential(), new Azure.Identity.InteractiveBrowserCredential());
                        var mime = Services.Attachments.AcceptedMime(image.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg")!;
                        var id = Services.Attachments.Save(File.ReadAllBytes(image), mime);
                        sb.AppendLine($"Stored {id}; loads back: {Services.Attachments.Load(id) is not null}; bad id rejected: {Services.Attachments.Load("att_../../x") is null}");
                        var share = new Services.ShareService(null, Services.Vision.Create(settings.Assistant, credential));
                        var (message, said) = await share.ComposeAsync(input.StartsWith("http") ? "" : input, [id]);
                        sb.AppendLine($"User text for the guards: {said}").AppendLine("Agent message:").AppendLine(message);
                    }
                }
                catch (Exception ex) { sb.AppendLine($"{ex.GetType().Name}: {ex.Message}"); }
                File.WriteAllText(rest.ElementAtOrDefault(0) ?? Path.Combine(Path.GetTempPath(), "share-test.txt"), sb.ToString());
                Environment.Exit(0);
            });
            return;
        }

        if (cl.Contains("--pmcollab-login", StringComparer.OrdinalIgnoreCase) || cl.Contains("--pmcollab-tools", StringComparer.OrdinalIgnoreCase))
        {
            _ = Task.Run(async () =>
            {
                var log = Path.Combine(Path.GetDirectoryName(TasksPath)!, "pmcollab.log");
                try
                {
                    var mcp = new Services.PmCollabMcp("https://dev1.pmcollab.ai/mcp/pmc");
                    if (cl.Contains("--pmcollab-login", StringComparer.OrdinalIgnoreCase))
                        File.AppendAllText(log, $"{DateTimeOffset.Now:u} {await mcp.SignInAsync()}\n");
                    var outPath = cl.SkipWhile(a => !a.Equals("--pmcollab-tools", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault()
                                  ?? Path.Combine(Path.GetTempPath(), "pmcollab-tools.json");
                    var tools = await mcp.ListToolsAsync();
                    File.WriteAllText(outPath, tools.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                    File.AppendAllText(log, $"{DateTimeOffset.Now:u} {tools.Count} tools listed to {outPath}\n");
                }
                catch (Exception ex) { File.AppendAllText(log, $"{DateTimeOffset.Now:u} {ex.GetType().Name}: {ex.Message}\n"); }
                Environment.Exit(0);
            });
            return;
        }

        // Context.dev MCP, for checking (works whether or not assistant.contextDev is on):
        // "--contextdev-tools <out.json>" lists the tools; "--contextdev-call <tool> <args.json> <out.json>" makes one call.
        if (cl.Contains("--contextdev-tools", StringComparer.OrdinalIgnoreCase) || cl.Contains("--contextdev-call", StringComparer.OrdinalIgnoreCase))
        {
            _ = Task.Run(async () =>
            {
                var json = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
                try
                {
                    var mcp = Services.ContextDevMcp.Create() ?? throw new InvalidOperationException("No context-dev-key.txt");
                    if (cl.Contains("--contextdev-call", StringComparer.OrdinalIgnoreCase))
                    {
                        var rest = cl.SkipWhile(x => !x.Equals("--contextdev-call", StringComparison.OrdinalIgnoreCase)).Skip(1).ToList();
                        var args = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(rest[1]))!.AsObject();
                        var result = await mcp.CallToolAsync(rest[0], args);
                        File.WriteAllText(rest[2], result?.ToJsonString(json) ?? "null");
                        Services.ContextDevMcp.Log($"cli {rest[0]}", result?["isError"]?.GetValue<bool>() != true);
                    }
                    else
                    {
                        var outPath = cl.SkipWhile(a => !a.Equals("--contextdev-tools", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault()
                                      ?? Path.Combine(Path.GetTempPath(), "contextdev-tools.json");
                        var tools = await mcp.ListToolsAsync();
                        File.WriteAllText(outPath, tools.ToJsonString(json));
                        Services.ContextDevMcp.Log($"cli tools/list ({tools.Count} tools)", true);
                    }
                }
                catch (Exception ex) { Services.ContextDevMcp.Log("cli", false, $"{ex.GetType().Name}: {ex.Message}"); }
                Environment.Exit(0);
            });
            return;
        }

        // "--mail-count": Inbox messages per day for the last 30 days (and the folder totals) to mail-count.txt, for checking catch-up.
        if (cl.Contains("--mail-count", StringComparer.OrdinalIgnoreCase))
        {
            _ = Task.Run(async () =>
            {
                var outPath = Path.Combine(Path.GetDirectoryName(TasksPath)!, "mail-count.txt");
                var lines = new List<string>();
                try
                {
                    var cal = new Services.CalendarService();
                    var inbox = await cal.MailGraphAsync("CTC", HttpMethod.Get, "me/mailFolders/inbox?$select=totalItemCount,unreadItemCount,childFolderCount");
                    lines.Add($"inbox total {inbox?["totalItemCount"]}, unread {inbox?["unreadItemCount"]}, child folders {inbox?["childFolderCount"]}");
                    var since = DateTimeOffset.UtcNow.AddDays(-30);
                    var days = new SortedDictionary<string, int>();
                    string? url = $"me/mailFolders/inbox/messages?$filter=receivedDateTime ge {since:yyyy-MM-ddTHH:mm:ssZ}&$select=receivedDateTime&$top=500";
                    var total = 0;
                    while (url is not null)
                    {
                        var res = await cal.MailGraphAsync("CTC", HttpMethod.Get, url);
                        foreach (var m in res?["value"]?.AsArray() ?? [])
                        {
                            var d = DateTimeOffset.Parse(m!["receivedDateTime"]!.GetValue<string>()).ToLocalTime().ToString("MM-dd");
                            days[d] = days.GetValueOrDefault(d) + 1; total++;
                        }
                        url = res?["@odata.nextLink"]?.GetValue<string>()?.Replace("https://graph.microsoft.com/v1.0/", "");
                    }
                    lines.Add($"last 30 days in Inbox: {total}");
                    lines.AddRange(days.Select(kv => $"{kv.Key} {kv.Value}"));
                }
                catch (Exception ex) { lines.Add(ex.Message); }
                File.WriteAllLines(outPath, lines);
                Environment.Exit(0);
            });
            return;
        }

        // "--mail-lists": writes the To/Cc addresses of recent Inbox mail (with counts) to mail-lists.txt, to find list addresses.
        if (cl.Contains("--mail-lists", StringComparer.OrdinalIgnoreCase))
        {
            _ = Task.Run(async () =>
            {
                var outPath = Path.Combine(Path.GetDirectoryName(TasksPath)!, "mail-lists.txt");
                try
                {
                    var cal = new Services.CalendarService();
                    var counts = new Dictionary<string, (int N, string Sample)>();
                    string? url = "me/mailFolders/inbox/messages?$top=100&$select=subject,toRecipients,ccRecipients";
                    for (var page = 0; page < 3 && url is not null; page++)
                    {
                        var res = await cal.MailGraphAsync("CTC", HttpMethod.Get, url);
                        foreach (var m in res?["value"]?.AsArray() ?? [])
                            foreach (var r in (m?["toRecipients"]?.AsArray() ?? []).Concat(m?["ccRecipients"]?.AsArray() ?? []))
                            {
                                var key = $"{r?["emailAddress"]?["name"]} <{r?["emailAddress"]?["address"]}>";
                                counts[key] = (counts.GetValueOrDefault(key).N + 1, counts.GetValueOrDefault(key).Sample ?? m?["subject"]?.ToString() ?? "");
                            }
                        url = res?["@odata.nextLink"]?.GetValue<string>()?.Replace("https://graph.microsoft.com/v1.0/", "");
                    }
                    File.WriteAllLines(outPath, counts.OrderByDescending(c => c.Value.N).Take(60).Select(c => $"{c.Value.N}\t{c.Key}\t{c.Value.Sample}"));
                }
                catch (Exception ex) { File.WriteAllText(outPath, ex.Message); }
                Environment.Exit(0);
            });
            return;
        }

        // Mail sign-in: "--mail-login CTC" adds mail permission to that calendar account (for mail triage).
        if (cl.Contains("--mail-login", StringComparer.OrdinalIgnoreCase))
        {
            var label = cl.SkipWhile(a => !a.Equals("--mail-login", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault() ?? "CTC";
            _ = Task.Run(async () =>
            {
                var log = Path.Combine(Path.GetDirectoryName(TasksPath)!, "mail.log");
                try
                {
                    var who = await new Services.CalendarService().SignInAsync(label, withMail: true);
                    var me = await new Services.CalendarService().MailGraphAsync(label, HttpMethod.Get, "me/mailFolders/inbox?$select=totalItemCount,unreadItemCount");
                    File.AppendAllText(log, $"{DateTimeOffset.Now:u} {label} mail signed in as {who}; inbox {me?["totalItemCount"]} items\n");
                }
                catch (Exception ex) { File.AppendAllText(log, $"{DateTimeOffset.Now:u} {ex.GetType().Name}: {ex.Message}\n"); }
                Environment.Exit(0);
            });
            return;
        }

        // Calendar sign-in: "--calendar-login CTC" opens the browser to sign in that M365 account once.
        if (cl.Contains("--calendar-login", StringComparer.OrdinalIgnoreCase))
        {
            var label = cl.SkipWhile(a => !a.Equals("--calendar-login", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault() ?? "Calendar";
            _ = Task.Run(async () =>
            {
                var log = Path.Combine(Path.GetDirectoryName(TasksPath)!, "calendar.log");
                try { File.AppendAllText(log, $"{DateTimeOffset.Now:u} {label} signed in as {await new Services.CalendarService().SignInAsync(label)}\n"); }
                catch (Exception ex) { File.AppendAllText(log, $"{DateTimeOffset.Now:u} {label} sign-in failed: {ex.Message}\n"); }
                Environment.Exit(0);
            });
            return;
        }

        var (settings, createdNew) = AppSettings.Load();
        UiScale.Apply(Resources, settings.Display.UiScale);
        _windowed = true;
        _window = new MainWindow(settings, createdNew);
        _window.Activate();
    }
}
