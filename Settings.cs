using System.Text.Json;
using Microsoft.Win32;

namespace BgWatch;

internal sealed class Settings
{
    public bool IncludeNonInteractive { get; set; }
    public bool ShowClaude { get; set; } = true;
    /// <summary>Noter sur ce PC les commandes de Claude annoncées mais non affichées (aucun contenu, rien d'envoyé).</summary>
    public bool MissedLog { get; set; } = true;
    public bool WelcomeShown { get; set; }
    /// <summary>Panneau épinglé (il reste affiché, et se rouvre au démarrage).</summary>
    public bool PanelPinned { get; set; }
    /// <summary>Panneau épinglé : au-dessus de toutes les fenêtres (sinon il peut passer derrière).</summary>
    public bool PinnedOnTop { get; set; } = true;
    public ThemeMode Theme { get; set; } = ThemeMode.Auto;
    /// <summary>Temps pendant lequel une tâche terminée reste affichée en haut du panneau.</summary>
    public int FinishedLingerSeconds { get; set; } = 6;
    /// <summary>Jours d'historique conservés (1 = aujourd'hui seulement).</summary>
    public int HistoryDays { get; set; } = 7;
    /// <summary>Raccourci Ctrl+Alt+B pour ouvrir / fermer le panneau.</summary>
    public bool Hotkey { get; set; } = true;
    /// <summary>Le hook Claude a déjà été proposé une fois (on ne le repropose pas).</summary>
    public bool HookOffered { get; set; }
    /// <summary>Faux (par défaut) : une fenêtre montre les nouveautés et demande. Vrai : installation sans demander.</summary>
    public bool AutoUpdate { get; set; } = false;
    public DateTime? LastUpdateCheck { get; set; }
    /// <summary>Version d'avant la mise à jour automatique (pour afficher « mis à jour en x »).</summary>
    public string? UpdatedFrom { get; set; }
    /// <summary>Dernière alerte « Claude a changé » déjà affichée (version:problème), pour ne pas répéter.</summary>
    public string? CompatWarnedFor { get; set; }
    public bool Notify { get; set; } = true;
    public int NotifyMinSeconds { get; set; } = 30;
    /// <summary>Notifier aussi la fin des commandes lancées par Claude (désactivé : Claude affiche déjà le résultat).</summary>
    public bool NotifyClaude { get; set; }
    /// <summary>Carte du quota Claude dans le panneau (lu dans les journaux de Claude Code).</summary>
    public bool ShowQuota { get; set; } = true;
    /// <summary>Lire le quota exact de Claude auprès d'Anthropic avec le jeton de Claude Code (voir ClaudeOAuthUsage).</summary>
    public bool ClaudeOAuthUsage { get; set; } = true;
    /// <summary>Lire le quota que l'appli de bureau Claude écrit sur ce PC (voir ClaudeDesktopUsage).</summary>
    public bool ClaudeDesktopUsage { get; set; } = true;
    /// <summary>Lire le quota auprès du serveur local d'Antigravity, quand il est ouvert (voir AntigravityLocalQuota).</summary>
    public bool AntigravityLocalUsage { get; set; } = true;
    /// <summary>Alertes : limite atteinte avant la remise à zéro, conversation très lourde.</summary>
    public bool QuotaAlerts { get; set; } = true;
    /// <summary>Conseil « vers qui basculer » sous les quotas du panneau (2.17).</summary>
    public bool QuotaAdvice { get; set; } = true;
    /// <summary>Notifier quand une session Claude attend une autorisation ou une réponse.</summary>
    public bool NotifyClaudeWaiting { get; set; } = true;
    /// <summary>Afficher ce que les agents annoncent par le serveur MCP (2.12).</summary>
    public bool AgentsEnabled { get; set; } = true;
    /// <summary>Signaler les échecs même plus courts que la durée minimale des notifications.</summary>
    public bool NotifyFailuresAlways { get; set; } = true;
    /// <summary>Panneau : tâches rangées par projet (quand au moins deux projets tournent).</summary>
    public bool GroupByProject { get; set; } = true;
    /// <summary>Panneau : CPU, mémoire et programme sous chaque tâche (2.11). Désactivé : le détail reste dans l'infobulle.</summary>
    public bool CardDetails { get; set; }
    /// <summary>Minutes sans activité avant « peut-être bloquée » ; 0 = jamais.</summary>
    public int StuckMinutes { get; set; } = 10;
    /// <summary>Abonnement Claude, pour l'estimation tant qu'aucun relevé réel n'existe.</summary>
    public string QuotaPlan { get; set; } = "Pro";
    /// <summary>Abonnement de chaque agent (clé : identifiant du fournisseur, ex. « claude »).</summary>
    public Dictionary<string, string> QuotaPlans { get; set; } = new();

