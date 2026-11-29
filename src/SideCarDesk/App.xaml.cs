using Microsoft.UI.Xaml;
using SideCarDesk.Services;

namespace SideCarDesk;

public partial class App : Application
{
    private Window? _window;

    public App() => InitializeComponent();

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

        _window = new MainWindow();
        _window.Activate();
    }
}
