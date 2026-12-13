using BgWatch;
using Xunit;

namespace BgWatch.Tests;

public class ProgressParserTests
{
    /// <summary>Simule l'écran d'une console : les lignes données, curseur sur la dernière.</summary>
    static ProgressInfo Parse(params string[] lines) =>
        ProgressParser.Parse(new ConsoleTail(lines, lines.Length - 1, []));

    // ── Vrais avancements, reconnus tout de suite ────────────────────────────────

    [Fact]
    public void Pip_download_bar()
    {
        var p = Parse("Collecting torch", "   ━━━━━━━━━━━━╺━━━━━━━━━━━━━━━━━━━━ 1.2/3.4 GB 25.1 MB/s eta 0:01:28");
        Assert.InRange(p.Percent!.Value, 35, 36);
        Assert.True(p.Strong);
        Assert.Equal("25.1 MB/s", p.Speed);
        Assert.Equal("0:01:28", p.Eta);
    }

    [Fact]
    public void Git_clone_receiving_objects()
    {
        var p = Parse("Cloning into 'repo'...", "Receiving objects:  45% (1234/2742), 12.30 MiB | 4.10 MiB/s");
        Assert.Equal(45, p.Percent);
        Assert.True(p.Strong);
    }

    [Fact]
    public void Docker_pull_layer()
    {
        var p = Parse("a1b2c3: Downloading [==========>                    ]  12.3MB/40MB");
        Assert.InRange(p.Percent!.Value, 30, 31);
        Assert.True(p.Strong);
    }

    [Fact]
    public void Gradle_executing_bar()
    {
        var p = Parse("<=========----> 68% EXECUTING [1m 12s]", "> :app:compileDebugKotlin");
        Assert.Equal(68, p.Percent);
        Assert.True(p.Strong);
    }

    [Fact]
    public void Curl_style_size_fraction()
    {
        var p = Parse("[####      ]  40.0%  32.0/80 MB  2.4 MB/s  eta 0:20");
        Assert.Equal(40, p.Percent);
        Assert.True(p.Strong);
    }

    [Fact]
    public void PowerShell_write_progress_bar()
    {
        var t = new ConsoleTail(["", ""], 1, [" Téléchargement", "    fichier.zip", "    [oooooooooo          ]"]);
        var p = ProgressParser.Parse(t);
        Assert.Equal(50, p.Percent);
        Assert.Contains("fichier.zip", p.Line);
    }

    // ── Des pourcentages qui ne sont pas un avancement ───────────────────────────

    [Theory]
    [InlineData("Coverage: 87% of statements")]
    [InlineData("All files |   92.5 |    80 | couverture")]
    [InlineData("Disk usage: 45% used")]
    [InlineData("CPU 12% · RAM 3.2/16 GB")]
    [InlineData("Memory: 3.2/16 GB")]
    [InlineData("Model accuracy: 98.1%")]
    public void Measurements_are_not_progress(string line)
    {
        var p = Parse("Done.", line);
        Assert.Null(p.Percent);
    }

    [Fact]
    public void Lone_percentage_is_weak()
    {
        // Un « 45% » isolé peut être n'importe quoi : le scanner attend qu'il bouge.
        var p = Parse("Result: 45%");
        Assert.Equal(45, p.Percent);
        Assert.False(p.Strong);
    }

    [Fact]
    public void Prompt_lines_are_ignored()
    {
        var p = Parse("100% done", "PS C:\\Users\\me>");
        // La ligne d'invite n'est pas prise pour une sortie ; la ligne au-dessus l'est.
        Assert.Equal(100, p.Percent);
    }

    [Fact]
    public void No_progress_gives_last_line()
    {
        var p = Parse("Starting dev server", "  Local: http://localhost:5173/");
        Assert.Null(p.Percent);
        Assert.Contains("localhost", p.Line);
    }

    // ── Invites et commandes tapées ──────────────────────────────────────────────

    [Theory]
    [InlineData("PS C:\\Users\\me>", true)]
    [InlineData("PS C:\\Users\\me> git status", true)]
    [InlineData("C:\\Windows>dir", true)]
    [InlineData("$ npm install", true)]
    [InlineData("❯ cargo build", true)]
    [InlineData("Receiving objects: 45%", false)]
    [InlineData("[####      ] 40%", false)]
    public void Prompt_detection(string line, bool isPrompt) =>
        Assert.Equal(isPrompt, ProgressParser.IsPrompt(line));

    [Fact]
    public void Last_typed_command()
    {
        var t = new ConsoleTail(["PS C:\\> Invoke-WebRequest https://x/y.zip -OutFile y.zip", "Writing web request"], 1, []);
        Assert.Equal("Invoke-WebRequest https://x/y.zip -OutFile y.zip", ProgressParser.LastTypedCommand(t));
    }
}
