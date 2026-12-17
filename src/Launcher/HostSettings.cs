using System.Globalization;
using System.Text.RegularExpressions;

namespace UT2004Online;

/// <summary>Gecontroleerde instellingen voor --host. Alles wat in de map-URL komt, is streng gefilterd (geen ? = # / spaties).</summary>
public sealed partial record HostSettings(string Map, string GameClass, string GameName, int MaxPlayers, string? ServerName, bool FriendsOnly)
{
    public const string DefaultMap = "DM-Rankin";
    public const int DefaultMaxPlayers = 8, MinPlayers = 2, MaxMaxPlayers = 32, MaxNameLength = 40;

    private sealed record GameTypeInfo(string Class, string Name, string Prefix, string? Map, string[] Aliases);

    private static readonly GameTypeInfo[] GameTypes =
    [
        // De eerste per prefix is het standaard-speltype voor maps met die prefix.
        new("XGame.xDeathMatch", "DeathMatch", "DM", DefaultMap, ["DM"]),
        new("XGame.xTeamGame", "Team DeathMatch", "DM", DefaultMap, ["TDM"]),
        new("XGame.xCTFGame", "Capture the Flag", "CTF", "CTF-FaceClassic", ["CTF"]),
        new("XGame.InstagibCTF", "Instagib CTF", "CTF", "CTF-FaceClassic", ["ICTF"]),
        new("Onslaught.ONSOnslaughtGame", "Onslaught", "ONS", "ONS-Torlan", ["ONS"]),
        new("UT2k4Assault.ASGameInfo", "Assault", "AS", "AS-Convoy", ["AS"]),
        new("XGame.xBombingRun", "Bombing Run", "BR", "BR-Anubis", ["BR"]),
        new("XGame.xDoubleDom", "Double Domination", "DOM", "DOM-Core", ["DOM", "DOM2"]),
        new("XGame.xVehicleCTFGame", "Vehicle CTF", "VCTF", null, ["VCTF"]),
        new("BonusPack.xMutantGame", "Mutant", "DM", DefaultMap, ["MUT"]),
        new("BonusPack.xLastManStandingGame", "Last Man Standing", "DM", DefaultMap, ["LMS"]),
        new("SkaarjPack.Invasion", "Invasion", "DM", DefaultMap, ["INV"]),
    ];

    /// <summary>De map-URL voor een listen server, zoals de Host Game-pagina van de game hem maakt.</summary>
    public string Url => $"{Map}?Game={GameClass}?MaxPlayers={MaxPlayers}?Listen";

    /// <summary>Null + melding als een optie niet klopt. <paramref name="mapExists"/>: staat Maps\&lt;map&gt;.ut2 in de game?</summary>
    public static HostSettings? TryCreate(Options o, Func<string, bool> mapExists, out string error)
    {
        error = "";
        var map = o.HostMap;
        if (map != null)
        {
            if (map.EndsWith(".ut2", StringComparison.OrdinalIgnoreCase)) map = map[..^4];
            if (!MapPattern().IsMatch(map)) { error = "de map bij --map is ongeldig (geen spaties, ? of mappen; bijvoorbeeld DM-Rankin)"; return null; }
        }

        GameTypeInfo? known;
        string cls;
        if (o.HostGameType != null)
        {
            var t = o.HostGameType;
            known = GameTypes.FirstOrDefault(g => Same(g.Class, t) || Same(g.Class[(g.Class.IndexOf('.') + 1)..], t)
                || Same(g.Name.Replace(" ", ""), t.Replace(" ", "")) || g.Aliases.Any(a => Same(a, t)));
            if (known == null && !ClassPattern().IsMatch(t))
            { error = "het speltype bij --gametype is onbekend (bijvoorbeeld DeathMatch, TDM, CTF, ONS of Pakket.Klasse)"; return null; }
            cls = known?.Class ?? t;
        }
        else
        {
            // Zonder --gametype: het speltype dat bij de map hoort (CTF-... = Capture the Flag), anders DeathMatch.
            var prefix = map?.Split('-')[0];
            known = GameTypes.FirstOrDefault(g => prefix != null && Same(g.Prefix, prefix)) ?? GameTypes[0];
            cls = known.Class;
        }

        map ??= known == null ? DefaultMap : known.Map;
        if (map == null) { error = $"geef bij {known!.Name} een map op met --map"; return null; }
        if (!mapExists(map)) { error = $"de map {map} staat niet in deze UT2004-installatie"; return null; }

        int max = DefaultMaxPlayers;
        if (o.HostMaxPlayers != null && (!int.TryParse(o.HostMaxPlayers, NumberStyles.None, CultureInfo.InvariantCulture, out max) || max is < MinPlayers or > MaxMaxPlayers))
        { error = $"--max-players moet een getal van {MinPlayers} tot en met {MaxMaxPlayers} zijn"; return null; }

        // De naam komt nooit in een URL; hij gaat ge-escaped via de sidecar naar de lobby en de game.
        var name = o.HostName?.Trim();
        if (name != null && (name.Length is 0 or > MaxNameLength || name.Any(c => char.IsControl(c) || c is '"' or '\\')))
        { error = $"de naam bij --name moet 1 tot {MaxNameLength} tekens zijn, zonder \" of \\"; return null; }

        return new(map, cls, known?.Name ?? cls[(cls.IndexOf('.') + 1)..], max, name, o.FriendsOnly);
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9_\-\[\]()!'+]{0,63}\z")] private static partial Regex MapPattern();
    [GeneratedRegex(@"\A[A-Za-z][A-Za-z0-9_]{0,31}\.[A-Za-z][A-Za-z0-9_]{0,31}\z")] private static partial Regex ClassPattern();
}
