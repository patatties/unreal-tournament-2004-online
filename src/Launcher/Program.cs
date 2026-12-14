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
        if (o.ShowVersion) { Console.WriteLine($"UT2004Online v{VersionString}"); return 0; }
        if (o.Help) { PrintHelp(); return 0; }

        var state = StateDirs.Resolve(o.StateDir);
        state.EnsureCreated();
        var log = new Log(Path.Combine(state.Logs, "launcher.log"), echo: o.Test || o.DryRun);
        log.Info($"Launcher v{VersionString} gestart.");
        try { File.WriteAllText(Path.Combine(state.Cache, "modversion.txt"), VersionString); } catch { }

        var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "UT2004Online.exe");
        var exeDir = Path.GetDirectoryName(exePath)!;
        Updater.CleanOld(exeDir, log);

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
        GameLocator.CopyTemplates(effectiveMod, state, log);
        var gameArgs = GameLocator.BuildArgs(o, state);

        if (gameExe == null)
        {
            var msg = $"UT2004.exe niet gevonden in {gameDir} (gezocht: {string.Join(", ", GameLocator.ExeCandidates)}). Gebruik --game-dir <pad>.";
            if (o.DryRun)
            {
                Console.WriteLine($"[dry-run] {msg}");
                gameExe = Path.Combine(gameDir, GameLocator.ExeCandidates[0]);
            }
            else { log.Error(msg); Console.Error.WriteLine(msg); return 2; }
        }

        var workDir = Path.GetDirectoryName(gameExe)!;
        var cmd = Native.CommandLine(gameExe, gameArgs);
        if (o.DryRun)
        {
            Console.WriteLine($"[dry-run] versie: {VersionString}");
            Console.WriteLine($"[dry-run] state: {state.Root}");
            Console.WriteLine($"[dry-run] mod: {effectiveMod}");
            Console.WriteLine($"[dry-run] cwd: {workDir}");
            Console.WriteLine($"[dry-run] cmd: {cmd}");
            return 0;
        }

        log.Info($"Start: {cmd}");
        try
        {
            int code;
            if (o.Test) code = Native.RunMinimizedNoActivate(gameExe, gameArgs, workDir);
            else
            {
                var psi = new ProcessStartInfo(gameExe) { WorkingDirectory = workDir, UseShellExecute = false };
                foreach (var a in gameArgs) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi)!;
                p.WaitForExit();
                code = p.ExitCode;
            }
            log.Info($"Game afgesloten, exitcode {code}.");
            return code;
        }
        catch (Exception e) { log.Error($"Starten mislukt: {e.Message}"); return 3; }
    }

    /// <summary>Geeft een exitcode terug als de launcher zichzelf vervangen en herstart heeft; anders null.</summary>
    private static async Task<int?> TryUpdateAsync(Options o, StateDirs state, Log log, string exePath, string modRoot, LauncherConfig cfg, string[] args)
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var upd = new Updater(http, log, Environment.GetEnvironmentVariable("UT2004ONLINE_API_BASE"));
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
                Updater.ExtractZip(v.ModZip, modRoot);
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
                Environment.SetEnvironmentVariable("UT2004ONLINE_JUST_UPDATED", "1");
                var psi = new ProcessStartInfo(exePath) { UseShellExecute = false };
                foreach (var a in args) psi.ArgumentList.Add(a);
                using var p = Process.Start(psi)!;
                p.WaitForExit();
                return p.ExitCode;
            }
        }
        return null;
    }

    private static void PrintHelp() => Console.WriteLine("""
        UT2004Online - launcher en updater voor de UT2004-mod

        Gebruik: UT2004Online.exe [opties] [-- extra game-argumenten]
          --game-dir <pad>   map met de UT2004-installatie (System\UT2004.exe)
          --game-exe <pad>   exe-pad (absoluut, of relatief aan game-dir)
          --mod-dir <pad>    map van de mod (standaard: ouder van launcher\)
          --no-update        sla de update-controle over (ook UT2004ONLINE_NO_UPDATE=1)
          --test             windowed, geen geluid, geen focus stelen
          --windowed         start in een venster
          --dry-run          toon de commandoregel en stop
          --version          toon het versienummer
        """);
}
