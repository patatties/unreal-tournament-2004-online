using System.IO.Compression;
using System.Runtime.InteropServices;
using UT2004Online;
using Xunit;

public class PlayerNameTests
{
    private static Log NewLog() => new(Path.Combine(Path.GetTempPath(), "ut2004online-test-" + Guid.NewGuid().ToString("N") + ".log"), echo: false);

    private static string TempIni(string content)
    {
        var p = Path.Combine(Path.GetTempPath(), "ut2004online-user-" + Guid.NewGuid().ToString("N") + ".ini");
        File.WriteAllText(p, content);
        return p;
    }

    [Theory]
    [InlineData("Peter", "Peter")]
    [InlineData("  Peter   de  Groot  ", "Peter de Groot")]
    [InlineData("Pe?ter\"%\\[x]=y", "Peterxy")]
    [InlineData("Jos\u00e9", "Jose")]                       // accent valt weg, letter blijft
    [InlineData("\u30c6\u30b9\u30c8Gamer", "Gamer")]          // niet-ASCII weg
    [InlineData("ABCDEFGHIJKLMNOPQRSTUVWXYZ", "ABCDEFGHIJKLMNOPQRST")] // max 20
    [InlineData("1234567890123456789 x", "1234567890123456789")]       // afkappen, geen eindspatie
    [InlineData("a\tb\u0001c", "a bc")]
    public void Sanitize(string input, string expected) => Assert.Equal(expected, PlayerName.Sanitize(input));

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("   ")] [InlineData("???")] [InlineData("\u30c6\u30b9\u30c8")] [InlineData("player")] [InlineData("Player")]
    public void SanitizeUnusable(string? input) => Assert.Null(PlayerName.Sanitize(input));

    [Theory]
    [InlineData(null, true)] [InlineData("", true)] [InlineData("Player", true)] [InlineData(" player ", true)]
    [InlineData("Peter", false)] [InlineData("Players", false)]
    public void IsDefault(string? cur, bool expected) => Assert.Equal(expected, PlayerName.IsDefault(cur));

    [Fact]
    public void AppliesToDefaultName()
    {
        var ini = TempIni("[DefaultPlayer]\r\nName=Player\r\nTeam=255\r\n");
        Assert.True(PlayerName.ApplySteamName(ini, "Steam Peter", NewLog()));
        var d = IniDocument.Load(ini);
        Assert.Equal("Steam Peter", d.Get("DefaultPlayer", "Name"));
        Assert.Equal("255", d.Get("DefaultPlayer", "Team"));
    }

    [Fact]
    public void AppliesWhenNameOrSectionMissing()
    {
        var ini = TempIni("[Other]\r\nA=1\r\n");
        Assert.True(PlayerName.ApplySteamName(ini, "Peter", NewLog()));
        Assert.Equal("Peter", IniDocument.Load(ini).Get("DefaultPlayer", "Name"));
    }

    [Fact]
    public void NeverOverwritesChosenName()
    {
        var ini = TempIni("[DefaultPlayer]\r\nName=Headhunter\r\n");
        Assert.False(PlayerName.ApplySteamName(ini, "Steam Peter", NewLog()));
        Assert.Equal("Headhunter", IniDocument.Load(ini).Get("DefaultPlayer", "Name"));
    }

    [Fact]
    public void SecondRunKeepsSteamNameEvenIfSteamNameChanges()
    {
        var ini = TempIni("[DefaultPlayer]\r\nName=Player\r\n");
        Assert.True(PlayerName.ApplySteamName(ini, "First", NewLog()));
        Assert.False(PlayerName.ApplySteamName(ini, "Second", NewLog()));
        Assert.Equal("First", IniDocument.Load(ini).Get("DefaultPlayer", "Name"));
    }

    [Fact]
    public void UnusableSteamNameLeavesDefaultAndMissingFileIsFine()
    {
        var ini = TempIni("[DefaultPlayer]\r\nName=Player\r\n");
        Assert.False(PlayerName.ApplySteamName(ini, "\u30c6\u30b9\u30c8", NewLog()));
        Assert.Equal("Player", IniDocument.Load(ini).Get("DefaultPlayer", "Name"));
        Assert.False(PlayerName.ApplySteamName(Path.Combine(Path.GetTempPath(), "bestaat-niet-" + Guid.NewGuid().ToString("N") + ".ini"), "Peter", NewLog()));
    }
}

