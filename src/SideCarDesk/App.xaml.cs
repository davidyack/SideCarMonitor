using Microsoft.UI.Xaml;
using SideCarDesk.Services;

namespace SideCarDesk;

public partial class App : Application
{
    private MainWindow? _window;
    private Mutex? _single;
    private EventWaitHandle? _wake;

    public App()
    {
        InitializeComponent();
        // Log anything that would otherwise end the app silently (WinUI only reports 0xc000027b), and keep running
        // when it's a UI-thread exception from a click or a draw rather than a corrupted state.
        UnhandledException += (_, e) =>
        {
            LogCrash("UI", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash("AppDomain", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { LogCrash("Task", e.Exception); e.SetObserved(); };
    }

    /// <summary>Appends the exception to %LOCALAPPDATA%\SideCarDesk\crash.log (newest last, kept under ~1 MB).</summary>
    internal static void LogCrash(string where, Exception? ex)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarDesk");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "crash.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Delete(path);
            File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}: {ex}" + Environment.NewLine + Environment.NewLine);
        }
        catch (Exception) { }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // "--import-pairing <file>": takes the pairing from a file (the phone's pairing JSON, or its
        // shared_prefs/pairing.xml read with adb), saves it encrypted, deletes the file, and exits.
        var cl = Environment.GetCommandLineArgs();
        var i = Array.FindIndex(cl, a => a.Equals("--import-pairing", StringComparison.OrdinalIgnoreCase));
        if (i >= 0)
        {
            var log = Path.Combine(PairingStore.Folder, "import.log");
            Directory.CreateDirectory(PairingStore.Folder);
            try
            {
                var path = cl.ElementAtOrDefault(i + 1) ?? throw new ArgumentException("No file given");
                var p = Pairing.Parse(File.ReadAllText(path)) ?? throw new FormatException("That file doesn't hold a SideCar pairing");
                PairingStore.Save(p);
                File.Delete(path);
                File.AppendAllText(log, $"{DateTimeOffset.Now:u} imported pairing with {p.Addresses.Count} address(es)\n");
            }
            catch (Exception ex) { File.AppendAllText(log, $"{DateTimeOffset.Now:u} import failed: {ex.Message}\n"); }
            Exit();
            return;
        }

        // One copy at a time: a second launch (Start menu, Start with Windows, a notification click) wakes the first.
        _single = new Mutex(true, @"Local\SideCarDesk.Single", out var first);
        _wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SideCarDesk.Wake");
        if (!first) { _wake.Set(); Exit(); return; }

        // "--background" (Start with Windows): start minimized on the taskbar.
        var background = cl.Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));
        _window = new MainWindow();
        _window.Activate();
        if (background) _window.HideToTray(quietly: true);
        var ui = _window.DispatcherQueue;
        new Thread(() => { while (_wake.WaitOne()) ui.TryEnqueue(() => _window.ShowFromTray()); }) { IsBackground = true }.Start();
    }
}
