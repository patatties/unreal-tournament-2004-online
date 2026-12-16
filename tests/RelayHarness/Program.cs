// RelayHarness: zet een Steam-sessie na zonder Steam.
//   host-sidecar  --HOST/SERVER-->  nep-lobby  <--LIST/JOIN--  client-sidecar
// Daarna loopt het gameverkeer: client-game -> 127.0.0.1:<clientpoort> (ClientRelay) -> nep-transport
//   -> HostRelay (eigen UDP-socket per peer) -> host-game 127.0.0.1:<gamepoort>, en terug.
// Gebruik: RelayHarness --game-port 7777 --port-file pad [--seconds 120] [--drop 0.0]
// Schrijft "CLIENTPORT=<n>" naar --port-file zodra de client gejoind is, en stats naar stdout.
using System.Net.Sockets;
using System.Text;
using UT2004Online;
using UT2004Online.Steam;

if (args.Contains("--live-lobby-test"))
{
    string Arg(string k, string d) { var i = Array.IndexOf(args, k); return i >= 0 && i + 1 < args.Length ? args[i + 1] : d; }
    return LiveLobbyTest.Run(Arg("--dll-dir", AppContext.BaseDirectory), int.Parse(Arg("--hold", "0")), args.Contains("--ready-file") ? Arg("--ready-file", "") : null);
}

if (args.Contains("--launcher-e2e"))
{
    string Arg(string k, string d) { var i = Array.IndexOf(args, k); return i >= 0 && i + 1 < args.Length ? args[i + 1] : d; }
    return LauncherE2E.Run(Arg, args.Contains("--ini-only"));
}

if (args.Contains("--lobby-watch"))
{
    string Arg(string k, string d) { var i = Array.IndexOf(args, k); return i >= 0 && i + 1 < args.Length ? args[i + 1] : d; }
    return LobbyWatch.Run(Arg);
}

int gamePort = 7777, seconds = 120; string? portFile = null; double drop = 0;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--game-port": gamePort = int.Parse(args[++i]); break;
        case "--seconds": seconds = int.Parse(args[++i]); break;
        case "--port-file": portFile = args[++i]; break;
        case "--drop": drop = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
    }
}

var log = new Log(null, true);
var net = new FakeSteamNetwork { DropRate = drop };
var hostUser = net.CreateUser(76561190000000001, "Host (nep-Steam)", new ulong[] { 76561190000000002 });
var clientUser = net.CreateUser(76561190000000002, "Client (nep-Steam)", new ulong[] { 76561190000000001 });
const string ver = "relay-harness";

using var hostSide = new Sidecar(hostUser, ver, log);
using var clientSide = new Sidecar(clientUser, ver, log);
hostSide.Start();
clientSide.Start();

using var h = new Line(hostSide.Port);
using var c = new Line(clientSide.Port);
h.Send($"HELLO {hostSide.Token} 1"); h.Expect("WELCOME");
c.Send($"HELLO {clientSide.Token} 1"); c.Expect("WELCOME");

h.Send("HOST");
var hosting = h.Expect("HOSTING");
h.Send($"SERVER port={gamePort} map=DM-Rankin gametype=DeathMatch players=0 maxplayers=8 name=RelayHarness");
Thread.Sleep(300);

c.Send("LIST compatible");
string? lobby = null;
while (true)
{
    var m = c.Expect("LOBBY", "LOBBYEND");
    if (m.Verb == "LOBBYEND") break;
    if (m.Get("ok") == "1" && m.Get("ready") == "1") lobby ??= m.Get("id");
}
if (lobby == null) { Console.WriteLine("FOUT: geen joinbare lobby gevonden"); return 2; }
c.Send($"JOIN {lobby}");
var joined = c.Expect("JOINED");
var clientPort = joined.GetInt("port");
Console.WriteLine($"JOINED lobby={lobby} clientport={clientPort} -> host game 127.0.0.1:{gamePort}");
if (portFile != null) File.WriteAllText(portFile, $"CLIENTPORT={clientPort}\r\n", Encoding.ASCII);

var end = DateTime.UtcNow.AddSeconds(seconds);
while (DateTime.UtcNow < end && !(portFile != null && File.Exists(portFile + ".stop")))
{
    Thread.Sleep(2000);
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] host: peers={hostSide.HostRelay?.PeerCount} {hostSide.HostRelay?.Stats} | client: {clientSide.ClientRelay?.Stats}");
}
Console.WriteLine($"EINDE host: {hostSide.HostRelay?.Stats} | client: {clientSide.ClientRelay?.Stats}");
c.Send("LEAVE"); h.Send("LEAVE");
Thread.Sleep(200);
return 0;

sealed class Line : IDisposable
{
    private readonly TcpClient _tcp = new();
    private readonly StreamReader _r;
    public Line(int port)
    {
        _tcp.Connect(System.Net.IPAddress.Loopback, port);
        _tcp.ReceiveTimeout = 10000;
        _r = new StreamReader(_tcp.GetStream(), Encoding.Latin1);
    }
    public void Send(string s) { var b = Encoding.Latin1.GetBytes(s + "\n"); _tcp.GetStream().Write(b); }
    public ControlMessage Expect(params string[] verbs)
    {
        while (true)
        {
            var line = _r.ReadLine() ?? throw new IOException("sidecar sloot de verbinding");
            var m = ControlProtocol.Parse(line);
            if (m == null) continue;
            if (m.Verb == "ERROR") throw new InvalidOperationException("sidecar: " + line);
            if (verbs.Contains(m.Verb)) return m;
        }
    }
    public void Dispose() => _tcp.Dispose();
}
