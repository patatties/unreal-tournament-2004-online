using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace UT2004Online.Steam;

public enum SidecarRole { None, Host, Client }

/// <summary>Uitkomst van een opdracht van de launcher: <see cref="Code"/> null = gelukt, anders een foutcode en een melding.</summary>
public sealed record StartResult(string? Code, string? Message) { public bool Ok => Code == null; }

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
    private readonly ConcurrentQueue<Action> _work = new(); // opdrachten van de launcher zelf
    private readonly ConcurrentDictionary<int, Client> _clients = new();
    private readonly CancellationTokenSource _cts = new();
    private Thread? _pump, _accept;
    private int _nextClient;
    private bool _highResTimer;

    // Toestand (alleen pomp-thread)
    private ulong _lobby, _hostId, _joining;
    private int _op;                  // volgnummer van de lopende Steam-aanroep; een antwoord met een ouder nummer is te laat
    private long _opDeadline;         // 0 = niets lopend
    private Action? _opTimedOut;
    private bool _joinedPending;      // JOINED nog niet bij een game afgeleverd (menu nog niet geladen of levelwissel)
    private string? _errorPending;    // ERROR voor de eerste game-verbinding
    private string? _openPending;     // OPEN (--host) voor de eerste game-verbinding
    private long _gameDeadline;       // de game moet zich melden (0 = niet van toepassing)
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
    /// <summary>Hoe lang we op Steam wachten bij het maken of joinen van een lobby (per aanroep).</summary>
    public TimeSpan SteamTimeout { get; set; } = TimeSpan.FromSeconds(10);
    /// <summary>Lobby uit de opdrachtregel: zo lang krijgt de game om zich te melden, anders verlaten we de lobby.</summary>
    public TimeSpan GameTimeout { get; set; } = TimeSpan.FromMinutes(3);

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

    /// <summary>Naar alle game-verbindingen. False als er geen enkele is.</summary>
    private bool Broadcast(string line)
    {
        bool any = false;
        foreach (var c in _clients.Values) if (c.Authenticated) { Send(c, line); any |= !c.Closed; }
        return any;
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
        while (_work.TryDequeue(out var work)) work();
        while (_inbox.TryDequeue(out var item)) Handle(item.C, item.Line);
        _steam.RunFrame();
        _steam.Transport.Receive(OnPeerData);
        CheckDeadlines();
        if (_hostRelay != null && Environment.TickCount64 - _lastPrune > 5000)
        {
            _lastPrune = Environment.TickCount64;
            foreach (var p in _hostRelay.Prune()) _steam.Transport.CloseSession(p);
        }
    }

    /// <summary>Begin van een Steam-aanroep met antwoord later. Een eerdere, nog lopende aanroep vervalt.</summary>
    private int BeginOp(Action timedOut)
    {
        _opDeadline = Environment.TickCount64 + (long)SteamTimeout.TotalMilliseconds;
        _opTimedOut = timedOut;
        return ++_op;
    }

    private void EndOp() { _op++; _opDeadline = 0; _opTimedOut = null; _joining = 0; }

    private void CheckDeadlines()
    {
        long now = Environment.TickCount64;
        if (_opDeadline != 0 && now > _opDeadline)
        {
            var timedOut = _opTimedOut;
            EndOp();
            timedOut?.Invoke();
        }
        if (_gameDeadline != 0 && now > _gameDeadline)
        {
            _gameDeadline = 0;
            const string msg = "de game reageerde niet op tijd; de Steam-lobby is verlaten";
            LeaveCurrent("de game heeft zich niet op tijd gemeld");
            _openPending = null;
            if (Broadcast(Error("timeout", msg))) Broadcast(StatusLine()); else _errorPending = Error("timeout", msg);
        }
    }

    private void StartGameDeadline() => _gameDeadline = Environment.TickCount64 + (long)GameTimeout.TotalMilliseconds;

    // --- Opdrachten van de launcher (voor de game draait) ----------------------------------------------------------
    /// <summary>
    /// Lobby joinen voordat de game start (+connect_lobby). Zelfde controles als JOIN uit de game. Na succes staat de relay klaar;
    /// de game krijgt JOINED zodra hij zich meldt. Antwoordt altijd, uiterlijk na de Steam-timeouts.
    /// </summary>
    public Task<StartResult> JoinAsync(ulong lobby)
    {
        var tcs = new TaskCompletionSource<StartResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Enqueue(() => Join(null, lobby, (code, msg) =>
        {
            if (code == null) StartGameDeadline();
            tcs.TrySetResult(new(code, msg));
        }));
        return tcs.Task;
    }

    /// <summary>Lobby maken voordat de game start (--host). Niet joinbaar tot de game zijn listen server meldt (SERVER).</summary>
    public Task<StartResult> HostAsync(HostSettings h)
    {
        var tcs = new TaskCompletionSource<StartResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Enqueue(() =>
        {
            _serverInfo[LobbyMeta.KeyMap] = h.Map;
            _serverInfo[LobbyMeta.KeyGameType] = h.GameName;
            _serverInfo[LobbyMeta.KeyMaxPlayers] = h.MaxPlayers.ToString();
            _serverInfo[LobbyMeta.KeyPlayers] = "0";
            if (h.ServerName != null) _serverInfo[LobbyMeta.KeyName] = h.ServerName;
            Host(null, h.FriendsOnly ? LobbyVisibility.FriendsOnly : LobbyVisibility.Public, h.MaxPlayers, (code, msg) =>
            {
                if (code == null) StartGameDeadline();
                tcs.TrySetResult(new(code, msg));
            });
        });
        return tcs.Task;
    }

    /// <summary>De game opent deze map-URL zodra hij zich meldt (listen server van --host), met deze servernaam.</summary>
    public void SetStartUrl(string url, string? serverName) =>
        _work.Enqueue(() => _openPending = ControlProtocol.Format("OPEN", ("url", url), ("name", serverName)));

    /// <summary>Melding die de game bij zijn eerste verbinding toont (Steam-pagina), naast het venster van de launcher.</summary>
    public void SetStartError(string msg) => _work.Enqueue(() => _errorPending = Error("start", msg));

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
                if (_errorPending != null || _openPending != null || _joinedPending) _log.Info("De game is verbonden met de sidecar; opdracht van de launcher doorgegeven.");
                Send(c, ControlProtocol.Format("WELCOME", ("version", ControlProtocol.Version), ("steam", _steam.IsAvailable),
                    ("name", _steam.PersonaName), ("proto", LobbyMeta.Proto), ("modver", _modVersion)));
                Send(c, StatusLine());
                DeliverPending(c);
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

    /// <summary>Wat er gebeurde voordat de game luisterde.</summary>
    private void DeliverPending(Client c)
    {
        if (_errorPending != null) { Send(c, _errorPending); _errorPending = null; }
        if (_openPending != null) { Send(c, _openPending); _openPending = null; }
        if (_joinedPending && _role == SidecarRole.Client) { SendJoined(() => { Send(c, JoinedLine()); return !c.Closed; }); }
    }

    private void SendJoined(Func<bool> send)
    {
        _joinedPending = !send();
        if (!_joinedPending) _gameDeadline = 0;
    }

    private string JoinedLine() => ControlProtocol.Format("JOINED", ("port", _clientRelay?.LocalPort ?? 0), ("lobby", _lobby), ("host", _steam.GetFriendName(_hostId)));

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

    private void Host(Client? c, LobbyVisibility vis, int max, Action<string?, string?>? done = null)
    {
        void Fail(string code, string msg) { if (done != null) done(code, msg); else Reply(c, Error(code, msg)); }

        if (done == null && !RequireSteam(c)) return;
        if (_role == SidecarRole.Host && _lobby != 0) { Reply(c, ControlProtocol.Format("HOSTING", ("lobby", _lobby), ("ready", _serverPort > 0))); return; }
        LeaveCurrent("nieuwe host-lobby");
        max = Math.Clamp(max, 2, 64);
        int op = BeginOp(() => Fail("timeout", "Steam antwoordt niet"));
        _steam.CreateLobby(vis, max, (lobby, err) =>
        {
            if (op != _op) { if (lobby != 0) _steam.LeaveLobby(lobby); return; } // te laat: niet laten rondzwerven
            EndOp();
            if (lobby == 0) { Fail("create", err ?? "lobby maken mislukt"); return; }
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
            done?.Invoke(null, null);
        });
    }

    private void Server(Client? c, ControlMessage m)
    {
        int port = m.GetInt("port");
        foreach (var k in new[] { LobbyMeta.KeyName, LobbyMeta.KeyMap, LobbyMeta.KeyGameType, LobbyMeta.KeyPlayers, LobbyMeta.KeyMaxPlayers })
            if (m.Values.TryGetValue(k, out var v)) _serverInfo[k] = v;
        bool wasReady = _serverPort > 0;
        _serverPort = port is > 0 and < 65536 ? port : 0;
        if (_role == SidecarRole.Host && _serverPort > 0)
        {
            _gameDeadline = 0;
            if (!wasReady) _log.Info($"Listen server draait op poort {_serverPort}; lobby {_lobby} is joinbaar (ready=1).");
        }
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

    /// <summary>
    /// De enige join-route: JOIN uit de game, een join-verzoek uit Steam en +connect_lobby van de launcher.
    /// Eerst de metadata ophalen en controleren, dan pas joinen, en daarna nog eens controleren (de data kan veranderd zijn).
    /// <paramref name="done"/>: alleen voor de launcher; (null, null) = gelukt, anders (code, melding).
    /// </summary>
    private void Join(Client? c, ulong id, Action<string?, string?>? done = null)
    {
        void Fail(string code, string msg)
        {
            _log.Info($"Joinen van lobby {id} gaat niet door ({code}): {msg}");
            if (done != null) done(code, msg); else Reply(c, Error(code, msg));
        }

        if (!_steam.IsAvailable) { Fail("nosteam", string.IsNullOrEmpty(_steam.UnavailableReason) ? "Steam niet actief" : _steam.UnavailableReason); return; }
        if (id == _lobby && _role == SidecarRole.Client && _clientRelay != null)
        {
            if (c != null) Send(c, JoinedLine()); else SendJoined(() => Broadcast(JoinedLine()));
            done?.Invoke(null, null);
            return;
        }
        if (id == _lobby && _role == SidecarRole.Host) { Fail("self", "dit is je eigen lobby"); return; }
        if (_joining != 0) { Fail("busy", "bezig met joinen"); return; }

        void TimedOut() => Fail("timeout", "Steam antwoordt niet; probeer het later nog eens");
        int op = BeginOp(TimedOut);
        _joining = id;
        _steam.RequestLobbyData(id, exists =>
        {
            if (op != _op) return;
            var problem = exists ? CheckLobby(id) : ("gone", "deze lobby bestaat niet meer");
            if (problem is { } p) { EndOp(); Fail(p.Code, p.Msg); return; }

            LeaveCurrent("andere lobby");
            if (c != null || done == null) Reply(c, ControlProtocol.Format("JOINING", ("lobby", id)));
            op = BeginOp(TimedOut);
            _steam.JoinLobby(id, (ok, err) => Joined(id, op, ok, err, Fail, done));
        });
    }

    /// <summary>Mag je deze lobby in, volgens de metadata? Null = ja.</summary>
    private (string Code, string Msg)? CheckLobby(ulong id)
    {
        var l = LobbyInfo.From(id, k => _steam.GetLobbyData(id, k), _steam.GetNumLobbyMembers(id));
        if (l.Game != LobbyMeta.GameId) return ("wronggame", "dit is geen lobby van Unreal Tournament 2004 Online");
        if (!l.Compatible) return ("incompatible", LobbyMeta.IncompatibleMessage(l.ModVersion, l.Proto));
        if (!l.Ready) return ("join", "de host is nog niet klaar (geen server actief)");
        if (l.MaxPlayers > 0 && l.Players >= l.MaxPlayers) return ("full", $"de server is vol ({l.Players}/{l.MaxPlayers} spelers)");
        return null;
    }

    private void Joined(ulong id, int op, bool ok, string? err, Action<string, string> fail, Action<string?, string?>? done)
    {
        if (op != _op) { if (ok && id != _lobby) _steam.LeaveLobby(id); return; } // te laat
        EndOp();
        if (!ok) { fail("join", err ?? "joinen mislukt"); return; }
        var problem = CheckLobby(id);
        var owner = _steam.GetLobbyOwner(id);
        if (problem == null && (owner == 0 || owner == _steam.LocalSteamId)) problem = ("join", "geen host in deze lobby");
        if (problem is { } p)
        {
            _steam.LeaveLobby(id);
            fail(p.Code, p.Msg);
            return;
        }
        _lobby = id;
        _role = SidecarRole.Client;
        _hostId = owner;
        _steam.Transport.AcceptSession(owner); // antwoorden van de host meteen toelaten
        _clientRelay = new ClientRelay(_steam.Transport, owner, _log);
        _steam.SetRichPresence("connect", $"+connect_lobby {id}");
        _log.Info($"In lobby {id} (host {owner}); game moet verbinden met 127.0.0.1:{_clientRelay.LocalPort}.");
        SendJoined(() => Broadcast(JoinedLine()));
        Broadcast(StatusLine());
        done?.Invoke(null, null);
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
        _serverPort = 0; // een volgende host-lobby is pas ready als de game zijn server opnieuw meldt
        _joinedPending = false;
        _gameDeadline = 0;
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
            if (!Broadcast(ControlProtocol.Format("LOBBYCLOSED", ("reason", "host heeft de lobby verlaten"))))
                _errorPending = Error("gone", "de host heeft de lobby intussen verlaten");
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
