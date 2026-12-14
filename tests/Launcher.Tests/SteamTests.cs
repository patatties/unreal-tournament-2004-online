using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using UT2004Online;
using UT2004Online.Steam;
using Xunit;

public class ControlProtocolTests
{
    [Fact]
    public void ErrorMessageIsNotTruncated()
    {
        // Live-test 14-12: de versie-mismatchmelding werd op 64 tekens afgekapt.
        var msg = LobbyMeta.IncompatibleMessage("0.0.9", "0+3369");
        Assert.True(msg.Length > 64);
        var m = ControlProtocol.Parse(ControlProtocol.Format("ERROR", ("code", "incompatible"), ("msg", msg)))!;
        Assert.Equal(msg, m.Get("msg"));
        // gewone waarden blijven begrensd
        var m2 = ControlProtocol.Parse(ControlProtocol.Format("LOBBY", ("name", new string('x', 100))))!;
        Assert.Equal(ControlProtocol.MaxValue, m2.Get("name").Length);
    }

    [Theory]
    [InlineData("DM-Rankin")]
    [InlineData("Bob's Server = 100% fun")]
    [InlineData("Ünïcödé naam ✓ 日本")]
    [InlineData("tab\tcr\rlf\n")]
    [InlineData("")]
    public void EscapeRoundTrip(string s)
    {
        var e = ControlProtocol.Escape(s, 1000);
        Assert.DoesNotContain(' ', e);
        Assert.DoesNotContain('=', e);
        Assert.All(e, ch => Assert.InRange(ch, (char)0x21, (char)0x7E));
        Assert.Equal(s, ControlProtocol.Unescape(e));
    }

    [Fact]
    public void ParseVerbArgsAndValues()
    {
        var m = ControlProtocol.Parse("  join 109775240000000001  host=Bob%27s%20Server players=3 ok=1 \r")!;
        Assert.Equal("JOIN", m.Verb);
        Assert.Equal("109775240000000001", m.Arg(0));
        Assert.Equal("Bob's Server", m.Get("HOST"));
        Assert.Equal(3, m.GetInt("players"));
        Assert.Equal("", m.Arg(5));
        Assert.Null(ControlProtocol.Parse("   "));
    }

    [Fact]
    public void FormatEscapesAndBools()
    {
        var line = ControlProtocol.Format("LOBBY", ("id", 42UL), ("host", "a b"), ("ok", true), ("ready", false), ("n", null));
        Assert.Equal("LOBBY id=42 host=a%20b ok=1 ready=0 n=", line);
        var back = ControlProtocol.Parse(line)!;
        Assert.Equal("a b", back.Get("host"));
    }

    [Fact]
    public void LongValuesAreCapped()
    {
        var line = ControlProtocol.Format("X", ("v", new string('a', 500)));
        Assert.True(line.Length <= ControlProtocol.MaxValue + 10);
    }

    [Theory]
    [InlineData("+connect_lobby 109775240000000123", 109775240000000123UL)]
    [InlineData("connect_lobby 5", 5UL)]
    [InlineData("+connect 1.2.3.4", 0UL)]
    [InlineData("", 0UL)]
    public void RichPresenceConnect(string s, ulong expected)
    {
        Assert.Equal(expected != 0, SteamworksBackend.TryParseConnect(s, out var id));
        Assert.Equal(expected, id);
    }
}

public class LobbyMetaTests
{
    private static LobbyInfo L(ulong id, string game, string proto, string host = "h") =>
        new(id, game, proto, "0.1.0", host, "srv", "DM-Rankin", "DeathMatch", 1, 8, true, 1);

    [Fact]
    public void ProtoIsModPlusEngine() => Assert.Equal($"{LobbyMeta.ModProtocol}+3374", LobbyMeta.Proto);

    [Fact]
    public void Compatibility()
    {
        Assert.True(LobbyMeta.IsCompatible(LobbyMeta.Proto));
        Assert.True(LobbyMeta.IsCompatible(" " + LobbyMeta.Proto + " "));
        Assert.False(LobbyMeta.IsCompatible("0+3374"));
        Assert.False(LobbyMeta.IsCompatible("1+3369"));
        Assert.False(LobbyMeta.IsCompatible(""));
        Assert.False(LobbyMeta.IsCompatible(null));
        Assert.Contains("0.0.9", LobbyMeta.IncompatibleMessage("0.0.9", "0+3369"));
    }

