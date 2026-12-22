using Xunit;

namespace BgWatch.Tests;

public class ClaudeCompatTests
{
    static readonly DateTime Start = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("a89886b81558e6450.output", true)]
    [InlineData("blo8a9mqx.output", false)]
    [InlineData("abc123def.output", false)]
    public void Agent_outputs_are_told_apart(string file, bool expected) =>
        Assert.Equal(expected, ClaudeTasks.IsAgentOutput(file));

    [Theory]
    [InlineData(0, true)]      // pendant la vie du shell
    [InlineData(300, true)]    // commande courte 5 min plus tard, shell jamais vu
    [InlineData(700, false)]   // plus aucun lanceur reconnu depuis plus de 10 min
    [InlineData(-60, false)]   // fichier bien avant le shell
    public void Recent_launcher_covers_a_file(int seconds, bool expected) =>
        Assert.Equal(expected, ClaudeCompat.CoversFile(Start.AddSeconds(seconds), Start, Start.AddSeconds(20)));
}