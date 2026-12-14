using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace UT2004Online.Steam;

public enum SidecarRole { None, Host, Client }

/// <summary>
/// Steam-sidecar in het launcherproces: regelprotocol voor de game (TCP 127.0.0.1), lobbies en de UDP-relay.
/// Alle Steam-aanroepen en alle toestand lopen over één pomp-thread; TCP-threads zetten alleen regels in een wachtrij.
/// Protocol: docs\sidecar-protocol.md.
/// </summary>
public sealed class Sidecar : IDisposable
{
    private sealed class Client(TcpClient tcp, int id)
    {
        public int Id { get; } = id;
        public TcpClient Tcp { get; } = tcp;
        public bool Authenticated;
        public readonly object WriteLock = new();
        public volatile bool Closed;
    }

    private readonly ISteamBackend _steam;
    private readonly Log _log;
    private readonly string _modVersion;
    private readonly TcpListener _listener;
    private readonly ConcurrentQueue<(Client? C, string Line)> _inbox = new();
    private readonly ConcurrentDictionary<int, Client> _clients = new();
    private readonly CancellationTokenSource _cts = new();
    private Thread? _pump, _accept;
    private int _nextClient;
    private bool _highResTimer;

    // Toestand (alleen pomp-thread)
    private ulong _lobby, _hostId, _joining;
    private SidecarRole _role;
    private HostRelay? _hostRelay;
    private ClientRelay? _clientRelay;
    private int _serverPort;
    private readonly Dictionary<string, string> _serverInfo = new();
    private long _lastPrune = Environment.TickCount64;

    public int Port { get; }
    public string Token { get; }
    public ISteamBackend Steam => _steam;
    public SidecarRole Role => _role;
    public ulong LobbyId => _lobby;
    public HostRelay? HostRelay => _hostRelay;
    public ClientRelay? ClientRelay => _clientRelay;
    /// <summary>Standaard gamepoort van een listen server, tot de game SERVER port= stuurt.</summary>
    public int DefaultGamePort { get; set; } = 7777;

    public Sidecar(ISteamBackend steam, string modVersion, Log? log = null, string? token = null)
    {
        _steam = steam;
        _modVersion = modVersion;
        _log = log ?? new Log(null, false);
        Token = token ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start(4);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

        _steam.JoinRequested += OnJoinRequested;
        _steam.InviteReceived += OnInviteReceived;
        _steam.LobbyMemberChanged += OnMemberChanged;
        _steam.SessionRequested += OnSessionRequested;
    }

    public void Start()
    {
        _accept = new Thread(AcceptLoop) { IsBackground = true, Name = "sidecar-accept" };
        _pump = new Thread(PumpLoop) { IsBackground = true, Name = "sidecar-pump" };
        _accept.Start();
        _pump.Start();
        _log.Info($"Sidecar luistert op 127.0.0.1:{Port} (Steam {(_steam.IsAvailable ? "actief" : "niet actief: " + _steam.UnavailableReason)}).");
    }

