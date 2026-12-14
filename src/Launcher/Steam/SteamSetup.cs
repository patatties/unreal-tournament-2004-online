namespace UT2004Online.Steam;

/// <summary>Start de sidecar voor de launcher en vertelt de game (user-ini) waar hij zit.</summary>
public static class SteamSetup
{
    public const string LinkSection = "UT2004Online.UT2004OnlineSteamLink";

    /// <summary>
    /// Kiest de backend: <c>--no-steam</c> / <c>UT2004ONLINE_STEAM=off</c> = uit; <c>UT2004ONLINE_STEAM_FAKE=1</c> = nep-netwerk
    /// met demo-lobbies (alleen tests/screenshots); anders echte Steam als die draait. Faalt nooit.
    /// </summary>
    public static ISteamBackend CreateBackend(Options o, string dllDir, string modVersion, Log log)
    {
        if (o.NoSteam || string.Equals(Environment.GetEnvironmentVariable("UT2004ONLINE_STEAM"), "off", StringComparison.OrdinalIgnoreCase))
        {
            log.Info("Steam niet actief: uitgezet (--no-steam / UT2004ONLINE_STEAM=off). LAN/internet werken gewoon.");
            return new UnavailableSteamBackend("Steam niet actief (uitgezet)");
        }
        if (Environment.GetEnvironmentVariable("UT2004ONLINE_STEAM_FAKE") == "1")
        {
            log.Warn("UT2004ONLINE_STEAM_FAKE=1: nep-Steam met demo-lobbies (alleen voor tests).");
            return FakeSteamBackend.CreateDemo(modVersion);
        }
        try { return SteamworksBackend.Create(dllDir, log); }
        catch (Exception e)
        {
            log.Warn($"Steam niet actief ({e.Message}).");
            return new UnavailableSteamBackend("Steam niet actief");
        }
    }

    public static Sidecar? Start(Options o, string dllDir, string modVersion, Log log)
    {
        ISteamBackend? backend = null;
        try
        {
            backend = CreateBackend(o, dllDir, modVersion, log);
            var s = new Sidecar(backend, modVersion, log);
            s.Start();
            return s;
        }
        catch (Exception e)
        {
            log.Error($"Sidecar niet gestart ({e.Message}); Steam-knoppen in de game tonen 'niet beschikbaar'.");
            backend?.Dispose();
            return null;
        }
    }

    /// <summary>Poort + token in de user-ini (sectie van UT2004OnlineSteamLink, config(user)). Poort 0 = geen sidecar.</summary>
    public static void WriteLinkConfig(string userIni, int port, string token, Log log)
    {
        try
        {
            if (!File.Exists(userIni)) { log.Warn($"{userIni} bestaat niet; sidecar-poort niet doorgegeven."); return; }
            var doc = IniDocument.Load(userIni);
            doc.Set(LinkSection, "SidecarPort", port.ToString());
            doc.Set(LinkSection, "SidecarToken", token);
            doc.Save(userIni);
        }
        catch (Exception e) { log.Warn($"Sidecar-poort niet in de user-ini gezet: {e.Message}"); }
    }
}
