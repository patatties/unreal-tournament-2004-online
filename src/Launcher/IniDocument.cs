using System.Text;

namespace UT2004Online;

/// <summary>
/// Unreal-ini als lijst regels, zodat commentaar, volgorde en onbekende regels behouden blijven.
/// Secties en sleutels zijn hoofdletterongevoelig (zoals in de engine). Regels die met ';' beginnen zijn commentaar.
/// Herhaalde sleutels in een sectie (Paths=, Suppress=, EditPackages=, ...) zijn een lijst.
/// </summary>
public sealed class IniDocument
{
    private readonly List<string> _lines;
    public bool Unicode { get; private set; }

    public IniDocument(IEnumerable<string> lines, bool unicode = false)
    {
        _lines = lines.ToList();
        Unicode = unicode;
    }

    public static IniDocument Parse(string text)
    {
        var l = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return new(l.Length > 0 && l[^1] == "" ? l[..^1] : l);
    }

    /// <summary>Leest ANSI (Latin-1, byte-getrouw) of UTF-16 LE met BOM, zoals de engine.</summary>
    public static IniDocument Load(string path)
    {
        var b = File.ReadAllBytes(path);
        bool uni = b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE;
        string text = uni ? Encoding.Unicode.GetString(b, 2, b.Length - 2)
            : b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF ? Encoding.UTF8.GetString(b, 3, b.Length - 3)
            : Encoding.Latin1.GetString(b);
        var d = Parse(text);
        d.Unicode = uni;
        return d;
    }

    public override string ToString() => string.Join("\r\n", _lines) + "\r\n";

    /// <summary>Schrijft ANSI als alles in Latin-1 past, anders UTF-16 LE met BOM (de engine leest beide).</summary>
    public void Save(string path)
    {
        var text = ToString();
        bool needUni = Unicode || text.Any(c => c > 0xFF);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        if (needUni)
        {
            var body = Encoding.Unicode.GetBytes(text);
            var all = new byte[body.Length + 2]; all[0] = 0xFF; all[1] = 0xFE; body.CopyTo(all, 2);
            File.WriteAllBytes(tmp, all);
        }
        else File.WriteAllBytes(tmp, Encoding.Latin1.GetBytes(text));
        File.Move(tmp, path, true);
    }

    public IReadOnlyList<string> Lines => _lines;

    internal static bool IsHeader(string line, out string name)
    {
        var t = line.Trim();
        if (t.Length > 2 && t[0] == '[' && t[^1] == ']') { name = t[1..^1].Trim(); return true; }
        name = "";
        return false;
    }

    internal static bool IsKeyLine(string line, out string key, out string value)
    {
        key = value = "";
        var t = line.TrimStart();
        if (t.Length == 0 || t[0] == ';' || t[0] == '[') return false;
        int eq = t.IndexOf('=');
        if (eq <= 0) return false;
        key = t[..eq].Trim();
        value = t[(eq + 1)..];
        return true;
    }

    /// <summary>Bereik van de sectie: header-index en index na de laatste regel. Null als de sectie ontbreekt.</summary>
    private (int Header, int End)? FindSection(string section)
    {
        for (int i = 0; i < _lines.Count; i++)
        {
            if (!IsHeader(_lines[i], out var n) || !n.Equals(section, StringComparison.OrdinalIgnoreCase)) continue;
            int j = i + 1;
            while (j < _lines.Count && !IsHeader(_lines[j], out _)) j++;
            return (i, j);
        }
        return null;
    }

    private List<int> KeyIndexes(string section, string key)
    {
        var r = new List<int>();
        if (FindSection(section) is not { } s) return r;
        for (int i = s.Header + 1; i < s.End; i++)
            if (IsKeyLine(_lines[i], out var k, out _) && k.Equals(key, StringComparison.OrdinalIgnoreCase)) r.Add(i);
        return r;
    }

    public bool HasSection(string section) => FindSection(section) != null;

