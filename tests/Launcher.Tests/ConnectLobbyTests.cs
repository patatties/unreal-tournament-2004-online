using UT2004Online;
using UT2004Online.Steam;
using Xunit;

public class ConnectLobbyOptionTests
{
    [Theory]
    [InlineData("+connect_lobby")]
    [InlineData("+CONNECT_LOBBY")]
    [InlineData("--connect-lobby")]
    public void ConsumedAndNotPassedToTheGame(string name)
    {
        var o = Options.Parse([name, "109775240000000001", "--windowed", "-foo"]);
        Assert.True(o.HasConnectLobby);
        Assert.Equal("109775240000000001", o.ConnectLobby);
        Assert.True(o.Windowed);
        Assert.Equal(["-foo"], o.PassThrough);
    }

    [Fact]
    public void SingleArgumentForm()
    {
        var o = Options.Parse(["+connect_lobby 123"]);
        Assert.True(o.HasConnectLobby);
        Assert.Equal("123", o.ConnectLobby);
        Assert.Empty(o.PassThrough);
    }

    [Fact]
    public void MissingValueDoesNotEatTheNextOption()
    {
        var o = Options.Parse(["+connect_lobby", "--test"]);
        Assert.True(o.HasConnectLobby);
        Assert.Null(o.ConnectLobby);
        Assert.True(o.Test);
        Assert.True(Options.Parse(["+connect_lobby"]).HasConnectLobby);
    }

    [Fact]
    public void AfterDoubleDashItGoesToTheGame()
    {
        var o = Options.Parse(["--", "+connect_lobby", "1"]);
        Assert.False(o.HasConnectLobby);
        Assert.Equal(["+connect_lobby", "1"], o.PassThrough);
    }

