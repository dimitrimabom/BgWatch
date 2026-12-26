using BgWatch;
using Xunit;

namespace BgWatch.Tests;

public class AntigravityLocalQuotaTests
{
    static readonly DateTime Now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);

    const string Json = """
    {"userStatus":{"name":"x","cascadeModelConfigData":{"clientModelConfigs":[
      {"label":"A","quotaInfo":{"remainingFraction":1,"resetTime":"2027-01-02T11:37:42Z"}},
      {"label":"B","quotaInfo":{"remainingFraction":0.6,"resetTime":"2027-01-02T11:37:42Z"}},
      {"label":"C","quotaInfo":{"remainingFraction":0.25,"resetTime":"2026-12-26T15:00:00Z"}},
      {"label":"D"}]}}}
    """;

    [Fact]
    public void Keeps_the_most_used_model_of_each_window()
    {
        var s = AntigravityLocalQuota.Parse(Json, Now)!;
        Assert.Equal("antigravity", s.Provider);
        Assert.Equal("local", s.Source);
        var week = s.Windows.First(w => w.Kind == "seven_day");
        Assert.Equal(40, week.Percent);
        Assert.Equal(new DateTime(2027, 1, 2, 11, 37, 42, DateTimeKind.Utc), week.ResetsAt);
        var five = s.Windows.First(w => w.Kind == "five_hour");
        Assert.Equal(75, five.Percent);
    }

    [Fact]
    public void Nothing_without_quota_or_with_an_unexpected_shape()
    {
        Assert.Null(AntigravityLocalQuota.Parse("""{"userStatus":{"cascadeModelConfigData":{"clientModelConfigs":[{"label":"A"}]}}}""", Now));
        Assert.Null(AntigravityLocalQuota.Parse("{}", Now));
    }

    [Fact]
    public void Hub_files_of_dead_processes_are_ignored()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bgw-hub-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            AntigravityLocalQuota.DaemonDirOverride = dir;
            File.WriteAllText(Path.Combine(dir, "hub_1.json"), """{"pid":2147000000,"httpPort":1111,"csrfToken":"dead"}""");
            Assert.Null(AntigravityLocalQuota.FindHub());
            File.WriteAllText(Path.Combine(dir, "hub_2.json"), "{\"pid\":" + Environment.ProcessId + ",\"httpPort\":2222,\"csrfToken\":\"live\"}");
            var hub = AntigravityLocalQuota.FindHub();
            Assert.NotNull(hub);
            Assert.Equal(2222, hub!.HttpPort);
        }
        finally { AntigravityLocalQuota.DaemonDirOverride = null; Directory.Delete(dir, true); }
    }
}
