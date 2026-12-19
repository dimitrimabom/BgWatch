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
