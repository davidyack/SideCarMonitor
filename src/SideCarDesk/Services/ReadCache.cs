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
