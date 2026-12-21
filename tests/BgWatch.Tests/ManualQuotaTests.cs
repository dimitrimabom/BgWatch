using BgWatch;
using Xunit;

namespace BgWatch.Tests;

public class ManualQuotaTests
{
    static QuotaSnapshot Snap(string provider, DateTime takenAt, double pct, DateTime reset) =>
        new(provider, takenAt, null, "manual", [new QuotaReading("seven_day", pct, reset)]);

    static readonly DateTime Now = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_saved_figure_is_shown_as_is_until_the_reset()
    {
        var q = ManualMonthlyQuotaProvider.Build("Cursor", "cursor", Snap("cursor", Now.AddDays(-2), 64, Now.AddDays(11)), Now);
        Assert.True(q.Monthly);
        Assert.False(q.HasFiveHour);
        Assert.Equal(64, q.SevenDay.Percent);
        Assert.False(q.SevenDay.Estimated);
        Assert.Equal("cursor", q.ProviderId);
    }

    [Fact]
    public void After_the_reset_the_gauge_restarts_at_zero_and_the_next_reset_is_a_month_later()
    {
        var reset = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var q = ManualMonthlyQuotaProvider.Build("Cursor", "cursor", Snap("cursor", reset.AddDays(-5), 90, reset), Now);
        Assert.Equal(0, q.SevenDay.Percent);
        Assert.True(q.SevenDay.Estimated);
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), q.SevenDay.ResetsAt);
    }

    [Fact]
    public void Without_a_saved_figure_there_is_no_percent()
    {
        var q = ManualMonthlyQuotaProvider.Build("GitHub Copilot", "copilot", null, Now);
        Assert.Null(q.SevenDay.Percent);
        Assert.False(q.FiveHour.Percent.HasValue);
    }

    [Fact]
    public void Read_uses_only_the_snapshots_of_its_own_agent()
    {
        var p = new ManualMonthlyQuotaProvider("copilot", "GitHub Copilot", () => true);
        var q = p.Read([Snap("cursor", Now, 80, Now.AddDays(5)), Snap("copilot", Now, 20, Now.AddDays(5))], Now, null);
        Assert.Equal(20, q.SevenDay.Percent);
    }

    [Fact]
    public void A_fast_pace_predicts_when_the_limit_will_be_reached()
    {
        var q = ManualMonthlyQuotaProvider.Build("Cursor", "cursor", Snap("cursor", Now, 70, Now.AddDays(20)), Now);
        Assert.NotNull(q.SevenDay.LimitAt);
    }
}
