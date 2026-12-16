using System.Text.Json;
using System.Text.Json.Nodes;

namespace UT2004Online;

public sealed record LauncherConfig(string? GameDir, string? GameExe, string? InstalledMod, string? ModOverride);

public static class GameLocator
{
    public static readonly string[] ExeCandidates = [@"System64\UT2004.exe", @"System\UT2004.exe"];

    public static LauncherConfig LoadConfig(StateDirs s)
    {
        try
        {
            var p = Path.Combine(s.Config, "launcher.json");
            if (!File.Exists(p)) return new(null, null, null, null);
            var n = JsonNode.Parse(File.ReadAllText(p))?.AsObject();
            string? G(string k) => n?[k]?.GetValue<string>();
            return new(G("gameDir"), G("gameExe"), G("installedMod"), G("modOverride"));
        }
        catch { return new(null, null, null, null); }
    }

    public static void SaveConfig(StateDirs s, LauncherConfig c)
    {
        var o = new JsonObject();
        if (c.GameDir != null) o["gameDir"] = c.GameDir;
        if (c.GameExe != null) o["gameExe"] = c.GameExe;
        if (c.InstalledMod != null) o["installedMod"] = c.InstalledMod;
        if (c.ModOverride != null) o["modOverride"] = c.ModOverride;
        Directory.CreateDirectory(s.Config);
        File.WriteAllText(Path.Combine(s.Config, "launcher.json"), o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Mod-root: --mod-dir, anders de bovenliggende map als de exe in "launcher\" staat, anders de exe-map.</summary>
    public static string ResolveModRoot(Options o, string exeDir)
    {
        if (!string.IsNullOrWhiteSpace(o.ModDir)) return Path.GetFullPath(o.ModDir);
        var leaf = Path.GetFileName(exeDir.TrimEnd('\\', '/'));
        var parent = Path.GetDirectoryName(exeDir.TrimEnd('\\', '/'));
        return leaf.Equals("launcher", StringComparison.OrdinalIgnoreCase) && parent != null ? parent : exeDir;
    }

    /// <summary>Volgorde: --game-dir, launcher.json, de bovenliggende map van de exe-map (TwoFly-modus).</summary>
    public static string ResolveGameDir(Options o, LauncherConfig cfg, string exeDir)
    {
        if (!string.IsNullOrWhiteSpace(o.GameDir)) return Path.GetFullPath(o.GameDir);
        if (!string.IsNullOrWhiteSpace(cfg.GameDir)) return Path.GetFullPath(cfg.GameDir);
        var parent = Path.GetDirectoryName(exeDir.TrimEnd('\\', '/'));
        return parent ?? exeDir;
    }

    /// <summary>Configureerbaar via --game-exe of launcher.json; anders eerst System64, dan System. Null = niet gevonden.</summary>
    public static string? ResolveGameExe(Options o, LauncherConfig cfg, string gameDir)
    {
        var explicitExe = !string.IsNullOrWhiteSpace(o.GameExe) ? o.GameExe : cfg.GameExe;
        if (!string.IsNullOrWhiteSpace(explicitExe))
            return Path.IsPathRooted(explicitExe) ? explicitExe : Path.GetFullPath(Path.Combine(gameDir, explicitExe));
        foreach (var c in ExeCandidates)
        {
            var p = Path.Combine(gameDir, c);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>Melding voor de speler als de game niet gevonden is (exitcode 2).</summary>
    public static string NotFoundMessage(string gameDir) =>
        $"Unreal Tournament 2004 is niet gevonden.\n\nGezocht:\n{string.Join("\n", ExeCandidates.Select(c => Path.Combine(gameDir, c)))}\n\n" +
        "Zet de mod in de map van de game (de launcher staat dan in de submap launcher), of geef de map op met --game-dir \"<pad>\".";

    /// <summary>
    /// Game-argumenten. Paden met spaties (My Games, Unreal Tournament 2004) worden als 8.3-pad doorgegeven:
    /// 3374 leest -userini= en -abslog= alleen tot de eerste spatie, ook met aanhalingstekens (getest in fase 2).
    /// -abslog= i.p.v. -log=: -log= opent een extra logvenster (fase 1).
    /// </summary>
    public static List<string> BuildArgs(Options o, StateDirs s, Func<string, string>? shorten = null, string iniName = "UT2004.ini")
    {
        shorten ??= Native.ShortPath;
        var a = new List<string>
        {
            $"-ini={shorten(Path.Combine(s.Config, iniName))}",
            $"-userini={shorten(Path.Combine(s.Config, "User.ini"))}",
            $"-abslog={shorten(Path.Combine(s.Logs, "UT2004.log"))}",
        };
        if (o.Windowed) a.Add("-windowed");
        if (o.Test) a.Add("-nosound");
        // De engine neemt alleen het EERSTE token als map-URL (bv. DM-Rankin?Game=...); zet een URL dus vooraan.
        var url = o.PassThrough.FirstOrDefault(x => x.Length > 0 && x[0] != '-');
        if (url != null) a.Insert(0, url);
        a.AddRange(o.PassThrough.Where(x => !ReferenceEquals(x, url)));
        return a;
    }
}