    [Fact]
    public void FilterDropsOtherGamesAndSortsCompatibleFirst()
    {
        var all = new[] { L(1, LobbyMeta.GameId, "0+3369", "zed"), L(2, "spacewar", LobbyMeta.Proto), L(3, LobbyMeta.GameId, LobbyMeta.Proto, "bob"), L(4, LobbyMeta.GameId, LobbyMeta.Proto, "Al") };
        var shown = LobbyMeta.Filter(all, onlyCompatible: false);
        Assert.Equal(new ulong[] { 4, 3, 1 }, shown.Select(x => x.Id));
        Assert.False(shown[2].Compatible);
        Assert.Equal(new ulong[] { 4, 3 }, LobbyMeta.Filter(all, onlyCompatible: true).Select(x => x.Id));
    }

    [Fact]
    public void ListFilters()
    {
        Assert.Equal(new[] { "game" }, LobbyMeta.ListFilters(false).Select(f => f.Key));
        var f = LobbyMeta.ListFilters(true);
        Assert.Contains(f, x => x.Key == "proto" && x.Value == LobbyMeta.Proto);
        Assert.Contains(f, x => x.Key == "game" && x.Value == LobbyMeta.GameId);
    }

    [Fact]
    public void FromLobbyData()
    {
        var d = new Dictionary<string, string> { ["game"] = LobbyMeta.GameId, ["proto"] = LobbyMeta.Proto, ["players"] = "3", ["maxplayers"] = "x", ["ready"] = "1", ["map"] = "DM-Gael" };
        var l = LobbyInfo.From(7, k => d.TryGetValue(k, out var v) ? v : "", 2);
        Assert.True(l.Compatible);
        Assert.Equal(3, l.Players);
        Assert.Equal(0, l.MaxPlayers);
        Assert.True(l.Ready);
        Assert.Equal("DM-Gael", l.Map);
        Assert.Equal(2, l.Members);
    }
}

/// <summary>Kleine UDP-"game" op localhost: echo-server of client.</summary>
internal sealed class UdpPeer : IDisposable
{
    public Socket S { get; } = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    public int Port => ((IPEndPoint)S.LocalEndPoint!).Port;
    public UdpPeer() { S.Bind(new IPEndPoint(IPAddress.Loopback, 0)); S.ReceiveTimeout = 3000; try { S.IOControl(-1744830452, new byte[4], null); } catch { } }
    public void SendTo(int port, byte[] data) => S.SendTo(data, new IPEndPoint(IPAddress.Loopback, port));
    public (byte[] Data, IPEndPoint From) Receive()
    {
        var buf = new byte[65536];
        EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
        int n = S.ReceiveFrom(buf, ref ep);
        return (buf.AsSpan(0, n).ToArray(), (IPEndPoint)ep);
    }
    public void Dispose() => S.Dispose();
}

public class RelayTests
{
    private const ulong HostId = 76561190000000101, ClientId = 76561190000000202, Client2Id = 76561190000000303;

