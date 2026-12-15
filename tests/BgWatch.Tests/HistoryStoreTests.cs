using BgWatch;
using Xunit;

namespace BgWatch.Tests;

[Collection("history")]
public class HistoryStoreTests
{
    static JobSnapshot Job(string title, DateTime ended) => new()
    {
        Key = title, Title = title, CommandLine = title, ExeName = "x", ShellName = "PowerShell",
        StartedAt = ended.AddSeconds(-10), EndedAt = ended, ExitCode = 0, State = JobState.Succeeded,
        Progress = new ProgressInfo(50, "1 MB/s", null, "x"), CpuPercent = 12,
    };

    [Fact]
    public void Trim_keeps_only_the_chosen_number_of_days_newest_first()
    {
        var list = new List<JobSnapshot>
        {
            Job("ancienne", DateTime.Today.AddDays(-10).AddHours(12)),
            Job("hier", DateTime.Today.AddDays(-1).AddHours(12)),
            Job("aujourd'hui", DateTime.Today.AddHours(1)),
        };
        Assert.Equal(["aujourd'hui"], HistoryStore.Trim(list, 1).Select(j => j.Title));
        Assert.Equal(["aujourd'hui", "hier"], HistoryStore.Trim(list, 7).Select(j => j.Title));
        Assert.Equal(3, HistoryStore.Trim(list, 30).Count);
    }

    [Fact]
    public void Finished_tasks_survive_a_restart()
    {
        // Écrit dans un dossier de test, jamais dans le vrai %USERPROFILE%\.bgwatch.
        var old = HistoryStore.Dir;
        var tmp = Path.Combine(Path.GetTempPath(), "bgwatch-hist-" + Guid.NewGuid().ToString("N"));
        HistoryStore.Dir = tmp;
        try
        {
            HistoryStore.Save([Job("npm run build", DateTime.Now)]);
            var back = HistoryStore.Load(7);
            Assert.Single(back);
            Assert.Equal("npm run build", back[0].Title);
            Assert.Equal(JobState.Succeeded, back[0].State);
            Assert.Null(back[0].Progress); // la progression n'est pas enregistrée
        }
        finally
        {
            HistoryStore.Dir = old;
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void Older_days_show_their_date()
    {
        Assert.Equal(DateTime.Today.AddHours(16.25).ToString("HH:mm"), JobListControl.WhenText(DateTime.Today.AddHours(16.25)));
        Assert.Contains("16:15", JobListControl.WhenText(DateTime.Today.AddDays(-1).AddHours(16.25)));
        Assert.NotEqual("16:15", JobListControl.WhenText(DateTime.Today.AddDays(-1).AddHours(16.25)));
    }
}
