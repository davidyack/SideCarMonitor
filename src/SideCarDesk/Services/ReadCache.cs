using System.Security.Cryptography;
using System.Text;

namespace SideCarDesk.Services;

/// <summary>
/// The last good answer for each GET (keyed by path + query), so pages keep their data through outages,
/// like the phone's read cache. Files in %LOCALAPPDATA%\SideCarDesk\cache; the oldest go past 25 MB.
/// </summary>
public static class ReadCache
{
    private const long MaxBytes = 25L * 1024 * 1024;
    private static readonly string Folder = Path.Combine(PairingStore.Folder, "cache");
    private static readonly object Gate = new();

    public sealed record Entry(string Text, DateTime At);

    private static string FileFor(string path) =>
        Path.Combine(Folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..32] + ".json");

    public static Entry? Get(string path)
    {
        var file = FileFor(path);
        lock (Gate)
        {
            if (!File.Exists(file)) return null;
            return new Entry(File.ReadAllText(file), File.GetLastWriteTime(file));
        }
    }

    /// <summary>When the kiosk last answered (the newest saved copy), or null if nothing is saved.</summary>
    public static DateTime? NewestAt()
    {
        lock (Gate)
            return Directory.Exists(Folder) ? new DirectoryInfo(Folder).GetFiles("*.json").Select(f => (DateTime?)f.LastWriteTime).Max() : null;
    }

    /// <summary>"Kiosk offline · 72 hours old" (minutes under an hour, days from 4 days).</summary>
    public static string OfflineLine(DateTime? savedAt)
    {
        if (savedAt is not { } at) return "Kiosk offline · nothing saved yet";
        var age = DateTime.Now - at;
        var old = age.TotalMinutes < 60 ? $"{Math.Max(1, (int)age.TotalMinutes)} min old"
            : age.TotalHours < 96 ? $"{(int)age.TotalHours} {((int)age.TotalHours == 1 ? "hour" : "hours")} old"
            : $"{(int)age.TotalDays} days old";
        return $"Kiosk offline · {old}";
    }

    /// <summary>Forgets a saved answer (e.g. a chat deleted for good, so it doesn't come back offline).</summary>
    public static void Remove(string path)
    {
        lock (Gate)
            try { File.Delete(FileFor(path)); } catch (IOException) { }
    }

    public static void Put(string path, string text)
    {
        lock (Gate)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FileFor(path), text);
            var files = new DirectoryInfo(Folder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            long total = 0;
            foreach (var f in files)
                if ((total += f.Length) > MaxBytes) f.Delete();
        }
    }
}