    /// <summary>Pompt de nep-transports (zoals de sidecar-pomp) op een achtergrondthread.</summary>
    private sealed class Pump : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly Thread _t;
        public Pump(params (FakeSteamBackend B, Action<ulong, ReadOnlySpan<byte>> Sink)[] sides)
        {
            _t = new Thread(() =>
            {
                while (!_cts.IsCancellationRequested)
                {
                    foreach (var (b, sink) in sides) { b.RunFrame(); b.Receive(sink); }
                    Thread.Sleep(1);
                }
            }) { IsBackground = true };
            _t.Start();
        }
        public void Dispose() { _cts.Cancel(); _t.Join(2000); }
    }

    private static byte[] Packet(int seq, int size)
    {
        var b = new byte[size];
        BitConverter.TryWriteBytes(b, seq);
        for (int i = 4; i < size; i++) b[i] = (byte)(seq * 31 + i);
        return b;
    }

    [Fact]
    public void DatagramsFlowBothWaysInOrderWithSizesIntact()
    {
        var net = new FakeSteamNetwork();
        using var host = net.CreateUser(HostId, "host");
        using var client = net.CreateUser(ClientId, "client");
        host.SessionRequested += p => host.AcceptSession(p);
        client.AcceptSession(HostId);

        using var gameServer = new UdpPeer();   // "listen server" van de host
        using var gameClient = new UdpPeer();   // de client-game
        using var hostRelay = new HostRelay(host, gameServer.Port);
        using var clientRelay = new ClientRelay(client, HostId);
        using var pump = new Pump((host, hostRelay.Deliver), (client, clientRelay.Deliver));

        int[] sizes = [1, 20, 576, 1200, 1400, 8000];
        IPEndPoint? seenFrom = null;
        for (int i = 0; i < 60; i++)
        {
            var p = Packet(i, sizes[i % sizes.Length]);
            gameClient.SendTo(clientRelay.LocalPort, p);
            var (got, from) = gameServer.Receive();
            Assert.Equal(p, got);
            Assert.True(IPAddress.IsLoopback(from.Address));
            if (seenFrom == null) seenFrom = from; else Assert.Equal(seenFrom, from); // één vast adres per peer

            var reply = Packet(1000 + i, sizes[(i + 3) % sizes.Length]);
            gameServer.S.SendTo(reply, from);
            var (back, backFrom) = gameClient.Receive();
            Assert.Equal(reply, back);
            Assert.Equal(clientRelay.LocalPort, backFrom.Port);
        }
        Assert.Equal(60, clientRelay.Stats.ToPeerPackets);
        Assert.Equal(60, hostRelay.Stats.ToGamePackets);
        Assert.Equal(60, hostRelay.Stats.ToPeerPackets);
        Assert.Equal(60, clientRelay.Stats.ToGamePackets);
        Assert.Equal(1, hostRelay.PeerCount);
    }

    [Fact]
    public void BurstKeepsOrder()
    {
        var net = new FakeSteamNetwork();
        using var host = net.CreateUser(HostId, "host");
        using var client = net.CreateUser(ClientId, "client");
        host.SessionRequested += p => host.AcceptSession(p);
        using var gameServer = new UdpPeer();
        using var gameClient = new UdpPeer();
        using var hostRelay = new HostRelay(host, gameServer.Port);
        using var clientRelay = new ClientRelay(client, HostId);
        using var pump = new Pump((host, hostRelay.Deliver), (client, clientRelay.Deliver));

        for (int i = 0; i < 200; i++) gameClient.SendTo(clientRelay.LocalPort, Packet(i, 300));
        for (int i = 0; i < 200; i++)
        {
            var (got, _) = gameServer.Receive();
            Assert.Equal(i, BitConverter.ToInt32(got, 0));
            Assert.Equal(300, got.Length);
        }
    }

    [Fact]
    public void EachPeerGetsItsOwnLocalAddress()
    {
        var net = new FakeSteamNetwork();
        using var host = net.CreateUser(HostId, "host");
        using var c1 = net.CreateUser(ClientId, "c1");
        using var c2 = net.CreateUser(Client2Id, "c2");
        host.SessionRequested += p => host.AcceptSession(p);
        c1.AcceptSession(HostId); // de client-sidecar accepteert de host bij het joinen
        c2.AcceptSession(HostId);
        using var gameServer = new UdpPeer();
        using var g1 = new UdpPeer();
        using var g2 = new UdpPeer();
        using var hostRelay = new HostRelay(host, gameServer.Port);
        using var r1 = new ClientRelay(c1, HostId);
        using var r2 = new ClientRelay(c2, HostId);
        using var pump = new Pump((host, hostRelay.Deliver), (c1, r1.Deliver), (c2, r2.Deliver));

        g1.SendTo(r1.LocalPort, Encoding.ASCII.GetBytes("een"));
        var (a, fromA) = gameServer.Receive();
        g2.SendTo(r2.LocalPort, Encoding.ASCII.GetBytes("twee"));
        var (b, fromB) = gameServer.Receive();
        Assert.Equal("een", Encoding.ASCII.GetString(a));
        Assert.Equal("twee", Encoding.ASCII.GetString(b));
        Assert.NotEqual(fromA.Port, fromB.Port);

        gameServer.S.SendTo(Encoding.ASCII.GetBytes("voor-twee"), fromB);
        Assert.Equal("voor-twee", Encoding.ASCII.GetString(g2.Receive().Data));
        gameServer.S.SendTo(Encoding.ASCII.GetBytes("voor-een"), fromA);
        Assert.Equal("voor-een", Encoding.ASCII.GetString(g1.Receive().Data));
        Assert.Equal(2, hostRelay.PeerCount);

        hostRelay.RemovePeer(ClientId);
        Assert.Equal(1, hostRelay.PeerCount);
    }

    [Fact]
    public void UnacceptedSessionIsHeldNotDelivered()
    {
        var net = new FakeSteamNetwork();
        using var host = net.CreateUser(HostId, "host");
        using var stranger = net.CreateUser(Client2Id, "vreemde");
        var requests = new List<ulong>();
        host.SessionRequested += requests.Add;
        stranger.Send(HostId, new byte[] { 1, 2, 3 });
        host.RunFrame();
        int got = host.Receive((_, _) => { });
        Assert.Equal(0, got);
        Assert.Equal(new[] { Client2Id }, requests);
        host.AcceptSession(Client2Id);
        Assert.Equal(1, host.Receive((p, d) => Assert.Equal(3, d.Length)));
    }

    [Fact]
    public void ClientRelayIgnoresNonHostPeers()
    {
        var net = new FakeSteamNetwork();
        using var client = net.CreateUser(ClientId, "client");
        using var relay = new ClientRelay(client, HostId);
        using var game = new UdpPeer();
        game.SendTo(relay.LocalPort, new byte[] { 9 });
        Thread.Sleep(100);
        relay.Deliver(Client2Id, new byte[] { 1 });
        game.S.ReceiveTimeout = 200;
        Assert.Throws<SocketException>(() => game.Receive());
        relay.Deliver(HostId, new byte[] { 7, 7 });
        game.S.ReceiveTimeout = 2000;
        Assert.Equal(new byte[] { 7, 7 }, game.Receive().Data);
    }
}

