using Xunit;

namespace BgWatch.Tests;

public class DaySummaryTests
{
    static readonly DateTime Day = new(2026, 12, 19);

    static JobSnapshot Job(string title, string? cwd, DateTime ended, double minutes, uint exit = 0, bool builtin = false) => new()
    {
        Key = title + ended.Ticks, Title = title, CommandLine = title, ExeName = "x.exe", ShellName = "PowerShell", Cwd = cwd,
        StartedAt = ended.AddMinutes(-minutes), EndedAt = ended, ExitCode = exit, IsBuiltin = builtin,
        State = exit == 0 ? JobState.Succeeded : JobState.Failed,
    };

    [Fact]
    public void An_empty_day_gives_no_summary()
    {
        Assert.Null(DaySummary.Build([], Day));
        Assert.Null(DaySummary.Build([Job("npm test", null, Day.AddDays(-1).AddHours(15), 3)], Day));
    }

    [Fact]
    public void Counts_failures_time_longest_and_projects_of_that_day_only()
    {
        var r = DaySummary.Build([
            Job("npm test", @"C:\a\web", Day.AddHours(10), 2),
            Job("flutter build apk", @"C:\a\app", Day.AddHours(11), 12),
            Job("npm run lint", @"C:\a\web", Day.AddHours(12), 1, exit: 1),
            Job("ctrl+c", @"C:\a\web", Day.AddHours(13), 5, exit: 0xC000013A),   // interrompue : ignorée
            Job("cd", @"C:\a\web", Day.AddHours(14), 0.01, builtin: true),     // commande interne : ignorée
            Job("hier", @"C:\a\web", Day.AddHours(-3), 40),                     // la veille : ignorée
        ], Day)!;
        Assert.Equal(3, r.Total);
        Assert.Equal(1, r.Failed);
        Assert.Equal(TimeSpan.FromMinutes(15), r.TotalTime);
        Assert.Equal("flutter build apk", r.Longest!.Title);
        Assert.Equal([("web", 2), ("app", 1)], r.Projects);
        Assert.Contains("flutter build apk", r.Text);
    }

    [Fact]
    public void Short_days_do_not_name_a_longest_task_and_text_stays_under_the_windows_limit()
    {
        var r = DaySummary.Build([Job(new string('x', 400), @"C:\a\web", Day.AddHours(10), 0.2)], Day)!;
        Assert.Null(r.Longest);
        Assert.True(r.Text.Length <= 255);
        var big = DaySummary.Build(Enumerable.Range(0, 30).Select(i => Job(new string('y', 200), @"C:\p\" + new string((char)('a' + i % 26), 80) + i, Day.AddHours(9).AddMinutes(i), 3)), Day)!;
        Assert.True(big.Text.Length <= 255);
    }

    [Fact]
    public void Due_once_a_day_after_the_chosen_hour()
    {
        Assert.False(DaySummary.Due(0, null, Day.AddHours(22)));
        Assert.False(DaySummary.Due(18, null, Day.AddHours(17).AddMinutes(59)));
        Assert.True(DaySummary.Due(18, "2026-12-18", Day.AddHours(18)));
        Assert.False(DaySummary.Due(18, "2026-12-19", Day.AddHours(21)));
    }
}
