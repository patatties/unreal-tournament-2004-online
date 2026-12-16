using System.Globalization;
using UT2004Online.Steam;

namespace UT2004Online;

/// <summary>
/// Wat de launcher vooraf doet voor +connect_lobby. Gaat iets mis, dan krijgt de speler een melding en start de game gewoon in het hoofdmenu.
///
/// Route: de launcher controleert en joint de lobby en zet de relay klaar VOORDAT de game start; de game start zonder URL en krijgt
/// JOINED van de sidecar zodra het hoofdmenu er is. Bewust niet met 127.0.0.1:poort als eerste game-argument:
///  - draait er al een UT2004-venster, dan stuurt UT2004.exe een URL daarheen (WM_COPYDATA) en stopt zelf: weg relay;
///  - start de game met een URL, dan is het hoofdmenu er niet en dus ook de Interaction niet die met de sidecar praat. Uitnodigingen,
///    "Join game" uit Steam, LEAVE en (bij een host) SERVER/ready werken dan niet.
/// Zo lopen opdrachtregel, lobbybrowser en Steam-verzoeken door dezelfde code.
/// </summary>
public static class StartActions
{
    /// <summary>"109775240000000001" → id. Alleen cijfers, past in 64 bits, niet 0.</summary>
    public static bool TryParseLobbyId(string? s, out ulong id) =>
        ulong.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id != 0;

    /// <summary>Voert de start-opdracht uit. Faalt nooit en blijft nooit hangen.</summary>
    public static void Apply(Options o, Sidecar? sidecar, bool menuActive, Log log)
    {
        if (!o.HasConnectLobby) return;
        void Problem(string msg)
        {
            sidecar?.SetStartError("Niet gejoind: " + msg);
            UserMessage.Notice(log, $"Je kunt deze Steam-lobby niet in: {msg}.\n\nUnreal Tournament 2004 start in het hoofdmenu.");
        }

        if (!TryParseLobbyId(o.ConnectLobby, out var id)) { Problem("het lobbynummer achter +connect_lobby is ongeldig"); return; }
        if (sidecar == null) { Problem("de Steam-koppeling van de launcher start niet (zie launcher.log)"); return; }
        if (!sidecar.Steam.IsAvailable) { Problem("Steam is niet actief. Start Steam, log in en probeer het opnieuw"); return; }
        if (!menuActive) { Problem("het mod-pakket UT2004Online.u ontbreekt"); return; }

        log.Info($"+connect_lobby {id}: lobby controleren en joinen...");
        var r = Wait(sidecar.JoinAsync(id), sidecar);
        if (r.Ok) log.Info($"Lobby {id} gejoind; de game verbindt via de relay zodra het hoofdmenu geladen is.");
        else Problem((r.Message ?? "onbekende fout").TrimEnd('.'));
    }

    private static StartResult Wait(Task<StartResult> t, Sidecar s) =>
        // De sidecar bewaakt de tijd zelf (twee Steam-aanroepen); dit is het vangnet als zijn pomp-thread vastzit.
        t.Wait(s.SteamTimeout * 2 + TimeSpan.FromSeconds(5)) ? t.Result : new StartResult("timeout", "Steam antwoordt niet; probeer het later nog eens");
}
