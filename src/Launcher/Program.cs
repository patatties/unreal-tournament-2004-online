using System.Diagnostics;
using System.Reflection;

namespace UT2004Online;

public static class Program
{
    public static string VersionString =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0-dev+unknown";

    public static async Task<int> Main(string[] args)
    {
        var o = Options.Parse(args);
        if (o.ShowVersion || o.Help || o.SteamCheck || o.DryRun || o.Test) ConsoleOutput.AttachToParent();
        UserMessage.Quiet = UserMessage.ShouldBeQuiet(o, ConsoleOutput.IsRedirected, Environment.GetEnvironmentVariable("UT2004ONLINE_NO_DIALOGS"));
        try { return await RunAsync(o, args); }
        catch (Exception e)
        {
            // Zonder console zou een onverwachte fout anders onzichtbaar zijn (bv. Documenten niet beschrijfbaar).
            UserMessage.Fatal(new Log(null, echo: true), $"De launcher is gestopt door een onverwachte fout:\n{e.GetType().Name}: {e.Message}");
            return 1;
        }
    }

    /// <summary>Vervangbaar voor tests.</summary>
    internal static Func<bool> GameAlreadyRunning { get; set; } = Native.IsGameWindowOpen;

    /// <summary>De eigenlijke launcher, zonder console-instellingen (tests roepen hem in hun eigen proces aan).</summary>
    /// <param name="backend">Alleen voor tests: deze Steam-backend gebruiken in plaats van echte Steam.</param>
    internal static async Task<int> RunAsync(Options o, string[] args, Steam.ISteamBackend? backend = null)
    {
        if (o.ShowVersion) { Console.WriteLine($"UT2004Online v{VersionString}"); return 0; }
        if (o.Help) { PrintHelp(); return 0; }

        var state = StateDirs.Resolve(o.StateDir);
        state.EnsureCreated();
        var log = new Log(Path.Combine(state.Logs, "launcher.log"), echo: o.Test || o.DryRun);
        log.Info($"Launcher v{VersionString} gestart.");
        try { File.WriteAllText(Path.Combine(state.Cache, "modversion.txt"), VersionString); } catch { }

        var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "UT2004Online.exe");
        var exeDir = Path.GetDirectoryName(exePath)!;
        if (o.SteamCheck) return SteamCheck(exeDir, log);
        Updater.CleanOld(exeDir, log);

        if ((o.HasConnectLobby || o.Host) && !o.DryRun && GameAlreadyRunning())
        {
            UserMessage.Fatal(log, "Unreal Tournament 2004 draait al.\n\n" + (o.Host
                ? "Host in de game zelf met Steam: Host, of sluit de game eerst."
                : "Kies de lobby in de game zelf onder Steam: Lobbies, of sluit de game eerst."));
            return 4;
        }

        var cfg = GameLocator.LoadConfig(state);
        var modRoot = GameLocator.ResolveModRoot(o, exeDir);

        // --- Updaten ---
        bool skip = o.NoUpdate
            || Environment.GetEnvironmentVariable("UT2004ONLINE_NO_UPDATE") == "1"
            || Environment.GetEnvironmentVariable("UT2004ONLINE_JUST_UPDATED") == "1";
        if (skip) log.Info("Updates uitgesteld (--no-update / UT2004ONLINE_NO_UPDATE / net bijgewerkt).");
        else
        {
            try
            {
                int? rc = await TryUpdateAsync(o, state, log, exePath, modRoot, cfg, args);
                if (rc != null) return rc.Value; // launcher is vervangen en opnieuw gestart
                cfg = GameLocator.LoadConfig(state);
            }
            catch (Exception e) { log.Error($"Update-fout (genegeerd): {e.Message}"); }
        }

