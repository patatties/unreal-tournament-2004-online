using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using UT2004Online;
using Xunit;

public class SemVerTests
{
    [Theory]
    [InlineData("v1.2.3", "1.2.2", 1)]
    [InlineData("1.2.3", "v1.2.3", 0)]
    [InlineData("0.1.0", "0.10.0", -1)]
    [InlineData("1.0.0", "1.0.0-rc.1", 1)]
    [InlineData("0.1.0-dev+abc", "0.1.0", -1)]
    [InlineData("1.0.0-alpha.2", "1.0.0-alpha.10", -1)]
    public void Compare(string a, string b, int sign)
    {
        Assert.True(SemVer.TryParse(a, out var x));
        Assert.True(SemVer.TryParse(b, out var y));
        Assert.Equal(sign, Math.Sign(x.CompareTo(y)));
    }

    [Theory]
    [InlineData("")] [InlineData("1.2")] [InlineData("abc")] [InlineData("1.x.3")]
    public void Invalid(string s) => Assert.False(SemVer.TryParse(s, out _));
}

public class ChecksumTests
{
    private static readonly string H1 = new('a', 64), H2 = new('B', 64);

    [Fact]
    public void ParsesBothFormats()
    {
        var d = Checksums.Parse($"{H1}  mod.zip\r\n# c\n{H2} *UT2004Online.exe\nrubbish\n");
        Assert.Equal(2, d.Count);
        Assert.Equal(H1, d["mod.zip"]);
        Assert.Equal(H2.ToLowerInvariant(), d["ut2004online.exe"]);
    }

    [Fact]
    public void MismatchRejected()
    {
        var f = Path.GetTempFileName();
        File.WriteAllText(f, "hallo");
        var good = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("hallo"))).ToLowerInvariant();
        Assert.True(Checksums.Verify(f, good));
        Assert.False(Checksums.Verify(f, new string('0', 64)));
        File.Delete(f);
    }
}

public class StateTests
{
    [Fact]
    public void ResolvesUnderDocuments()
    {
        var s = StateDirs.ForDocuments(@"C:\Users\x\Documents");
        Assert.Equal(@"C:\Users\x\Documents\My Games\Unreal Tournament 2004", s.Root);
        Assert.EndsWith(@"\config", s.Config); Assert.EndsWith(@"\saves", s.Saves);
        Assert.EndsWith(@"\logs", s.Logs); Assert.EndsWith(@"\cache", s.Cache);
    }

    [Fact]
    public void RealDocumentsFolderResolves() =>
        Assert.StartsWith(StateDirs.GetDocumentsFolder(), StateDirs.Resolve().Root);

    [Fact]
    public void GameExeProbeOrder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "System"));
        File.WriteAllText(Path.Combine(dir, "System", "UT2004.exe"), "");
        var cfg = new LauncherConfig(null, null, null, null);
        Assert.EndsWith(@"System\UT2004.exe", GameLocator.ResolveGameExe(new Options(), cfg, dir));
        Directory.CreateDirectory(Path.Combine(dir, "System64"));
        File.WriteAllText(Path.Combine(dir, "System64", "UT2004.exe"), "");
        Assert.EndsWith(@"System64\UT2004.exe", GameLocator.ResolveGameExe(new Options(), cfg, dir));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void ArgsPassThrough()
    {
        var o = Options.Parse(["--test", "--", "-foo", "DM-Rankin?Game=XGame.xDeathMatch", "-bar"]);
        var a = GameLocator.BuildArgs(o, new StateDirs(@"C:\s"));
        Assert.Contains("-windowed", a); Assert.Contains("-nosound", a);
        Assert.Contains(@"-ini=C:\s\config\UT2004.ini", a);
        Assert.Contains(@"-userini=C:\s\config\User.ini", a);
        Assert.Contains(@"-abslog=C:\s\logs\UT2004.log", a);
        Assert.DoesNotContain(a, x => x.StartsWith("-log=", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("DM-Rankin?Game=XGame.xDeathMatch", a[0]); // URL moet het eerste token zijn
        Assert.Equal(["-foo", "-bar"], a.TakeLast(2));
    }

    [Fact]
    public void VfsOptionsAreConsumed()
    {
        var o = Options.Parse(["--vfs-exe", @"C:\x\Unreal Tournament 2004.exe", "--vfs-dll", @"C:\m\vfs\ut2004vfs.dll", "--windowed", "-foo"]);
        Assert.Equal(@"C:\x\Unreal Tournament 2004.exe", o.VfsExe);
        Assert.Equal(@"C:\m\vfs\ut2004vfs.dll", o.VfsDll);
        Assert.True(o.Windowed);
        Assert.Equal(["-foo"], o.PassThrough);
    }
}

public class FakeHandler : HttpMessageHandler
{
    public Func<HttpRequestMessage, HttpResponseMessage> Fn = _ => new(HttpStatusCode.NotFound);
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) => Task.FromResult(Fn(r));
}

