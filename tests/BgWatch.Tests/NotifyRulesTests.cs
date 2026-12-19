using Xunit;

namespace BgWatch.Tests;

public class NotifyRulesTests
{
    static readonly DateTime End = new(2026, 12, 19, 15, 0, 0);

    static JobSnapshot Job(string? key = "npm test", string? cwd = @"C:\a\web", double minutes = 1, uint exit = 0) => new()
    {
        Key = "k", Title = key ?? "x", CommandLine = key ?? "x", ExeName = "x.exe", ShellName = "PowerShell",
        HistoryKey = key, Cwd = cwd, StartedAt = End.AddMinutes(-minutes), EndedAt = End, ExitCode = exit,
        State = exit == 0 ? JobState.Succeeded : JobState.Failed,
    };

    static List<NotifyRule> Rules(params NotifyRule[] r) => r.ToList();
    static NotifyRule R(string kind, string match, NotifyMode mode, int minutes = 5) => new(kind, match, mode, minutes);

    [Fact]
    public void Without_a_rule_the_general_setting_decides()
    {
        Assert.Null(NotifyRules.Decide([], Job(), true));
        Assert.Null(NotifyRules.Decide(Rules(R(NotifyRules.Project, "api", NotifyMode.Never)), Job(), true));
    }

    [Fact]
    public void Always_and_never_apply_whatever_the_duration()
    {
        Assert.True(NotifyRules.Decide(Rules(R(NotifyRules.Command, "npm test", NotifyMode.Always)), Job(minutes: 0.05), false));
        Assert.False(NotifyRules.Decide(Rules(R(NotifyRules.Project, "web", NotifyMode.Never)), Job(minutes: 90, exit: 1), true));
    }

    [Fact]
    public void Long_needs_the_duration_but_a_failure_still_counts_if_asked()
    {
        var r = Rules(R(NotifyRules.Command, "npm test", NotifyMode.Long, 5));
        Assert.False(NotifyRules.Decide(r, Job(minutes: 2), true));
        Assert.True(NotifyRules.Decide(r, Job(minutes: 6), false));
        Assert.True(NotifyRules.Decide(r, Job(minutes: 0.1, exit: 1), true));
        Assert.False(NotifyRules.Decide(r, Job(minutes: 0.1, exit: 1), false));
    }

    [Fact]
    public void The_command_rule_wins_over_the_project_rule()
    {
        var r = Rules(R(NotifyRules.Project, "web", NotifyMode.Never), R(NotifyRules.Command, "npm test", NotifyMode.Always));
        Assert.True(NotifyRules.Decide(r, Job(), false));
        Assert.False(NotifyRules.Decide(r, Job(key: "npm run lint"), false));
    }

    [Fact]
    public void Matching_ignores_case_and_a_task_without_keys_has_no_rule()
    {
        var r = Rules(R(NotifyRules.Project, "WEB", NotifyMode.Never), R(NotifyRules.Command, "NPM TEST", NotifyMode.Always));
        Assert.True(NotifyRules.Decide(r, Job(), false));
        Assert.False(NotifyRules.Decide(r, Job(key: null), false));
        Assert.Null(NotifyRules.Decide(r, Job(key: null, cwd: null), false));
    }

    [Fact]
    public void Set_replaces_removes_and_sorts_commands_before_projects()
    {
        var r = NotifyRules.Set([], NotifyRules.Project, "web", NotifyMode.Never);
        r = NotifyRules.Set(r, NotifyRules.Command, "npm test", NotifyMode.Always);
        r = NotifyRules.Set(r, NotifyRules.Project, "WEB", NotifyMode.Long, 15);
        Assert.Equal(2, r.Count);
        Assert.Equal(NotifyRules.Command, r[0].Kind);
        Assert.Equal(new NotifyRule(NotifyRules.Project, "WEB", NotifyMode.Long, 15), r[1]);
        r = NotifyRules.Set(r, NotifyRules.Command, "npm test", null);
        Assert.Single(r);
    }

    [Fact]
    public void Rules_survive_a_save_and_reload()
    {
        var s = new Settings { NotifyRules = [new(NotifyRules.Command, "flutter build apk", NotifyMode.Long, 15)] };
        var json = System.Text.Json.JsonSerializer.Serialize(s);
        var back = System.Text.Json.JsonSerializer.Deserialize<Settings>(json)!;
        Assert.Equal(s.NotifyRules, back.NotifyRules);
    }
}
