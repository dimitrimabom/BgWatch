using Xunit;

namespace BgWatch.Tests;

public class JobChainTests
{
    static readonly DateTime Now = new(2026, 12, 21, 15, 0, 0);
    const string Bash = @"C:\Program Files\Git\bin\bash.exe";
    static bool Exists(string _) => true;

    static JobSnapshot Job(string cmd = "npm run build", string? shellExe = "powershell.exe", string? cwd = @"C:\a\web",
        JobState state = JobState.Running, uint exit = 0) => new()
    {
        Key = Guid.NewGuid().ToString(), Title = cmd, CommandLine = cmd, ExeName = "x.exe", ShellName = "PowerShell",
        ShellExe = shellExe, Cwd = cwd, State = state, ExitCode = exit, StartedAt = Now.AddSeconds(-20),
        EndedAt = state == JobState.Running ? null : Now,
    };

    [Fact]
    public void The_chained_command_runs_in_the_same_folder_with_the_same_shell()
    {
        var p = JobChain.Plan(Job(), "npm test", Bash, Exists)!;
        Assert.Equal("npm test", p.Command);
        Assert.Equal(@"C:\a\web", p.Folder);
        Assert.Equal("powershell.exe", p.Exe);
        var bash = JobChain.Plan(Job(shellExe: "bash.exe"), "ls", Bash, Exists)!;
        Assert.Equal(Bash, bash.Exe);
    }

    [Fact]
    public void No_plan_without_a_command_a_folder_or_a_known_shell()
    {
        Assert.Null(JobChain.Plan(Job(), "   ", Bash, Exists));
        Assert.Null(JobChain.Plan(Job(cwd: null), "npm test", Bash, Exists));
        Assert.Null(JobChain.Plan(Job(), "npm test", Bash, _ => false));
        Assert.Null(JobChain.Plan(Job(shellExe: "fish.exe"), "npm test", Bash, Exists));
        Assert.Null(JobChain.Plan(Job(shellExe: "bash.exe"), "npm test", null, Exists));
    }

    [Fact]
    public void After_success_both_modes_run()
    {
        var ok = Job(state: JobState.Succeeded);
        Assert.True(JobChain.ShouldRun(ChainWhen.OnSuccess, ok));
        Assert.True(JobChain.ShouldRun(ChainWhen.Always, ok));
    }

    [Fact]
    public void After_a_failure_only_always_runs()
    {
        var bad = Job(state: JobState.Failed, exit: 1);
        Assert.False(JobChain.ShouldRun(ChainWhen.OnSuccess, bad));
        Assert.True(JobChain.ShouldRun(ChainWhen.Always, bad));
    }

    [Theory]
    [InlineData(130u)]
    [InlineData(143u)]
    [InlineData(0xC000013Au)]
    public void After_a_stop_wanted_by_the_user_nothing_runs(uint exit)
    {
        var stopped = Job(state: JobState.Failed, exit: exit);
        Assert.False(JobChain.ShouldRun(ChainWhen.OnSuccess, stopped));
        Assert.False(JobChain.ShouldRun(ChainWhen.Always, stopped));
    }

    [Fact]
    public void An_unknown_result_does_not_count_as_success()
    {
        var unknown = Job(state: JobState.Unknown);
        Assert.False(JobChain.ShouldRun(ChainWhen.OnSuccess, unknown));
    }
}
