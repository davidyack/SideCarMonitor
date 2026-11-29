using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace SideCarDesk.Services;

/// <summary>
/// The same pairing the phone got from the kiosk's QR code: where to reach the kiosk (home first,
/// then Tailscale), the pairing key, and the SHA-256 of the kiosk's TLS certificate.
/// </summary>
public sealed record Pairing(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("url")] string? Url,
    [property: JsonPropertyName("urls")] List<string>? Urls,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("cert")] string Cert)
{
    /// <summary>All addresses to try, in order.</summary>
    [JsonIgnore]
    public List<string> Addresses => (Urls is { Count: > 0 } ? Urls : [Url ?? ""])
        .Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.TrimEnd('/')).Distinct().ToList();

    /// <summary>
    /// Reads a pairing from the QR payload JSON, or from the phone's shared_prefs/pairing.xml
    /// (where the JSON sits XML-escaped in &lt;string name="pairing"&gt;).
    /// </summary>
    public static Pairing? Parse(string text)
    {
        text = text.Trim().TrimStart('﻿');
        if (text.StartsWith('<'))
        {
            try
            {
                text = XDocument.Parse(text).Descendants("string")
                    .FirstOrDefault(e => (string?)e.Attribute("name") == "pairing")?.Value ?? "";
            }
            catch (System.Xml.XmlException) { return null; }
        }
        try
        {
            var p = JsonSerializer.Deserialize<Pairing>(text);
            return p is { Key.Length: >= 32, Cert.Length: 64 } && p.Addresses.Count > 0 ? p : null;
        }
        catch (JsonException) { return null; }
    }

    public string Encode() => JsonSerializer.Serialize(this);
}

/// <summary>Keeps the pairing DPAPI-encrypted (this Windows user only) in %LOCALAPPDATA%\SideCarDesk.</summary>
public static class PairingStore
{
    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideCarDesk");

    private static string FilePath => Path.Combine(Folder, "pairing.bin");

    public static Pairing? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var json = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser);
            return Pairing.Parse(Encoding.UTF8.GetString(json));
        }
        catch (CryptographicException) { return null; }
    }

    public static void Save(Pairing p)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(p.Encode()), null, DataProtectionScope.CurrentUser));
    }

    public static void Clear() => File.Delete(FilePath);
}
