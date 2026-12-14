using System.Text;

namespace UT2004Online;

/// <summary>
/// Spelersnaam uit Steam (persona-naam) overnemen in de user-ini, maar alleen als de speler zelf nog geen naam koos.
/// UT2004 bewaart de naam in User.ini onder [DefaultPlayer] Name= (default "Player"; de menu-instelling en
/// "SetName" schrijven daar ook naartoe via UpdateURL).
/// </summary>
public static class PlayerName
{
    public const string Section = "DefaultPlayer";
    public const string Key = "Name";
    public const string DefaultName = "Player";
    public const int MaxLength = 20; // GameInfo.ChangeName kapt af op 20 tekens

    /// <summary>Tekens die UT2004 in een naam niet aanvaardt of die in URL/ini-opties breken.</summary>
    private const string Forbidden = "?\"%\\[]=;,:|<>*/~^`{}";

    /// <summary>Maakt van een Steam-naam een naam die UT2004 aanvaardt (ASCII, max 20 tekens). Null als er niets bruikbaars overblijft.</summary>
    public static string? Sanitize(string? steamName)
    {
        if (string.IsNullOrWhiteSpace(steamName)) return null;
        var sb = new StringBuilder();
        bool lastSpace = true; // leidende spaties weglaten, dubbele samenvouwen
        foreach (var rune in steamName.Normalize(NormalizationForm.FormD))
        {
            char c = rune;
            if (c == ' ' || c == '\t' || c == '\u00A0') { if (!lastSpace) { sb.Append(' '); lastSpace = true; } continue; }
            if (c < 0x21 || c > 0x7E || Forbidden.IndexOf(c) >= 0) continue; // niet-ASCII (ook losse accenten na FormD), stuurtekens, verboden tekens
            sb.Append(c); lastSpace = false;
        }
        var s = sb.ToString().Trim();
        if (s.Length > MaxLength) s = s[..MaxLength].TrimEnd();
        if (s.Length == 0) return null;
        if (s.Equals(DefaultName, StringComparison.OrdinalIgnoreCase)) return null; // hetzelfde als de default: niets te doen
        return s;
    }

    /// <summary>Alleen de standaardnaam (of leeg/ontbrekend) mag overschreven worden; een zelf gekozen naam nooit.</summary>
    public static bool IsDefault(string? current) =>
        string.IsNullOrWhiteSpace(current) || current.Trim().Equals(DefaultName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Zet de Steam-naam in de user-ini als de huidige naam de default is. True als er geschreven is.</summary>
    public static bool ApplySteamName(string userIni, string? steamName, Log log)
    {
        try
        {
            var name = Sanitize(steamName);
            if (name == null) return false;
            if (!File.Exists(userIni)) return false;
            var doc = IniDocument.Load(userIni);
            var current = doc.Get(Section, Key);
            if (!IsDefault(current)) { log.Info($"Spelersnaam '{current}' blijft (door de speler gekozen)."); return false; }
            doc.Set(Section, Key, name);
            doc.Save(userIni);
            log.Info($"Spelersnaam gezet op Steam-naam '{name}'.");
            return true;
        }
        catch (Exception e) { log.Warn($"Spelersnaam niet gezet: {e.Message}"); return false; }
    }
}
