using Xunit;

namespace BgWatch.Tests;

public class QuotaAdviceTests
{
    static readonly DateTime Now = new(2026, 12, 21, 12, 0, 0, DateTimeKind.Local);

    static QuotaReport R(string id, string name, double? five, double? week, bool calibrated = true, DateTime? fiveReset = null, bool hasFive = true, bool monthly = false) =>
        new(new QuotaWindowState(QuotaKind.FiveHour, five, false, fiveReset, null, 0, null),
            new QuotaWindowState(QuotaKind.SevenDay, week, false, Now.ToUniversalTime().AddDays(3), null, 0, null),
            null, "Pro", true, calibrated, name, id, hasFive, monthly);

    [Fact]
    public void Suggests_the_roomiest_other_agent_when_one_is_tight()
    {
        var a = QuotaAdvice.Compute([R("claude", "Claude", 92, 30), R("codex", "Codex", 12, 41), R("antigravity", "Antigravity", null, 20, hasFive: false)], Now);
        Assert.NotNull(a);
        Assert.Equal("Claude", a!.From);
        Assert.Equal("Antigravity", a.To);        // 20 % : le plus large
        Assert.Equal(92, a.FromPercent);
    }

    [Fact]
    public void Nothing_when_nobody_is_tight_or_nobody_has_room()
    {
        Assert.Null(QuotaAdvice.Compute([R("claude", "Claude", 60, 30), R("codex", "Codex", 10, 10)], Now));
        Assert.Null(QuotaAdvice.Compute([R("claude", "Claude", 95, 30), R("codex", "Codex", 70, 10)], Now));
        Assert.Null(QuotaAdvice.Compute([R("claude", "Claude", 95, 30)], Now));
    }

    [Fact]
    public void Uncalibrated_estimates_never_count_either_way()
    {
        Assert.Null(QuotaAdvice.Compute([R("claude", "Claude", 99, 30, calibrated: false), R("codex", "Codex", 10, 10)], Now));
        Assert.Null(QuotaAdvice.Compute([R("claude", "Claude", 95, 30), R("codex", "Codex", 10, 10, calibrated: false)], Now));
    }

    [Fact]
    public void No_advice_when_the_tight_window_resets_within_minutes()
    {
        var soon = Now.ToUniversalTime().AddMinutes(10);
        Assert.Null(QuotaAdvice.Compute([R("claude", "Claude", 95, 30, fiveReset: soon), R("codex", "Codex", 10, 10)], Now));
        var later = Now.ToUniversalTime().AddHours(2);
        Assert.NotNull(QuotaAdvice.Compute([R("claude", "Claude", 95, 30, fiveReset: later), R("codex", "Codex", 10, 10)], Now));
    }

    [Fact]
    public void A_window_that_does_not_exist_is_ignored()
    {
        // Antigravity gratuit : pas de fenêtre de 5 h, son faux 5 h à 99 % ne doit pas le rendre « serré ».
        Assert.Null(QuotaAdvice.Compute([R("antigravity", "Antigravity", 99, 20, hasFive: false), R("codex", "Codex", 10, 10)], Now));
    }
}
