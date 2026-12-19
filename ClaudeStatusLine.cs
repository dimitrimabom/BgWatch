using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BgWatch;

/// <summary>
/// Quota exact de Claude Code, par sa barre d'état (code.claude.com/docs/en/statusline) : à chaque rafraîchissement,
/// Claude Code passe à la commande un JSON qui contient <c>rate_limits</c> (5 h et 7 jours, % utilisé et remise à zéro).
/// BgWatch s'y branche (<c>BgWatch.exe --statusline</c>), dépose le relevé dans <c>~/.bgwatch</c> et affiche une ligne courte.
/// Seulement en terminal et dans les éditeurs : l'application de bureau Claude ne lance pas la barre d'état.
/// Une barre d'état déjà configurée par l'utilisateur n'est jamais remplacée.
/// </summary>
internal static class ClaudeStatusLine
{
    internal const string Arg = "--statusline";

    static string Command => "\"" + Application.ExecutablePath.Replace('\\', '/') + "\" " + Arg;

    static bool IsOurs(JsonNode? n) => n?["command"]?.GetValue<string>() is string c && c.Contains(Arg) && c.Contains("BgWatch", StringComparison.OrdinalIgnoreCase);

    public static bool IsInstalled()
    {
        try { return IsOurs(ClaudeHooks.Load()?["statusLine"]); }
        catch { return false; }
    }

    /// <summary>L'utilisateur a déjà sa propre barre d'état : on n'y touche pas.</summary>
    public static bool HasOther()
    {
        try { return ClaudeHooks.Load()?["statusLine"] is JsonNode n && !IsOurs(n); }
        catch { return false; }
    }

    /// <summary>Installe la barre d'état ; faux si une autre est déjà configurée.</summary>
    public static bool Install()
    {
        var root = ClaudeHooks.Load() ?? new JsonObject();
        if (root["statusLine"] is JsonNode n && !IsOurs(n)) return false;
        ClaudeHooks.Backup();
        root["statusLine"] = new JsonObject { ["type"] = "command", ["command"] = Command, ["padding"] = 0 };
        ClaudeHooks.Save(root);
        return true;
    }

    /// <summary>BgWatch a changé de dossier (réinstallation) : on corrige le chemin.</summary>
    public static void UpgradeIfMoved()
    {
        try
        {
            var root = ClaudeHooks.Load();
            if (root?["statusLine"] is JsonNode n && IsOurs(n) && n["command"]!.GetValue<string>() != Command) Install();
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    public static void Uninstall()
    {
        var root = ClaudeHooks.Load();
        if (root == null || !IsOurs(root["statusLine"])) return;
        ClaudeHooks.Backup();
        root.Remove("statusLine");
        ClaudeHooks.Save(root);
    }

    /// <summary>Appelé par Claude Code : lit le JSON sur l'entrée standard, dépose le relevé, écrit la ligne d'état.</summary>
    public static void Run()
    {
        string line = "";
        try
        {
            using var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            var snap = Parse(stdin.ReadToEnd(), DateTime.UtcNow);
            if (snap != null)
            {
                Directory.CreateDirectory(Settings.Dir);
                var tmp = QuotaSnapshots.InboxPath + "." + Environment.ProcessId + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snap));
                File.Move(tmp, QuotaSnapshots.InboxPath, overwrite: true);
                line = Line(snap);
            }
        }
        catch (Exception ex) { Log.Error(ex); }
        try
        {
            using var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
            stdout.Write(line);
        }
        catch { /* pas de sortie : Claude Code affichera une ligne vide */ }
    }

    /// <summary>Relevé tiré du JSON de la barre d'état ; null s'il n'y a pas de limites (clé API, première réponse pas encore reçue…).</summary>
    internal static QuotaSnapshot? Parse(string json, DateTime nowUtc)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("rate_limits", out var rl) || rl.ValueKind != JsonValueKind.Object) return null;
        var windows = new List<QuotaReading>();
        foreach (var kind in new[] { QuotaKind.FiveHour, QuotaKind.SevenDay })
        {
            if (!rl.TryGetProperty(QuotaEstimator.Key(kind), out var w) || w.ValueKind != JsonValueKind.Object) continue;
            if (!w.TryGetProperty("used_percentage", out var p) || !p.TryGetDouble(out double pct)) continue;
            windows.Add(new QuotaReading(QuotaEstimator.Key(kind), pct, w.TryGetProperty("resets_at", out var r) ? Time(r) : null));
        }
        return windows.Count == 0 ? null : new QuotaSnapshot("claude", nowUtc, null, "statusline", windows.ToArray());
    }

    /// <summary>Date de remise à zéro : secondes Unix ou date ISO, selon la version de Claude Code.</summary>
    static DateTime? Time(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out double s))
            return DateTime.UnixEpoch.AddSeconds(s > 1e11 ? s / 1000 : s);
        if (e.ValueKind == JsonValueKind.String && DateTime.TryParse(e.GetString(), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t))
            return t;
        return null;
    }

    static string Line(QuotaSnapshot s) => string.Join(" · ", s.Windows.Select(w =>
        (w.Kind == "five_hour" ? "5 h " : L.T("semaine ", "week ")) + Fmt.Percent(w.Percent)));
}
