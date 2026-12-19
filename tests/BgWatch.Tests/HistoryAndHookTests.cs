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
    public void Status_line_is_installed_only_when_none_exists()
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, """{ "model": "opus" }""");
        Assert.True(ClaudeStatusLine.Install());
        Assert.True(ClaudeStatusLine.IsInstalled());
        Assert.Contains("--statusline", File.ReadAllText(path));
        Assert.Contains("opus", File.ReadAllText(path));
        ClaudeStatusLine.Uninstall();
        Assert.False(ClaudeStatusLine.IsInstalled());
        Assert.DoesNotContain("statusLine", File.ReadAllText(path));

        File.WriteAllText(path, """{ "statusLine": { "type": "command", "command": "~/.claude/mine.sh" } }""");
        Assert.True(ClaudeStatusLine.HasOther());
        Assert.False(ClaudeStatusLine.Install());
        ClaudeStatusLine.Uninstall();
        Assert.Contains("mine.sh", File.ReadAllText(path));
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
        var notif = JsonNode.Parse(File.ReadAllText(path))!["hooks"]!["Notification"]!.AsArray();
        Assert.Single(notif);
        Assert.Equal(ClaudeHooks.NotificationMatcher, notif[0]!["matcher"]!.GetValue<string>());

        ClaudeHooks.Uninstall();
        Assert.False(ClaudeHooks.IsInstalled());
        var after = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Single(after["hooks"]!["PreToolUse"]!.AsArray());
        Assert.Null(after["hooks"]!["Notification"]);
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

public class OrphanMatchingTests
{
    [Theory]
    [InlineData("sleep 40; echo fini", "sleep")]
    [InlineData("python -u \"C:/x/fake_download.py\"", "python")]
    [InlineData("cd /c/x && npm run build", "npm")]
    [InlineData("flutter build apk | tee log.txt", "tee")]
    [InlineData("/c/tools/gradlew.bat assembleDebug", "gradlew")]
    public void Command_words_find_the_launched_program(string command, string exe) =>
        Assert.Contains(exe, Scanner.CommandWords(command), StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Project_name_comes_from_cwd() =>
        Assert.Equal("bgwatch", new HookInbox.Event(DateTime.UtcNow, "x", null, @"C:\Users\me\Dev\bgwatch\").Project);
}

[Collection("claude-config-dir")]
public class ClaudeHookUpgradeTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "bgwatch-tests-" + Guid.NewGuid().ToString("N"));
    readonly string? _old = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");

    public ClaudeHookUpgradeTests()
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
    public void Old_hook_is_replaced_by_current_one_and_others_are_kept()
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, """
        { "hooks": { "PreToolUse": [
          { "matcher": "Edit", "hooks": [ { "type": "command", "command": "lint.sh" } ] },
          { "matcher": "Bash|PowerShell", "hooks": [ { "type": "command", "command": "$d = Join-Path $env:USERPROFILE '.bgwatch\\hooks'; old" } ] }
        ] } }
        """);
        Assert.True(ClaudeHooks.UpgradeIfOutdated());
        Assert.False(ClaudeHooks.UpgradeIfOutdated()); // déjà à jour : on ne retouche pas le fichier
        var pre = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!["hooks"]!["PreToolUse"]!.AsArray();
        Assert.Equal(2, pre.Count);
        Assert.Equal("lint.sh", pre[0]!["hooks"]![0]!["command"]!.GetValue<string>());
        string cmd = pre[1]!["hooks"]![0]!["command"]!.GetValue<string>();
        Assert.Equal(ClaudeHooks.HookCommand, cmd);
        Assert.Contains("InputEncoding", cmd);
        Assert.Contains("Get-Process BgWatch", cmd);
    }

    [Fact]
    public void No_hook_means_nothing_to_upgrade()
    {
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """{ "model": "opus" }""");
        Assert.False(ClaudeHooks.UpgradeIfOutdated());
    }
}

