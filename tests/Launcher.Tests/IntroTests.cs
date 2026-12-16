using UT2004Online;
using Xunit;

[Collection("meldingen")]
public class IntroTests
{
    private static readonly Log NoLog = new(null, false);

    [Fact]
    public void SkipAndRestore()
    {
        var f = Path.GetTempFileName();
        try
        {
            File.WriteAllText(f, "[URL]\r\nLocalMap=NvidiaLogo.ut2\r\n;LocalMap=NoIntro.ut2\r\n");
            GameIni.RestoreIntro(f, NoLog); // niets te doen
            GameIni.SkipIntro(f, NoLog);
            Assert.Equal("NoIntro.ut2", IniDocument.Load(f).Get("URL", "LocalMap"));
            GameIni.SkipIntro(f, NoLog); // na een crash nog eens: de echte waarde blijft bewaard
            GameIni.RestoreIntro(f, NoLog);
            Assert.Equal("NvidiaLogo.ut2", IniDocument.Load(f).Get("URL", "LocalMap"));
            // Zet de speler de intro zelf uit, dan blijft dat zo.
            File.WriteAllText(f, "[URL]\r\nLocalMap=NoIntro.ut2\r\n");
            GameIni.SkipIntro(f, NoLog);
            GameIni.RestoreIntro(f, NoLog);
            Assert.Equal("NoIntro.ut2", IniDocument.Load(f).Get("URL", "LocalMap"));
        }
        finally { File.Delete(f); }
    }

    [Theory]
    [InlineData("--host")]
    [InlineData("+connect_lobby")]
    public async Task RunningGameGivesMessageAndNoSecondGame(string option)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ut-running-" + Guid.NewGuid().ToString("N"));
        using var msg = new CapturedMessages();
        Program.GameAlreadyRunning = () => true;
        try
        {
            string[] args = [option, "123", "--test", "--no-update", "--state-dir", dir];
            Assert.Equal(4, await Program.RunAsync(Options.Parse(args), args));
            Assert.Contains("draait al", Assert.Single(msg.All));
        }
        finally { Program.GameAlreadyRunning = Native.IsGameWindowOpen; Directory.Delete(dir, true); }
    }
}
