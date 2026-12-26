using System.Text.Json;
using BgWatch;
using Xunit;

namespace BgWatch.Tests;

public class ClaudeDesktopUsageTests
{
    static readonly DateTime Now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
    static long Ms(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds();
    static string Json(params (DateTime at, int fh, int sd)[] s) => JsonSerializer.Serialize(new
    {
        version = 2,
        samples = s.Select(x => new { t = Ms(x.at), org = "o", u = new { fh = x.fh, sd = x.sd } })
    });

    [Fact]
    public void Latest_sample_gives_exact_percents_and_a_five_hour_reset()
    {
        // La session a monté de 3 à 40 % depuis 10:10 ; la fenêtre a démarré à 10:00, remise à zéro à 15:00.
        var j = Json((Now.AddHours(-3), 0, 20), (new DateTime(2026, 12, 26, 10, 10, 0, DateTimeKind.Utc), 3, 20), (Now.AddMinutes(-15), 40, 22));
        var s = ClaudeDesktopUsage.Parse(j, [], Now);
        Assert.NotNull(s);
        Assert.Equal("desktop", s!.Source);
        Assert.Equal(Now.AddMinutes(-15), s.TakenAt);
        var five = s.Windows.First(w => w.Kind == "five_hour");
        Assert.Equal(40, five.Percent);
        Assert.Equal(new DateTime(2026, 12, 26, 15, 0, 0, DateTimeKind.Utc), five.ResetsAt);
        var week = s.Windows.First(w => w.Kind == "seven_day");
        Assert.Equal(22, week.Percent);
        Assert.Null(week.ResetsAt);
    }

    [Fact]
    public void Week_reset_comes_from_an_earlier_statusline_reading()
    {
        var anchor = new DateTime(2026, 12, 16, 11, 7, 0, DateTimeKind.Utc);
        var prior = new[] { new QuotaSnapshot("claude", Now.AddDays(-9), null, "statusline", [new QuotaReading("seven_day", 10, anchor)]) };
        var s = ClaudeDesktopUsage.Parse(Json((Now.AddMinutes(-15), 0, 30)), prior, Now)!;
        Assert.Equal(new DateTime(2026, 12, 30, 11, 7, 0, DateTimeKind.Utc), s.Windows.First(w => w.Kind == "seven_day").ResetsAt);
    }

    [Fact]
    public void Finished_five_hour_window_is_left_out()
    {
        var s = ClaudeDesktopUsage.Parse(Json((Now.AddHours(-8), 50, 30)), [], Now)!;
        Assert.DoesNotContain(s.Windows, w => w.Kind == "five_hour");
    }

    [Fact]
    public void Unexpected_content_gives_nothing()
    {
        Assert.Null(ClaudeDesktopUsage.Parse("{}", [], Now));
        Assert.Null(ClaudeDesktopUsage.Parse("""{"samples":[{"x":1}]}""", [], Now));
    }

    [Fact]
    public void Desktop_reading_without_reset_is_shown_as_is()
    {
        var snap = new QuotaSnapshot("claude", Now.AddMinutes(-20), null, "desktop", [new QuotaReading("seven_day", 57, null)]);
        var q = QuotaEstimator.Compute([], [snap], Now);
        Assert.Equal(57, q.SevenDay.Percent);
        Assert.False(q.SevenDay.Estimated);
    }
}
