// Kijkt via ECHTE Steam (Spacewar 480) vanuit een tweede proces naar de lobby van een launcher met --host. Alleen handmatig starten, met akkoord
// van de eigenaar van het account: RelayHarness --lobby-watch --name <servernaam> [--seconds <s>] [--id-file <f>] [--refused-file <f>] [--dll-dir <map>]
//  --id-file:      lees hieruit een lobby-id en volg de metadata van die lobby rechtstreeks (friends-only staat niet in de lijst)
//  --refused-file: maak twee lobbies die een launcher moet weigeren (ander protocol, andere game) en schrijf hun id's hierheen
// Geen uitnodigingen, geen overlay; toont nooit Steam-namen.
using UT2004Online;
using UT2004Online.Steam;

static class LobbyWatch
{
    static readonly string[] Keys = ["game", "proto", "name", "map", "gametype", "players", "maxplayers", "ready"];

    public static int Run(Func<string, string, string> arg)
    {
        var backend = SteamworksBackend.Create(arg("--dll-dir", AppContext.BaseDirectory), new Log(null, false));
        if (!backend.IsAvailable) { Console.WriteLine("Steam niet beschikbaar"); return 2; }
        string name = arg("--name", ""), idFile = arg("--id-file", ""), refused = arg("--refused-file", "");
        var made = new List<ulong>();
        void Say(string s) { Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {s}"); Console.Out.Flush(); }
        bool Pump(Func<bool> until, int ms)
        {
            for (var end = DateTime.UtcNow.AddMilliseconds(ms); DateTime.UtcNow < end; Thread.Sleep(20)) { backend.RunFrame(); if (until()) return true; }
            return false;
        }
        string Describe(ulong id) => string.Join(" ", Keys.Select(k => $"{k}={backend.GetLobbyData(id, k)}"));
        try
        {
            if (refused != "")
            {
                foreach (var (game, proto) in new[] { (LobbyMeta.GameId, "0+3369"), ("andere-game", LobbyMeta.Proto) })
                {
                    ulong id = 0;
                    backend.CreateLobby(LobbyVisibility.Public, 2, (l, _) => id = l);
                    if (!Pump(() => id != 0, 10000)) { Say("lobby maken mislukt"); return 1; }
                    made.Add(id);
                    foreach (var (k, v) in new[] { ("game", game), ("proto", proto), ("modver", "0.0.9"), ("name", "fase 8 weigertest"), ("ready", "1") }) backend.SetLobbyData(id, k, v);
                    Say($"weigertest-lobby {id}: {Describe(id)}");
                }
                Pump(() => false, 1500);
                File.WriteAllLines(refused, made.Select(m => m.ToString()));
            }
            string last = "", lastDirect = "";
            for (var end = DateTime.UtcNow.AddSeconds(int.Parse(arg("--seconds", "60"))); DateTime.UtcNow < end;)
            {
                IReadOnlyList<ulong>? list = null;
                backend.RequestLobbyList([new("game", LobbyMeta.GameId), new("name", name)], l => list = l);
                var now = !Pump(() => list != null, 8000) ? "lijst: geen antwoord"
                    : list!.Count == 0 ? "lijst: niet gevonden" : "lijst: " + string.Join(" | ", list.Select(l => $"{l} {Describe(l)}"));
                if (now != last) Say(last = now);
                if (idFile != "" && File.Exists(idFile) && ulong.TryParse(File.ReadAllText(idFile).Trim(), out var direct))
                {
                    bool? ok = null;
                    backend.RequestLobbyData(direct, b => ok = b);
                    var d = !Pump(() => ok != null, 5000) ? "direct: geen antwoord" : ok == true ? $"direct: {direct} {Describe(direct)}" : $"direct: {direct} bestaat niet";
                    if (d != lastDirect) Say(lastDirect = d);
                }
                Pump(() => false, 1000);
            }
        }
        finally
        {
            foreach (var id in made) backend.LeaveLobby(id);
            Pump(() => false, 500);
            backend.Dispose();
            Say("afgesloten");
        }
        return 0;
    }
}
