namespace UT2004Online;

public enum IniOp { Set, List, Add, Remove, Clear }

/// <summary>Eén opdracht uit een ini-template. <see cref="Id"/> identificeert opdracht + waarde(n), voor het her-samenvoegen.</summary>
public sealed record IniDirective(IniOp Op, string Section, string Key, IReadOnlyList<string> Values)
{
    public string Id => $"{Op}|{Section.ToLowerInvariant()}|{Key.ToLowerInvariant()}|{string.Join("\u0001", Values)}";

    public bool ApplyTo(IniDocument d) => Op switch
    {
        IniOp.Set => d.Set(Section, Key, Values[0]),
        IniOp.List => d.SetList(Section, Key, Values),
        IniOp.Add => Values.Aggregate(false, (c, v) => d.AddUnique(Section, Key, v) | c),
        IniOp.Remove => Values.Aggregate(false, (c, v) => d.RemoveValue(Section, Key, v) | c),
        IniOp.Clear => d.RemoveKey(Section, Key),
        _ => false,
    };
}

/// <summary>
/// Ini-template (config\*.ini.template) = lijst overrides bovenop Default.ini/DefUser.ini van de game.
///
/// Syntax per regel, binnen een [Sectie]:
///   Sleutel=Waarde     vervangen: alle bestaande regels met die sleutel worden één regel met deze waarde.
///                      Staat dezelfde sleutel meerdere keren in dezelfde sectie van de template,
///                      dan is het een lijst en vervangt de template de hele lijst (bv. alle Paths=).
///   +Sleutel=Waarde    toevoegen aan een lijst (Paths=, EditPackages=, ServerPackages=, ServerActors=, ...),
///                      alleen als die waarde er nog niet staat. De rest van de lijst blijft.
///   -Sleutel=Waarde    die waarde uit de lijst halen.
///   !Sleutel           alle regels met die sleutel weghalen.
///   ; ...              commentaar. Lege regels worden overgeslagen.
/// </summary>
public static class IniTemplate
{
    public static List<IniDirective> Parse(string text)
    {
        var result = new List<IniDirective>();
        var sets = new Dictionary<string, (int Index, string Section, string Key, List<string> Values)>();
        string? section = null;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var t = raw.Trim();
            if (t.Length == 0 || t[0] == ';' || t[0] == '#') continue;
            if (IniDocument.IsHeader(t, out var name)) { section = name; continue; }
            if (section == null) continue; // sleutels buiten een sectie negeren
            char op = t[0];
            if (op == '!')
            {
                var k = t[1..].TrimEnd('=').Trim();
                if (k.Length > 0) result.Add(new(IniOp.Clear, section, k, []));
                continue;
            }
            var body = op is '+' or '-' ? t[1..] : t;
            int eq = body.IndexOf('=');
            if (eq <= 0) continue;
            var key = body[..eq].Trim();
            var value = body[(eq + 1)..].Trim();
            if (op == '+') { result.Add(new(IniOp.Add, section, key, [value])); continue; }
            if (op == '-') { result.Add(new(IniOp.Remove, section, key, [value])); continue; }
            var id = section.ToLowerInvariant() + "|" + key.ToLowerInvariant();
            if (sets.TryGetValue(id, out var s)) s.Values.Add(value);
            else
            {
                sets[id] = (result.Count, section, key, [value]);
                result.Add(null!); // plaatshouder, volgorde bewaren
            }
        }
        foreach (var s in sets.Values)
            result[s.Index] = new(s.Values.Count > 1 ? IniOp.List : IniOp.Set, s.Section, s.Key, s.Values);
        return result;
    }

    /// <summary>
    /// Past de template toe. Zonder vorige template (eerste keer): alles. Met vorige template: alleen opdrachten
    /// die nieuw of gewijzigd zijn sinds de vorige keer, zodat wat de speler zelf veranderde blijft staan.
    /// Geeft de toegepaste opdrachten terug.
    /// </summary>
    public static List<IniDirective> Merge(IniDocument doc, string templateText, string? previousTemplateText)
    {
        var now = Parse(templateText);
        var before = previousTemplateText == null ? null : Parse(previousTemplateText).Select(d => d.Id).ToHashSet();
        var applied = new List<IniDirective>();
        foreach (var d in now)
        {
            if (before != null && before.Contains(d.Id)) continue;
            d.ApplyTo(doc);
            applied.Add(d);
        }
        return applied;
    }
}
