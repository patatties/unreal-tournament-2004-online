using System.Text;
using UT2004Online;
using Xunit;

// Synthetische ini's (geen inhoud van de game: die hoort niet in deze publieke repo).
public class IniDocumentTests
{
    private const string Base = """
        [Engine.Engine]
        ;RenderDevice=D3D11Drv.D3D11RenderDevice
        RenderDevice=D3D9Drv.D3D9RenderDevice
        Language=int

        [Core.System]
        SavePath=../Save
        Paths=../System/*.u
        Paths=../Maps/*.ut2
        Suppress=DevLoad

        [WinDrv.WindowsClient]
        WindowedViewportX=640
        """;

    [Fact]
    public void SetReplacesActiveKeyAndKeepsComment()
    {
        var d = IniDocument.Parse(Base);
        Assert.True(d.Set("engine.engine", "renderdevice", "D3D11Drv.D3D11RenderDevice"));
        Assert.Equal("D3D11Drv.D3D11RenderDevice", d.Get("Engine.Engine", "RenderDevice"));
        Assert.Contains(";RenderDevice=D3D11Drv.D3D11RenderDevice", d.Lines);
        Assert.Contains("RenderDevice=D3D11Drv.D3D11RenderDevice", d.Lines); // schrijfwijze van de game blijft
        Assert.False(d.Set("Engine.Engine", "RenderDevice", "D3D11Drv.D3D11RenderDevice")); // geen wijziging
    }

    [Fact]
    public void SetAddsKeyAtEndOfSectionAndCreatesSection()
    {
        var d = IniDocument.Parse(Base);
        d.Set("Engine.Engine", "New", "1");
        var l = d.Lines.ToList();
        Assert.Equal(l.IndexOf("Language=int") + 1, l.IndexOf("New=1")); // voor de lege regel
        d.Set("Brand.New", "K", "v");
        Assert.Equal("v", d.Get("Brand.New", "K"));
        Assert.Equal("[Brand.New]", d.Lines[^2]);
        Assert.Equal("K=v", d.Lines[^1]);
    }

    [Fact]
    public void ListOperations()
    {
        var d = IniDocument.Parse(Base);
        Assert.True(d.AddUnique("Core.System", "Paths", @"C:\Mod\System\*.u"));
        Assert.False(d.AddUnique("Core.System", "Paths", @"c:\mod\system\*.U"));
        Assert.Equal(["../System/*.u", "../Maps/*.ut2", @"C:\Mod\System\*.u"], d.GetAll("Core.System", "Paths"));
        Assert.True(d.RemoveValue("Core.System", "Paths", "../Maps/*.ut2"));
        Assert.Equal(["../System/*.u", @"C:\Mod\System\*.u"], d.GetAll("Core.System", "Paths"));
        d.SetList("Core.System", "Paths", ["a", "b"]);
        Assert.Equal(["a", "b"], d.GetAll("Core.System", "Paths"));
        Assert.Equal("DevLoad", d.Get("Core.System", "Suppress"));
        Assert.True(d.RemoveKey("Core.System", "Paths"));
        Assert.Empty(d.GetAll("Core.System", "Paths"));
    }

