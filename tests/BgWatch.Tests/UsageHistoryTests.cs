using Xunit;

namespace BgWatch.Tests;

[Collection("Language")]
public class UsageHistoryTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "bgw-usage-" + Guid.NewGuid().ToString("N"));
    readonly string _old = UsageHistory.Dir;

    public UsageHistoryTests() { UsageHistory.Dir = _dir; UsageHistory.Reset(); }

    public void Dispose()
    {
        UsageHistory.Dir = _old;
        UsageHistory.Reset();
        try { Directory.Delete(_dir, true); } catch { }
    }

    static UsageEntry E(string id, DateTime local, double cost) =>
        new(id, local.ToUniversalTime(), "s", null, "m", cost, 0);

    [Fact]
    public void Sums_per_day_and_survives_a_restart()
    {
        var now = DateTime.Now;
        UsageHistory.Record("claude", [E("a", now, 1.5), E("b", now, 0.5), E("c", now.AddDays(-40), 3)]);
        Assert.Equal(2.0, UsageHistory.Total("claude", 1), 3);
        Assert.Equal(5.0, UsageHistory.Total("claude", 90), 3);
        Assert.Equal(2.0, UsageHistory.Total("claude", 30), 3);
        UsageHistory.Reset();                                   // relit le fichier
        Assert.Equal(5.0, UsageHistory.Total("claude", 90), 3);
    }

    [Fact]
    public void A_day_total_never_goes_down()
    {
        var day = DateTime.Now.AddDays(-5);
        UsageHistory.Record("claude", [E("a", day, 4)]);
        Assert.False(UsageHistory.Record("claude", [E("b", day, 1)]));   // fenêtre partielle : on garde 4
        Assert.Equal(4.0, UsageHistory.Total("claude", 30), 3);
    }

    [Fact]
    public void Agents_are_kept_apart_and_old_days_are_dropped()
    {
        UsageHistory.Record("claude", [E("a", DateTime.Now, 1)]);
        UsageHistory.Record("antigravity", [E("b", DateTime.Now, 2)]);
        Assert.Equal(1.0, UsageHistory.Total("claude", 7), 3);
        Assert.Equal(2.0, UsageHistory.Total("antigravity", 7), 3);
        UsageHistory.Record("claude", [E("old", DateTime.Now.AddDays(-UsageHistory.KeepDays - 5), 9)]);
        Assert.Equal(1.0, UsageHistory.Total("claude", 1000), 3);
    }
}