public class UpdaterTests
{
    private static string Tmp() { var d = Path.Combine(Path.GetTempPath(), "utu-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }

    [Fact]
    public async Task OfflineReturnsNull()
    {
        var h = new FakeHandler { Fn = _ => throw new HttpRequestException("offline") };
        var u = new Updater(new HttpClient(h), new Log(null, false));
        Assert.Null(await u.GetLatestAsync());
    }

    [Fact]
    public async Task NoReleases404ReturnsNull()
    {
        var u = new Updater(new HttpClient(new FakeHandler()), new Log(null, false));
        Assert.Null(await u.GetLatestAsync());
    }

    private static (FakeHandler, string zipHash) Release(bool corrupt)
    {
        var zipBytes = Encoding.UTF8.GetBytes("zipdata");
        var hash = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        if (corrupt) hash = new string('0', 64);
        var h = new FakeHandler
        {
            Fn = r =>
            {
                var p = r.RequestUri!.AbsolutePath;
                if (p.EndsWith("/releases/latest"))
                    return new(HttpStatusCode.OK) { Content = new StringContent(
                        "{\"tag_name\":\"v9.0.0\",\"assets\":[" +
                        "{\"name\":\"unreal-tournament-2004-online-9.0.0.zip\",\"browser_download_url\":\"https://x/a.zip\"}," +
                        "{\"name\":\"checksums.txt\",\"browser_download_url\":\"https://x/c.txt\"}]}") };
                if (p.EndsWith("a.zip")) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
                if (p.EndsWith("c.txt")) return new(HttpStatusCode.OK) { Content = new StringContent($"{hash}  unreal-tournament-2004-online-9.0.0.zip\n") };
                return new(HttpStatusCode.NotFound);
            }
        };
        return (h, hash);
    }

    [Fact]
    public async Task ValidChecksumAccepted()
    {
        var (h, _) = Release(false);
        var u = new Updater(new HttpClient(h), new Log(null, false));
        var rel = await u.GetLatestAsync();
        Assert.NotNull(rel);
        var v = await u.DownloadAndVerifyAsync(rel!, Tmp());
        Assert.NotNull(v?.ModZip);
    }

    [Fact]
    public async Task ChecksumMismatchAborts()
    {
        var (h, _) = Release(true);
        var u = new Updater(new HttpClient(h), new Log(null, false));
        var rel = await u.GetLatestAsync();
        Assert.Null(await u.DownloadAndVerifyAsync(rel!, Tmp()));
    }

    [Fact]
    public async Task HttpDownloadRefusedWithoutOverride()
    {
        var h = new FakeHandler { Fn = _ => new(HttpStatusCode.OK) { Content = new StringContent(
            "{\"tag_name\":\"v9.0.0\",\"assets\":[{\"name\":\"checksums.txt\",\"browser_download_url\":\"http://x/c.txt\"}]}") } };
        var u = new Updater(new HttpClient(h), new Log(null, false));
        var rel = await u.GetLatestAsync();
        Assert.Null(await u.DownloadAndVerifyAsync(rel!, Tmp()));
    }

    [Fact]
    public void ZipSlipRejected()
    {
        var d = Tmp(); var z = Path.Combine(d, "e.zip");
        using (var fs = File.Create(z)) using (var a = new ZipArchive(fs, ZipArchiveMode.Create))
            using (var w = new StreamWriter(a.CreateEntry("../evil.txt").Open())) w.Write("x");
        Assert.Throws<InvalidDataException>(() => Updater.ExtractZip(z, Path.Combine(d, "out")));
    }

    [Fact]
    public void ExtractSkipsRunningLauncherExe()
    {
        var d = Tmp(); var z = Path.Combine(d, "m.zip"); var out_ = Path.Combine(d, "out");
        Directory.CreateDirectory(Path.Combine(out_, "launcher"));
        var exe = Path.Combine(out_, "launcher", "UT2004Online.exe");
        File.WriteAllText(exe, "old");
        using (var fs = File.Create(z)) using (var a = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(a.CreateEntry("launcher/UT2004Online.exe").Open())) w.Write("new");
            using (var w = new StreamWriter(a.CreateEntry("System/UT2004Online.u").Open())) w.Write("u");
        }
        Updater.ExtractZip(z, out_, exe);
        Assert.Equal("old", File.ReadAllText(exe));
        Assert.Equal("u", File.ReadAllText(Path.Combine(out_, "System", "UT2004Online.u")));
    }}
