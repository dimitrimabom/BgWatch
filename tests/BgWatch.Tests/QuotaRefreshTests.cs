using System.Text.Json.Nodes;
using Xunit;

namespace BgWatch.Tests;

[Collection("Language")]
public sealed class QuotaRefreshTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "bgw-qr-" + Guid.NewGuid().ToString("N"));
    static readonly DateTime Now = DateTime.UtcNow;

    public QuotaRefreshTests() { QuotaSnapshots.DirOverride = _dir; }
    public void Dispose() { QuotaSnapshots.DirOverride = null; try { Directory.Delete(_dir, true); } catch { } }

    static JsonObject Reply(string tool, string args = "{}") =>
        (JsonObject)JsonNode.Parse(McpServer.Handle("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + args + "}}")!)!["result"]!;

    static string AllText(JsonObject r) => string.Join("\n", r["content"]!.AsArray().Select(c => c!["text"]!.GetValue<string>()));

    [Fact]
    public void A_request_is_pending_until_cleared_or_too_old()
    {
        Assert.Null(QuotaRefresh.Pending(Now));
        QuotaRefresh.Request(Now);
        Assert.NotNull(QuotaRefresh.Pending(Now.AddMinutes(1)));
        Assert.Null(QuotaRefresh.Pending(Now.Add(QuotaRefresh.Ttl).AddSeconds(5)));
        QuotaRefresh.Clear();
        Assert.Null(QuotaRefresh.Pending(Now));
    }

    [Fact]
    public void A_garbage_request_file_is_ignored()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "quota-refresh-request"), "n'importe quoi");
        Assert.Null(QuotaRefresh.Pending(Now));
    }

    [Fact]
    public void Announcements_carry_the_hint_only_while_a_request_is_pending()
    {
        Assert.DoesNotContain("fresh quota reading", AllText(Reply("needs_input", """{"message":"ok ?"}""")));
        QuotaRefresh.Request(DateTime.UtcNow);
        Assert.Contains("report_quota", AllText(Reply("task_start", """{"title":"x"}""")));
        Assert.Contains("fresh quota reading", AllText(Reply("needs_input", """{"message":"ok ?"}""")));
    }

    [Fact]
    public void An_error_or_a_quota_report_does_not_carry_the_hint_and_the_report_clears_the_request()
    {
        QuotaRefresh.Request(DateTime.UtcNow);
        Assert.DoesNotContain("fresh quota reading", AllText(Reply("task_start"))); // titre manquant : erreur
        var r = Reply("report_quota", """{"five_hour_percent":3,"weekly_percent":50}""");
        Assert.Equal("ok", AllText(r));
        Assert.Null(QuotaRefresh.Pending(DateTime.UtcNow));
        Assert.DoesNotContain("fresh quota reading", AllText(Reply("task_start", """{"title":"y"}""")));
    }

    [Fact]
    public void The_copied_prompt_names_both_tools_in_both_languages()
    {
        bool old = L.Fr;
        try
        {
            foreach (bool fr in new[] { true, false })
            {
                L.Fr = fr;
                Assert.Contains("get_usage", QuotaRefresh.Prompt());
                Assert.Contains("report_quota", QuotaRefresh.Prompt());
            }
        }
        finally { L.Fr = old; }
    }

    [Theory]
    [InlineData(20, "just now")]
    [InlineData(12 * 60, "12 min")]
    [InlineData(3 * 3600 + 100, "3 h")]
    public void Age_text_is_short(int seconds, string expected)
    {
        bool old = L.Fr;
        try { L.Fr = false; Assert.Equal(expected, JobListControl.AgeText(TimeSpan.FromSeconds(seconds))); }
        finally { L.Fr = old; }
    }
}