        // --- Game starten ---
        var effectiveMod = cfg.ModOverride is { Length: > 0 } mo && Directory.Exists(mo) ? mo : modRoot;
        var gameDir = GameLocator.ResolveGameDir(o, cfg, exeDir);
        var gameExe = GameLocator.ResolveGameExe(o, cfg, gameDir);
        if (gameExe == null)
        {
            var msg = $"UT2004.exe niet gevonden in {gameDir} (gezocht: {string.Join(", ", GameLocator.ExeCandidates)}). Gebruik --game-dir <pad>.";
            if (o.DryRun)
            {
                Console.WriteLine($"[dry-run] {msg}");
                gameExe = Path.Combine(gameDir, GameLocator.ExeCandidates[0]);
            }
            else
            {
                log.Error(msg);
                if (!o.Test) Console.Error.WriteLine(msg); // --test echoot het log al
                UserMessage.Fatal(log, GameLocator.NotFoundMessage(gameDir));
                return 2;
            }
        }

        var workDir = Path.GetDirectoryName(gameExe)!;
        // De engine zoekt maps in ..\Maps vanuit zijn eigen map. In de VFS-repack staan de maps in de .bins;
        // vul hieronder vfsMaps, dan controleert mapExists in de index in plaats van op schijf.
        HashSet<string>? vfsMaps = null;
        string MapNameOnly(string m) => m.EndsWith(".ut2", StringComparison.OrdinalIgnoreCase) ? m[..^4] : m;
        bool mapExists(string map) => vfsMaps != null
            ? vfsMaps.Contains(MapNameOnly(map))
            : File.Exists(Path.Combine(workDir, "..", "Maps", map + ".ut2"));
        bool menuActive = false;
        try
        {
            menuActive = GameIni.Prepare(new GameIniContext(state, workDir, gameDir, effectiveMod, Native.PrimaryDisplayResolution), log).MenuActive;
        }
        catch (Exception e) { log.Error($"Ini's samenvoegen mislukt (game start met de bestaande ini's): {e.Message}"); }
        GameIni.RestoreIntro(Path.Combine(state.Config, "UT2004.ini"), log); // na een crash
        var iniName = "UT2004.ini";
        if (o.Test)
        {
            // Testmodus (AGENTS.md 8): nooit muis vangen, nooit volledig scherm. In een aparte kopie,
            // zodat de echte ini van de speler niet verandert.
            try
            {
                var real = Path.Combine(state.Config, "UT2004.ini");
                if (File.Exists(real))
                {
                    var t = IniDocument.Load(real);
                    t.Set("WinDrv.WindowsClient", "CaptureMouse", "False");
                    t.Set("WinDrv.WindowsClient", "StartupFullscreen", "False");
                    iniName = "UT2004.test.ini";
                    t.Save(Path.Combine(state.Config, iniName));
                }
            }
            catch (Exception e) { log.Warn($"Test-ini niet gemaakt: {e.Message}"); }
        }
        // --no-steam only disables our sidecar. The game also has its own public uplink.
        // Never start a LAN listen match with the player's public settings, even on an IO failure.
        var url = o.PassThrough.FirstOrDefault(x => x.Length > 0 && x[0] != '-');
        var options = url?.Split('?').Skip(1).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (o.NoSteam && options != null && options.Contains("Listen") && options.Contains("LAN"))
        {
            var lan = IniDocument.Load(Path.Combine(state.Config, iniName));
            foreach (var key in new[] { "DoUplink", "UplinkToGamespy", "SendStats" })
                lan.Set("IpDrv.MasterServerUplink", key, "False");
            // MasterServerLauncher still needs one entry to provide LAN queries.
            lan.Set("IpDrv.MasterServerLink", "MasterServerList", "(Address=\"127.0.0.1\",Port=28902,Group=1)");
            lan.Set("UWeb.WebServer", "bEnabled", "False");
            if (options.Contains("TwoFlyParty")) lan.Set("Engine.AccessControl", "GamePassword", "");
            iniName = "UT2004.lan.ini";
            lan.Save(Path.Combine(state.Config, iniName));
        }
        var gameArgs = GameLocator.BuildArgs(o, state, iniName: iniName);

