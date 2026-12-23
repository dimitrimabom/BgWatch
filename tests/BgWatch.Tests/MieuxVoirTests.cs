using Xunit;

namespace BgWatch.Tests;

public class MieuxVoirTests
{
    static JobSnapshot Job(string key, string? cwd = null, JobState state = JobState.Running, DateTime? idle = null,
        string? server = null, uint? exit = null, string[]? lines = null, string cmd = "npm run build") => new()
    {
        Key = key, Title = cmd, CommandLine = cmd, ExeName = "node.exe", ShellName = "PowerShell",
        Cwd = cwd, State = state, IdleSince = idle, ServerUrl = server, ExitCode = exit, LastLines = lines,
        StartedAt = DateTime.Now.AddMinutes(-3), EndedAt = state == JobState.Running ? null : DateTime.Now,
    };

    // ── Projet ──────────────────────────────────────────────────────────────────────────────────────
    [Theory]
    [InlineData(@"C:\Users\rina\Dev\bgwatch", "bgwatch")]
    [InlineData(@"C:\Users\rina\Dev\bgwatch\", "bgwatch")]
    [InlineData(@"D:\", @"D:\")]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    public void ProjectName_is_the_folder_name(string? cwd, string? expected) =>
        Assert.Equal(expected, Job("k", cwd).ProjectName);

    [Fact]
    public void Groups_keep_first_appearance_order_and_put_unknown_last()
    {
        var running = new[] { Job("1"), Job(@"2", @"C:\a\web"), Job("3", @"C:\a\api"), Job("4", @"C:\b\WEB") };
        var groups = ProjectGroups.Build(running, [], 10, DateTime.Now);
        Assert.Equal(["web", "api", ""], groups.Select(g => g.Name).ToArray());
        Assert.Equal(2, groups[0].Jobs.Count);                       // « web » et « WEB » : même projet
        Assert.True(ProjectGroups.Worthwhile(groups));
    }

    [Fact]
    public void One_project_keeps_its_heading()
    {
        var groups = ProjectGroups.Build([Job("1", @"C:\a\web"), Job("2", @"C:\a\web")], [], 10, DateTime.Now);
        Assert.True(ProjectGroups.Worthwhile(groups));
    }

    [Fact]
    public void Tasks_with_no_known_project_get_no_heading()
    {
        var groups = ProjectGroups.Build([Job("1"), Job("2")], [], 10, DateTime.Now);
        Assert.False(ProjectGroups.Worthwhile(groups));
    }

    [Fact]
    public void Group_counts_failures_of_its_project_but_not_interruptions()
    {
        var finished = new[]
        {
            Job("f1", @"C:\a\web", JobState.Failed, exit: 1),
            Job("f2", @"C:\a\web", JobState.Failed, exit: 0xC000013A),   // Ctrl+C : pas un échec
            Job("f3", @"C:\a\api", JobState.Succeeded, exit: 0),
        };
        var groups = ProjectGroups.Build([Job("1", @"C:\a\web"), Job("2", @"C:\a\api")], finished, 10, DateTime.Now);
        Assert.Equal(1, groups.Single(g => g.Name == "web").Failed);
        Assert.Equal(0, groups.Single(g => g.Name == "api").Failed);
    }

    // ── Tâche bloquée ───────────────────────────────────────────────────────────────────────────────
    [Fact]
    public void Quiet_means_no_cpu_and_no_disk()
    {
        Assert.True(Stuck.IsQuiet(0.1, 100));
        Assert.False(Stuck.IsQuiet(3, 100));
        Assert.False(Stuck.IsQuiet(0.1, 50_000));
    }

    [Fact]
    public void Track_keeps_the_start_while_quiet_and_resets_on_activity()
    {
        var t0 = new DateTime(2026, 12, 19, 10, 0, 0);
        var since = Stuck.Track(null, true, false, t0, null);
        Assert.Equal(t0, since);
        since = Stuck.Track(since, true, false, t0.AddMinutes(5), t0.AddMinutes(5).AddSeconds(-1));
        Assert.Equal(t0, since);                                      // rien n'a bougé : on garde le début
        Assert.Null(Stuck.Track(since, false, false, t0.AddMinutes(6), t0.AddMinutes(6).AddSeconds(-1)));  // CPU
        Assert.Null(Stuck.Track(since, true, true, t0.AddMinutes(6), t0.AddMinutes(6).AddSeconds(-1)));   // nouvelle ligne
    }

    [Fact]
    public void Track_starts_over_after_a_long_gap_such_as_sleep()
    {
        var t0 = new DateTime(2026, 12, 19, 10, 0, 0);
        var wake = t0.AddHours(8);
        Assert.Equal(wake, Stuck.Track(t0, true, false, wake, t0.AddSeconds(1)));
    }

    [Fact]
    public void IsStuck_needs_the_delay_and_never_flags_servers_or_finished_jobs()
    {
        var now = new DateTime(2026, 12, 19, 10, 30, 0);
        Assert.True(Job("1", idle: now.AddMinutes(-11)).IsStuck(10, now));
        Assert.False(Job("2", idle: now.AddMinutes(-9)).IsStuck(10, now));
        Assert.False(Job("3", idle: now.AddMinutes(-60)).IsStuck(0, now));                       // détection coupée
        Assert.False(Job("4", idle: now.AddMinutes(-60), server: "http://localhost:5173").IsStuck(10, now));
        Assert.False(Job("5", state: JobState.Succeeded, idle: now.AddMinutes(-60)).IsStuck(10, now));
        Assert.False(Job("6").IsStuck(10, now));
    }

    [Fact]
    public void Group_counts_stuck_tasks()
    {
        var now = DateTime.Now;
        var groups = ProjectGroups.Build([Job("1", @"C:\a\web", idle: now.AddMinutes(-20)), Job("2", @"C:\a\api")], [], 10, now);
        Assert.Equal(1, groups.Single(g => g.Name == "web").Stuck);
        Assert.Equal(0, groups.Single(g => g.Name == "api").Stuck);
    }

    // ── Rapport d'échec ─────────────────────────────────────────────────────────────────────────────
    [Fact]
    public void Failure_report_has_command_result_and_last_lines()
    {
        var j = Job("1", @"C:\Users\rina\Dev\web", JobState.Failed, exit: 1,
            lines: ["error TS2304: Cannot find name 'foo'", "Found 1 error."]);
        var text = JobActions.FailureReport(j, @"C:\Users\rina");
        Assert.Contains("npm run build", text);
        Assert.Contains("~\\Dev\\web", text);
        Assert.DoesNotContain("rina", text);                         // le dossier personnel est masqué
        Assert.Contains("TS2304", text);
        Assert.Contains("Found 1 error.", text);
        Assert.Contains("```", text);
    }

    [Fact]
    public void Failure_report_masks_secrets_even_in_lines_already_stored()
    {
        var j = Job("1", @"C:\a\web", JobState.Failed, exit: 1, cmd: "curl -H \"Authorization: Bearer abcdef1234567890abcdef\" https://x.test",
            lines: ["token=ghp_abcdefghijklmnopqrstuvwxyz0123456789"]);
        var text = JobActions.FailureReport(j, @"C:\Users\rina");
        Assert.DoesNotContain("abcdef1234567890abcdef", text);
        Assert.DoesNotContain("ghp_abcdefghijklmnopqrstuvwxyz0123456789", text);
    }

    [Fact]
    public void Failure_report_without_output_says_so()
    {
        var text = JobActions.FailureReport(Job("1", null, JobState.Failed, exit: 2), @"C:\Users\rina");
        Assert.Contains("```", text);
        Assert.DoesNotContain("Dossier", text); Assert.DoesNotContain("Folder", text);                      // pas de dossier connu : la ligne n'apparaît pas
    }
}