    /// <summary>Abonnement d'un agent ; pour Claude, QuotaPlan (réglage unique des versions 2.5 à 2.7.1) sert de valeur par défaut.</summary>
    public string PlanFor(string provider, string? fallback = null) =>
        QuotaPlans.TryGetValue(provider, out var p) ? p : provider == "claude" ? QuotaPlan : fallback ?? QuotaPlan;
    public void SetPlan(string provider, string plan) => QuotaPlans[provider] = plan;

    /// <summary>Règles de notification par commande ou par projet (2.9) ; vide = le réglage général décide.</summary>
    public List<NotifyRule> NotifyRules { get; set; } = new();
    /// <summary>Heure du bilan de la journée (0 = jamais) et dernier jour où il a été montré (« 2026-12-19 »).</summary>
    public int DailySummaryHour { get; set; }
    public string? DailySummaryShown { get; set; }
    /// <summary>Appli Android sur le même Wi-Fi (2.10) : désactivée par défaut ; clé et identifiant créés à l'activation.</summary>
    public bool PhoneEnabled { get; set; }
    public string? PhoneKey { get; set; }
    public string? PhoneId { get; set; }
    public int PhonePort { get; set; } = PhoneLink.DefaultPort;
    /// <summary>N'envoyer sur le téléphone que si personne n'a touché le PC depuis 2 minutes.</summary>
    public bool PhoneOnlyAway { get; set; } = true;
    /// <summary>Montre sur le téléphone ce qui tourne en ce moment (2.21) : tâches, réponses attendues, quotas.</summary>
    public bool PhoneMirror { get; set; } = true;
    /// <summary>Ancien nom du réglage (avant 2.15) : lu une fois pour reprendre le choix, jamais réécrit.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? NtfyOnlyAway { get; set; }
    /// <summary>La barre d'état (quota exact en terminal) a déjà été proposée aux utilisateurs du hook.</summary>
    public bool StatusLineOffered { get; set; }
    /// <summary>Format des réglages, pour adapter ceux des versions précédentes.</summary>
    public int SettingsVersion { get; set; }

    const int CurrentSettingsVersion = 2;

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".bgwatch");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public static Settings Load()
    {
        Settings s;
        try
        {
            s = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings()
                : new Settings { SettingsVersion = CurrentSettingsVersion };
        }
        catch (Exception ex) { Log.Error(ex); s = new Settings { SettingsVersion = CurrentSettingsVersion }; }
        // Fichier modifié à la main : valeurs absentes ou hors limites ramenées à un état sûr.
        s.NotifyRules = (s.NotifyRules ?? new()).Where(r => r is { Match.Length: > 0 } && r.Kind is BgWatch.NotifyRules.Command or BgWatch.NotifyRules.Project).ToList();
        if (s.NtfyOnlyAway is bool old) { s.PhoneOnlyAway = old; s.NtfyOnlyAway = null; s.Save(); }
        if (!DaySummary.Hours.Contains(s.DailySummaryHour)) s.DailySummaryHour = 0;

        if (s.SettingsVersion < 2)
        {
            // 1.0.1 (issue #1) : l'ancien seuil de 10 s enregistré par la 1.0.0 passe à 30 s.
            s.NotifyMinSeconds = Math.Max(s.NotifyMinSeconds, 30);
            s.SettingsVersion = CurrentSettingsVersion;
            s.Save();
        }
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Error(ex); }
    }
}

internal static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "BgWatch";

    public static bool IsEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(Name) is string;
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(Name, $"\"{Environment.ProcessPath}\" --autostart");
        else k.DeleteValue(Name, false);
    }
}

internal static class Log
{
    public static void Info(string message) => Write(message);

    public static void Error(Exception ex) => Write(ex.ToString());

    static void Write(string text)
    {
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            File.AppendAllText(Path.Combine(Settings.Dir, "bgwatch.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}\n");
        }
        catch { }
    }
}
