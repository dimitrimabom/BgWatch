using BgWatch;
using Xunit;

namespace BgWatch.Tests;

[Collection("Language")]
public class MissedCommandLogTests
{
    static readonly DateTime T0 = new(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);
    static HookInbox.Event Ev(string cmd, string? desc = "secret description") => new(T0, cmd, desc, @"C:\Users\x\Dev\bgwatch");
    static HashSet<string> Running(params string[] n) => new(n);

    [Fact]
    public void TooRecent_IsNotNoted() =>
        Assert.Null(new MissedCommandLog().Evaluate(Ev("npm run build"), T0.AddSeconds(3), Running("npm"), "aucun", 0));

    [Fact]
    public void ShortCommandAlreadyFinished_IsNotNoted() =>
        Assert.Null(new MissedCommandLog().Evaluate(Ev("git status"), T0.AddSeconds(20), Running("node"), "aucun", 0));

    [Fact]
    public void RunningButNotShown_IsNoted_WithoutTheCommand()
    {
        var line = new MissedCommandLog().Evaluate(Ev("npm run build --token=abc123"), T0.AddSeconds(20), Running("npm"), "powershell 15 s, 0 enfant(s)", 0);
        Assert.NotNull(line);
        Assert.Contains("npm", line);
        Assert.Contains("bgwatch", line);
        Assert.Contains("powershell 15 s", line);
        Assert.DoesNotContain("abc123", line);
        Assert.DoesNotContain("secret description", line);
        Assert.DoesNotContain("--token", line);
    }

    [Fact]
    public void SameCommand_IsNotedOnlyOnce()
    {
        var log = new MissedCommandLog();
        var e = Ev("npm run build");
        Assert.NotNull(log.Evaluate(e, T0.AddSeconds(20), Running("npm"), "aucun", 0));
        Assert.Null(log.Evaluate(e, T0.AddSeconds(25), Running("npm"), "aucun", 0));
    }

    [Fact]
    public void Safe_KeepsOnlyAName()
    {
        Assert.Equal("my-app", MissedCommandLog.Safe(@"C:\a b\my-app"));
        Assert.Equal(40, MissedCommandLog.Safe(new string('x', 90)).Length);
    }

    [Fact]
    public void Setting_IsOnByDefault() => Assert.True(new Settings().MissedLog);
}
