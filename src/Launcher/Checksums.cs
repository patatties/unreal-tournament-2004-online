using System.Security.Cryptography;

namespace UT2004Online;

public static class Checksums
{
    /// <summary>Parseert checksums.txt ("sha256  bestand" of "sha256 *bestand"). Sleutels zijn case-insensitive.</summary>
    public static Dictionary<string, string> Parse(string text)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int sp = line.IndexOfAny([' ', '\t']);
            if (sp != 64) continue;
            var hash = line[..64].ToLowerInvariant();
            if (!IsHex(hash)) continue;
            var name = line[(sp + 1)..].Trim().TrimStart('*').Trim();
            name = name.Replace('\\', '/');
            int slash = name.LastIndexOf('/');
            if (slash >= 0) name = name[(slash + 1)..];
            if (name.Length > 0) d[name] = hash;
        }
        return d;
    }

    private static bool IsHex(string s) => s.All(Uri.IsHexDigit);

    public static string Sha256File(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    public static bool Verify(string path, string expectedHex) =>
        string.Equals(Sha256File(path), expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
}
