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
    // [Console]::InputEncoding : sans lui, PowerShell 5.1 lit l'entrée en page de code OEM et abîme les accents.
    // Get-Process : si BgWatch ne tourne pas, on n'écrit rien (les fichiers s'accumuleraient).
    internal const string HookCommand =
        "if (-not (Get-Process BgWatch -ErrorAction SilentlyContinue)) { exit 0 }; " +
        "[Console]::InputEncoding = [Text.Encoding]::UTF8; " +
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

    /// <summary>Hook installé par une version précédente (commande différente) : on le remplace par l'actuel.</summary>
    public static bool UpgradeIfOutdated()
    {
        try
        {
            var root = Load();
            if (root?["hooks"]?["PreToolUse"] is not JsonArray arr) return false;
            var ours = arr.Where(IsOurs).ToList();
            if (ours.Count == 0) return false;
            bool current = ours.Count == 1 && ours[0]?["hooks"] is JsonArray hs
                           && hs.Any(h => h?["command"]?.GetValue<string>() == HookCommand)
                           && root?["hooks"]?["Notification"] is JsonArray notif && notif.Count(IsOurs) == 1
                           && notif.First(IsOurs)?["matcher"]?.GetValue<string>() == NotificationMatcher;
            if (current) return false;
            Install();
            return true;
        }
        catch (Exception ex) { Log.Error(ex); return false; }
    }

    /// <summary>Claude Code est-il installé sur ce PC (dossier de réglages présent) ?</summary>
    public static bool ClaudePresent => Directory.Exists(ClaudeDir);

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
        // Claude attend l'utilisateur (autorisation, question) : BgWatch le signale.
        if (hooks["Notification"] is not JsonArray notif) hooks["Notification"] = notif = new JsonArray();
        foreach (var n in notif.Where(IsOurs).ToList()) notif.Remove(n);
        notif.Add(new JsonObject
        {
            ["matcher"] = NotificationMatcher,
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

    /// <summary>Types de notification de Claude Code qui veulent dire « Claude attend votre réponse ».</summary>
    internal const string NotificationMatcher = "permission_prompt|elicitation_dialog|elicitation_url_dialog|agent_needs_input";

    public static void Uninstall()
    {
        var root = Load();
        if (root?["hooks"] is not JsonObject hooks || hooks["PreToolUse"] is not JsonArray pre) return;
        Backup();
        foreach (var n in pre.Where(IsOurs).ToList()) pre.Remove(n);
        if (pre.Count == 0) hooks.Remove("PreToolUse");
        if (hooks["Notification"] is JsonArray notif)
        {
            foreach (var n in notif.Where(IsOurs).ToList()) notif.Remove(n);
            if (notif.Count == 0) hooks.Remove("Notification");
        }
        if (hooks.Count == 0) root.Remove("hooks");
        Save(root);
    }

    static bool IsOurs(JsonNode? entry) =>
        entry?["hooks"] is JsonArray hs && hs.Any(h => h?["command"]?.GetValue<string>()?.Contains(Marker) == true);

    /// <summary>null si le fichier n'existe pas ; exception si ce n'est pas du JSON valide (on n'écrase jamais un fichier illisible).</summary>
    internal static JsonObject? Load()
    {
        if (!File.Exists(SettingsPath)) return null;
        var text = File.ReadAllText(SettingsPath);
        if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
        return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
               ?? throw new InvalidDataException("settings.json");
    }

    internal static void Save(JsonObject root)
    {
        Directory.CreateDirectory(ClaudeDir);
        var tmp = SettingsPath + ".bgwatch-tmp";
        File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, SettingsPath, overwrite: true);
    }

    internal static void Backup()
    {
        if (File.Exists(SettingsPath)) File.Copy(SettingsPath, SettingsPath + ".bgwatch-backup", overwrite: true);
    }
}
