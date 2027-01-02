using UT2004Online;
using Xunit;

public class LanListenTests
{
    [Fact]
    public async Task PrivateListenUsesSeparateIniWithoutUplink()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string config = Directory.CreateDirectory(Path.Combine(root.FullName, "config")).FullName;
            var saved = Path.Combine(config, "UT2004.ini");
            const string section = "IpDrv.MasterServerUplink";
            File.WriteAllText(saved, "[IpDrv.MasterServerUplink]\nDoUplink=True\nUplinkToGamespy=True\nSendStats=True\n");
            string[] args = ["--state-dir", root.FullName, "--game-dir", root.FullName, "--dry-run", "--no-update",
                             "--no-steam", "--", "DM-Rankin?Listen?LAN"];
            Assert.Equal(0, await UT2004Online.Program.RunAsync(Options.Parse(args), args));
            Assert.Equal("True", IniDocument.Load(saved).Get(section, "DoUplink"));
            var lan = IniDocument.Load(Path.Combine(config, "UT2004.lan.ini"));
            foreach (var key in new[] { "DoUplink", "UplinkToGamespy", "SendStats" })
                Assert.Equal("False", lan.Get(section, key));
        }
        finally { root.Delete(true); }
    }
}