/// <summary>Regelclient zoals de UnrealScript-TcpLink.</summary>
internal sealed class LineClient : IDisposable
{
    private readonly TcpClient _tcp = new();
    private readonly StreamReader _r;
    public List<string> Seen { get; } = new();
    public LineClient(int port)
    {
        _tcp.Connect(IPAddress.Loopback, port);
        _r = new StreamReader(_tcp.GetStream(), Encoding.Latin1);
        _tcp.ReceiveTimeout = 5000;
    }
    public void Send(string line) { var b = Encoding.Latin1.GetBytes(line + "\n"); _tcp.GetStream().Write(b); }
    public ControlMessage Expect(string verb, int timeoutMs = 5000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            string? line;
            try { line = _r.ReadLine(); } catch (IOException) { break; }
            if (line == null) break;
            Seen.Add(line);
            var m = ControlProtocol.Parse(line);
            if (m != null && m.Verb == verb) return m;
        }
        throw new Xunit.Sdk.XunitException($"Geen {verb} binnen {timeoutMs} ms. Gezien:\n" + string.Join("\n", Seen));
    }
    public List<ControlMessage> CollectUntil(string item, string end)
    {
        var list = new List<ControlMessage>();
        while (true)
        {
            var line = _r.ReadLine() ?? throw new Xunit.Sdk.XunitException("verbinding dicht");
            Seen.Add(line);
            var m = ControlProtocol.Parse(line)!;
            if (m.Verb == item) list.Add(m);
            if (m.Verb == end) return list;
        }
    }
    public bool IsClosedByServer()
    {
        try { return _r.ReadLine() == null || _r.ReadLine() == null; } catch { return true; }
    }
    public void Dispose() => _tcp.Dispose();
}

public class SidecarTests
{
    private const ulong HostId = 76561190000001001, ClientId = 76561190000002002, OldId = 76561190000003003;

    private static LineClient Connect(Sidecar s, out ControlMessage welcome)
    {
        var c = new LineClient(s.Port);
        c.Send($"HELLO {s.Token} 1");
        welcome = c.Expect("WELCOME");
        c.Expect("STATUS");
        return c;
    }

    [Fact]
    public void WrongTokenIsRejected()
    {
        var net = new FakeSteamNetwork();
        using var s = new Sidecar(net.CreateUser(HostId, "h"), "0.1.0");
        s.Start();
        using var c = new LineClient(s.Port);
        c.Send("HELLO verkeerd 1");
        var e = c.Expect("ERROR");
        Assert.Equal("auth", e.Get("code"));
        Assert.True(c.IsClosedByServer());

        using var c2 = new LineClient(s.Port);
        c2.Send("STATUS");
        Assert.Equal("auth", c2.Expect("ERROR").Get("code"));
    }

