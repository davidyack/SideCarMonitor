using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace SideCarMonitor.Services;

/// <summary>
/// Pictures sent to the kiosk by the phone or desk (shared to chat, or to Share) so the assistant can look at them:
/// stored as %LOCALAPPDATA%\SideCarMonitor\attachments\att_&lt;12 hex&gt;.&lt;ext&gt; and deleted after 7 days. Ids are checked
/// against that exact pattern, so a request can never name another file.
/// </summary>
public static partial class Attachments
{
    public const long MaxBytes = 15 * 1024 * 1024;
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(7);

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarMonitor", "attachments");

    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/jpeg"] = ".jpg", ["image/png"] = ".png", ["image/webp"] = ".webp",
    };

    [GeneratedRegex("^att_[0-9a-f]{12}$")]
    private static partial Regex IdPattern();

    public static bool IsValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    /// <summary>The image type without parameters ("image/jpeg"), or null when it isn't one we take.</summary>
    public static string? AcceptedMime(string? contentType)
    {
        var mime = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        if (mime == "image/jpg") mime = "image/jpeg";
        return Extensions.ContainsKey(mime) ? mime : null;
    }

    /// <summary>Saves the picture and returns its new id (also clears out pictures older than 7 days).</summary>
    public static string Save(byte[] data, string mime)
    {
        Directory.CreateDirectory(Folder);
        Cleanup();
        var id = "att_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        var path = Path.Combine(Folder, id + Extensions[mime]);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, overwrite: true);
        return id;
    }

    /// <summary>The picture's bytes and type, or null when the id isn't valid or the picture is gone.</summary>
    public static (byte[] Data, string Mime)? Load(string? id)
    {
        if (!IsValidId(id)) return null;
        foreach (var (mime, ext) in Extensions)
        {
            var path = Path.Combine(Folder, id + ext);
            if (!File.Exists(path)) continue;
            if (DateTime.Now - File.GetLastWriteTime(path) > KeepFor) { TryDelete(path); return null; }
            try { return (File.ReadAllBytes(path), mime); }
            catch (IOException) { return null; }
        }
        return null;
    }

    public static void Cleanup()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            foreach (var f in Directory.EnumerateFiles(Folder))
                if (DateTime.Now - File.GetLastWriteTime(f) > KeepFor) TryDelete(f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
