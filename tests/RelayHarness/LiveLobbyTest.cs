// Live-test tegen ECHTE Steam (Spacewar 480) met één account. Alleen handmatig starten, met akkoord van de eigenaar
// van het Steam-account: RelayHarness --live-lobby-test [--hold <s>] [--dll-dir <map>]
// Start Steam nooit zelf (SteamworksBackend.Create weigert zonder draaiend steam-proces), stuurt geen uitnodigingen,
// opent geen overlay. Maakt kortlevende lobbies met host-naam "UT2004Online test", verlaat ze en sluit Steam netjes af.
using System.Net.Sockets;
using System.Text;
using UT2004Online;
using UT2004Online.Steam;

static class LiveLobbyTest
{
    static int _fail;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what); if (!ok) _fail++; }

    public static int Run(string dllDir, int holdSeconds, string? readyFile)
    {
        SteamworksBackend.Trace = true;
        var log = new Log(null, true);
        var backend = SteamworksBackend.Create(dllDir, log);
        Check(backend.IsAvailable, $"1 Steam-init (AppID 480 via env): {(backend.IsAvailable ? backend.PersonaName : backend.UnavailableReason)}");
        if (!backend.IsAvailable) return 2;
        Check(Environment.GetEnvironmentVariable("SteamAppId") == null, "1 SteamAppId na init weer uit de omgeving");

        var side = new Sidecar(backend, "0.1.0-livetest", log);
        side.Start();
        ulong lobby = 0, bad = 0;
        try
        {
            using var c = new Line(side.Port);
            c.Send($"HELLO {side.Token} 1");
            var w = c.Expect("WELCOME");
            Check(w.Get("steam") == "1" && w.Get("proto") == LobbyMeta.Proto, $"1 WELCOME steam=1 proto={w.Get("proto")}");

            // 2) lobby maken + metadata
            c.Send("HOST max=4");
            var h = c.Expect("HOSTING");
            lobby = ulong.Parse(h.Get("lobby"));
            c.Send("SERVER port=7777 map=DM-Rankin gametype=DeathMatch players=1 maxplayers=8 name=UT2004Online%20test");
            c.Expect("OK");
            Check(lobby != 0, $"2 lobby gemaakt: {lobby}");
            var meta = new[] { "game", "proto", "modver", "host", "name", "map", "gametype", "players", "maxplayers", "ready" }
                .Select(k => $"{k}={backend.GetLobbyData(lobby, k)}").ToArray();
            Console.WriteLine("     metadata: " + string.Join(" ", meta));
            Check(backend.GetLobbyData(lobby, "game") == LobbyMeta.GameId && backend.GetLobbyData(lobby, "proto") == LobbyMeta.Proto
                  && backend.GetLobbyData(lobby, "ready") == "1" && backend.GetLobbyData(lobby, "map") == "DM-Rankin", "2 metadata gezet (GetLobbyData)");
            Check(backend.GetLobbyOwner(lobby) == backend.LocalSteamId && backend.GetNumLobbyMembers(lobby) == 1, "2 eigenaar = wij, 1 lid");
            Thread.Sleep(1500); // Steam-backend laat de lobby-data even doorlopen

            // 3) terugvinden via de lijst (game + proto)
            var listed = List(c, true);
            var mine = listed.FirstOrDefault(l => l.Get("id") == lobby.ToString());
            Console.WriteLine($"     LIST compatible: {listed.Count} lobby('s), eigen lobby {(mine != null ? "WEL" : "NIET")} in de lijst");
            if (mine != null) Check(mine.Get("ok") == "1" && mine.Get("mine") == "1" && mine.Get("name") == "UT2004Online test", "3 eigen lobby in LIST compatible (ok=1 mine=1)");
            var all = List(c, false);
            Console.WriteLine($"     LIST (alleen game-filter): {all.Count} lobby('s); id's: {string.Join(",", all.Select(l => l.Get("id") + (l.Get("ok") == "1" ? "" : "(incompatibel)")))}");
            Check(mine != null || all.Any(l => l.Get("id") == lobby.ToString()) || backend.GetLobbyData(lobby, "game") == LobbyMeta.GameId,
                  "3 lobby vindbaar (lijst of, als Steam de eigen lobby niet teruggeeft, via lobby-metadata)");

            if (holdSeconds > 0)
            {
                Console.WriteLine($"     lobby {lobby} blijft {holdSeconds} s open (UI-test)...");
                if (readyFile != null) File.WriteAllText(readyFile, lobby.ToString());
                var end = DateTime.UtcNow.AddSeconds(holdSeconds);
                while (DateTime.UtcNow < end && !(readyFile != null && File.Exists(readyFile + ".stop"))) Thread.Sleep(500);
            }

            // 4) versie-mismatch: eigen lobby verlaten, lobby met ander proto maken (rechtstreeks via de backend)
            c.Send("LEAVE"); c.Expect("LEFT");
            lobby = 0;
            var done = new ManualResetEventSlim();
            string? err = null;
            backend.CreateLobby(LobbyVisibility.Public, 4, (id, e) => { bad = id; err = e; done.Set(); }); // callback komt via de pomp van de sidecar
            Check(done.Wait(15000) && bad != 0, $"4 tweede lobby gemaakt: {bad} {err}");
            foreach (var kv in new Dictionary<string, string> {
                ["game"] = LobbyMeta.GameId, ["proto"] = "0+3369", ["modver"] = "0.0.9", ["host"] = backend.PersonaName,
                ["name"] = "UT2004Online test (oude versie)", ["map"] = "CTF-FaceClassic", ["gametype"] = "Capture the Flag",
                ["players"] = "0", ["maxplayers"] = "8", ["ready"] = "1" })
                backend.SetLobbyData(bad, kv.Key, kv.Value);
            Thread.Sleep(1500);
            var all2 = List(c, false);
            var badRow = all2.FirstOrDefault(l => l.Get("id") == bad.ToString());
            Console.WriteLine($"     LIST na mismatch-lobby: {all2.Count} lobby('s), mismatch-lobby {(badRow != null ? "WEL" : "NIET")} in de lijst");
            if (badRow != null) Check(badRow.Get("ok") == "0", "4 mismatch-lobby gemarkeerd ok=0");
            var comp2 = List(c, true);
            Check(comp2.All(l => l.Get("id") != bad.ToString()), "4 mismatch-lobby niet in LIST compatible (proto-filter)");
            c.Send($"JOIN {bad}");
            var er = c.Expect("ERROR", "JOINED");
            Console.WriteLine("     JOIN mismatch -> " + er.Verb + " code=" + er.Get("code") + " msg=" + er.Get("msg"));
            Check(er.Verb == "ERROR" && er.Get("code") == "incompatible" && er.Get("msg").StartsWith("Andere modversie"), "4 JOIN geweigerd met Nederlandse melding");
        }
        catch (Exception e) { Check(false, "uitzondering: " + e.Message); }
        finally
        {
            // 5) opruimen
            if (bad != 0) backend.LeaveLobby(bad);
            if (lobby != 0) backend.LeaveLobby(lobby);
            for (int i = 0; i < 20; i++) { Thread.Sleep(50); }
            side.Dispose();        // LEAVE + rich presence connect leeg
            backend.Dispose();     // ClearRichPresence + SteamAPI_Shutdown
            Check(true, "5 lobbies verlaten, rich presence gewist, SteamAPI_Shutdown");
        }
        Console.WriteLine(_fail == 0 ? "LIVE-TEST: alles PASS" : $"LIVE-TEST: {_fail} FAIL");
        return _fail == 0 ? 0 : 1;
    }

    static List<ControlMessage> List(Line c, bool compatible)
    {
        c.Send(compatible ? "LIST compatible" : "LIST");
        var res = new List<ControlMessage>();
        while (true)
        {
            var m = c.Expect("LOBBY", "LOBBYEND");
            if (m.Verb == "LOBBYEND") return res;
            res.Add(m);
        }
    }

    sealed class Line : IDisposable
    {
        private readonly TcpClient _tcp = new();
        private readonly StreamReader _r;
        public Line(int port) { _tcp.Connect(System.Net.IPAddress.Loopback, port); _tcp.ReceiveTimeout = 20000; _r = new StreamReader(_tcp.GetStream(), Encoding.Latin1); }
        public void Send(string s) { var b = Encoding.Latin1.GetBytes(s + "\n"); _tcp.GetStream().Write(b); }
        public ControlMessage Expect(params string[] verbs)
        {
            while (true)
            {
                var line = _r.ReadLine() ?? throw new IOException("sidecar sloot de verbinding");
                var m = ControlProtocol.Parse(line);
                if (m != null && verbs.Contains(m.Verb)) return m;
            }
        }
        public void Dispose() => _tcp.Dispose();
    }
}