    [Fact]
    public void WithoutSteamEverythingDegradesGracefully()
    {
        using var s = new Sidecar(new UnavailableSteamBackend("Steam niet actief"), "0.1.0");
        s.Start();
        using var c = Connect(s, out var w);
        Assert.Equal("0", w.Get("steam"));
        c.Send("STATUS");
        var st = c.Expect("STATUS");
        Assert.Equal("0", st.Get("steam"));
        Assert.Equal("Steam niet actief", st.Get("reason"));
        c.Send("HOST public");
        Assert.Equal("nosteam", c.Expect("ERROR").Get("code"));
        c.Send("LIST");
        Assert.Equal("0", c.Expect("LOBBYEND").Get("count"));
        c.Send("JOIN 123");
        Assert.Equal("nosteam", c.Expect("ERROR").Get("code"));
        c.Send("PING");
        c.Expect("PONG");
    }

    [Fact]
    public void HostListJoinRelayAndLeave()
    {
        var net = new FakeSteamNetwork();
        var hostSteam = net.CreateUser(HostId, "Host Speler", new[] { ClientId });
        var clientSteam = net.CreateUser(ClientId, "Client Speler", new[] { HostId });
        // Een lobby van een oude modversie: zichtbaar maar grijs, nooit joinen.
        var oldLobby = net.AddStaticLobby(OldId, new Dictionary<string, string>
        {
            ["game"] = LobbyMeta.GameId, ["proto"] = "0+3369", ["modver"] = "0.0.9", ["host"] = "Oud", ["ready"] = "1",
        });
        net.AddStaticLobby(OldId + 1, new Dictionary<string, string> { ["game"] = "spacewar", ["proto"] = "x" });

        using var gameServer = new UdpPeer();
        using var hostSc = new Sidecar(hostSteam, "0.1.0-test", null);
        using var clientSc = new Sidecar(clientSteam, "0.1.0-test", null);
        hostSc.Start();
        clientSc.Start();
        using var hostUi = Connect(hostSc, out var hw);
        using var clientUi = Connect(clientSc, out _);
        Assert.Equal("1", hw.Get("steam"));
        Assert.Equal("Host Speler", hw.Get("name"));
        Assert.Equal(LobbyMeta.Proto, hw.Get("proto"));

        hostUi.Send("HOST public");
        var hosting = hostUi.Expect("HOSTING");
        ulong lobby = ulong.Parse(hosting.Get("lobby"));
        Assert.Equal("0", hosting.Get("ready"));
        Assert.Equal(SidecarRole.Host, hostSc.Role);

        // Nog geen server: niet in de lijst (niet joinbaar), joinen mislukt.
        clientUi.Send("LIST");
        var before = clientUi.CollectUntil("LOBBY", "LOBBYEND");
        Assert.DoesNotContain(before, l => l.Get("id") == lobby.ToString());
        clientUi.Send($"JOIN {lobby}");
        Assert.Equal("join", clientUi.Expect("ERROR").Get("code"));

        hostUi.Send($"SERVER port={gameServer.Port} map=DM-Rankin gametype=DeathMatch players=1 maxplayers=8 name=Mijn%20server");
        hostUi.Expect("OK");
        Assert.Equal("1", hostSteam.GetLobbyData(lobby, "ready"));
        Assert.Equal("DM-Rankin", hostSteam.GetLobbyData(lobby, "map"));
        Assert.Equal("+connect_lobby " + lobby, hostSteam.RichPresence["connect"]);

        clientUi.Send("LIST");
        var lobbies = clientUi.CollectUntil("LOBBY", "LOBBYEND");
        Assert.Equal(2, lobbies.Count); // andere game is weg
        var mine = lobbies.Single(l => l.Get("id") == lobby.ToString());
        Assert.Equal("1", mine.Get("ok"));
        Assert.Equal("Host Speler", mine.Get("host"));
        Assert.Equal("Mijn server", mine.Get("name"));
        Assert.Equal("0.1.0-test", mine.Get("version"));
        var old = lobbies.Single(l => l.Get("id") == oldLobby.ToString());
        Assert.Equal("0", old.Get("ok"));
        Assert.Equal("0.0.9", old.Get("version"));

        clientUi.Send("LIST compatible");
        Assert.Single(clientUi.CollectUntil("LOBBY", "LOBBYEND"));

        // Andere versie: duidelijke melding, nooit joinen.
        clientUi.Send($"JOIN {oldLobby}");
        var err = clientUi.Expect("ERROR");
        Assert.Equal("incompatible", err.Get("code"));
        Assert.Contains("0.0.9", err.Get("msg"));
        Assert.False(clientSteam.IsLobbyMember(oldLobby, ClientId));

        clientUi.Send($"JOIN {lobby}");
        clientUi.Expect("JOINING");
        var joined = clientUi.Expect("JOINED");
        int relayPort = joined.GetInt("port");
        Assert.True(relayPort > 0);
        Assert.Equal("Host Speler", joined.Get("host"));
        Assert.Equal("1", hostUi.Expect("MEMBER").Get("joined"));

        // De client-"game" verbindt met 127.0.0.1:relayPort; de "listen server" antwoordt.
        using var gameClient = new UdpPeer();
        for (int i = 0; i < 20; i++)
        {
            var payload = Encoding.ASCII.GetBytes($"pakket-{i}-" + new string('x', i * 50));
            gameClient.SendTo(relayPort, payload);
            var (got, from) = gameServer.Receive();
            Assert.Equal(payload, got);
            gameServer.S.SendTo(Encoding.ASCII.GetBytes($"ack-{i}"), from);
            Assert.Equal($"ack-{i}", Encoding.ASCII.GetString(gameClient.Receive().Data));
        }
        Assert.Equal(1, hostSc.HostRelay!.PeerCount);

        clientUi.Send("STATUS");
        var st = clientUi.Expect("STATUS");
        Assert.Equal("client", st.Get("role"));
        Assert.Equal(relayPort.ToString(), st.Get("relayport"));

        clientUi.Send("LEAVE");
        clientUi.Expect("LEFT");
        Assert.Equal("0", hostUi.Expect("MEMBER").Get("joined"));
        SpinWait.SpinUntil(() => hostSc.HostRelay!.PeerCount == 0, 3000);
        Assert.Equal(0, hostSc.HostRelay!.PeerCount);
        Assert.Equal(SidecarRole.None, clientSc.Role);
    }