    public string? Get(string section, string key)
    {
        var idx = KeyIndexes(section, key);
        if (idx.Count == 0) return null;
        IsKeyLine(_lines[idx[0]], out _, out var v);
        return v;
    }

    public List<string> GetAll(string section, string key) =>
        KeyIndexes(section, key).Select(i => { IsKeyLine(_lines[i], out _, out var v); return v; }).ToList();

    /// <summary>Plek om een nieuwe regel in de sectie te zetten (na de laatste niet-lege regel); maakt de sectie aan als die ontbreekt.</summary>
    private int InsertPoint(string section)
    {
        if (FindSection(section) is { } s)
        {
            int at = s.End;
            while (at - 1 > s.Header && string.IsNullOrWhiteSpace(_lines[at - 1])) at--;
            return at;
        }
        if (_lines.Count > 0 && !string.IsNullOrWhiteSpace(_lines[^1])) _lines.Add("");
        _lines.Add($"[{section}]");
        return _lines.Count;
    }

    /// <summary>Eén waarde: eerste voorkomen vervangen, overige voorkomens weg; anders toevoegen.</summary>
    public bool Set(string section, string key, string value)
    {
        var idx = KeyIndexes(section, key);
        var line = $"{key}={value}";
        if (idx.Count == 1 && IsKeyLine(_lines[idx[0]], out _, out var old) && old == value) return false;
        if (idx.Count == 0) { _lines.Insert(InsertPoint(section), line); return true; }
        var keyName = IsKeyLine(_lines[idx[0]], out var k0, out _) ? k0 : key; // schrijfwijze van de game houden
        _lines[idx[0]] = $"{keyName}={value}";
        for (int n = idx.Count - 1; n >= 1; n--) _lines.RemoveAt(idx[n]);
        return true;
    }

    /// <summary>Hele lijst vervangen: alle regels met deze sleutel weg, de nieuwe lijst op de plek van de eerste.</summary>
    public bool SetList(string section, string key, IReadOnlyList<string> values)
    {
        if (GetAll(section, key).SequenceEqual(values)) return false;
        var idx = KeyIndexes(section, key);
        int at;
        if (idx.Count > 0)
        {
            at = idx[0];
            for (int n = idx.Count - 1; n >= 0; n--) _lines.RemoveAt(idx[n]);
        }
        else at = InsertPoint(section);
        _lines.InsertRange(at, values.Select(v => $"{key}={v}"));
        return true;
    }

    /// <summary>Waarde aan een lijst toevoegen (na het laatste voorkomen), alleen als die er nog niet staat.</summary>
    public bool AddUnique(string section, string key, string value)
    {
        if (GetAll(section, key).Any(v => v.Trim().Equals(value.Trim(), StringComparison.OrdinalIgnoreCase))) return false;
        var idx = KeyIndexes(section, key);
        _lines.Insert(idx.Count > 0 ? idx[^1] + 1 : InsertPoint(section), $"{key}={value}");
        return true;
    }

    /// <summary>Alle regels met deze sleutel en waarde weg.</summary>
    public bool RemoveValue(string section, string key, string value)
    {
        bool changed = false;
        foreach (var i in KeyIndexes(section, key).AsEnumerable().Reverse())
            if (IsKeyLine(_lines[i], out _, out var v) && v.Trim().Equals(value.Trim(), StringComparison.OrdinalIgnoreCase)) { _lines.RemoveAt(i); changed = true; }
        return changed;
    }

    /// <summary>Alle regels met deze sleutel weg; met filter alleen de waarden waarvoor het filter waar is.</summary>
    public bool RemoveKey(string section, string key, Func<string, bool>? where = null)
    {
        bool changed = false;
        foreach (var i in KeyIndexes(section, key).AsEnumerable().Reverse())
            if (IsKeyLine(_lines[i], out _, out var v) && (where == null || where(v))) { _lines.RemoveAt(i); changed = true; }
        return changed;
    }
}
