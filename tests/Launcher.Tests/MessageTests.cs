using UT2004Online;
using Xunit;

/// <summary>Tests die <see cref="UserMessage.Sink"/> gebruiken, draaien na elkaar (statische toestand).</summary>
[CollectionDefinition("meldingen", DisableParallelization = true)]
public class MessageCollection;

/// <summary>Vangt meldingen op in plaats van een venster te tonen.</summary>
public sealed class CapturedMessages : IDisposable
{
    public List<string> All { get; } = new();
    public CapturedMessages() => UserMessage.Sink = m => { lock (All) All.Add(m); };
    public void Dispose() => UserMessage.Sink = null;
}

[Collection("meldingen")]
public class MessageTests
{
    [Theory]
    [InlineData(new[] { "--test" }, false, null, true)]
    [InlineData(new[] { "--dry-run" }, false, null, true)]
    [InlineData(new string[0], true, null, true)]      // omgeleide uitvoer
    [InlineData(new string[0], false, "1", true)]      // UT2004ONLINE_NO_DIALOGS=1
    [InlineData(new string[0], false, null, false)]    // gewone start: venster
    public void QuietRules(string[] args, bool redirected, string? env, bool quiet) =>
        Assert.Equal(quiet, UserMessage.ShouldBeQuiet(Options.Parse(args), redirected, env));

    [Fact]
    public async Task GameNotFoundGivesMessageAndExitCode2()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ut-nogame-" + Guid.NewGuid().ToString("N"));
        using var msg = new CapturedMessages();
        try
        {
            string[] args = ["--test", "--no-update", "--no-steam", "--game-dir", Path.Combine(dir, "leeg"), "--state-dir", Path.Combine(dir, "state")];
            Assert.Equal(2, await Program.RunAsync(Options.Parse(args), args));
            var m = Assert.Single(msg.All);
            Assert.Contains("niet gevonden", m);
            Assert.Contains(Path.Combine(dir, "leeg", "System", "UT2004.exe"), m);
            Assert.Contains("Melding: Unreal Tournament 2004 is niet gevonden.", File.ReadAllText(Path.Combine(dir, "state", "logs", "launcher.log")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task GameThatCannotStartGivesMessageAndExitCode3()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ut-badgame-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "System"));
        File.WriteAllText(Path.Combine(dir, "System", "UT2004.exe"), "geen programma");
        using var msg = new CapturedMessages();
        try
        {
            string[] args = ["--test", "--no-update", "--no-steam", "--game-dir", dir, "--state-dir", Path.Combine(dir, "state")];
            Assert.Equal(3, await Program.RunAsync(Options.Parse(args), args));
            Assert.Contains("kan niet gestart worden", Assert.Single(msg.All));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RestartForwardsAllArgumentsUnchangedWithoutConsole()
    {
        string[] args = ["+connect_lobby", "109775240000000001", "--host", "--name", "Peter's \"server\" ?x", "--", "-foo"];
        var psi = Program.RestartInfo(@"C:\x\UT2004Online.exe", args, redirect: false);
        Assert.Equal(args, psi.ArgumentList);
        Assert.True(psi.CreateNoWindow);
        Assert.False(psi.UseShellExecute);
        Assert.False(psi.RedirectStandardOutput);
        Assert.Equal("1", psi.Environment["UT2004ONLINE_JUST_UPDATED"]);
        Assert.True(Program.RestartInfo("x.exe", args, redirect: true).RedirectStandardOutput);
    }
}