    [Fact]
    public void InviteAndSteamJoinRequestOpenTheGame()
    {
        var net = new FakeSteamNetwork();
        var hostSteam = net.CreateUser(HostId, "Host", new[] { ClientId });
        var clientSteam = net.CreateUser(ClientId, "Client", new[] { HostId });
        using var gameServer = new UdpPeer();
        using var hostSc = new Sidecar(hostSteam, "0.1.0");
        using var clientSc = new Sidecar(clientSteam, "0.1.0");
        hostSc.Start();
        clientSc.Start();
        using var hostUi = Connect(hostSc, out _);
        using var clientUi = Connect(clientSc, out _);

        hostUi.Send("INVITE");
        Assert.Equal("nolobby", hostUi.Expect("ERROR").Get("code"));

        hostUi.Send("HOST friends");
        ulong lobby = ulong.Parse(hostUi.Expect("HOSTING").Get("lobby"));
        hostUi.Send($"SERVER port={gameServer.Port} map=DM-Gael");
        hostUi.Expect("OK");

        hostUi.Send("FRIENDS");
        var friends = hostUi.CollectUntil("FRIEND", "FRIENDEND");
        Assert.Equal("Client", Assert.Single(friends).Get("name"));

        hostUi.Send($"INVITE {ClientId}");
        Assert.Equal("Client", hostUi.Expect("OK").Get("friend"));
        var inv = clientUi.Expect("INVITED");
        Assert.Equal(lobby.ToString(), inv.Get("lobby"));
        Assert.Equal("Host", inv.Get("from"));

        hostUi.Send("INVITE");
        Assert.Equal("1", hostUi.Expect("OK").Get("overlay"));
        Assert.Equal(1, hostSteam.InviteDialogsOpened);

        // Speler accepteert in Steam: de sidecar joint zelf en meldt JOINED aan de game (die dan "open" doet).
        clientSteam.SimulateJoinRequest(lobby);
        var joined = clientUi.Expect("JOINED");
        Assert.True(joined.GetInt("port") > 0);
        Assert.Equal(SidecarRole.Client, clientSc.Role);

        // Host stopt: client krijgt LOBBYCLOSED en ruimt de relay op.
        hostUi.Send("LEAVE");
        hostUi.Expect("LEFT");
        clientUi.Expect("LOBBYCLOSED");
        SpinWait.SpinUntil(() => clientSc.Role == SidecarRole.None, 3000);
        Assert.Null(clientSc.ClientRelay);
    }