public class HookMatchingTests
{
    [Fact]
    public void Description_is_never_given_to_the_wrong_program()
    {
        var inbox = new HookInbox();
        var now = DateTime.UtcNow;
        // Deux commandes lancées à la même seconde.
        var f = typeof(HookInbox).GetField("_events", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var events = (List<HookInbox.Event>)f.GetValue(inbox)!;
        events.Add(new HookInbox.Event(now, "Start-Sleep 18; Get-Content x", "Lire le résultat"));
        events.Add(new HookInbox.Event(now.AddMilliseconds(300), "python -u train.py", "Entraîner le modèle"));

        long t = now.AddMilliseconds(400).ToFileTimeUtc();
        Assert.Null(inbox.Match("a", t, "BgWatch.exe"));                               // aucune ne cite BgWatch
        Assert.Equal("Entraîner le modèle", inbox.Match("b", t, "python.exe")?.Description);
        Assert.Equal("Lire le résultat", inbox.Match("c", t)?.Description);           // commande interne : par l'heure
    }
}

public class DurationKeyNumberTests
{
    [Fact]
    public void Numbers_that_change_the_duration_are_kept() =>
        Assert.NotEqual(DurationHistory.KeyFor("sleep 120"), DurationHistory.KeyFor("sleep 30"));
}

/// <summary>Cas réels : commandes de Claude vues par BgWatch sous Git Bash, détachées de Claude.</summary>
public class DetachedDescriptionTests
{
    const string Dir = @"C:\Users\me\Dev\portfolio";
    static readonly DateTime T0 = DateTime.UtcNow.AddMinutes(-5);

    static HookInbox With(string command, string? description = "Compiler le portfolio", string cwd = Dir)
    {
        var inbox = new HookInbox();
        inbox.Add(new HookInbox.Event(T0, command, description, cwd));
        return inbox;
    }

    [Theory]
    [InlineData("npm run build", @"bash ""/c/Program Files/nodejs/npm"" run build")]
    [InlineData("npm ci && npm run build 2>&1 | tail -5", @"bash ""/c/Program Files/nodejs/npm"" ci")]
    [InlineData("npm run lint; npm run build", @"bash ""/c/Program Files/nodejs/npm"" run build")]
    [InlineData("next build", "next build")]
    public void Finds_the_name_Claude_gave(string claude, string seen) =>
        Assert.Equal("Compiler le portfolio", With(claude).Describe(seen, Dir, T0.AddSeconds(20))?.Description);

    [Fact]
    public void Project_can_be_named_in_the_command() =>
        Assert.NotNull(With("cd portfolio && npm ci", cwd: @"C:\Users\me\Dev").Describe("npm ci", Dir, T0.AddSeconds(2)));

    [Fact]
    public void One_command_can_name_several_processes()
    {
        var inbox = With("npm run build");
        Assert.NotNull(inbox.Describe("npm run build", Dir, T0.AddSeconds(1)));
        Assert.NotNull(inbox.Describe("npm run build", Dir, T0.AddSeconds(2)));
    }

    [Theory]
    [InlineData("npm run build", "npm run lint", Dir, 10)]
    [InlineData("npm run build:docs", "npm run build", Dir, 10)]
    [InlineData("npm run build", "npm run build", @"C:\Users\me\Dev\autre", 10)]
    [InlineData("npm run build", "npm run build", Dir, 1200)]
    [InlineData("npm run build", "npm run build", Dir, -60)]
    [InlineData("node server.js", "node", Dir, 10)]
    public void Never_guesses(string claude, string seen, string cwd, int seconds) =>
        Assert.Null(With(claude).Describe(seen, cwd, T0.AddSeconds(seconds)));

    [Fact]
    public void No_description_no_name() =>
        Assert.Null(With("npm ci", description: null).Describe("npm ci", Dir, T0.AddSeconds(3)));
}
