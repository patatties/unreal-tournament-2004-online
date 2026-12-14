namespace UT2004Online.Steam;

/// <summary>Vaste waarden en regels voor Steam-lobbies (AppID 480 is gedeeld: altijd filteren op game en proto).</summary>
public static class LobbyMeta
{
    public const uint SpacewarAppId = 480;

    /// <summary>Protocolversie van de mod (relay + lobbydata). Ophogen bij elke incompatibele wijziging.</summary>
    public const int ModProtocol = 1;

    /// <summary>Netwerkversie van de engine (OldUnreal 3374, netwerk-compatibel met 3369).</summary>
    public const int EngineVersion = 3374;

    public const string GameId = "unreal-tournament-2004";
    public static string Proto => $"{ModProtocol}+{EngineVersion}";

    public const string KeyGame = "game", KeyProto = "proto", KeyModVersion = "modver", KeyHost = "host",
        KeyName = "name", KeyMap = "map", KeyGameType = "gametype", KeyPlayers = "players",
        KeyMaxPlayers = "maxplayers", KeyReady = "ready";

    public const int DefaultMaxMembers = 16;

    public static bool IsCompatible(string? proto) => string.Equals(proto?.Trim(), Proto, StringComparison.Ordinal);

    /// <summary>Melding voor de speler als een lobby een andere protocolversie heeft.</summary>
    public static string IncompatibleMessage(string? theirModVersion, string? theirProto) =>
        $"Andere modversie ({(string.IsNullOrEmpty(theirModVersion) ? "onbekend" : theirModVersion)}, protocol {(string.IsNullOrEmpty(theirProto) ? "?" : theirProto)}; " +
        $"jij hebt protocol {Proto}). Werk de mod bij (of vraag de host dat te doen).";

    /// <summary>Stringfilters voor RequestLobbyList. Zonder <paramref name="onlyCompatible"/> ook andere versies (grijs in de UI).</summary>
    public static List<KeyValuePair<string, string>> ListFilters(bool onlyCompatible)
    {
        var f = new List<KeyValuePair<string, string>> { new(KeyGame, GameId) };
        if (onlyCompatible) f.Add(new(KeyProto, Proto));
        return f;
    }

    /// <summary>
    /// Laatste controle op een lijst (Steam filtert al op "game", maar een nepnetwerk of oude data niet altijd):
    /// lobbies van een andere game vallen weg, de rest krijgt <see cref="LobbyInfo.Compatible"/>.
    /// </summary>
    public static List<LobbyInfo> Filter(IEnumerable<LobbyInfo> lobbies, bool onlyCompatible) =>
        lobbies.Where(l => l.Game == GameId && (!onlyCompatible || l.Compatible))
               .OrderByDescending(l => l.Compatible).ThenBy(l => l.HostName, StringComparer.OrdinalIgnoreCase).ToList();
}

public sealed record LobbyInfo(
    ulong Id, string Game, string Proto, string ModVersion, string HostName, string ServerName,
    string Map, string GameType, int Players, int MaxPlayers, bool Ready, int Members)
{
    public bool Compatible => LobbyMeta.IsCompatible(Proto);

    public static LobbyInfo From(ulong id, Func<string, string> get, int members)
    {
        static int I(string s) => int.TryParse(s, out var v) ? v : 0;
        return new(id, get(LobbyMeta.KeyGame), get(LobbyMeta.KeyProto), get(LobbyMeta.KeyModVersion), get(LobbyMeta.KeyHost),
            get(LobbyMeta.KeyName), get(LobbyMeta.KeyMap), get(LobbyMeta.KeyGameType), I(get(LobbyMeta.KeyPlayers)),
            I(get(LobbyMeta.KeyMaxPlayers)), get(LobbyMeta.KeyReady) == "1", members);
    }
}