    [Fact]
    public void DemoBackendHasCompatibleAndIncompatibleLobby()
    {
        using var demo = FakeSteamBackend.CreateDemo("0.1.0");
        using var s = new Sidecar(demo, "0.1.0");
        s.Start();
        using var c = Connect(s, out var w);
        Assert.Equal("1", w.Get("steam"));
        c.Send("LIST");
        var l = c.CollectUntil("LOBBY", "LOBBYEND");
        Assert.Equal(2, l.Count);
        Assert.Equal(new[] { "1", "0" }, l.Select(x => x.Get("ok")));
    }
}

public class SteamSetupTests
{
    [Fact]
    public void NoSteamProcessMeansUnavailableWithoutLoadingAnything()
    {
        // Procescheck ingespoten: ook op een pc waar Steam wel draait wordt Steam hier nooit geraakt.
        var log = new Log(null, false);
        bool asked = false;
        using var b = SteamworksBackend.Create(Path.GetTempPath(), log, isSteamRunning: () => { asked = true; return false; });
        Assert.True(asked);
        Assert.False(b.IsAvailable);
        Assert.Equal("Steam niet actief", b.UnavailableReason);
    }

    [Fact]
    public void MissingDllMeansUnavailable()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ut2004-nosteamdll-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var b = SteamworksBackend.Create(dir, new Log(null, false), requireSteamProcess: false);
            Assert.False(b.IsAvailable);
            Assert.Contains("ontbreekt", b.UnavailableReason);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void NoSteamOptionAndEnv()
    {
        var o = Options.Parse(new[] { "--no-steam" });
        Assert.True(o.NoSteam);
        using var b = SteamSetup.CreateBackend(o, Path.GetTempPath(), "0.1.0", new Log(null, false));
        Assert.False(b.IsAvailable);
        Assert.StartsWith("Steam niet actief", b.UnavailableReason);
    }

    [Fact]
    public void WritesLinkConfigToUserIni()
    {
        var f = Path.Combine(Path.GetTempPath(), "ut2004-user-" + Guid.NewGuid().ToString("N") + ".ini");
        File.WriteAllText(f, "[Engine.Player]\r\nConfiguredInternetSpeed=50000\r\n");
        try
        {
            SteamSetup.WriteLinkConfig(f, 51234, "abc123", new Log(null, false));
            var d = IniDocument.Load(f);
            Assert.Equal("51234", d.Get(SteamSetup.LinkSection, "SidecarPort"));
            Assert.Equal("abc123", d.Get(SteamSetup.LinkSection, "SidecarToken"));
            Assert.Equal("50000", d.Get("Engine.Player", "ConfiguredInternetSpeed"));
            SteamSetup.WriteLinkConfig(f, 0, "", new Log(null, false));
            Assert.Equal("0", IniDocument.Load(f).Get(SteamSetup.LinkSection, "SidecarPort"));
        }
        finally { File.Delete(f); }
    }

    /// <summary>
    /// Alle exports die SteamNative gebruikt bestaan in de vastgezette steam_api64.dll (SDK 1.65). Alleen laden,
    /// nooit SteamAPI_Init. Draait als de dll er is (tools\fetch-steam-api.ps1 of UT2004ONLINE_STEAM_API_DLL).
    /// </summary>
    [Fact]
    public void PinnedSteamApiHasAllExports()
    {
        var dll = Environment.GetEnvironmentVariable("UT2004ONLINE_STEAM_API_DLL");
        if (string.IsNullOrEmpty(dll)) dll = Path.Combine(AppContext.BaseDirectory, SteamNative.DllName);
        if (!File.Exists(dll)) return;
        Assert.True(NativeLibrary.TryLoad(dll, out var lib));
        var missing = SteamNative.RequiredExports.Where(e => !NativeLibrary.TryGetExport(lib, e, out _)).ToList();
        Assert.Empty(missing);
        var n = SteamNative.TryLoad(dll, out var err);
        Assert.NotNull(n);
        Assert.Equal("", err);
    }
}
