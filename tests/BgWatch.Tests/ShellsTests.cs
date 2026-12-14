using BgWatch;
using Xunit;

namespace BgWatch.Tests;

public class ShellsTests
{
    [Theory]
    [InlineData("pwsh.exe", "pwsh.exe", true)]
    [InlineData("pwsh.exe", "pwsh.exe -NoLogo", true)]
    [InlineData("pwsh.exe", "pwsh.exe -NoExit -Command \". shellIntegration.ps1\"", true)]
    [InlineData("powershell.exe", "powershell.exe -NoProfile -Command Get-Date", false)]
    [InlineData("powershell.exe", "powershell.exe -NoProfile -NonInteractive -EncodedCommand ZQBjAGgAbwA=", false)]
    [InlineData("powershell.exe", "powershell.exe script.ps1", false)]
    [InlineData("cmd.exe", "C:\\WINDOWS\\system32\\cmd.exe", true)]
    [InlineData("cmd.exe", "cmd.exe /k vcvars64.bat", true)]
    [InlineData("cmd.exe", "cmd.exe /d /s /c \"npm run build\"", false)]
    [InlineData("bash.exe", "bash.exe --login -i", true)]
    [InlineData("bash.exe", "bash.exe -c \"sleep 5\"", false)]
    [InlineData("bash.exe", "bash.exe -lc \"make\"", false)]
    [InlineData("bash.exe", "bash.exe build.sh", false)]
    public void Interactive_detection(string exe, string cmd, bool interactive) =>
        Assert.Equal(interactive, Shells.IsInteractive(exe, cmd));

    [Theory]
    [InlineData("node.exe", "\"C:\\Program Files\\nodejs\\node.exe\" \"C:\\Program Files\\nodejs\\node_modules\\npm\\bin\\npm-cli.js\" install", "npm install")]
    [InlineData("python.exe", "python.exe -m pip install requests", "pip install requests")]
    [InlineData("python.exe", "python -c \"import time; time.sleep(1)\"", "python -c")]
    [InlineData("cmd.exe", "C:\\WINDOWS\\system32\\cmd.exe /c \"\"C:\\flutter\\bin\\flutter.bat\" build apk --debug\"", "flutter build apk --debug")]
    [InlineData("git.exe", "\"C:\\Program Files\\Git\\cmd\\git.exe\" clone https://github.com/a/b", "git clone https://github.com/a/b")]
    public void Titles(string exe, string cmd, string expectedStart) =>
        Assert.StartsWith(expectedStart, Shells.Title(exe, cmd));

    [Theory]
    [InlineData("powershell.exe -NoProfile -Command \"$__claudeCodeScript = $env:X\"", true)]
    [InlineData("bash.exe -c \"... eval \\\"$__claude_line\\\"\"", true)]
    [InlineData("pwsh.exe -NoLogo", false)]
    public void Claude_launcher_detection(string cmd, bool expected) =>
        Assert.Equal(expected, Shells.IsClaudeLauncher(cmd));
}

public class BrowserHelperTests
{
    [Theory]
    [InlineData("\"C:\\Program Files (x86)\\Internet Download Manager\\IDMMsgHost.exe\" chrome-extension://llbjbkhnmlidjebalopleeepgdfgcpec/ --parent-window=0", null, true)]
    [InlineData("C:\\WINDOWS\\system32\\cmd.exe /d /s /c \"\"C:\\x\\host.exe\" chrome-extension://abc/\"", null, true)]
    [InlineData("C:\\WINDOWS\\system32\\cmd.exe /d /s /c \"\"C:\\x\\host.bat\" C:\\x\\manifest.json {id}\"", "firefox.exe", true)]
    [InlineData("C:\\WINDOWS\\system32\\cmd.exe /c npm run build", "explorer.exe", false)]
    [InlineData("python download.py https://example.com/file.zip", null, false)]
    public void Browser_extension_hosts_are_recognized(string cmd, string? parent, bool expected) =>
        Assert.Equal(expected, Shells.IsBrowserHelper(cmd, parent));
}

public class TooltipTests
{
    [Fact]
    public void Long_commands_are_shortened_in_the_tooltip()
    {
        string script = string.Join("\n", Enumerable.Range(1, 80).Select(i => $"ligne {i} " + new string('x', 200)));
        string tip = JobListControl.TipText(script);
        var lines = tip.Split('\n');
        Assert.Equal(4, lines.Length);                      // 3 lignes + le renvoi au clic droit
        Assert.All(lines.Take(3), l => Assert.True(l.Length <= 62));
    }

    [Fact]
    public void Short_commands_are_shown_whole() =>
        Assert.Equal("npm run build", JobListControl.TipText("npm run build"));
}

public class TooltipWrapTests
{
    [Fact]
    public void One_long_line_is_wrapped_between_words()
    {
        string tip = JobListControl.TipText("powershell -NoProfile -ExecutionPolicy Bypass -File .\\release.ps1 -Version 1.3.0 -Publish");
        var lines = tip.Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.All(lines, l => Assert.True(l.Length <= 60));
        Assert.False(lines[0].EndsWith('-'));               // pas de mot coupé en deux
    }
}

public class UpdaterAssetTests
{
    [Fact]
    public void Each_windows_gets_its_own_installer()
    {
        Assert.Equal("BgWatch-Setup-2.1.0.exe", Updater.SetupName("2.1.0", is64BitWindows: true));
        Assert.Equal("BgWatch-x86-Setup-2.1.0.exe", Updater.SetupName("2.1.0", is64BitWindows: false));
        // Les versions <= 2.0.0 prennent tout fichier « BgWatch-Setup-*.exe » : le 32 bits ne doit pas commencer ainsi.
        Assert.False(Updater.SetupName("2.1.0", false).StartsWith("BgWatch-Setup-"));
    }
}
