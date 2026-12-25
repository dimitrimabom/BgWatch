using BgWatch;
using Xunit;

namespace BgWatch.Tests;

public class ScannerTests
{
    [Theory]
    [InlineData("sleep 40; python x.py | tee", new[] { "sleep", "python", "tee" })]
    [InlineData("npm run build", new[] { "npm" })]
    [InlineData("cd /tmp && make -j4", new[] { "cd", "make" })]
    [InlineData("echo $(date) done", new[] { "echo", "date)" })]
    [InlineData("\"C:\\Tools\\node.exe\" app.js", new[] { "node" })]
    [InlineData("/usr/bin/python3 script.py", new[] { "python3" })]
    [InlineData("(sleep 1)", new[] { "sleep" })]
    [InlineData("a\nb", new[] { "a", "b" })]
    public void CommandWords_extracts_first_word_of_each_command(string command, string[] expected) =>
        Assert.Equal(expected, Scanner.CommandWords(command).ToArray());

    [Theory]
    [InlineData(false, false, true)]  // orphelin : à rattacher
    [InlineData(true, true, true)]    // enfant d'un shell non reconnu comme lanceur : à rattacher
    [InlineData(true, false, false)]  // enfant d'un autre programme (npm → node) : suite de la tâche du parent
    public void CanAdopt_orphan_or_child_of_a_shell(bool parentExists, bool parentIsShell, bool expected) =>
        Assert.Equal(expected, Scanner.CanAdopt(parentExists, parentIsShell));

    [Fact]
    public void UnderTrackedJob_finds_a_tracked_ancestor()
    {
        var parents = new Dictionary<uint, uint> { [4] = 3, [3] = 2, [2] = 1 };
        uint? ParentOf(uint p) => parents.TryGetValue(p, out var x) ? x : null;
        Assert.True(Scanner.UnderTrackedJobCore(4, ParentOf, p => p == 2));
        Assert.False(Scanner.UnderTrackedJobCore(4, ParentOf, p => p == 9));
        Assert.False(Scanner.UnderTrackedJobCore(1, ParentOf, p => true));
    }

    [Fact]
    public void UnderTrackedJob_stops_on_a_parent_loop()
    {
        uint? Loop(uint p) => p == 1 ? 2u : 1u;
        Assert.False(Scanner.UnderTrackedJobCore(1, Loop, _ => false));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(";;&&||")]
    public void CommandWords_empty_input_gives_nothing(string command) =>
        Assert.Empty(Scanner.CommandWords(command));

    [Theory]
    [InlineData("une seule ligne", "une seule ligne")]
    [InlineData("première\ndeuxième", "première")]
    [InlineData("  espaces  \nsuite", "espaces")]
    [InlineData("", "")]
    public void FirstLine_keeps_only_first_trimmed_line(string input, string expected) =>
        Assert.Equal(expected, Scanner.FirstLine(input));

    [Fact]
    public void Clip_leaves_short_text_untouched() =>
        Assert.Equal(new string('a', 90), Scanner.Clip(new string('a', 90)));

    [Fact]
    public void Clip_truncates_long_text_to_90_chars_with_ellipsis()
    {
        var r = Scanner.Clip(new string('a', 91));
        Assert.Equal(90, r.Length);
        Assert.EndsWith("…", r);
    }
}
