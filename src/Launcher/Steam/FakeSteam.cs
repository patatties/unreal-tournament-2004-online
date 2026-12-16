using System.Collections.Concurrent;

namespace UT2004Online.Steam;

/// <summary>
/// Nep-"Steam" in één proces: lobbies, metadata, leden, uitnodigingen en een datagram-transport.
/// Voor unit-tests, de relay-integratietest en <c>UT2004ONLINE_STEAM_FAKE=1</c> (screenshots zonder Steam).
/// </summary>
public sealed class FakeSteamNetwork
{
    internal sealed class Lobby
    {
        public ulong Id, Owner;
        public LobbyVisibility Visibility;
        public int MaxMembers;
        public bool Joinable = true;
        public readonly Dictionary<string, string> Data = new(StringComparer.Ordinal);
        public readonly List<ulong> Members = new();
    }

    internal readonly object Lock = new();
    internal readonly Dictionary<ulong, Lobby> Lobbies = new();
    internal readonly Dictionary<ulong, FakeSteamBackend> Users = new();
    private ulong _nextLobby = 109775240000000000UL;

    /// <summary>Kunstmatig pakketverlies (0..1), voor robuustheidstests.</summary>
    public double DropRate { get; set; }
    private readonly Random _rng = new(1234);

    public FakeSteamBackend CreateUser(ulong steamId, string name, IEnumerable<ulong>? friends = null)
    {
        var b = new FakeSteamBackend(this, steamId, name, friends);
        lock (Lock) Users[steamId] = b;
        return b;
    }

    internal ulong NewLobbyId() { lock (Lock) return ++_nextLobby; }

    /// <summary>Een lobby van een "andere" speler die niet echt bestaat (demo/tests van de lijst).</summary>
    public ulong AddStaticLobby(ulong owner, IDictionary<string, string> data, int members = 1, LobbyVisibility vis = LobbyVisibility.Public)
    {
        var id = NewLobbyId();
        lock (Lock)
        {
            var l = new Lobby { Id = id, Owner = owner, Visibility = vis, MaxMembers = LobbyMeta.DefaultMaxMembers };
            foreach (var kv in data) l.Data[kv.Key] = kv.Value;
            l.Members.Add(owner);
            for (int i = 1; i < members; i++) l.Members.Add(owner + (ulong)i);
            Lobbies[id] = l;
        }
        return id;
    }

    internal bool Route(ulong from, ulong to, ReadOnlySpan<byte> data)
    {
        FakeSteamBackend? target;
        lock (Lock)
        {
            if (!Users.TryGetValue(to, out target)) return false;
            if (DropRate > 0 && _rng.NextDouble() < DropRate) return true; // "verzonden", maar kwijt
        }
        target.Incoming(from, data.ToArray());
        return true;
    }

    internal void Post(ulong to, Action<FakeSteamBackend> a)
    {
        FakeSteamBackend? t;
        lock (Lock) Users.TryGetValue(to, out t);
        t?.Enqueue(() => a(t));
    }
}

public sealed class FakeSteamBackend : ISteamBackend, IPeerTransport
{
    private readonly FakeSteamNetwork _net;
    private readonly ConcurrentQueue<Action> _pending = new();
    private readonly ConcurrentQueue<(ulong From, byte[] Data)> _inbox = new();
    private readonly ConcurrentDictionary<ulong, bool> _accepted = new();
    private readonly ConcurrentDictionary<ulong, ConcurrentQueue<byte[]>> _held = new();
    private readonly HashSet<ulong> _friends;
    private bool _disposed;

    public FakeSteamBackend(FakeSteamNetwork net, ulong id, string name, IEnumerable<ulong>? friends)
    {
        _net = net;
        LocalSteamId = id;
        PersonaName = name;
        _friends = friends != null ? new HashSet<ulong>(friends) : new HashSet<ulong>();
    }

    public bool IsAvailable => !_disposed;
    public string UnavailableReason => _disposed ? "afgesloten" : "";
    public ulong LocalSteamId { get; }
    public string PersonaName { get; }
    public IPeerTransport Transport => this;
    public Dictionary<string, string?> RichPresence { get; } = new();
    public int InviteDialogsOpened { get; private set; }
    /// <summary>Test: Steam antwoordt niet meer (lobby-resultaten blijven weg).</summary>
    public bool Silent { get; set; }

    public event Action<ulong>? JoinRequested;
    public event Action<ulong, ulong>? InviteReceived;
    public event Action<ulong, ulong, bool>? LobbyMemberChanged;
    public event Action<ulong>? SessionRequested;

    internal void Enqueue(Action a) => _pending.Enqueue(a);

    /// <summary>Resultaat van een lobby-aanroep; bij <see cref="Silent"/> vastgehouden tot <see cref="ReleaseAnswers"/>.</summary>
    private void Answer(Action a) { if (Silent) _heldAnswers.Enqueue(a); else Enqueue(a); }
    private readonly ConcurrentQueue<Action> _heldAnswers = new();

