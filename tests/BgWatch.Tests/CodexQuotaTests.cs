using System.Text;
using BgWatch;
using Xunit;

namespace BgWatch.Tests;

public class CodexQuotaTests
{
    static CodexLimits? Parse(string json) => CodexUsageLog.TryParse(Encoding.UTF8.GetBytes(json));

    const string Line = """{"timestamp":"2026-12-21T10:00:00.000Z","type":"event_msg","payload":{"type":"token_count","info":null,"rate_limits":{"primary":{"used_percent":12.5,"window_minutes":300,"resets_at":1797850000},"secondary":{"used_percent":41.0,"window_minutes":10080,"resets_at":1798200000},"plan_type":"plus"}}}""";

    [Fact]
    public void Reads_both_windows_and_the_plan()
    {
        var l = Parse(Line)!;
        Assert.Equal(2, l.Windows.Length);
        Assert.Equal(12.5, l.Windows[0].UsedPercent);
        Assert.Equal(300, l.Windows[0].Minutes);
        Assert.Equal("plus", l.Plan);
        Assert.Equal(new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc), l.At);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"timestamp":"2026-12-21T10:00:00Z","payload":{"type":"token_count","rate_limits":null}}""")]
    [InlineData("""{"timestamp":"2026-12-21T10:00:00Z","payload":{"rate_limits":{}}}""")]
    [InlineData("""{"payload":{"rate_limits":{"primary":{"used_percent":5}}}}""")]
    public void Lines_without_usable_limits_are_ignored(string json) => Assert.Null(Parse(json));

    [Fact]
    public void Build_maps_windows_by_length_and_shows_exact_figures()
    {
        var now = new DateTime(2026, 12, 21, 10, 5, 0, DateTimeKind.Utc);
        var l = new CodexLimits(now.AddMinutes(-2), [new CodexWindow(12, 300, now.AddHours(3)), new CodexWindow(41, 10080, now.AddDays(2))], "plus");
        var q = CodexQuotaProvider.Build(l, now);
        Assert.Equal("codex", q.ProviderId);
        Assert.True(q.HasFiveHour);
        Assert.Equal(12, q.FiveHour.Percent);
        Assert.Equal(41, q.SevenDay.Percent);
        Assert.False(q.FiveHour.Estimated);
        Assert.Equal("Plus", q.Plan);
    }

    [Fact]
    public void A_single_long_window_is_the_week_and_hides_the_five_hour_gauge()
    {
        var now = DateTime.UtcNow;
        var q = CodexQuotaProvider.Build(new CodexLimits(now, [new CodexWindow(30, 10080, now.AddDays(1))], null), now);
        Assert.False(q.HasFiveHour);
        Assert.Equal(30, q.SevenDay.Percent);
    }

    [Fact]
    public void A_window_that_already_reset_starts_again_at_zero_as_an_estimate()
    {
        var now = DateTime.UtcNow;
        var q = CodexQuotaProvider.Build(new CodexLimits(now.AddHours(-6), [new CodexWindow(90, 300, now.AddHours(-1))], null), now);
        Assert.Equal(0, q.FiveHour.Percent);
        Assert.True(q.FiveHour.Estimated);
    }

    [Fact]
    public void Latest_reads_the_newest_limits_from_session_files()
    {
        string dir = Path.Combine(Path.GetTempPath(), "bgw-codex-" + Guid.NewGuid().ToString("N"));
        string day = Path.Combine(dir, "2026", "12", "21");
        Directory.CreateDirectory(day);
        try
        {
            File.WriteAllText(Path.Combine(day, "rollout-a.jsonl"), Line.Replace("12.5", "3") + "\n" + Line + "\n{\"truncated");
            var l = new CodexUsageLog(dir).Latest(DateTime.UtcNow);
            Assert.Equal(12.5, l!.Windows[0].UsedPercent);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Latest_is_null_without_the_folder() => Assert.Null(new CodexUsageLog(Path.Combine(Path.GetTempPath(), "nope-" + Guid.NewGuid())).Latest(DateTime.UtcNow));
}