public class ExtractLockedFileTests
{
    private static string NewDir() { var d = Path.Combine(Path.GetTempPath(), "ut2004online-ext-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }

    private static string MakeZip(string dir, byte[] dllBytes)
    {
        var zip = Path.Combine(dir, "mod.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var s = z.CreateEntry("launcher/steam_api64.dll").Open()) s.Write(dllBytes);
            using (var s = z.CreateEntry("marker.txt").Open()) s.Write("x"u8);
        }
        return zip;
    }

    [Fact]
    public void LockedIdenticalFileIsSkipped()
    {
        var d = NewDir(); var dest = Path.Combine(d, "mod"); Directory.CreateDirectory(Path.Combine(dest, "launcher"));
        var bytes = new byte[5000]; new Random(1).NextBytes(bytes);
        var dll = Path.Combine(dest, "launcher", "steam_api64.dll");
        File.WriteAllBytes(dll, bytes);
        var zip = MakeZip(d, bytes);
        using (new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.Read)) // geen delete/write toegestaan
            Updater.ExtractZip(zip, dest);
        Assert.Equal(bytes, File.ReadAllBytes(dll));
        Assert.False(File.Exists(dll + ".old"));
        Assert.True(File.Exists(Path.Combine(dest, "marker.txt")));
    }

    [Fact]
    public void LockedDifferentFileIsMovedToOldAndReplaced()
    {
        var d = NewDir(); var dest = Path.Combine(d, "mod"); Directory.CreateDirectory(Path.Combine(dest, "launcher"));
        var oldBytes = new byte[5000]; new Random(1).NextBytes(oldBytes);
        var newBytes = new byte[6000]; new Random(2).NextBytes(newBytes);
        var dll = Path.Combine(dest, "launcher", "steam_api64.dll");
        File.WriteAllBytes(dll, oldBytes);
        var zip = MakeZip(d, newBytes);
        using (new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) // zoals een geladen dll: niet te overschrijven, wel te hernoemen
            Updater.ExtractZip(zip, dest);
        Assert.Equal(newBytes, File.ReadAllBytes(dll));
        Assert.Equal(oldBytes, File.ReadAllBytes(dll + ".old"));
        Updater.CleanOld(Path.GetDirectoryName(dll)!, new Log(Path.Combine(d, "l.log"), false));
        Assert.False(File.Exists(dll + ".old"));
    }

    [Fact]
    public void ReallyLoadedDllIsReplaced()
    {
        var d = NewDir(); var dest = Path.Combine(d, "mod"); Directory.CreateDirectory(Path.Combine(dest, "launcher"));
        var sys = Path.Combine(Environment.SystemDirectory, "version.dll");
        if (!File.Exists(sys)) return;
        var dll = Path.Combine(dest, "launcher", "steam_api64.dll");
        File.Copy(sys, dll);
        var newBytes = new byte[7000]; new Random(3).NextBytes(newBytes);
        var zip = MakeZip(d, newBytes);
        var lib = NativeLibrary.Load(dll);
        try
        {
            Assert.ThrowsAny<IOException>(() => File.WriteAllBytes(dll, newBytes)); // bewijs dat overschrijven echt niet kan
            Updater.ExtractZip(zip, dest);
            Assert.Equal(newBytes, File.ReadAllBytes(dll));
            Assert.True(File.Exists(dll + ".old"));
        }
        finally { NativeLibrary.Free(lib); }
    }

    [Fact]
    public void SkipPathStillWorks()
    {
        var d = NewDir(); var dest = Path.Combine(d, "mod"); Directory.CreateDirectory(Path.Combine(dest, "launcher"));
        var dll = Path.Combine(dest, "launcher", "steam_api64.dll");
        File.WriteAllText(dll, "oud");
        var zip = MakeZip(d, new byte[] { 1, 2, 3 });
        Updater.ExtractZip(zip, dest, dll);
        Assert.Equal("oud", File.ReadAllText(dll));
    }
}
