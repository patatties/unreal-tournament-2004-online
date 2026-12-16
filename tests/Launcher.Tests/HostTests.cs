using UT2004Online;
using UT2004Online.Steam;
using Xunit;

public class HostSettingsTests
{
    private static HostSettings? Create(out string error, params string[] args) =>
        HostSettings.TryCreate(Options.Parse(["--host", .. args]), m => m != "DM-BestaatNiet", out error);

    [Fact]
    public void Defaults()
    {
        var h = Create(out _)!;
        Assert.Equal("DM-Rankin?Game=XGame.xDeathMatch?MaxPlayers=8?Listen", h.Url);
        Assert.False(h.FriendsOnly);
        Assert.Null(h.ServerName);
    }

    [Theory]
    [InlineData("CTF-FaceClassic", null, "CTF-FaceClassic?Game=XGame.xCTFGame?")]
    [InlineData("ONS-Torlan.ut2", null, "ONS-Torlan?Game=Onslaught.ONSOnslaughtGame?")]
    [InlineData(null, "ctf", "CTF-FaceClassic?Game=XGame.xCTFGame?")]
    [InlineData(null, "Team DeathMatch", "DM-Rankin?Game=XGame.xTeamGame?")]
    [InlineData(null, "xTeamGame", "DM-Rankin?Game=XGame.xTeamGame?")]
    [InlineData("DM-Gael", "MijnMod.MijnGame", "DM-Gael?Game=MijnMod.MijnGame?")]
    [InlineData("DM-1on1-Trite[v2]", null, "DM-1on1-Trite[v2]?Game=XGame.xDeathMatch?")]
    public void MapAndGameType(string? map, string? type, string url)
    {
        var a = new List<string>();
        if (map != null) a.AddRange(["--map", map]);
        if (type != null) a.AddRange(["--gametype", type]);
        Assert.StartsWith(url, Create(out _, a.ToArray())!.Url);
    }

    [Theory]
    [InlineData("--map", "DM-Rankin?Game=Evil.Game")]
    [InlineData("--map", "DM Rankin")]
    [InlineData("--map", @"..\..\evil")]
    [InlineData("--map", "DM-Rankin#x")]
    [InlineData("--map", "10.0.0.1/DM-Rankin")]
    [InlineData("--map", "DM-Rankin\n")]
    [InlineData("--map", "DM-BestaatNiet")]
    [InlineData("--map", "")]
    [InlineData("--gametype", "XGame.xDeathMatch?AdminName=x")]
    [InlineData("--gametype", "Onbekend")]
    [InlineData("--gametype", "VCTF")] // geen standaardmap
    [InlineData("--max-players", "1")]
    [InlineData("--max-players", "33")]
    [InlineData("--max-players", "8?x")]
    [InlineData("--max-players", "acht")]
    [InlineData("--name", "")]
    [InlineData("--name", "x\ny")]
    [InlineData("--name", "12345678901234567890123456789012345678901")]
    public void Refused(string option, string value)
    {
        Assert.Null(Create(out var error, option, value));
        Assert.NotEqual("", error);
    }

    [Fact]
    public void OptionsAreConsumedAndMissingValueIsAnError()
    {
        var o = Options.Parse(["--host", "--map", "DM-Gael", "--name", "Mijn ? server", "--max-players", "4", "--friends-only", "--gametype", "TDM", "-foo"]);
        Assert.True(o is { Host: true, FriendsOnly: true, HostMap: "DM-Gael", HostName: "Mijn ? server", HostMaxPlayers: "4", HostGameType: "TDM" });
        Assert.Equal(["-foo"], o.PassThrough);
        // De naam mag een ? bevatten, maar staat nooit in de URL.
        Assert.DoesNotContain("Mijn", HostSettings.TryCreate(o, _ => true, out _)!.Url);
        o = Options.Parse(["--host", "--map", "--test"]);
        Assert.True(o.Test);
        Assert.Null(HostSettings.TryCreate(o, _ => true, out _));
    }
}

[Collection("meldingen")]
public class HostFlowTests
{
    private const ulong HostId = 76561190000001001, ClientId = 76561190000002002;

    private static List<string> Apply(Sidecar s, params string[] args)
    {
        using var msg = new CapturedMessages();
        StartActions.Apply(Options.Parse(args), s, true, m => m == "DM-Rankin", new Log(null, false));
        return msg.All;
    }

    private static ControlMessage Hello(LineClient c, Sidecar s)
    {
        c.Send($"HELLO {s.Token} 1");
        c.Expect("WELCOME");
        return c.Expect("STATUS");
    }

