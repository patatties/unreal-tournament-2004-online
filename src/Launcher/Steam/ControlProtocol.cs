using System.Globalization;
using System.Text;

namespace UT2004Online.Steam;

/// <summary>
/// Regelprotocol tussen game (UnrealScript TcpLink) en sidecar. Zie docs\sidecar-protocol.md.
/// Een regel = <c>WERKWOORD [arg ...] [sleutel=waarde ...]</c>, gescheiden door spaties.
/// Waarden zijn ge-escaped: alles buiten zichtbaar ASCII, plus spatie, '%' en '=', wordt %XX (tot U+00FF) of %uXXXX.
/// </summary>
public static class ControlProtocol
{
    /// <summary>Versie van dit regelprotocol (los van <see cref="LobbyMeta.ModProtocol"/>).</summary>
    public const int Version = 1;

    /// <summary>UnrealScript-strings en TcpLink-buffers: regels kort houden.</summary>
    public const int MaxLine = 1000;
    public const int MaxValue = 64;
    /// <summary>Meldingen (msg, reason) mogen langer zijn: Nederlandse foutteksten passen niet in 64 tekens.</summary>
    public const int MaxText = 240;

    public static string Escape(string? s, int max = MaxValue)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.Length > max) s = s[..max];
        var sb = new StringBuilder(s.Length + 8);
        foreach (var c in s)
        {
            if (c > 0x20 && c < 0x7F && c != '%' && c != '=') sb.Append(c);
            else if (c <= 0xFF) sb.Append('%').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
            else sb.Append("%u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    public static string Unescape(string s)
    {
        if (s.IndexOf('%') < 0) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '%')
            {
                if (i + 6 <= s.Length && (s[i + 1] == 'u' || s[i + 1] == 'U')
                    && int.TryParse(s.AsSpan(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var u))
                { sb.Append((char)u); i += 5; continue; }
                if (i + 3 <= s.Length && int.TryParse(s.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                { sb.Append((char)b); i += 2; continue; }
            }
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    public static string Format(string verb, params (string Key, object? Value)[] kv) => Format(verb, Array.Empty<string>(), kv);

    public static string Format(string verb, IEnumerable<string> args, params (string Key, object? Value)[] kv)
    {
        var sb = new StringBuilder(verb);
        foreach (var a in args) sb.Append(' ').Append(Escape(a, MaxLine));
        foreach (var (k, v) in kv)
        {
            var val = v switch
            {
                null => "",
                bool b => b ? "1" : "0",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => v.ToString() ?? "",
            };
            sb.Append(' ').Append(k).Append('=').Append(Escape(val, k is "msg" or "reason" or "url" ? MaxText : MaxValue));
        }
        var line = sb.ToString();
        return line.Length > MaxLine ? line[..MaxLine] : line;
    }

    public static ControlMessage? Parse(string? line)
    {
        if (line == null) return null;
        line = line.Trim();
        if (line.Length == 0) return null;
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var msg = new ControlMessage(parts[0].ToUpperInvariant());
        for (int i = 1; i < parts.Length; i++)
        {
            var p = parts[i];
            int eq = p.IndexOf('=');
            if (eq > 0) msg.Values[p[..eq].ToLowerInvariant()] = Unescape(p[(eq + 1)..]);
            else msg.Args.Add(Unescape(p));
        }
        return msg;
    }
}

public sealed class ControlMessage(string verb)
{
    public string Verb { get; } = verb;
    public List<string> Args { get; } = new();
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string Arg(int i) => i < Args.Count ? Args[i] : "";
    public string Get(string key, string def = "") => Values.TryGetValue(key, out var v) ? v : def;
    public int GetInt(string key, int def = 0) => int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : def;
}
