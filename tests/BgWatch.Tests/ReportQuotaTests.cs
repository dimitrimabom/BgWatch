using System.Text.Json;
using System.Text.Json.Nodes;
using BgWatch;
using Xunit;

namespace BgWatch.Tests;

[Collection("Language")]
public sealed class ReportQuotaTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "bgw-rq-" + Guid.NewGuid().ToString("N"));
    static readonly DateTime Now = new(2026, 12, 21, 11, 10, 0, DateTimeKind.Utc);

    public ReportQuotaTests() { QuotaSnapshots.DirOverride = _dir; }
    public void Dispose() { QuotaSnapshots.DirOverride = null; try { Directory.Delete(_dir, true); } catch { } }

    static bool IsError(JsonObject r) => r["isError"]?.GetValue<bool>() == true;

    [Fact]
    public void A_report_lands_in_the_inbox_and_is_merged_as_an_exact_claude_reading()
    {
        var r = McpServer.ReportQuota("Pro", 8, "2026-12-21T11:30:00Z", 54, "2026-12-26T05:00:00.000Z", Now);
        Assert.False(IsError(r));
        Assert.True(File.Exists(QuotaSnapshots.InboxPath));

        var list = QuotaSnapshots.Load();
        var s = Assert.Single(list);
        Assert.Equal("claude", s.Provider);
        Assert.Equal("agent", s.Source);
        Assert.Equal("Pro", s.Plan);
        Assert.Equal(8, s.Windows.Single(w => w.Kind == "five_hour").Percent);
        Assert.Equal(new DateTime(2026, 12, 26, 5, 0, 0, DateTimeKind.Utc), s.Windows.Single(w => w.Kind == "seven_day").ResetsAt);
        Assert.False(File.Exists(QuotaSnapshots.InboxPath));
    }

    [Fact]
    public void One_window_alone_is_enough()
    {
        Assert.False(IsError(McpServer.ReportQuota(null, null, null, 54, null, Now)));
        Assert.Single(Assert.Single(QuotaSnapshots.Load()).Windows);
    }

    [Theory]
    [InlineData(-1.0, null)]
    [InlineData(101.0, null)]
    [InlineData(null, 250.0)]
    public void Impossible_percentages_are_refused(double? five, double? week)
    {
        Assert.True(IsError(McpServer.ReportQuota(null, five, null, week, null, Now)));
        Assert.False(File.Exists(QuotaSnapshots.InboxPath));
    }

    [Fact]
    public void A_report_without_any_number_is_refused()
    {
        Assert.True(IsError(McpServer.ReportQuota("Pro", null, null, null, null, Now)));
        Assert.False(File.Exists(QuotaSnapshots.InboxPath));
    }

    [Fact]
    public void The_install_prompt_asks_claude_for_exact_numbers_in_both_languages()
    {
        bool old = L.Fr;
        try
        {
            L.Fr = true; Assert.Contains("report_quota", TrayApp.InstallPrompt());
            L.Fr = false; Assert.Contains("report_quota", TrayApp.InstallPrompt());
        }
        finally { L.Fr = old; }
    }
}
