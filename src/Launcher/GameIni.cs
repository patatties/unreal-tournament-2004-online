namespace UT2004Online;

/// <summary>Invoer voor het opbouwen van de state-ini's.</summary>
public sealed record GameIniContext(
    StateDirs State,
    string GameExeDir,          // map van UT2004.exe = basismap/werkmap van de game
    string GameDir,             // installatiemap (bevat System\)
    string ModRoot,             // map van de mod (bevat config\*.ini.template en evt. System\UT2004Online.u)
    Func<(int W, int H)?>? NativeResolution = null);

public sealed record GameIniResult(string Ini, string UserIni, bool IniCreated, bool UserIniCreated, bool MenuActive, List<string> Notes);

/// <summary>
/// Bouwt config\UT2004.ini en config\User.ini in My Games:
///  1. bestaat het bestand nog niet: kopie van Default.ini / DefUser.ini van de game;
///  2. template uit &lt;mod&gt;\config\*.ini.template samenvoegen (eerste keer alles, daarna alleen wat in de template veranderde);
///  3. launcher-sleutels die altijd gelden (state-paden, mod-pakketpad, versie-menu);
///  4. alleen bij de eerste keer: volledig-scherm-resolutie = native resolutie.
/// De laatst toegepaste template staat als kopie naast de ini (&lt;naam&gt;.applied-template).
/// </summary>
public static class GameIni
{
    public const string MenuPackage = "UT2004Online";
    public const string ModMenuClass = "UT2004Online.UT2004OnlineMainMenu";
    public const string DefaultMenuClass = "GUI2K4.UT2K4MainMenuWS";

    public static string AppliedTemplatePath(string iniPath) => iniPath + ".applied-template";

    public static GameIniResult Prepare(GameIniContext c, Log log)
    {
        var s = c.State;
        var notes = new List<string>();
        var modSystem = Path.Combine(c.ModRoot, "System");
        bool pkgInMod = File.Exists(Path.Combine(modSystem, MenuPackage + ".u"));
        bool pkgInGame = File.Exists(Path.Combine(c.GameExeDir, MenuPackage + ".u"))
                         || File.Exists(Path.Combine(c.GameDir, "System", MenuPackage + ".u"));
        bool menu = pkgInMod || pkgInGame;
        bool modSystemSeparate = pkgInMod && !SamePath(modSystem, c.GameExeDir) && !SamePath(modSystem, Path.Combine(c.GameDir, "System"));

        var sys = PrepareOne(c, log, notes, "UT2004.ini", "Default.ini", "UT2004.ini.template", (doc, fresh) =>
        {
            // State-paden. Bewezen met 3374 (fase 2): absolute paden met spaties werken in de ini.
            doc.Set("Core.System", "SavePath", s.Saves);
            doc.Set("Core.System", "CachePath", s.PackageCache);
            // Mod-pakketten uit de modmap laden (TwoFly-modus: mod los van de installatie).
            // Verouderde absolute paden (oude modmap die niet meer bestaat) opruimen.
            doc.RemoveKey("Core.System", "Paths", v => IsStaleAbsolute(v));
            if (modSystemSeparate) doc.AddUnique("Core.System", "Paths", Path.Combine(modSystem, "*.u"));
            if (menu) doc.Set("Engine.GameEngine", "MainMenuClass", ModMenuClass);
            else if (IsModMenu(doc.Get("Engine.GameEngine", "MainMenuClass"))) doc.Set("Engine.GameEngine", "MainMenuClass", DefaultMenuClass);
            if (fresh && c.NativeResolution?.Invoke() is { } r && r.W > 0 && r.H > 0)
            {
                doc.Set("WinDrv.WindowsClient", "FullscreenViewportX", r.W.ToString());
                doc.Set("WinDrv.WindowsClient", "FullscreenViewportY", r.H.ToString());
                notes.Add($"Volledig scherm op native resolutie {r.W}x{r.H} gezet.");
            }
        });

        var user = PrepareOne(c, log, notes, "User.ini", "DefUser.ini", "User.ini.template", (doc, fresh) =>
        {
            // Screenshots: 3374 kent geen ShotDir (staat wel in DefUser.ini, maar geen enkele binary leest hem).
            // ShotMask wordt achter "..\ScreenShots\" geplakt en mag een relatief pad bevatten: zo komen ze in My Games.
            var rel = RelativeFromGame(c.GameExeDir, s.Screenshots);
            if (rel != null) doc.Set("Screenshots", "ShotMask", Path.Combine(rel, "Shot%c"));
            else notes.Add("Screenshots: andere schijf dan de game, blijven in <game>\\ScreenShots.");
            doc.Set("Screenshots", "ShotDir", s.Screenshots); // niet gebruikt door 3374, wel duidelijk voor wie de ini leest
            if (menu) doc.Set("GUI2K4.UT2K4MainMenuWS", "ForceMainMenuClass", ModMenuClass);
            else if (IsModMenu(doc.Get("GUI2K4.UT2K4MainMenuWS", "ForceMainMenuClass"))) doc.Set("GUI2K4.UT2K4MainMenuWS", "ForceMainMenuClass", DefaultMenuClass);
        });

        if (menu) log.Info($"{MenuPackage}.u gevonden ({(pkgInMod ? modSystem : "game-System")}); hoofdmenu met versielabel actief.");
        foreach (var n in notes) log.Info(n);
        return new(sys.Path, user.Path, sys.Created, user.Created, menu, notes);
    }

