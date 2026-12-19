using Xunit;

namespace BgWatch.Tests;

public class HistoryViewTests
{
    static readonly DateTime Now = new(2026, 12, 19, 15, 0, 0);

    static JobSnapshot Job(string key, string title, string? cwd, DateTime ended, uint exit = 0) => new()
    {
        Key = key, Title = title, CommandLine = title, ExeName = "x.exe", ShellName = "PowerShell", Cwd = cwd,
        StartedAt = ended.AddSeconds(-20), EndedAt = ended, ExitCode = exit,
        State = exit == 0 ? JobState.Succeeded : JobState.Failed,
    };

    static List<HistEntry> Build(IEnumerable<JobSnapshot> jobs, bool failedOnly = false, params string[] flipped) =>
        HistoryView.Build(jobs.ToList(), failedOnly, new HashSet<string>(flipped), Now);

    [Fact]
    public void Only_today_one_project_is_a_plain_list()
    {
        var e = Build([Job("1", "npm test", @"C:\a\web", Now.AddMinutes(-5)), Job("2", "npm run lint", @"C:\a\web", Now.AddMinutes(-9))]);
        Assert.All(e, x => Assert.Equal(HistKind.Row, x.Kind));
        Assert.Equal(2, e.Count);
    }

    [Fact]
    public void Several_projects_the_same_day_get_headings_in_order_of_latest_activity()
    {
        var e = Build([
            Job("1", "a", @"C:\x\api", Now.AddMinutes(-1)),
            Job("2", "b", @"C:\x\web", Now.AddMinutes(-2)),
            Job("3", "c", @"C:\x\api", Now.AddMinutes(-3)),
        ]);
        var heads = e.Where(x => x.Kind == HistKind.Project).ToList();
        Assert.Equal(["api", "web"], heads.Select(h => h.Label).ToArray());
        Assert.Equal(2, heads[0].Count);
        Assert.All(heads, h => Assert.True(h.Open));              // aujourd'hui : déplié
        Assert.DoesNotContain(e, x => x.Kind == HistKind.Day);    // un seul jour, aujourd'hui : pas d'intitulé de jour
    }

    [Fact]
    public void Past_days_get_a_day_heading_and_start_collapsed()
    {
        var e = Build([Job("1", "a", @"C:\x\api", Now.AddMinutes(-1)), Job("2", "b", @"C:\x\web", Now.AddDays(-1))]);
        Assert.Equal(["d|20261219", "d|20261218"], e.Where(x => x.Kind == HistKind.Day).Select(x => x.Key).ToArray());
        var yesterday = e.Single(x => x.Kind == HistKind.Project && x.Label == "web");
        Assert.False(yesterday.Open);
        Assert.DoesNotContain(e, x => x.Kind == HistKind.Row && x.Job!.Key == "2");   // replié : ses tâches ne sont pas listées

        var opened = Build([Job("1", "a", @"C:\x\api", Now.AddMinutes(-1)), Job("2", "b", @"C:\x\web", Now.AddDays(-1))], false, yesterday.Key);
        Assert.Contains(opened, x => x.Kind == HistKind.Row && x.Job!.Key == "2");
    }

    [Fact]
    public void Repeated_commands_are_merged_and_expand_on_demand()
    {
        var jobs = Enumerable.Range(0, 5).Select(i => Job("r" + i, "npm run build", @"C:\x\web", Now.AddMinutes(-i), i == 3 ? 1u : 0u)).ToList();
        var e = Build(jobs);
        var merged = Assert.Single(e);
        Assert.Equal(HistKind.Merged, merged.Kind);
        Assert.Equal(5, merged.Count);
        Assert.Equal(1, merged.Failed);
        Assert.Equal("r0", merged.Job!.Key);                      // la plus récente

        var open = Build(jobs, false, merged.Key);
        Assert.Equal(1 + 5, open.Count);
        Assert.All(open.Skip(1), x => Assert.True(x.Child));
    }

    [Fact]
    public void Same_command_in_two_projects_is_not_merged()
    {
        var e = Build([Job("1", "npm test", @"C:\x\api", Now.AddMinutes(-1)), Job("2", "npm test", @"C:\x\web", Now.AddMinutes(-2))]);
        Assert.DoesNotContain(e, x => x.Kind == HistKind.Merged);
    }

    [Fact]
    public void Failed_only_keeps_real_failures_but_not_interruptions()
    {
        var e = Build([
            Job("1", "a", @"C:\x\api", Now.AddMinutes(-1)),
            Job("2", "b", @"C:\x\api", Now.AddMinutes(-2), 1),
            Job("3", "c", @"C:\x\api", Now.AddMinutes(-3), 0xC000013A),
        ], failedOnly: true);
        Assert.Equal("b", Assert.Single(e).Label);
        Assert.Empty(Build([Job("1", "a", @"C:\x\api", Now.AddMinutes(-1))], failedOnly: true));
    }

    [Fact]
    public void Day_labels()
    {
        Assert.Equal("Aujourd'hui", HistoryView.DayLabel(Now, Now, fr: true));
        Assert.Equal("Hier", HistoryView.DayLabel(Now.AddDays(-1), Now, fr: true));
        Assert.Equal("Lundi 14 décembre", HistoryView.DayLabel(new DateTime(2026, 12, 14), Now, fr: true));
        Assert.Equal("Today", HistoryView.DayLabel(Now, Now, fr: false));
        Assert.Equal("Monday 14 December", HistoryView.DayLabel(new DateTime(2026, 12, 14), Now, fr: false));
    }
}