    /// <summary>Test: de vastgehouden antwoorden komen alsnog binnen (te laat).</summary>
    public void ReleaseAnswers() { Silent = false; while (_heldAnswers.TryDequeue(out var a)) Enqueue(a); }

    public void RunFrame()
    {
        // Alleen wat er bij het begin van de ronde klaarstond (zoals Steam: resultaten komen een frame later).
        int n = _pending.Count;
        for (int i = 0; i < n && _pending.TryDequeue(out var a); i++) a();
    }

    // --- Lobbies ----------------------------------------------------------------------------------------------
    public void CreateLobby(LobbyVisibility visibility, int maxMembers, Action<ulong, string?> done)
    {
        var id = _net.NewLobbyId();
        lock (_net.Lock)
        {
            var l = new FakeSteamNetwork.Lobby { Id = id, Owner = LocalSteamId, Visibility = visibility, MaxMembers = maxMembers };
            l.Members.Add(LocalSteamId);
            _net.Lobbies[id] = l;
        }
        Answer(() => done(id, null));
    }

    public void RequestLobbyList(IReadOnlyList<KeyValuePair<string, string>> stringFilters, Action<IReadOnlyList<ulong>> done)
    {
        List<ulong> ids;
        lock (_net.Lock)
        {
            ids = _net.Lobbies.Values
                .Where(l => l.Joinable || l.Owner == LocalSteamId)
                .Where(l => l.Visibility == LobbyVisibility.Public || _friends.Contains(l.Owner))
                .Where(l => stringFilters.All(f => l.Data.TryGetValue(f.Key, out var v) && v == f.Value))
                .Select(l => l.Id).ToList();
        }
        Enqueue(() => done(ids));
    }

    public void RequestLobbyData(ulong lobby, Action<bool> done)
    {
        bool exists;
        lock (_net.Lock) exists = _net.Lobbies.ContainsKey(lobby);
        Answer(() => done(exists));
    }

    public void JoinLobby(ulong lobby, Action<bool, string?> done)
    {
        string? err = null;
        List<ulong> others = new();
        lock (_net.Lock)
        {
            if (!_net.Lobbies.TryGetValue(lobby, out var l)) err = "lobby bestaat niet meer";
            else if (!l.Joinable) err = "lobby is (nog) niet joinbaar";
            else if (l.Members.Count >= l.MaxMembers) err = "lobby is vol";
            else
            {
                if (!l.Members.Contains(LocalSteamId)) l.Members.Add(LocalSteamId);
                others = l.Members.Where(m => m != LocalSteamId).ToList();
            }
        }
        if (err == null)
            foreach (var m in others) _net.Post(m, u => u.LobbyMemberChanged?.Invoke(lobby, LocalSteamId, true));
        Answer(() => done(err == null, err));
    }

    public void LeaveLobby(ulong lobby)
    {
        List<ulong> others = new();
        lock (_net.Lock)
        {
            if (!_net.Lobbies.TryGetValue(lobby, out var l)) return;
            l.Members.Remove(LocalSteamId);
            others = l.Members.ToList();
            if (l.Members.Count == 0) _net.Lobbies.Remove(lobby);
            else if (l.Owner == LocalSteamId) l.Owner = l.Members[0]; // zoals Steam: eigenaar gaat over
        }
        foreach (var m in others) _net.Post(m, u => u.LobbyMemberChanged?.Invoke(lobby, LocalSteamId, false));
    }

    public string GetLobbyData(ulong lobby, string key)
    {
        lock (_net.Lock) return _net.Lobbies.TryGetValue(lobby, out var l) && l.Data.TryGetValue(key, out var v) ? v : "";
    }

    public bool SetLobbyData(ulong lobby, string key, string value)
    {
        lock (_net.Lock)
        {
            if (!_net.Lobbies.TryGetValue(lobby, out var l) || l.Owner != LocalSteamId) return false;
            l.Data[key] = value;
            return true;
        }
    }

    public void SetLobbyJoinable(ulong lobby, bool joinable)
    {
        lock (_net.Lock) if (_net.Lobbies.TryGetValue(lobby, out var l) && l.Owner == LocalSteamId) l.Joinable = joinable;
    }

    public ulong GetLobbyOwner(ulong lobby) { lock (_net.Lock) return _net.Lobbies.TryGetValue(lobby, out var l) ? l.Owner : 0; }
    public int GetNumLobbyMembers(ulong lobby) { lock (_net.Lock) return _net.Lobbies.TryGetValue(lobby, out var l) ? l.Members.Count : 0; }
    public bool IsLobbyMember(ulong lobby, ulong user) { lock (_net.Lock) return _net.Lobbies.TryGetValue(lobby, out var l) && l.Members.Contains(user); }