    [Fact]
    public void LobbyIsReadyOnlyWhenTheServerRunsAndGoneAfterExit()
    {
        var net = new FakeSteamNetwork();
        var steam = net.CreateUser(HostId, "Host");
        var other = net.CreateUser(ClientId, "Client");
        var s = new Sidecar(steam, "0.2.0");
        s.Start();
        Assert.Empty(Apply(s, "--host", "--name", "Mijn server", "--max-players", "4"));
        var lobby = s.LobbyId;
        Assert.NotEqual(0UL, lobby);
        string G(string k) => other.GetLobbyData(lobby, k);
        Assert.Equal((LobbyMeta.GameId, LobbyMeta.Proto, "0"), (G("game"), G("proto"), G("ready")));
        Assert.Equal(("Mijn server", "DM-Rankin", "DeathMatch", "4"), (G("name"), G("map"), G("gametype"), G("maxplayers")));

        using (var early = new Sidecar(other, "0.2.0"))
        {
            early.Start();
            Assert.Contains("nog niet klaar", Assert.Single(Apply(early, "+connect_lobby", lobby.ToString())));
        }

        using var g = new LineClient(s.Port);
        Assert.Equal("host", Hello(g, s).Get("role"));
        var open = g.Expect("OPEN");
        Assert.Equal("DM-Rankin?Game=XGame.xDeathMatch?MaxPlayers=4?Listen", open.Get("url"));
        Assert.Equal("Mijn server", open.Get("name"));
        g.Send("PING"); g.Expect("PONG");
        Assert.Equal("0", G("ready"));

        g.Send("SERVER port=7777 map=DM-Rankin gametype=DeathMatch players=1 maxplayers=4 name=Mijn%20server");
        g.Expect("OK");
        Assert.Equal("1", G("ready"));

        // Na een levelwissel komt OPEN niet nog eens.
        using var g2 = new LineClient(s.Port);
        Hello(g2, s);
        g2.Send("PING"); g2.Expect("PONG");
        Assert.DoesNotContain(g2.Seen, l => l.StartsWith("OPEN"));

        s.Dispose(); // game afgesloten
        Assert.Equal("", G("game"));
    }

    [Fact]
    public void LongUrlIsNotTruncated()
    {
        using var s = new Sidecar(new UnavailableSteamBackend("Steam niet actief"), "0.2.0");
        s.Start();
        var url = "DM-" + new string('x', 60) + "?Game=" + new string('a', 30) + "." + new string('b', 30) + "?MaxPlayers=32?Listen";
        s.SetStartUrl(url, null);
        using var g = new LineClient(s.Port);
        Hello(g, s);
        Assert.Equal(url, g.Expect("OPEN").Get("url"));
    }

    [Fact]
    public void FriendsOnlyLobbyIsNotListedForStrangers()
    {
        var net = new FakeSteamNetwork();
        using var s = new Sidecar(net.CreateUser(HostId, "Host"), "0.2.0");
        s.Start();
        Assert.Empty(Apply(s, "--host", "--friends-only"));
        var stranger = net.CreateUser(ClientId, "Vreemde");
        IReadOnlyList<ulong>? ids = null;
        stranger.RequestLobbyList(LobbyMeta.ListFilters(true), l => ids = l);
        stranger.RunFrame();
        Assert.Empty(ids!);
    }

    [Fact]
    public void WithoutSteamALanServerStartsAndThePlayerIsTold()
    {
        using var s = new Sidecar(new UnavailableSteamBackend("Steam niet actief"), "0.2.0");
        s.Start();
        var m = Assert.Single(Apply(s, "--host"));
        Assert.Contains("Steam is niet actief", m);
        Assert.Contains("LAN-server", m);
        using var g = new LineClient(s.Port);
        Assert.Equal("none", Hello(g, s).Get("role"));
        Assert.EndsWith("?Listen", g.Expect("OPEN").Get("url"));
    }

    [Fact]
    public void SteamTimeoutFallsBackToLanAndTheLateLobbyIsLeft()
    {
        var net = new FakeSteamNetwork();
        var b = net.CreateUser(HostId, "Host");
        using var s = new Sidecar(b, "0.2.0") { SteamTimeout = TimeSpan.FromMilliseconds(300) };
        s.Start();
        b.Silent = true;
        Assert.Contains("LAN-server", Assert.Single(Apply(s, "--host")));
        b.ReleaseAnswers();
        Thread.Sleep(200);
        Assert.Equal(SidecarRole.None, s.Role);
        Assert.Empty(net.Lobbies);
    }

    [Fact]
    public void InvalidOptionOrBothSwitchesStartTheMainMenu()
    {
        var net = new FakeSteamNetwork();
        using var s = new Sidecar(net.CreateUser(HostId, "Host"), "0.2.0");
        s.Start();
        Assert.Contains("Hosten lukt niet", Assert.Single(Apply(s, "--host", "--map", "DM-X?Listen")));
        Assert.Contains("kies er een", Assert.Single(Apply(s, "--host", "+connect_lobby", "123")));
        Assert.Empty(net.Lobbies);
        using var g = new LineClient(s.Port);
        Hello(g, s);
        g.Send("PING"); g.Expect("PONG");
        Assert.DoesNotContain(g.Seen, l => l.StartsWith("OPEN"));
    }
}
