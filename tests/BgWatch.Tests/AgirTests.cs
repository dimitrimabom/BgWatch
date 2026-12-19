using System.Text;
using Xunit;

namespace BgWatch.Tests;

/// <summary>2.7 : relancer depuis l'historique, rechercher et filtrer, fournisseur de quota.</summary>
public class AgirTests
{
    static readonly DateTime Now = new(2026, 12, 19, 15, 0, 0);
    const string Bash = @"C:\Program Files\Git\bin\bash.exe";
    static bool Exists(string _) => true;

    static JobSnapshot Job(string cmd, string? shellExe = null, bool claude = false, bool builtin = false, string? cwd = @"C:\a\web",
        JobState state = JobState.Succeeded, string title = "", string shellName = "PowerShell", DateTime? ended = null, uint exit = 0) => new()
    {
        Key = Guid.NewGuid().ToString(), Title = title.Length > 0 ? title : cmd, CommandLine = cmd, ExeName = "x.exe", ShellName = shellName,
        ShellExe = shellExe, FromClaude = claude, IsBuiltin = builtin, Cwd = cwd, State = state, ExitCode = exit,
        StartedAt = (ended ?? Now).AddSeconds(-20), EndedAt = ended ?? Now,
    };

    // ── Relancer ─────────────────────────────────────────────────────────────

    [Fact]
    public void Process_command_line_is_rerun_through_cmd_and_window_stays_open()
    {
        var p = JobActions.Rerun(Job("\"C:\\Program Files\\nodejs\\node.exe\" C:\\x\\npm-cli.js run build"), Bash, Exists)!;
        Assert.Equal("cmd.exe", p.Exe);
        Assert.StartsWith("/s /k \"", p.Arguments);
        Assert.Equal(@"C:\a\web", p.Folder);
    }

    [Fact]
    public void PowerShell_command_is_encoded_so_quotes_survive()
    {
        string cmd = "Write-Host \"a b\"; Get-ChildItem 'x y'";
        var p = JobActions.Rerun(Job(cmd, shellExe: "powershell.exe"), Bash, Exists)!;
        Assert.Equal("powershell.exe", p.Exe);
        string b64 = p.Arguments.Split(' ').Last();
        Assert.Equal(cmd, Encoding.Unicode.GetString(Convert.FromBase64String(b64)));
        Assert.Contains("-NoExit", p.Arguments);
    }

    [Fact]
    public void Claude_bash_command_runs_in_git_bash_or_not_at_all()
    {
        var j = Job("npm test && echo \"ok\"", shellExe: "bash.exe", claude: true);
        var p = JobActions.Rerun(j, Bash, Exists)!;
        Assert.Equal(Bash, p.Exe);
        Assert.StartsWith("-c \"npm test && echo \\\"ok\\\"", p.Arguments);
        Assert.Null(JobActions.Rerun(j, null, Exists));             // pas de Git Bash : pas de relance
    }

    [Fact]
    public void Unknown_or_unsafe_cases_are_not_rerun()
    {
        Assert.Null(JobActions.Rerun(Job("npm test", state: JobState.Running), Bash, Exists));      // encore en cours
        Assert.Null(JobActions.Rerun(Job("npm test", cwd: null), Bash, Exists));                     // dossier inconnu
        Assert.Null(JobActions.Rerun(Job("npm test"), Bash, _ => false));                           // dossier disparu
        Assert.Null(JobActions.Rerun(Job("(texte non visible)", claude: true), Bash, Exists));      // Claude sans hook
        Assert.Null(JobActions.Rerun(Job("(commande interne)", builtin: true), Bash, Exists));      // commande interne non lue
        Assert.Null(JobActions.Rerun(Job("ls", shellExe: "fish.exe"), Bash, Exists));               // shell non géré
    }

    /// <summary>Exécute vraiment le plan (sans garder la fenêtre ouverte) et renvoie ce qu'il affiche.</summary>
    static string RunPlan(RerunPlan p)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(p.Exe, p.Arguments)
        { WorkingDirectory = p.Folder, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        string o = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit(20000);
        return o.Trim();
    }

