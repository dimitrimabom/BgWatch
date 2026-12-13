using System.Text.Json.Nodes;
using BgWatch;
using Xunit;

namespace BgWatch.Tests;

public class DurationKeyTests
{
    [Theory]
    [InlineData("flutter build apk --debug --target-platform android-arm64", "flutter build apk")]
    [InlineData("npm install", "npm install")]
    [InlineData("npm run build", "npm run build")]
    [InlineData("git clone https://github.com/a/b", "git clone")]
    [InlineData("pip install requests", "pip install requests")]
    [InlineData("dotnet publish -c Release -o C:\\out", "dotnet publish")]
    [InlineData("C:\\tools\\gradlew.bat assembleDebug", "gradlew assembledebug")]
    public void Keys_keep_only_command_words(string title, string expected) =>
        Assert.Equal(expected, DurationHistory.KeyFor(title));

    [Theory]
    [InlineData("python -c \"import time\"")]   // trop vague : n'importe quel script
    [InlineData("node")]
    [InlineData("")]
    [InlineData(null)]
    public void Vague_commands_have_no_key(string? title) =>
        Assert.Null(DurationHistory.KeyFor(title));

    [Fact]
    public void Keys_never_contain_secrets_or_paths()
    {
        var key = DurationHistory.KeyFor("curl -H token=abc123 https://api.example.com/x");
        Assert.Equal("curl", key);
    }
}

/// <summary>Installation du hook dans un dossier Claude temporaire (jamais les vrais réglages).</summary>
[Collection("claude-config-dir")]
public class ClaudeHooksTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "bgwatch-tests-" + Guid.NewGuid().ToString("N"));
    readonly string? _old = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");

    public ClaudeHooksTests()
    {
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", _dir);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", _old);
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Install_keeps_existing_settings_and_uninstall_restores_them()
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, """
        {
          // commentaire de l'utilisateur
          "model": "opus",
          "hooks": { "PreToolUse": [ { "matcher": "Edit", "hooks": [ { "type": "command", "command": "lint.sh" } ] } ] },
        }
        """);

        Assert.False(ClaudeHooks.IsInstalled());
        ClaudeHooks.Install();
        Assert.True(ClaudeHooks.IsInstalled());
        Assert.True(File.Exists(path + ".bgwatch-backup"));

        var root = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("opus", root["model"]!.GetValue<string>());
        var pre = root["hooks"]!["PreToolUse"]!.AsArray();
        Assert.Equal(2, pre.Count); // le hook existant de l'utilisateur est conservé
        var ours = pre[1]!["hooks"]![0]!;
        Assert.True(ours["async"]!.GetValue<bool>());
        Assert.Equal("powershell", ours["shell"]!.GetValue<string>());
        Assert.Equal("Bash|PowerShell", pre[1]!["matcher"]!.GetValue<string>());

        ClaudeHooks.Install(); // deux fois : pas de doublon
        Assert.Equal(2, JsonNode.Parse(File.ReadAllText(path))!["hooks"]!["PreToolUse"]!.AsArray().Count);

        ClaudeHooks.Uninstall();
        Assert.False(ClaudeHooks.IsInstalled());
        var after = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Single(after["hooks"]!["PreToolUse"]!.AsArray());
        Assert.Equal("lint.sh", after["hooks"]!["PreToolUse"]![0]!["hooks"]![0]!["command"]!.GetValue<string>());
    }

    [Fact]
    public void Install_creates_settings_when_missing_and_uninstall_cleans_up()
    {
        ClaudeHooks.Install();
        Assert.True(ClaudeHooks.IsInstalled());
        ClaudeHooks.Uninstall();
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(_dir, "settings.json")))!.AsObject();
        Assert.False(root.ContainsKey("hooks"));
    }

    [Fact]
    public void Invalid_settings_are_never_overwritten()
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, "{ ceci n'est pas du json");
        Assert.ThrowsAny<Exception>(() => ClaudeHooks.Install());
        Assert.Equal("{ ceci n'est pas du json", File.ReadAllText(path));
    }
}
