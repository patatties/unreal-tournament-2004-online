// Twee complete launchers (Program.RunAsync) in een proces op hetzelfde nep-Steamnetwerk, elk met een echte game:
//   host:   --host --name ...            client: +connect_lobby <id van die lobby>
// Gebruik: RelayHarness --launcher-e2e --game-dir <UT2004> --mod-dir <mod> --work <scratch> [--port 7790] [--ini-only]
// De aanroeper sluit de games (WM_CLOSE); --ini-only maakt alleen de ini's, zodat die vooraf aangepast kunnen worden.
using UT2004Online;
using UT2004Online.Steam;

static class LauncherE2E
{
    public static int Run(Func<string, string, string> arg, bool iniOnly)
    {
        string work = arg("--work", ""), port = arg("--port", "7790");
        UT2004Online.Program.GameAlreadyRunning = () => false; // twee games op een desktop: de client krijgt -NewWindow
        UserMessage.Sink = m => Console.WriteLine("MELDING: " + m.Replace("\n", " "));
        string[] Common(string side) => ["--test", "--no-update", "--game-dir", arg("--game-dir", ""), "--mod-dir", arg("--mod-dir", ""), "--state-dir", Path.Combine(work, side)];
        if (iniOnly)
        {
            foreach (var side in new[] { "host", "client" }) Launch([.. Common(side), "--dry-run"], null).Wait();
            return 0;
        }

        var net = new FakeSteamNetwork();
        var hostUser = net.CreateUser(76561190000000001, "HostSpeler");
        var clientUser = net.CreateUser(76561190000000002, "ClientSpeler");
        var spy = net.CreateUser(76561190000000003, "Kijker");
        ulong Find()
        {
            IReadOnlyList<ulong> ids = [];
            spy.RequestLobbyList(LobbyMeta.ListFilters(true), l => ids = l);
            spy.RunFrame();
            return ids.FirstOrDefault();
        }

        var host = Launch([.. Common("host"), "--host", "--name", "E2E server", "--max-players", "4", "--", $"-port={port}", "-multihome=127.0.0.1"], hostUser);
        ulong lobby = 0;
        for (int i = 0; i < 1200 && !host.IsCompleted && lobby == 0; i++) { Thread.Sleep(100); lobby = Find(); }
        if (lobby == 0) { Console.WriteLine("FAIL  host-lobby nooit joinbaar"); return 1; }
        var meta = string.Join(" ", new[] { "game", "proto", "name", "map", "gametype", "players", "maxplayers", "ready" }.Select(k => $"{k}={spy.GetLobbyData(lobby, k)}"));
        Console.WriteLine($"PASS  host-lobby {lobby} joinbaar: {meta}");

        var client = Launch([.. Common("client"), "+connect_lobby", lobby.ToString(), "--", "-NewWindow", "-multihome=127.0.0.1"], clientUser);
        bool two = false;
        while (!client.IsCompleted)
        {
            Thread.Sleep(500);
            if (!two && spy.GetLobbyData(lobby, "players") == "2") { two = true; Console.WriteLine("PASS  de listen server meldt 2 spelers"); }
        }
        if (!two) Console.WriteLine("FAIL  nooit 2 spelers op de server");
        Thread.Sleep(500);
        Console.WriteLine($"{(spy.IsLobbyMember(lobby, clientUser.LocalSteamId) ? "FAIL" : "PASS")}  client uit de lobby na afsluiten");
        host.Wait();
        Console.WriteLine($"{(spy.GetLobbyData(lobby, "game") == "" ? "PASS" : "FAIL")}  lobby weg nadat de host-game stopte");
        return 0;
    }

    private static Task<int> Launch(string[] args, ISteamBackend? steam)
    {
        Console.WriteLine("launcher: " + string.Join(' ', args));
        return Task.Run(() => UT2004Online.Program.RunAsync(Options.Parse(args), args, steam));
    }
}