    // --- TCP ------------------------------------------------------------------------------------------------------
    private void AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = _listener.AcceptTcpClient(); }
            catch { return; }
            if (_clients.Count >= 8) { tcp.Dispose(); continue; }
            tcp.NoDelay = true;
            var c = new Client(tcp, Interlocked.Increment(ref _nextClient));
            _clients[c.Id] = c;
            new Thread(() => ReadLoop(c)) { IsBackground = true, Name = $"sidecar-client-{c.Id}" }.Start();
        }
    }

    private void ReadLoop(Client c)
    {
        try
        {
            using var reader = new StreamReader(c.Tcp.GetStream(), Encoding.Latin1, false, 1024, leaveOpen: true);
            while (!_cts.IsCancellationRequested)
            {
                var line = reader.ReadLine();
                if (line == null) break;
                if (line.Length > ControlProtocol.MaxLine) line = line[..ControlProtocol.MaxLine];
                if (line.Trim().Length > 0) _inbox.Enqueue((c, line));
            }
        }
        catch { }
        finally { Drop(c); }
    }

    private void Drop(Client c)
    {
        c.Closed = true;
        _clients.TryRemove(c.Id, out _);
        try { c.Tcp.Dispose(); } catch { }
    }

    private void Send(Client c, string line)
    {
        if (c.Closed) return;
        var bytes = Encoding.Latin1.GetBytes(line + "\r\n");
        try { lock (c.WriteLock) c.Tcp.GetStream().Write(bytes); }
        catch { Drop(c); }
    }

    private void Broadcast(string line)
    {
        foreach (var c in _clients.Values) if (c.Authenticated) Send(c, line);
    }

    /// <summary>Antwoord naar de vrager, of (bij events zonder vrager) naar alle game-verbindingen.</summary>
    private void Reply(Client? c, string line) { if (c != null) Send(c, line); else Broadcast(line); }

    // --- Pomp -----------------------------------------------------------------------------------------------------
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

    private void PumpLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { PumpOnce(); }
            catch (Exception e) { _log.Error($"Sidecar-pomp: {e.Message}"); }
            bool relaying = _hostRelay != null || _clientRelay != null;
            SetHighResTimer(relaying);
            Thread.Sleep(relaying ? 1 : 10);
        }
    }

    /// <summary>Eén ronde: commando's, Steam-callbacks, datagrams. Public voor tests die zonder thread willen pompen.</summary>
    public void PumpOnce()
    {
        while (_inbox.TryDequeue(out var item)) Handle(item.C, item.Line);
        _steam.RunFrame();
        _steam.Transport.Receive(OnPeerData);
        if (_hostRelay != null && Environment.TickCount64 - _lastPrune > 5000)
        {
            _lastPrune = Environment.TickCount64;
            foreach (var p in _hostRelay.Prune()) _steam.Transport.CloseSession(p);
        }
    }

    private void SetHighResTimer(bool on)
    {
        if (on == _highResTimer || !OperatingSystem.IsWindows()) return;
        try { if (on) timeBeginPeriod(1); else timeEndPeriod(1); _highResTimer = on; } catch { }
    }

    private void OnPeerData(ulong peer, ReadOnlySpan<byte> data)
    {
        if (_role == SidecarRole.Host) _hostRelay?.Deliver(peer, data);
        else if (_role == SidecarRole.Client) _clientRelay?.Deliver(peer, data);
    }

    // --- Commando's -----------------------------------------------------------------------------------------------
    /// <summary>Verwerkt één regel (pomp-thread).</summary>
    private void Handle(Client? c, string line)
    {
        var m = ControlProtocol.Parse(line);
        if (m == null) return;
        if (c != null && !c.Authenticated && m.Verb != "HELLO")
        {
            Send(c, ControlProtocol.Format("ERROR", ("code", "auth"), ("msg", "eerst HELLO <token>")));
            Drop(c);
            return;
        }
        switch (m.Verb)
        {
            case "HELLO":
                if (c == null) return;
                if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(m.Arg(0)), Encoding.ASCII.GetBytes(Token)))
                {
                    Send(c, ControlProtocol.Format("ERROR", ("code", "auth"), ("msg", "verkeerd token")));
                    _log.Warn("Sidecar: verbinding met verkeerd token geweigerd.");
                    Drop(c);
                    return;
                }
                c.Authenticated = true;
                Send(c, ControlProtocol.Format("WELCOME", ("version", ControlProtocol.Version), ("steam", _steam.IsAvailable),
                    ("name", _steam.PersonaName), ("proto", LobbyMeta.Proto), ("modver", _modVersion)));
                Send(c, StatusLine());
                break;
            case "STATUS": Reply(c, StatusLine()); break;
            case "PING": Reply(c, "PONG"); break;
            case "HOST": Host(c, m.Arg(0).Equals("friends", StringComparison.OrdinalIgnoreCase) ? LobbyVisibility.FriendsOnly : LobbyVisibility.Public, m.GetInt("max", LobbyMeta.DefaultMaxMembers)); break;
            case "SERVER": Server(c, m); break;
            case "LIST": List(c, m.Arg(0).Equals("compatible", StringComparison.OrdinalIgnoreCase)); break;
            case "JOIN":
                if (!ulong.TryParse(m.Arg(0), out var id) || id == 0) { Reply(c, Error("badarg", "JOIN <lobby-id>")); break; }
                Join(c, id);
                break;
            case "INVITE": Invite(c, m.Arg(0)); break;
            case "FRIENDS": Friends(c); break;
            case "LEAVE": LeaveCurrent("op verzoek"); Reply(c, "LEFT"); Broadcast(StatusLine()); break;
            default: Reply(c, Error("unknown", $"onbekend commando {m.Verb}")); break;
        }
    }

    private static string Error(string code, string msg) => ControlProtocol.Format("ERROR", ("code", code), ("msg", msg));

    private bool RequireSteam(Client? c)
    {
        if (_steam.IsAvailable) return true;
        Reply(c, Error("nosteam", string.IsNullOrEmpty(_steam.UnavailableReason) ? "Steam niet actief" : _steam.UnavailableReason));
        return false;
    }

    public string StatusLine() => ControlProtocol.Format("STATUS",
        ("steam", _steam.IsAvailable), ("name", _steam.PersonaName), ("reason", _steam.IsAvailable ? "" : _steam.UnavailableReason),
        ("lobby", _lobby), ("role", _role.ToString().ToLowerInvariant()), ("members", _lobby != 0 ? _steam.GetNumLobbyMembers(_lobby) : 0),
        ("relayport", _clientRelay?.LocalPort ?? 0), ("ready", _serverPort > 0), ("proto", LobbyMeta.Proto));

    private void Host(Client? c, LobbyVisibility vis, int max)
    {
        if (!RequireSteam(c)) return;
        if (_role == SidecarRole.Host && _lobby != 0) { Reply(c, ControlProtocol.Format("HOSTING", ("lobby", _lobby), ("ready", _serverPort > 0))); return; }
        LeaveCurrent("nieuwe host-lobby");
        max = Math.Clamp(max, 2, 64);
        _steam.CreateLobby(vis, max, (lobby, err) =>
        {
            if (lobby == 0) { Reply(c, Error("create", err ?? "lobby maken mislukt")); return; }
            _lobby = lobby;
            _role = SidecarRole.Host;
            _hostId = _steam.LocalSteamId;
            _steam.SetLobbyData(lobby, LobbyMeta.KeyGame, LobbyMeta.GameId);
            _steam.SetLobbyData(lobby, LobbyMeta.KeyProto, LobbyMeta.Proto);
            _steam.SetLobbyData(lobby, LobbyMeta.KeyModVersion, _modVersion);
            _steam.SetLobbyData(lobby, LobbyMeta.KeyHost, _steam.PersonaName);
            _hostRelay = new HostRelay(_steam.Transport, _serverPort > 0 ? _serverPort : DefaultGamePort, _log);
            ApplyServerInfo();
            _steam.SetRichPresence("connect", $"+connect_lobby {lobby}");
            _log.Info($"Steam-lobby {lobby} gemaakt ({vis}); wacht op listen server.");
            Broadcast(ControlProtocol.Format("HOSTING", ("lobby", lobby), ("ready", _serverPort > 0)));
            Broadcast(StatusLine());
        });
    }

    private void Server(Client? c, ControlMessage m)
    {
        int port = m.GetInt("port");
        foreach (var k in new[] { LobbyMeta.KeyName, LobbyMeta.KeyMap, LobbyMeta.KeyGameType, LobbyMeta.KeyPlayers, LobbyMeta.KeyMaxPlayers })
            if (m.Values.TryGetValue(k, out var v)) _serverInfo[k] = v;
        _serverPort = port is > 0 and < 65536 ? port : 0;
        ApplyServerInfo();
        Reply(c, ControlProtocol.Format("OK", ("cmd", "SERVER")));
    }

    private void ApplyServerInfo()
    {
        if (_role != SidecarRole.Host || _lobby == 0) return;
        foreach (var kv in _serverInfo) _steam.SetLobbyData(_lobby, kv.Key, kv.Value);
        _steam.SetLobbyData(_lobby, LobbyMeta.KeyReady, _serverPort > 0 ? "1" : "0");
        _steam.SetLobbyJoinable(_lobby, _serverPort > 0);
        if (_hostRelay != null && _serverPort > 0) _hostRelay.GamePort = _serverPort;
    }

    private void List(Client? c, bool onlyCompatible)
    {
        if (!RequireSteam(c)) { Reply(c, ControlProtocol.Format("LOBBYEND", ("count", 0))); return; }
        _steam.RequestLobbyList(LobbyMeta.ListFilters(onlyCompatible), ids =>
        {
            var infos = ids.Select(id => LobbyInfo.From(id, k => _steam.GetLobbyData(id, k), _steam.GetNumLobbyMembers(id)));
            var list = LobbyMeta.Filter(infos, onlyCompatible);
            foreach (var l in list)
                Reply(c, ControlProtocol.Format("LOBBY", ("id", l.Id), ("host", l.HostName), ("name", l.ServerName), ("map", l.Map),
                    ("gametype", l.GameType), ("players", l.Players), ("max", l.MaxPlayers), ("version", l.ModVersion), ("proto", l.Proto),
                    ("ok", l.Compatible), ("ready", l.Ready), ("members", l.Members), ("mine", l.Id == _lobby)));
            Reply(c, ControlProtocol.Format("LOBBYEND", ("count", list.Count)));
        });
    }

    private void Join(Client? c, ulong id)
    {
        if (!RequireSteam(c)) return;
        if (id == _lobby && _role == SidecarRole.Client && _clientRelay != null)
        {
            Reply(c, ControlProtocol.Format("JOINED", ("port", _clientRelay.LocalPort), ("lobby", id), ("host", _steam.GetFriendName(_hostId))));
            return;
        }
        if (id == _lobby && _role == SidecarRole.Host) { Reply(c, Error("self", "dit is je eigen lobby")); return; }
        if (_joining != 0) { Reply(c, Error("busy", "bezig met joinen")); return; }

        // Vooraf: lobbydata die we al kennen (uit de lijst). Andere versie = nooit joinen.
        var proto = _steam.GetLobbyData(id, LobbyMeta.KeyProto);
        if (proto.Length > 0 && !LobbyMeta.IsCompatible(proto))
        {
            Reply(c, Error("incompatible", LobbyMeta.IncompatibleMessage(_steam.GetLobbyData(id, LobbyMeta.KeyModVersion), proto)));
            return;
        }
        LeaveCurrent("andere lobby");
        _joining = id;
        Reply(c, ControlProtocol.Format("JOINING", ("lobby", id)));
        _steam.JoinLobby(id, (ok, err) =>
        {
            _joining = 0;
            if (!ok) { Reply(c, Error("join", err ?? "joinen mislukt")); return; }
            var p = _steam.GetLobbyData(id, LobbyMeta.KeyProto);
            string? problem = null;
            if (_steam.GetLobbyData(id, LobbyMeta.KeyGame) != LobbyMeta.GameId) problem = "geen UT2004-lobby";
            else if (!LobbyMeta.IsCompatible(p)) problem = LobbyMeta.IncompatibleMessage(_steam.GetLobbyData(id, LobbyMeta.KeyModVersion), p);
            else if (_steam.GetLobbyData(id, LobbyMeta.KeyReady) != "1") problem = "de host is nog niet klaar (geen server actief)";
            var owner = _steam.GetLobbyOwner(id);
            if (problem == null && (owner == 0 || owner == _steam.LocalSteamId)) problem = "geen host in deze lobby";
            if (problem != null)
            {
                _steam.LeaveLobby(id);
                Reply(c, Error(problem.StartsWith("Andere") ? "incompatible" : "join", problem));
                return;
            }
            _lobby = id;
            _role = SidecarRole.Client;
            _hostId = owner;
            _steam.Transport.AcceptSession(owner); // antwoorden van de host meteen toelaten
            _clientRelay = new ClientRelay(_steam.Transport, owner, _log);
            _steam.SetRichPresence("connect", $"+connect_lobby {id}");
            _log.Info($"In lobby {id} (host {owner}); game moet verbinden met 127.0.0.1:{_clientRelay.LocalPort}.");
            Broadcast(ControlProtocol.Format("JOINED", ("port", _clientRelay.LocalPort), ("lobby", id), ("host", _steam.GetFriendName(owner))));
            Broadcast(StatusLine());
        });
    }

    private void Invite(Client? c, string arg)
    {
        if (!RequireSteam(c)) return;
        if (_lobby == 0) { Reply(c, Error("nolobby", "eerst hosten of een lobby joinen")); return; }
        if (ulong.TryParse(arg, out var friend) && friend != 0)
        {
            bool ok = _steam.InviteUserToLobby(_lobby, friend);
            Reply(c, ok ? ControlProtocol.Format("OK", ("cmd", "INVITE"), ("friend", _steam.GetFriendName(friend))) : Error("invite", "uitnodigen mislukt"));
            return;
        }
        bool overlay = _steam.OpenInviteDialog(_lobby);
        Reply(c, ControlProtocol.Format("OK", ("cmd", "INVITE"), ("overlay", overlay)));
    }

    private void Friends(Client? c)
    {
        if (!RequireSteam(c)) { Reply(c, ControlProtocol.Format("FRIENDEND", ("count", 0))); return; }
        var list = _steam.GetFriends().OrderByDescending(f => f.Online).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Take(100).ToList();
        foreach (var f in list) Reply(c, ControlProtocol.Format("FRIEND", ("id", f.Id), ("name", f.Name), ("online", f.Online)));
        Reply(c, ControlProtocol.Format("FRIENDEND", ("count", list.Count)));
    }

    private void LeaveCurrent(string why)
    {
        if (_lobby != 0)
        {
            _log.Info($"Lobby {_lobby} verlaten ({why}).");
            _steam.LeaveLobby(_lobby);
            _steam.SetRichPresence("connect", null);
        }
        if (_hostRelay != null) foreach (var p in _hostRelay.Peers) _steam.Transport.CloseSession(p);
        _hostRelay?.Dispose();
        _clientRelay?.Dispose();
        if (_role == SidecarRole.Client && _hostId != 0) _steam.Transport.CloseSession(_hostId);
        _hostRelay = null;
        _clientRelay = null;
        _lobby = 0;
        _hostId = 0;
        _role = SidecarRole.None;
    }

    // --- Steam-events (pomp-thread, uit RunFrame) -------------------------------------------------------------------
    private void OnJoinRequested(ulong lobby)
    {
        _log.Info($"Join-verzoek via Steam voor lobby {lobby}.");
        Join(null, lobby);
    }

    private void OnInviteReceived(ulong lobby, ulong from)
    {
        if (lobby == _lobby) return;
        Broadcast(ControlProtocol.Format("INVITED", ("lobby", lobby), ("from", _steam.GetFriendName(from))));
    }

    private void OnMemberChanged(ulong lobby, ulong user, bool entered)
    {
        if (lobby != _lobby || user == _steam.LocalSteamId) return;
        Broadcast(ControlProtocol.Format("MEMBER", ("name", _steam.GetFriendName(user)), ("joined", entered), ("members", _steam.GetNumLobbyMembers(lobby))));
        if (entered) return;
        if (_role == SidecarRole.Host)
        {
            _hostRelay?.RemovePeer(user);
            _steam.Transport.CloseSession(user);
        }
        else if (_role == SidecarRole.Client && user == _hostId)
        {
            LeaveCurrent("host is weg");
            Broadcast(ControlProtocol.Format("LOBBYCLOSED", ("reason", "host heeft de lobby verlaten")));
            Broadcast(StatusLine());
        }
    }

    private void OnSessionRequested(ulong peer)
    {
        if (_lobby != 0 && (peer == _hostId || _steam.IsLobbyMember(_lobby, peer)))
        {
            _steam.Transport.AcceptSession(peer);
            _log.Info($"P2P-sessie met {peer} geaccepteerd.");
        }
        else _log.Warn($"P2P-sessie van {peer} geweigerd (niet in onze lobby).");
    }

    public void Dispose()
    {
        if (_cts.IsCancellationRequested) return;
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        foreach (var c in _clients.Values) Drop(c);
        _pump?.Join(2000);
        try { LeaveCurrent("afsluiten"); } catch { }
        SetHighResTimer(false);
        _steam.JoinRequested -= OnJoinRequested;
        _steam.InviteReceived -= OnInviteReceived;
        _steam.LobbyMemberChanged -= OnMemberChanged;
        _steam.SessionRequested -= OnSessionRequested;
    }
}