        // VFS (repack): vanilla-bestanden worden rechtstreeks uit de .bins gelezen door ut2004vfs.dll in het game-proces.
        var vfsExe = o.VfsExe ?? Environment.GetEnvironmentVariable("UT2004ONLINE_VFS_EXE");
        var vfsDll = o.VfsDll ?? Environment.GetEnvironmentVariable("UT2004ONLINE_VFS_DLL");
        bool vfs = !string.IsNullOrWhiteSpace(vfsExe) || !string.IsNullOrWhiteSpace(vfsDll);
        if (vfs)
        {
            if (string.IsNullOrWhiteSpace(vfsExe) || string.IsNullOrWhiteSpace(vfsDll))
            { log.Error("VFS onvolledig: geef zowel --vfs-exe als --vfs-dll."); return 3; }
            vfsExe = Path.GetFullPath(vfsExe);
            vfsDll = Path.GetFullPath(vfsDll);
            if (!File.Exists(vfsExe) || !File.Exists(vfsDll))
            {
                var m = $"VFS-bestanden ontbreken: exe {(File.Exists(vfsExe) ? "ok" : "ONTBREEKT")}, dll {(File.Exists(vfsDll) ? "ok" : "ONTBREEKT")} ({vfsDll}).";
                log.Error(m); Console.Error.WriteLine(m); return 3;
            }
            log.Info($"VFS: exe {vfsExe}, dll {vfsDll}, root {gameDir}, mod {effectiveMod}, state {state.Root}");
            vfsMaps = VfsIndex.ReadMapNames(vfsExe, log);
            Environment.SetEnvironmentVariable("UT2004VFS_EXE", vfsExe);
            Environment.SetEnvironmentVariable("UT2004VFS_ROOT", gameDir);
            Environment.SetEnvironmentVariable("UT2004VFS_MOD", effectiveMod);
            Environment.SetEnvironmentVariable("UT2004VFS_STATE", state.Root);
            Environment.SetEnvironmentVariable("UT2004VFS_LOG", Path.Combine(state.Logs, "vfs.log"));
        }

        // DPI: 3374 is niet DPI-aware en een extern manifest wordt genegeerd (fase 1). Compat-laag alleen voor het child-proces.
        var compat = Native.AppendCompatLayer(Environment.GetEnvironmentVariable("__COMPAT_LAYER"));
        var cmd = Native.CommandLine(gameExe, gameArgs);
        if (o.DryRun)
        {
            Console.WriteLine($"[dry-run] versie: {VersionString}");
            Console.WriteLine($"[dry-run] state: {state.Root}");
            Console.WriteLine($"[dry-run] mod: {effectiveMod}");
            Console.WriteLine($"[dry-run] cwd: {workDir}");
            Console.WriteLine($"[dry-run] env: __COMPAT_LAYER={compat}");
            Console.WriteLine($"[dry-run] steam: {(o.NoSteam ? "uit (--no-steam)" : "sidecar start bij het spelen; " + (Steam.SteamworksBackend.IsSteamProcessRunning() ? "Steam draait" : "Steam niet actief"))}");
            Console.WriteLine($"[dry-run] vfs: {(vfs ? $"{vfsDll} (exe {vfsExe})" : "uit")}");
            if (o.HasConnectLobby) Console.WriteLine($"[dry-run] +connect_lobby: {(StartActions.TryParseLobbyId(o.ConnectLobby, out var lid) ? lid : "ongeldig lobbynummer")}");
            if (o.Host) Console.WriteLine($"[dry-run] --host: {(HostSettings.TryCreate(o, mapExists, out var herr) is { } hs ? $"{hs.Url} naam={hs.ServerName ?? "(uit de game)"} {(hs.FriendsOnly ? "alleen vrienden" : "openbaar")}" : "ongeldig: " + herr)}");
            Console.WriteLine($"[dry-run] cmd: {cmd}");
            return 0;
        }

        // Steam-sidecar (fase 6): lobbies + relay, zolang de game draait. Zonder Steam: alleen "Steam niet actief" in de UI.
        var userIni = Path.Combine(state.Config, "User.ini");
        using var sidecar = Steam.SteamSetup.Start(o, exeDir, VersionString, log, backend);
        Steam.SteamSetup.WriteLinkConfig(userIni, sidecar?.Port ?? 0, sidecar?.Token ?? "", log);
        // Eerste keer met Steam: spelersnaam = Steam-naam, maar alleen als de naam nog "Player" is.
        if (sidecar is { Steam.IsAvailable: true }) PlayerName.ApplySteamName(userIni, sidecar.Steam.PersonaName, log);