    private const string LauncherSection = "UT2004Online.Launcher", IntroKey = "IntroMap";
    public const string NoIntroMap = "NoIntro.ut2"; // hoort bij de game

    /// <summary>
    /// Het introfilmpje voor deze ene start overslaan (+connect_lobby, --host): de speler wil meteen de server op. De oude waarde blijft in de
    /// ini staan, zodat <see cref="RestoreIntro"/> hem ook na een crash terugzet. De game bewaart onze sectie als hij de ini herschrijft.
    /// </summary>
    public static void SkipIntro(string ini, Log log)
    {
        try
        {
            if (!File.Exists(ini)) return;
            var d = IniDocument.Load(ini);
            var map = d.Get("URL", "LocalMap");
            if (string.IsNullOrEmpty(map) || map.Equals(NoIntroMap, StringComparison.OrdinalIgnoreCase)) return;
            d.Set(LauncherSection, IntroKey, map);
            d.Set("URL", "LocalMap", NoIntroMap);
            d.Save(ini);
        }
        catch (Exception e) { log.Warn($"Intro overslaan lukt niet: {e.Message}"); }
    }

    /// <summary>Zet de intro terug na <see cref="SkipIntro"/>; doet niets als er niets over te zetten valt.</summary>
    public static void RestoreIntro(string ini, Log log)
    {
        try
        {
            if (!File.Exists(ini)) return;
            var d = IniDocument.Load(ini);
            if (d.Get(LauncherSection, IntroKey) is not { Length: > 0 } map) return;
            d.Set("URL", "LocalMap", map);
            d.Set(LauncherSection, IntroKey, "");
            d.Save(ini);
        }
        catch (Exception e) { log.Warn($"Intro terugzetten lukt niet: {e.Message}"); }
    }

    private static (string Path, bool Created) PrepareOne(GameIniContext c, Log log, List<string> notes,
        string name, string baseName, string templateName, Action<IniDocument, bool> launcherKeys)
    {
        var target = Path.Combine(c.State.Config, name);
        var appliedPath = AppliedTemplatePath(target);
        bool fresh = !File.Exists(target);
        IniDocument doc;
        if (fresh)
        {
            var basePath = FindBase(c, baseName);
            if (basePath == null)
            {
                log.Warn($"{baseName} niet gevonden in de game; {name} wordt door de game zelf aangemaakt (zonder onze instellingen).");
                return (target, false);
            }
            doc = IniDocument.Load(basePath);
            log.Info($"{name} aangemaakt uit {basePath}.");
        }
        else
        {
            try { doc = IniDocument.Load(target); }
            catch (Exception e) { log.Error($"{name} niet leesbaar ({e.Message}); ongewijzigd gelaten."); return (target, false); }
        }
        var before = doc.ToString();

        var tplPath = Path.Combine(c.ModRoot, "config", templateName);
        string? tpl = File.Exists(tplPath) ? File.ReadAllText(tplPath) : null;
        if (tpl != null)
        {
            string? prev = !fresh && File.Exists(appliedPath) ? File.ReadAllText(appliedPath) : null;
            var applied = IniTemplate.Merge(doc, tpl, prev);
            if (applied.Count > 0)
                log.Info($"{templateName}: {applied.Count} instelling(en) toegepast ({(prev == null ? "volledig" : "alleen gewijzigde")}).");
        }
        else log.Info($"Geen {templateName} in {Path.Combine(c.ModRoot, "config")}.");

        launcherKeys(doc, fresh);

        if (fresh || doc.ToString() != before)
        {
            doc.Save(target);
            if (!fresh) log.Info($"{name} bijgewerkt.");
        }
        if (tpl != null) File.WriteAllText(appliedPath, tpl);
        return (target, fresh);
    }

    private static string? FindBase(GameIniContext c, string baseName)
    {
        foreach (var dir in new[] { c.GameExeDir, Path.Combine(c.GameDir, "System") })
        {
            var p = Path.Combine(dir, baseName);
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static bool IsModMenu(string? v) => v != null && v.Trim().StartsWith(MenuPackage + ".", StringComparison.OrdinalIgnoreCase);

    private static bool IsStaleAbsolute(string v)
    {
        v = v.Trim();
        if (!Path.IsPathFullyQualified(v)) return false;
        var dir = Path.GetDirectoryName(v);
        return dir != null && !Directory.Exists(dir);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Relatief pad van "..\ScreenShots" (gezien vanuit de exe-map) naar de doelmap; null bij een andere schijf.</summary>
    public static string? RelativeFromGame(string gameExeDir, string target)
    {
        var shotsDir = Path.GetFullPath(Path.Combine(gameExeDir, "..", "ScreenShots"));
        if (!string.Equals(Path.GetPathRoot(shotsDir), Path.GetPathRoot(Path.GetFullPath(target)), StringComparison.OrdinalIgnoreCase)) return null;
        return Path.GetRelativePath(shotsDir, target);
    }
}