    // --- Vrienden / uitnodigen ------------------------------------------------------------------------------------
    public bool OpenInviteDialog(ulong lobby) { InviteDialogsOpened++; return true; }

    public bool InviteUserToLobby(ulong lobby, ulong user)
    {
        var from = LocalSteamId;
        _net.Post(user, u => u.InviteReceived?.Invoke(lobby, from));
        return true;
    }

    public IReadOnlyList<FriendInfo> GetFriends()
    {
        lock (_net.Lock)
            return _friends.Select(f => new FriendInfo(f, _net.Users.TryGetValue(f, out var u) ? u.PersonaName : $"vriend-{f % 1000}", _net.Users.ContainsKey(f))).ToList();
    }

    public string GetFriendName(ulong user) { lock (_net.Lock) return _net.Users.TryGetValue(user, out var u) ? u.PersonaName : $"speler-{user % 1000}"; }

    public void SetRichPresence(string key, string? value) => RichPresence[key] = value;

    /// <summary>Test: doe alsof de speler in Steam op "Join" klikte.</summary>
    public void SimulateJoinRequest(ulong lobby) => Enqueue(() => JoinRequested?.Invoke(lobby));

    // --- Transport --------------------------------------------------------------------------------------------
    public bool Send(ulong peer, ReadOnlySpan<byte> data) => !_disposed && _net.Route(LocalSteamId, peer, data);

    internal void Incoming(ulong from, byte[] data)
    {
        if (_accepted.ContainsKey(from)) { _inbox.Enqueue((from, data)); return; }
        // Zoals ISteamNetworkingMessages: eerst een sessieverzoek; tot die tijd vasthouden.
        var q = _held.GetOrAdd(from, _ => new ConcurrentQueue<byte[]>());
        bool first = q.IsEmpty;
        if (q.Count < 256) q.Enqueue(data);
        if (first) Enqueue(() => { if (!_accepted.ContainsKey(from)) SessionRequested?.Invoke(from); });
    }

    public int Receive(Action<ulong, ReadOnlySpan<byte>> sink, int max = 256)
    {
        int n = 0;
        while (n < max && _inbox.TryDequeue(out var m)) { sink(m.From, m.Data); n++; }
        return n;
    }

    public void AcceptSession(ulong peer)
    {
        _accepted[peer] = true;
        if (_held.TryRemove(peer, out var q))
            while (q.TryDequeue(out var d)) _inbox.Enqueue((peer, d));
    }

    public void CloseSession(ulong peer)
    {
        _accepted.TryRemove(peer, out _);
        _held.TryRemove(peer, out _);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_net.Lock) _net.Users.Remove(LocalSteamId);
    }

    /// <summary>Demo-netwerk voor <c>UT2004ONLINE_STEAM_FAKE=1</c>: één compatibele en één oude lobby.</summary>
    public static FakeSteamBackend CreateDemo(string modVersion)
    {
        var net = new FakeSteamNetwork();
        var me = net.CreateUser(76561190000000001UL, "Speler (nep-Steam)", new[] { 76561190000000002UL, 76561190000000003UL });
        net.CreateUser(76561190000000002UL, "Vriend Online");
        net.AddStaticLobby(76561190000000002UL, new Dictionary<string, string>
        {
            [LobbyMeta.KeyGame] = LobbyMeta.GameId, [LobbyMeta.KeyProto] = LobbyMeta.Proto, [LobbyMeta.KeyModVersion] = modVersion,
            [LobbyMeta.KeyHost] = "Vriend Online", [LobbyMeta.KeyName] = "Vriend zijn server", [LobbyMeta.KeyMap] = "DM-Rankin",
            [LobbyMeta.KeyGameType] = "DeathMatch", [LobbyMeta.KeyPlayers] = "3", [LobbyMeta.KeyMaxPlayers] = "8", [LobbyMeta.KeyReady] = "1",
        }, members: 3);
        net.AddStaticLobby(76561190000000003UL, new Dictionary<string, string>
        {
            [LobbyMeta.KeyGame] = LobbyMeta.GameId, [LobbyMeta.KeyProto] = "0+3369", [LobbyMeta.KeyModVersion] = "0.0.9",
            [LobbyMeta.KeyHost] = "Oude Versie", [LobbyMeta.KeyName] = "Oude server", [LobbyMeta.KeyMap] = "CTF-FaceClassic",
            [LobbyMeta.KeyGameType] = "Capture the Flag", [LobbyMeta.KeyPlayers] = "6", [LobbyMeta.KeyMaxPlayers] = "12", [LobbyMeta.KeyReady] = "1",
        }, members: 6);
        net.AddStaticLobby(76561190000000004UL, new Dictionary<string, string>
        {
            [LobbyMeta.KeyGame] = "andere-game", [LobbyMeta.KeyProto] = "7", [LobbyMeta.KeyHost] = "Spacewar-speler",
        });
        return me;
    }
}
