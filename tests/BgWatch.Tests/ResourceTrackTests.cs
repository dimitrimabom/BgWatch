using BgWatch;
using Xunit;

namespace BgWatch.Tests;

[Collection("Language")]
public class ResourceTrackTests : IDisposable
{
    readonly bool _old = L.Fr;
    public ResourceTrackTests() => L.Fr = true;
    public void Dispose() => L.Fr = _old;

    const long Mo = 1024 * 1024;

    [Fact]
    public void Keeps_the_memory_peak_and_the_cpu_average()
    {
        var t = new ResourceTrack();
        t.Add(10, 100 * Mo, 0, 1);
        t.Add(30, 400 * Mo, 0, 1);
        t.Add(20, 200 * Mo, 0, 1);
        Assert.Equal(400 * Mo, t.PeakMemory);
        Assert.Equal(20, t.AverageCpu, 3);
        Assert.Equal(3, t.Samples);
    }

    [Fact]
    public void Sums_io_by_elapsed_time_and_ignores_a_long_sleep_gap()
    {
        var t = new ResourceTrack();
        t.Add(0, Mo, 2 * Mo, 1);      // 2 Mio
        t.Add(0, Mo, 2 * Mo, 3600);   // PC en veille : plafonné à 5 s -> 10 Mio
        Assert.Equal(12 * Mo, t.IoTotalBytes, 1);
    }

    [Fact]
    public void Nothing_measured_gives_a_zero_average_and_no_tip()
    {
        Assert.Equal(0, new ResourceTrack().AverageCpu);
        Assert.Equal("", ResourceTrack.Tip(new JobSnapshot { Key = "k", Title = "t", CommandLine = "c", ExeName = "x", ShellName = "s" }));
    }

    [Fact]
    public void Tip_of_a_running_task_shows_now_and_since_the_start()
    {
        var j = new JobSnapshot { Key = "k", Title = "t", CommandLine = "c", ExeName = "x", ShellName = "s",
            CpuPercent = 14, MemoryBytes = 1000 * Mo, PeakMemoryBytes = 1600 * Mo, AvgCpuPercent = 28, IoTotalBytes = 900 * Mo };
        var tip = ResourceTrack.Tip(j);
        Assert.Contains("maintenant", tip);
        Assert.Contains("moyenne 28 %", tip);
        Assert.Contains("pic", tip);
        Assert.Contains("lus et écrits", tip);
    }

    [Fact]
    public void Tip_of_a_finished_task_has_no_now_and_hides_tiny_io()
    {
        var j = new JobSnapshot { Key = "k", Title = "t", CommandLine = "c", ExeName = "x", ShellName = "s", EndedAt = DateTime.Now,
            PeakMemoryBytes = 50 * Mo, AvgCpuPercent = 5, IoTotalBytes = 1000 };
        var tip = ResourceTrack.Tip(j);
        Assert.DoesNotContain("maintenant", tip);
        Assert.DoesNotContain("E/S", tip);
    }
}
