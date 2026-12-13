using System.Text.Json;
using System.Text.Json.Nodes;

namespace BgWatch;

/// <summary>
/// Installe / retire le hook PreToolUse de Claude Code qui envoie à BgWatch la commande et sa description.
/// Mécanisme documenté de Claude Code (code.claude.com/docs/en/hooks) : bien plus stable que la détection des processus.
/// Le hook est asynchrone : il ne ralentit ni ne bloque jamais Claude.
/// </summary>
internal static class ClaudeHooks
{
    const string Marker = @".bgwatch\hooks";

    static string ClaudeDir => Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } d
        ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    public static string SettingsPath => Path.Combine(ClaudeDir, "settings.json");

    // Lit le JSON de l'évènement sur l'entrée standard et le dépose dans un fichier que BgWatch lit puis supprime.
    const string HookCommand =
        "$d = Join-Path $env:USERPROFILE '" + Marker + "'; " +
        "New-Item -ItemType Directory -Force -Path $d | Out-Null; " +
        "[Console]::In.ReadToEnd() | Set-Content -Encoding UTF8 -Path (Join-Path $d ((Get-Date).Ticks.ToString() + '-' + $PID + '.json'))";

    public static bool IsInstalled()
    {
        try
        {
            var root = Load();
            return root?["hooks"]?["PreToolUse"] is JsonArray arr && arr.Any(IsOurs);
        }
        catch { return false; }
    }

    public static void Install()
    {
        var root = Load() ?? new JsonObject();
        Backup();
        if (root["hooks"] is not JsonObject hooks) root["hooks"] = hooks = new JsonObject();
        if (hooks["PreToolUse"] is not JsonArray pre) hooks["PreToolUse"] = pre = new JsonArray();
        foreach (var n in pre.Where(IsOurs).ToList()) pre.Remove(n);
        pre.Add(new JsonObject
        {
            ["matcher"] = "Bash|PowerShell",
            ["hooks"] = new JsonArray(new JsonObject
            {
                ["type"] = "command",
                ["shell"] = "powershell",
                ["command"] = HookCommand,
                ["async"] = true,
                ["timeout"] = 15,
            }),
        });
        Save(root);
    }

    public static void Uninstall()
    {
        var root = Load();
        if (root?["hooks"] is not JsonObject hooks || hooks["PreToolUse"] is not JsonArray pre) return;
        Backup();
        foreach (var n in pre.Where(IsOurs).ToList()) pre.Remove(n);
        if (pre.Count == 0) hooks.Remove("PreToolUse");
        if (hooks.Count == 0) root.Remove("hooks");
        Save(root);
    }

    static bool IsOurs(JsonNode? entry) =>
        entry?["hooks"] is JsonArray hs && hs.Any(h => h?["command"]?.GetValue<string>()?.Contains(Marker) == true);

    /// <summary>null si le fichier n'existe pas ; exception si ce n'est pas du JSON valide (on n'écrase jamais un fichier illisible).</summary>
    static JsonObject? Load()
    {
        if (!File.Exists(SettingsPath)) return null;
        var text = File.ReadAllText(SettingsPath);
        if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
        return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
               ?? throw new InvalidDataException("settings.json");
    }

    static void Save(JsonObject root)
    {
        Directory.CreateDirectory(ClaudeDir);
        var tmp = SettingsPath + ".bgwatch-tmp";
        File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, SettingsPath, overwrite: true);
    }

    static void Backup()
    {
        if (File.Exists(SettingsPath)) File.Copy(SettingsPath, SettingsPath + ".bgwatch-backup", overwrite: true);
    }
}