    [Fact]
    public void Rerun_really_runs_the_command_with_quotes_intact()
    {
        string dir = Path.GetTempPath();
        var cmd = JobActions.Rerun(Job("echo a \"b c\"& echo %CD%", cwd: dir), null, keepOpen: false)!;
        Assert.Contains("a \"b c\"", RunPlan(cmd));
        Assert.Contains(dir.TrimEnd('\\'), RunPlan(cmd), StringComparison.OrdinalIgnoreCase);   // dans le bon dossier

        var ps = JobActions.Rerun(Job("Write-Output ('x' + \"y z\" + $(1+1))", shellExe: "powershell.exe", cwd: dir), null, keepOpen: false)!;
        Assert.Equal("xy z2", RunPlan(ps));

        if (JobActions.FindGitBash() is string bash)
        {
            var b = JobActions.Rerun(Job("echo \"a  b\" 'c\"d' $((1+1))", shellExe: "bash.exe", claude: true, cwd: dir), bash, keepOpen: false)!;
            Assert.Equal("a  b c\"d 2", RunPlan(b));
        }
    }

    [Theory]
    [InlineData("abc", "\"abc\"")]
    [InlineData("a \"b\"", "\"a \\\"b\\\"\"")]
    [InlineData(@"C:\dir\", "\"C:\\dir\\\\\"")]
    [InlineData(@"a\""b", "\"a\\\\\\\"b\"")]
    public void QuoteArg_follows_windows_rules(string input, string expected) =>
        Assert.Equal(expected, JobActions.QuoteArg(input));

    // ── Rechercher et filtrer ────────────────────────────────────────────────

    static List<JobSnapshot> Sample() =>
    [
        Job("npm run build", title: "Compiler le site", cwd: @"C:\a\web", ended: Now.AddMinutes(-1), exit: 1, state: JobState.Failed),
        Job("pytest", claude: true, shellName: "Claude · api", cwd: @"C:\a\api", ended: Now.AddMinutes(-2)),
        Job("cargo build", cwd: @"C:\a\moteur", ended: Now.AddDays(-2)),
    ];

    static List<JobSnapshot> Rows(HistFilter f) =>
        HistoryView.Build(Sample(), f, new HashSet<string>(), Now).Where(e => e.Job != null).Select(e => e.Job!).ToList();

    [Fact]
    public void Search_matches_title_command_and_project_ignoring_case_and_accents()
    {
        Assert.Single(Rows(new HistFilter(Query: "COMPILER")));
        Assert.Single(Rows(new HistFilter(Query: "run build")));     // tous les mots
        Assert.Single(Rows(new HistFilter(Query: "moteur")));        // nom du projet
        Assert.Single(Rows(new HistFilter(Query: "compilér")));      // accents ignorés
        Assert.Empty(Rows(new HistFilter(Query: "build docker")));
    }

    [Fact]
    public void Search_opens_past_days_so_results_are_not_hidden()
    {
        var rows = Rows(new HistFilter(Query: "cargo"));
        Assert.Equal("cargo build", Assert.Single(rows).CommandLine);  // sans recherche, avant-hier est replié
        Assert.DoesNotContain(Rows(new HistFilter()), j => j.CommandLine == "cargo build");
    }

    [Fact]
    public void Source_and_failure_filters_combine()
    {
        Assert.Equal("pytest", Assert.Single(Rows(new HistFilter(Source: HistSource.Claude))).CommandLine);
        Assert.Equal(2, Rows(new HistFilter(Source: HistSource.Terminal)).Count);
        Assert.Equal("npm run build", Assert.Single(Rows(new HistFilter(FailedOnly: true, Source: HistSource.Terminal))).CommandLine);
        Assert.Empty(Rows(new HistFilter(FailedOnly: true, Source: HistSource.Claude)));
    }

    [Fact]
    public void Claude_command_found_by_the_hook_counts_as_claude()
    {
        var j = Job("npm test", shellName: "Claude · web");
        Assert.True(HistoryView.IsClaude(j));
        Assert.False(HistoryView.IsClaude(Job("npm test")));
    }

    // ── Fournisseur de quota ─────────────────────────────────────────────────

    [Fact]
    public void Claude_provider_reads_logs_and_names_itself()
    {
        string dir = Path.Combine(Path.GetTempPath(), "bgwatch-agir-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            IQuotaProvider p = new ClaudeQuotaProvider(new ClaudeUsageLog(dir));
            Assert.True(p.IsAvailable);
            Assert.Equal("claude", p.Id);
            var r = p.Read([], DateTime.UtcNow, "Pro");
            Assert.Equal("Claude", r.Provider);
            Assert.False(new ClaudeQuotaProvider(new ClaudeUsageLog(Path.Combine(dir, "absent"))).IsAvailable);
        }
        finally { Directory.Delete(dir, true); }
    }
}
