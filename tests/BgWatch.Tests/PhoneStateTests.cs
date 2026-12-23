using System.Text.Json;
using Xunit;

namespace BgWatch.Tests;

[Collection("Language")]
public class PhoneStateTests
{
    static JobSnapshot Job(string title, string cwd = @"C:\dev\web", double? pct = null, DateTime? start = null) => new()
    {
        Key = title, Title = title, CommandLine = "SECRET --token abc123", ExeName = "node.exe", ShellName = "PowerShell",
        Cwd = cwd, StartedAt = start ?? new DateTime(2026, 5, 1, 10, 0, 0), Progress = pct is double d ? new ProgressInfo(d, null, null, null) : null,
    };

    static QuotaReport Quota(double? h5, double? wk) => new(
        new QuotaWindowState(QuotaKind.FiveHour, h5, false, new DateTime(2026, 5, 1, 14, 0, 0), null, 0, null),
        new QuotaWindowState(QuotaKind.SevenDay, wk, false, new DateTime(2026, 5, 6, 9, 0, 0), null, 0, null),
        null, "Max 5x", true);

    static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Message_lists_tasks_with_project_and_progress_but_never_the_command_line()
    {
        L.Fr = true;
        var p = PhoneState.Build([Job("Build du site", pct: 41.6)], [], [], 15, new DateTime(2026, 5, 1, 10, 5, 0));
        var root = Parse(p.Json);
        Assert.Equal("state", root.GetProperty("t").GetString());
        var t = root.GetProperty("tasks")[0];
        Assert.Equal("Build du site", t.GetProperty("title").GetString());
        Assert.Equal("web", t.GetProperty("project").GetString());
        Assert.Equal(42, t.GetProperty("pct").GetInt32());
        Assert.DoesNotContain("SECRET", p.Json);
        Assert.DoesNotContain("abc123", p.Json);
    }

    [Fact]
    public void Key_ignores_the_clock_so_an_unchanged_state_is_not_resent()
    {
        var jobs = new[] { Job("npm test") };
        var a = PhoneState.Build(jobs, [], [], 15, new DateTime(2026, 5, 1, 10, 5, 0));
        var b = PhoneState.Build(jobs, [], [], 15, new DateTime(2026, 5, 1, 10, 9, 0));
        Assert.Equal(a.Key, b.Key);
        Assert.NotEqual(a.Json, b.Json); // l'heure du PC, elle, change
        var c = PhoneState.Build([Job("npm test", pct: 10)], [], [], 15, new DateTime(2026, 5, 1, 10, 9, 0));
        Assert.NotEqual(a.Key, c.Key);
    }

    [Fact]
    public void Waiting_replies_and_quotas_are_included()
    {
        L.Fr = true;
        var att = new ClaudeAttention("s1", @"C:\dev\api", "", "elicitation_dialog", new DateTime(2026, 5, 1, 9, 0, 0, DateTimeKind.Utc));
        var p = PhoneState.Build([], [att], [Quota(37.4, 12)], 15, new DateTime(2026, 5, 1, 10, 0, 0));
        var root = Parse(p.Json);
        var w = root.GetProperty("waiting")[0];
        Assert.Equal("Claude", w.GetProperty("agent").GetString());
        Assert.Equal("api", w.GetProperty("project").GetString());
        Assert.Equal("Une question vous est posée", w.GetProperty("text").GetString());
        var q = root.GetProperty("quotas")[0];
        Assert.Equal(37, q.GetProperty("h5").GetInt32());
        Assert.Equal(12, q.GetProperty("wk").GetInt32());
    }

    [Fact]
    public void Lists_are_capped_and_long_titles_clipped()
    {
        var jobs = Enumerable.Range(0, 50).Select(i => Job(new string('x', 300) + i, start: new DateTime(2026, 5, 1, 10, 0, 0).AddSeconds(i))).ToList();
        var p = PhoneState.Build(jobs, [], [], 15, DateTime.Now);
        var tasks = Parse(p.Json).GetProperty("tasks");
        Assert.Equal(PhoneState.MaxTasks, tasks.GetArrayLength());
        Assert.True(tasks[0].GetProperty("title").GetString()!.Length <= 80);
        Assert.True(p.Json.Length < PhoneCrypto.MaxFrame / 2); // tient largement dans une trame
    }

    [Fact]
    public void Empty_state_is_valid_and_mirror_setting_is_on_by_default()
    {
        var root = Parse(PhoneState.Build([], [], [], 15, DateTime.Now).Json);
        Assert.Equal(0, root.GetProperty("tasks").GetArrayLength());
        Assert.True(new Settings().PhoneMirror);
    }
}