    [Theory]
    [InlineData("109775240000000001", true)]
    [InlineData("18446744073709551615", true)]
    [InlineData("18446744073709551616", false)]
    [InlineData("0", false)]
    [InlineData("-5", false)]
    [InlineData("+5", false)]
    [InlineData(" 5", false)]
    [InlineData("5?x", false)]
    [InlineData("0x10", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void LobbyIdValidation(string? s, bool ok) => Assert.Equal(ok, StartActions.TryParseLobbyId(s, out _));
}

[Collection("meldingen")]
public class ConnectLobbyTests
{
    private const ulong HostId = 76561190000001001, ClientId = 76561190000002002;
    private static readonly Log NoLog = new(null, false);

    private static Dictionary<string, string> Meta(params (string K, string V)[] change)
    {
        var d = new Dictionary<string, string>
        {
            ["game"] = LobbyMeta.GameId, ["proto"] = LobbyMeta.Proto, ["modver"] = "0.2.0", ["host"] = "Host",
            ["players"] = "1", ["maxplayers"] = "8", ["ready"] = "1",
        };
        foreach (var (k, v) in change) d[k] = v;
        return d;
    }

    /// <summary>Voert +connect_lobby uit en geeft de meldingen; de sidecar blijft voor verdere controles open.</summary>
    private static List<string> Connect(Sidecar s, string lobby, bool menu = true)
    {
        using var msg = new CapturedMessages();
        StartActions.Apply(Options.Parse(["+connect_lobby", lobby]), s, menu, _ => true, NoLog);
        return msg.All;
    }

    private static (FakeSteamNetwork Net, FakeSteamBackend Steam, Sidecar S) Client()
    {
        var net = new FakeSteamNetwork();
        var b = net.CreateUser(ClientId, "Client");
        var s = new Sidecar(b, "0.2.0") { SteamTimeout = TimeSpan.FromMilliseconds(400) };
        s.Start();
        return (net, b, s);
    }

    private static ControlMessage Hello(LineClient c, Sidecar s)
    {
        c.Send($"HELLO {s.Token} 1");
        c.Expect("WELCOME");
        return c.Expect("STATUS");
    }

    [Fact]
    public void JoinsBeforeTheGameStartsAndDeliversJoinedOnFirstHello()
    {
        var net = new FakeSteamNetwork();
        using var gameServer = new UdpPeer();
        using var host = new Sidecar(net.CreateUser(HostId, "Host Speler"), "0.2.0");
        using var client = new Sidecar(net.CreateUser(ClientId, "Client"), "0.2.0");
        host.Start();
        client.Start();
        using var h = new LineClient(host.Port);
        Hello(h, host);
        h.Send("HOST public");
        var lobby = h.Expect("HOSTING").Get("lobby");
        h.Send($"SERVER port={gameServer.Port} map=DM-Rankin players=1 maxplayers=8");
        h.Expect("OK");

        Assert.Empty(Connect(client, lobby));
        Assert.Equal(SidecarRole.Client, client.Role);

        using var g = new LineClient(client.Port);
        Assert.Equal("client", Hello(g, client).Get("role"));
        var joined = g.Expect("JOINED");
        Assert.Equal(lobby, joined.Get("lobby"));
        Assert.Equal("Host Speler", joined.Get("host"));
        using var game = new UdpPeer();
        game.SendTo(joined.GetInt("port"), [1, 2, 3]);
        Assert.Equal(new byte[] { 1, 2, 3 }, gameServer.Receive().Data);

        // Een volgende verbinding (levelwissel) krijgt JOINED niet nog eens: dat zou opnieuw verbinden.
        using var g2 = new LineClient(client.Port);
        Hello(g2, client);
        g2.Send("PING");
        g2.Expect("PONG");
        Assert.DoesNotContain(g2.Seen, l => l.StartsWith("JOINED"));
    }

    [Fact]
    public void IncompatibleVersion()
    {
        var (net, b, s) = Client();
        using var _ = s;
        var id = net.AddStaticLobby(HostId, Meta(("proto", "0+3369"), ("modver", "0.0.9")));
        var m = Assert.Single(Connect(s, id.ToString()));
        Assert.Contains("Andere modversie (0.0.9", m);
        Assert.Contains("hoofdmenu", m);
        Assert.False(b.IsLobbyMember(id, ClientId));
        Assert.Equal(SidecarRole.None, s.Role);

        // De game toont het ook: ERROR bij de eerste verbinding.
        using var g = new LineClient(s.Port);
        Hello(g, s);
        Assert.Contains("Andere modversie", g.Expect("ERROR").Get("msg"));
    }

    [Fact]
    public void OtherGameFullNotReadyAndGone()
    {
        var (net, b, s) = Client();
        using var _ = s;
        Assert.Contains("geen lobby van Unreal", Assert.Single(Connect(s, net.AddStaticLobby(HostId, Meta(("game", "spacewar"))).ToString())));
        Assert.Contains("vol (8/8", Assert.Single(Connect(s, net.AddStaticLobby(HostId, Meta(("players", "8"))).ToString())));
        Assert.Contains("vol", Assert.Single(Connect(s, net.AddStaticLobby(HostId, Meta(), members: LobbyMeta.DefaultMaxMembers).ToString())));
        Assert.Contains("nog niet klaar", Assert.Single(Connect(s, net.AddStaticLobby(HostId, Meta(("ready", "0"))).ToString())));
        Assert.Contains("bestaat niet meer", Assert.Single(Connect(s, "109775249999999999")));
        Assert.Equal(SidecarRole.None, s.Role);
    }

    [Fact]
    public void InvalidIdNoSteamAndMissingPackage()
    {
        var (net, _, s) = Client();
        using var _1 = s;
        Assert.Contains("lobbynummer", Assert.Single(Connect(s, "12?x")));
        Assert.Contains("UT2004Online.u", Assert.Single(Connect(s, net.AddStaticLobby(HostId, Meta()).ToString(), menu: false)));
        using var off = new Sidecar(new UnavailableSteamBackend("Steam niet actief"), "0.2.0");
        off.Start();
        Assert.Contains("Steam is niet actief", Assert.Single(Connect(off, "123")));
    }

    [Fact]
    public void SteamSilentGivesTimeoutAndALateJoinIsUndone()
    {
        var (net, b, s) = Client();
        using var _ = s;
        var id = net.AddStaticLobby(HostId, Meta());
        b.Silent = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Contains("antwoordt niet", Assert.Single(Connect(s, id.ToString())));
        Assert.True(sw.ElapsedMilliseconds < 5000);
        b.ReleaseAnswers();
        Thread.Sleep(200);
        Assert.Equal(SidecarRole.None, s.Role);
        Assert.False(b.IsLobbyMember(id, ClientId));
        // Daarna werkt joinen gewoon weer.
        Assert.Empty(Connect(s, id.ToString()));
        Assert.Equal(SidecarRole.Client, s.Role);
    }

    [Fact]
    public void GameThatNeverConnectsLeavesTheLobby()
    {
        var (net, b, s) = Client();
        using var _ = s;
        s.GameTimeout = TimeSpan.FromMilliseconds(200);
        var id = net.AddStaticLobby(HostId, Meta());
        Assert.Empty(Connect(s, id.ToString()));
        Assert.True(SpinWait.SpinUntil(() => s.Role == SidecarRole.None, 3000));
        Assert.False(b.IsLobbyMember(id, ClientId));
        using var g = new LineClient(s.Port);
        Hello(g, s);
        Assert.Equal("timeout", g.Expect("ERROR").Get("code"));
    }

    [Fact]
    public void SteamJoinRequestBeforeTheMenuIsDeliveredToo()
    {
        var (net, b, s) = Client();
        using var _ = s;
        var id = net.AddStaticLobby(HostId, Meta());
        b.SimulateJoinRequest(id);
        Assert.True(SpinWait.SpinUntil(() => s.Role == SidecarRole.Client, 3000));
        // Zelfde lobby ook nog via +connect_lobby: geen fout, en JOINED komt een keer.
        Assert.Empty(Connect(s, id.ToString()));
        using var g = new LineClient(s.Port);
        Hello(g, s);
        Assert.Equal(id.ToString(), g.Expect("JOINED").Get("lobby"));
        g.Send("PING");
        g.Expect("PONG");
        Assert.Single(g.Seen, l => l.StartsWith("JOINED"));
    }
}
