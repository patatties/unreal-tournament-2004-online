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

    /// <summary>Kopieert ini-templates uit &lt;modroot&gt;\config\ naar de state-config als ze daar nog niet staan.</summary>
    public static List<string> CopyTemplates(string modRoot, StateDirs s, Log log)
    {
        var copied = new List<string>();
        foreach (var name in new[] { "UT2004.ini", "User.ini" })
        {
            var dst = Path.Combine(s.Config, name);
            if (File.Exists(dst)) continue;
            var src = Path.Combine(modRoot, "config", name);
            if (!File.Exists(src)) { log.Info($"Geen template voor {name} in de mod; de game maakt hem zelf aan."); continue; }
            File.Copy(src, dst);
            copied.Add(name);
            log.Info($"Template gekopieerd: {name}");
        }
        return copied;
    }

    public static List<string> BuildArgs(Options o, StateDirs s)
    {
        var a = new List<string>
        {
            $"-ini={Path.Combine(s.Config, "UT2004.ini")}",
            $"-userini={Path.Combine(s.Config, "User.ini")}",
            $"-log={Path.Combine(s.Logs, "UT2004.log")}",
        };
        if (o.Windowed) a.Add("-windowed");
        if (o.Test) a.Add("-nosound");
        a.AddRange(o.PassThrough);
        return a;
    }
}