    [Fact]
    public void SaveRoundTripAnsiAndUnicode()
    {
        var dir = Path.Combine(Path.GetTempPath(), "uti-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, "a.ini");
        var d = IniDocument.Parse(Base);
        d.Save(p);
        Assert.NotEqual(0xFF, File.ReadAllBytes(p)[0]); // ANSI
        Assert.Equal(Base.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n", Encoding.Latin1.GetString(File.ReadAllBytes(p)).Replace("\r\r", "\r"));
        d.Set("Core.System", "SavePath", @"C:\Users\Zoë\Документы\My Games\Unreal Tournament 2004\saves");
        d.Save(p);
        var b = File.ReadAllBytes(p);
        Assert.Equal(0xFF, b[0]); Assert.Equal(0xFE, b[1]); // UTF-16 LE met BOM
        Assert.Equal(@"C:\Users\Zoë\Документы\My Games\Unreal Tournament 2004\saves", IniDocument.Load(p).Get("Core.System", "SavePath"));
        Directory.Delete(dir, true);
    }
}

public class IniTemplateTests
{
    private const string Base = """
        [Core.System]
        Paths=../System/*.u
        Paths=../Maps/*.ut2
        EditPackages=Core
        EditPackages=Engine

        [WinDrv.WindowsClient]
        MaxOfflineFrameRate=200
        FullscreenViewportX=1024
        """;

    [Fact]
    public void ParseOps()
    {
        var t = IniTemplate.Parse("""
            ; commentaar
            Losse=1
            [A]
            K=1
            L=x
            L=y
            +P=add
            -P=del
            !Q
            """);
        Assert.Equal(5, t.Count);
        Assert.Equal((IniOp.Set, "K"), (t[0].Op, t[0].Key));
        Assert.Equal(IniOp.List, t[1].Op); Assert.Equal(["x", "y"], t[1].Values);
        Assert.Equal(IniOp.Add, t[2].Op); Assert.Equal(IniOp.Remove, t[3].Op); Assert.Equal(IniOp.Clear, t[4].Op);
    }

    [Fact]
    public void FirstMergeAppliesEverything()
    {
        var d = IniDocument.Parse(Base);
        var applied = IniTemplate.Merge(d, """
            [WinDrv.WindowsClient]
            MaxOfflineFrameRate=240
            [Core.System]
            +EditPackages=UT2004Online
            +Paths=../System/*.u
            -Paths=../Maps/*.ut2
            [New.Section]
            A=1
            """, null);
        Assert.Equal(5, applied.Count);
        Assert.Equal("240", d.Get("WinDrv.WindowsClient", "MaxOfflineFrameRate"));
        Assert.Equal(["Core", "Engine", "UT2004Online"], d.GetAll("Core.System", "EditPackages"));
        Assert.Equal(["../System/*.u"], d.GetAll("Core.System", "Paths")); // + is uniek, - haalt weg
        Assert.Equal("1", d.Get("New.Section", "A"));
    }

    [Fact]
    public void ListInTemplateReplacesWholeList()
    {
        var d = IniDocument.Parse(Base);
        IniTemplate.Merge(d, "[Core.System]\nEditPackages=Core\nEditPackages=Mine\n", null);
        Assert.Equal(["Core", "Mine"], d.GetAll("Core.System", "EditPackages"));
        Assert.Equal(2, d.GetAll("Core.System", "Paths").Count);
    }

    [Fact]
    public void RemergeKeepsUserChangesAndAppliesOnlyChangedKeys()
    {
        const string v1 = "[WinDrv.WindowsClient]\nMaxOfflineFrameRate=240\nFullscreenViewportX=1920\n[Core.System]\n+EditPackages=UT2004Online\n";
        const string v2 = "[WinDrv.WindowsClient]\nMaxOfflineFrameRate=300\nFullscreenViewportX=1920\n[Core.System]\n+EditPackages=UT2004Online\n[X]\nNew=1\n";
        var d = IniDocument.Parse(Base);
        IniTemplate.Merge(d, v1, null);
        // de speler past dingen aan in het menu
        d.Set("WinDrv.WindowsClient", "FullscreenViewportX", "2560");
        d.RemoveValue("Core.System", "EditPackages", "UT2004Online");

        // zelfde template nog eens: niets
        Assert.Empty(IniTemplate.Merge(d, v1, v1));
        Assert.Equal("2560", d.Get("WinDrv.WindowsClient", "FullscreenViewportX"));

        // nieuwe template-versie: alleen wat veranderde of nieuw is
        var applied = IniTemplate.Merge(d, v2, v1);
        Assert.Equal(2, applied.Count);
        Assert.Equal("300", d.Get("WinDrv.WindowsClient", "MaxOfflineFrameRate"));
        Assert.Equal("2560", d.Get("WinDrv.WindowsClient", "FullscreenViewportX")); // keuze speler blijft
        Assert.DoesNotContain("UT2004Online", d.GetAll("Core.System", "EditPackages")); // niet opnieuw opgedrongen
        Assert.Equal("1", d.Get("X", "New"));
    }
}

public class GameIniTests
{
    private sealed class Env : IDisposable
    {
        public readonly string Root = Path.Combine(Path.GetTempPath(), "utg " + Guid.NewGuid().ToString("N")); // met spatie
        public string Game => Path.Combine(Root, "game");
        public string GameSystem => Path.Combine(Game, "System");
        public string Mod => Path.Combine(Root, "mod");
        public StateDirs State => new(Path.Combine(Root, "My Games", "Unreal Tournament 2004"));
        public Env()
        {
            Directory.CreateDirectory(GameSystem);
            Directory.CreateDirectory(Path.Combine(Mod, "config"));
            File.WriteAllText(Path.Combine(GameSystem, "Default.ini"),
                "[Core.System]\r\nSavePath=../Save\r\nCachePath=../Cache\r\nPaths=../System/*.u\r\n\r\n[Engine.GameEngine]\r\nMainMenuClass=GUI2K4.UT2K4MainMenuWS\r\n\r\n[WinDrv.WindowsClient]\r\nFullscreenViewportX=640\r\nFullscreenViewportY=480\r\n");
            File.WriteAllText(Path.Combine(GameSystem, "DefUser.ini"),
                "[Screenshots]\r\nShotMask=Shot%c\r\nShotCount=0\r\nShotDir=..\\Screenshots\r\n");
            File.WriteAllText(Path.Combine(Mod, "config", "UT2004.ini.template"), "[WinDrv.WindowsClient]\nFullscreenViewportX=1920\nFullscreenViewportY=1080\nMaxOfflineFrameRate=240\n");
            File.WriteAllText(Path.Combine(Mod, "config", "User.ini.template"), "[Engine.PlayerController]\nDesiredFOV=90.000000\n");
            State.EnsureCreated();
        }
        public GameIniContext Ctx((int, int)? res = null) => new(State, GameSystem, Game, Mod, () => res);
        public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
    }

    [Fact]
    public void FirstRunBuildsFromDefaultsTemplatesAndState()
    {
        using var e = new Env();
        var r = GameIni.Prepare(e.Ctx((3440, 1440)), new Log(null, false));
        Assert.True(r.IniCreated); Assert.True(r.UserIniCreated); Assert.False(r.MenuActive);
        var ini = IniDocument.Load(r.Ini);
        Assert.Equal(e.State.Saves, ini.Get("Core.System", "SavePath"));
        Assert.Equal(e.State.PackageCache, ini.Get("Core.System", "CachePath"));
        Assert.Equal("3440", ini.Get("WinDrv.WindowsClient", "FullscreenViewportX")); // native wint van template
        Assert.Equal("1440", ini.Get("WinDrv.WindowsClient", "FullscreenViewportY"));
        Assert.Equal("240", ini.Get("WinDrv.WindowsClient", "MaxOfflineFrameRate"));
        Assert.Equal("GUI2K4.UT2K4MainMenuWS", ini.Get("Engine.GameEngine", "MainMenuClass"));
        var user = IniDocument.Load(r.UserIni);
        Assert.Equal("90.000000", user.Get("Engine.PlayerController", "DesiredFOV"));
        // ShotMask leidt van ..\ScreenShots naar My Games\...\screenshots
        var mask = user.Get("Screenshots", "ShotMask")!;
        var resolved = Path.GetFullPath(Path.Combine(e.Game, "ScreenShots", mask.Replace("Shot%c", "")));
        Assert.Equal(Path.GetFullPath(e.State.Screenshots).TrimEnd('\\'), resolved.TrimEnd('\\'));
        Assert.True(File.Exists(GameIni.AppliedTemplatePath(r.Ini)));
    }

    [Fact]
    public void SecondRunKeepsPlayerSettingsAndNativeResOnlyOnce()
    {
        using var e = new Env();
        var r = GameIni.Prepare(e.Ctx((2560, 1440)), new Log(null, false));
        var ini = IniDocument.Load(r.Ini);
        ini.Set("WinDrv.WindowsClient", "FullscreenViewportX", "1280"); // speler kiest iets anders
        ini.Set("WinDrv.WindowsClient", "MaxOfflineFrameRate", "120");
        ini.Save(r.Ini);
        // mod-update: template verandert alleen MaxOfflineFrameRate niet, maar voegt iets toe
        File.AppendAllText(Path.Combine(e.Mod, "config", "UT2004.ini.template"), "[Engine.Engine]\nRenderDevice=D3D11Drv.D3D11RenderDevice\n");
        var r2 = GameIni.Prepare(e.Ctx((3840, 2160)), new Log(null, false));
        Assert.False(r2.IniCreated);
        ini = IniDocument.Load(r2.Ini);
        Assert.Equal("1280", ini.Get("WinDrv.WindowsClient", "FullscreenViewportX"));
        Assert.Equal("120", ini.Get("WinDrv.WindowsClient", "MaxOfflineFrameRate"));
        Assert.Equal("D3D11Drv.D3D11RenderDevice", ini.Get("Engine.Engine", "RenderDevice"));
    }

    [Fact]
    public void MenuLinesAndModPathWhenPackagePresent()
    {
        using var e = new Env();
        Directory.CreateDirectory(Path.Combine(e.Mod, "System"));
        File.WriteAllText(Path.Combine(e.Mod, "System", "UT2004Online.u"), "x");
        var r = GameIni.Prepare(e.Ctx(), new Log(null, false));
        Assert.True(r.MenuActive);
        var ini = IniDocument.Load(r.Ini);
        Assert.Equal(GameIni.ModMenuClass, ini.Get("Engine.GameEngine", "MainMenuClass"));
        Assert.Contains(Path.Combine(e.Mod, "System", "*.u"), ini.GetAll("Core.System", "Paths"));
        Assert.Equal(GameIni.ModMenuClass, IniDocument.Load(r.UserIni).Get("GUI2K4.UT2K4MainMenuWS", "ForceMainMenuClass"));

        // pakket weg (mod verwijderd): menu terug naar standaard, oud pad opgeruimd
        Directory.Delete(Path.Combine(e.Mod, "System"), true);
        var r2 = GameIni.Prepare(e.Ctx(), new Log(null, false));
        ini = IniDocument.Load(r2.Ini);
        Assert.False(r2.MenuActive);
        Assert.Equal(GameIni.DefaultMenuClass, ini.Get("Engine.GameEngine", "MainMenuClass"));
        Assert.Equal(["../System/*.u"], ini.GetAll("Core.System", "Paths"));
        Assert.Equal(GameIni.DefaultMenuClass, IniDocument.Load(r2.UserIni).Get("GUI2K4.UT2K4MainMenuWS", "ForceMainMenuClass"));
    }

    [Fact]
    public void MissingDefaultsLeavesIniToGame()
    {
        using var e = new Env();
        File.Delete(Path.Combine(e.GameSystem, "Default.ini"));
        var r = GameIni.Prepare(e.Ctx(), new Log(null, false));
        Assert.False(File.Exists(r.Ini));
        Assert.True(File.Exists(r.UserIni));
    }
}

public class NativeTests
{
    [Theory]
    [InlineData("-windowed", "-windowed")]
    [InlineData(@"-ini=C:\a b\UT2004.ini", "\"-ini=\\\"C:\\a b\\UT2004.ini\\\"\"")]
    [InlineData("DM-Rankin?Game=XGame.xDeathMatch", "DM-Rankin?Game=XGame.xDeathMatch")]
    [InlineData("a b", "\"a b\"")]
    public void QuoteForUnreal(string arg, string expected) => Assert.Equal(expected, Native.Quote(arg));

    [Theory]
    [InlineData(null, "HighDpiAware")]
    [InlineData("", "HighDpiAware")]
    [InlineData("RunAsInvoker", "RunAsInvoker HighDpiAware")]
    [InlineData("~ highdpiaware", "~ highdpiaware")]
    public void CompatLayerAppends(string? existing, string expected) => Assert.Equal(expected, Native.AppendCompatLayer(existing));

    [Fact]
    public void ShortPathHasNoSpaces()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ut sp " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var s = Native.ShortPath(Path.Combine(dir, "UT2004.ini")); // bestand bestaat nog niet
        Assert.EndsWith("UT2004.ini", s);
        if (s.Contains(' ')) Assert.Equal(Path.Combine(dir, "UT2004.ini"), s); // 8.3 uit: origineel pad
        File.WriteAllText(s, "x");
        Assert.True(File.Exists(Path.Combine(dir, "UT2004.ini"))); // kort pad wijst naar dezelfde plek
        Directory.Delete(dir, true);
    }
}