        var gameIni = Path.Combine(state.Config, iniName);
        try
        {
            if ((o.HasConnectLobby || o.Host) && mapExists("NoIntro")) GameIni.SkipIntro(gameIni, log);
            StartActions.Apply(o, sidecar, menuActive, mapExists, log);
            log.Info($"Start: {cmd}");
            Environment.SetEnvironmentVariable("__COMPAT_LAYER", compat); // erft alleen door naar de game
            // Eigen CreateProcess (geen ProcessStartInfo): de game heeft een eigen quoting nodig (zie Native.Quote).
            int code = Native.Run(gameExe, gameArgs, workDir, o.Test ? Native.SW_SHOWMINNOACTIVE : null,
                injectDll: vfs ? vfsDll : null, log: m => log.Info(m));
            log.Info($"Game afgesloten, exitcode {code}.");
            return code;
        }
        catch (Exception e)
        {
            UserMessage.Fatal(log, $"Unreal Tournament 2004 kan niet gestart worden.\n\n{gameExe}\n{e.Message}");
            return 3;
        }
        finally
        {
            GameIni.RestoreIntro(gameIni, log);
            // Oude poort mag niet blijven staan (een later los gestarte game zou anders een vreemde poort proberen).
            if (sidecar != null) Steam.SteamSetup.WriteLinkConfig(userIni, 0, "", log);
            sidecar?.Dispose();       // eerst lobby verlaten en relays dicht ...
            sidecar?.Steam.Dispose(); // ... dan SteamAPI_Shutdown
        }
    }

    /// <summary>Geeft een exitcode terug als de launcher zichzelf vervangen en herstart heeft; anders null.</summary>
    private static async Task<int?> TryUpdateAsync(Options o, StateDirs state, Log log, string exePath, string modRoot, LauncherConfig cfg, string[] args)
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var upd = new Updater(http, log, Environment.GetEnvironmentVariable("UT2004ONLINE_API_BASE"), state.Cache);
        var rel = await upd.GetLatestAsync();
        if (rel == null) return null;

        SemVer.TryParse(VersionString, out var own);
        var current = own;
        if (SemVer.TryParse(cfg.InstalledMod, out var inst) && inst > current) current = inst;
        if (rel.Version <= current) { log.Info($"Up-to-date (huidig {current}, laatste {rel.Tag})."); return null; }

        log.Info($"Nieuwere release {rel.Tag} gevonden (huidig {current}).");
        var v = await upd.DownloadAndVerifyAsync(rel, Path.Combine(state.Cache, "update"));
        if (v == null) return null;

        if (v.ModZip != null)
        {
            string? overridePath = null;
            if (Updater.IsWritable(modRoot))
            {
                Updater.ExtractZip(v.ModZip, modRoot, exePath);
                log.Info($"Mod {rel.Version} uitgepakt in {modRoot}.");
            }
            else
            {
                overridePath = Path.Combine(state.Cache, "mod", rel.Version.ToString());
                Updater.ExtractZip(v.ModZip, overridePath);
                log.Warn($"Installatiemap niet beschrijfbaar; mod {rel.Version} uitgepakt in {overridePath} en daarvandaan gebruikt.");
            }
            GameLocator.SaveConfig(state, cfg with { InstalledMod = rel.Version.ToString(), ModOverride = overridePath });
        }

        if (v.LauncherExe != null)
        {
            if (Updater.SwapExe(exePath, v.LauncherExe, log))
            {
                log.Info("Nieuwe launcher geplaatst; herstart.");
                return Restart(exePath, args);
            }
        }
        return null;
    }

    /// <summary>Herstart na een zelf-update: alle argumenten ongewijzigd door, en geen consolevenster.</summary>
    internal static ProcessStartInfo RestartInfo(string exePath, string[] args, bool redirect)
    {
        var psi = new ProcessStartInfo(exePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            // Een venster-programma erft omgeleide uitvoer niet vanzelf: dan zelf doorgeven.
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["UT2004ONLINE_JUST_UPDATED"] = "1";
        return psi;
    }

    private static int Restart(string exePath, string[] args)
    {
        bool redirect = ConsoleOutput.IsRedirected;
        using var p = Process.Start(RestartInfo(exePath, args, redirect))!;
        if (redirect)
        {
            var copy = Task.WhenAll(
                p.StandardOutput.BaseStream.CopyToAsync(Console.OpenStandardOutput()),
                p.StandardError.BaseStream.CopyToAsync(Console.OpenStandardError()));
            try { copy.Wait(); } catch { /* lezer weg: de game blijft gewoon draaien */ }
        }
        p.WaitForExit();
        return p.ExitCode;
    }

    /// <summary>
    /// --steam-check: laadt steam_api64.dll en controleert alle exports (NativeAOT-pad). Alleen als Steam al draait,
    /// wordt Steam ook echt geïnitialiseerd (AppID 480) en weer afgesloten. Start Steam nooit.
    /// </summary>
    private static int SteamCheck(string exeDir, Log log)
    {
        var dll = Path.Combine(exeDir, Steam.SteamNative.DllName);
        var n = Steam.SteamNative.TryLoad(dll, out var err);
        Console.WriteLine(n != null ? $"steam_api64.dll: geladen, {Steam.SteamNative.RequiredExports.Length} exports aanwezig" : $"steam_api64.dll: {err}");
        if (n == null) return 1;
        bool running = Steam.SteamworksBackend.IsSteamProcessRunning();
        Console.WriteLine($"Steam-client: {(running ? "draait" : "niet actief")}");
        if (!running) return 0;
        using var b = Steam.SteamworksBackend.Create(exeDir, log);
        Console.WriteLine(b.IsAvailable ? $"Steam OK: {b.PersonaName} ({b.LocalSteamId}), AppID {Steam.LobbyMeta.SpacewarAppId}" : $"Steam: {b.UnavailableReason}");
        return b.IsAvailable ? 0 : 1;
    }

    private static void PrintHelp() => Console.WriteLine("""
        UT2004Online - launcher en updater voor de UT2004-mod

        Gebruik: UT2004Online.exe [opties] [-- extra game-argumenten]
          --game-dir <pad>   map met de UT2004-installatie (System\UT2004.exe)
          --game-exe <pad>   exe-pad (absoluut, of relatief aan game-dir)
          --mod-dir <pad>    map van de mod (standaard: ouder van launcher\)
          +connect_lobby <id>  join deze Steam-lobby (ook --connect-lobby <id>). Lukt dat niet, dan volgt een
                             melding en start de game in het hoofdmenu
          --host             host meteen een server met een Steam-lobby (zonder Steam: alleen LAN)
            --map <naam>         standaard DM-Rankin, of een map die bij --gametype hoort
            --gametype <type>    standaard wat bij de map hoort, anders DeathMatch. DM, TDM, CTF, ICTF, ONS, AS, BR,
                                 DOM, VCTF, MUT, LMS, INV of Pakket.Klasse
            --max-players <n>    2 t/m 32, standaard 8
            --name <naam>        servernaam (max. 40 tekens), standaard die van de game
            --friends-only       lobby alleen voor je Steam-vrienden
          --no-update        sla de update-controle over (ook UT2004ONLINE_NO_UPDATE=1)
          --no-steam         geen Steam-sidecar (ook UT2004ONLINE_STEAM=off); LAN/internet werken gewoon
          --steam-check      controleer steam_api64.dll (en Steam zelf, alleen als die al draait)
          --test             windowed, geen geluid, geen focus stelen, muis niet vangen
                             (eigen kopie config\UT2004.test.ini; de echte ini blijft zoals hij is)
          --windowed         start in een venster
          --vfs-exe <pad>    repack-exe met vanilla-index (VFS-modus; vanilla wordt niet uitgepakt)
          --vfs-dll <pad>    ut2004vfs.dll die in het game-proces geladen wordt (VFS-modus)
          --dry-run          bouw de ini's, toon de commandoregel en stop
          --version          toon het versienummer
        """);
}
