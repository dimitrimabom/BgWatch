using BgWatch;
using Xunit;

namespace BgWatch.Tests;

public class ClaudeOAuthUsageTests
{
    static readonly DateTime Now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Parse_reads_both_windows()
    {
        var s = ClaudeOAuthUsage.Parse("""{"five_hour":{"utilization":42.5,"resets_at":"2026-12-26T15:00:00+00:00"},"seven_day":{"utilization":9,"resets_at":"2026-12-30T11:07:00Z"}}""", Now);
        Assert.NotNull(s);
        Assert.Equal("claude", s!.Provider);
        Assert.Equal("oauth", s.Source);
        Assert.Equal(2, s.Windows.Length);
        Assert.Equal(42.5, s.Windows[0].Percent);
        Assert.Equal(new DateTime(2026, 12, 26, 15, 0, 0, DateTimeKind.Utc), s.Windows[0].ResetsAt);
        Assert.Equal(9, s.Windows[1].Percent);
    }

    [Fact]
    public void Parse_without_windows_gives_nothing()
        => Assert.Null(ClaudeOAuthUsage.Parse("""{"five_hour":null,"seven_day":null}""", Now));

    [Fact]
    public void Token_is_read_only_when_valid()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bgw-oauth-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var f = Path.Combine(dir, "c.json");
        try
        {
            ClaudeOAuthUsage.CredentialsOverride = f;
            long future = new DateTimeOffset(Now.AddHours(2)).ToUnixTimeMilliseconds();
            long past = new DateTimeOffset(Now.AddHours(-2)).ToUnixTimeMilliseconds();
            File.WriteAllText(f, "{\"claudeAiOauth\":{\"accessToken\":\"abc\",\"expiresAt\":" + future + "}}");
            Assert.Equal("abc", ClaudeOAuthUsage.ReadToken(Now));
            File.WriteAllText(f, "{\"claudeAiOauth\":{\"accessToken\":\"abc\",\"expiresAt\":" + past + "}}");
            Assert.Null(ClaudeOAuthUsage.ReadToken(Now));
            File.WriteAllText(f, "{}");
            Assert.Null(ClaudeOAuthUsage.ReadToken(Now));
        }
        finally { ClaudeOAuthUsage.CredentialsOverride = null; Directory.Delete(dir, true); }
    }
}
