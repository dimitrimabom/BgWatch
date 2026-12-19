namespace BgWatch;

/// <summary>Ce qu'une règle demande : toujours prévenir, jamais, ou seulement si la tâche a duré assez longtemps.</summary>
public enum NotifyMode { Always, Never, Long }

/// <summary>
/// Règle de notification pour une commande (« flutter build apk ») ou un projet (nom du dossier).
/// <paramref name="Kind"/> : <see cref="NotifyRules.Command"/> ou <see cref="NotifyRules.Project"/>.
/// <paramref name="Minutes"/> : durée minimale pour <see cref="NotifyMode.Long"/>.
/// </summary>
public sealed record NotifyRule(string Kind, string Match, NotifyMode Mode, int Minutes = 5);

/// <summary>
/// Choix de la règle qui s'applique à une tâche : celle de sa commande d'abord, puis celle de son projet ;
/// sans règle, le réglage général décide. Logique pure, testée à part.
/// </summary>
internal static class NotifyRules
{
    public const string Command = "command", Project = "project";

    /// <summary>Clé de commande d'une tâche (la même que pour l'historique des durées), null si trop vague.</summary>
    public static string? CommandKey(JobSnapshot j) => string.IsNullOrWhiteSpace(j.HistoryKey) ? null : j.HistoryKey.Trim().ToLowerInvariant();

    /// <summary>Nom du projet d'une tâche (son dossier), null si inconnu.</summary>
    public static string? ProjectKey(JobSnapshot j) => j.ProjectName;

    public static string? KeyFor(string kind, JobSnapshot j) => kind == Command ? CommandKey(j) : ProjectKey(j);

    public static NotifyRule? Get(IReadOnlyList<NotifyRule> rules, string kind, string? match) =>
        match == null ? null : rules.FirstOrDefault(r => r.Kind == kind && string.Equals(r.Match, match, StringComparison.OrdinalIgnoreCase));

    /// <summary>La règle qui s'applique : commande avant projet ; null = réglage général.</summary>
    public static NotifyRule? Find(IReadOnlyList<NotifyRule> rules, JobSnapshot j) =>
        Get(rules, Command, CommandKey(j)) ?? Get(rules, Project, ProjectKey(j));

    /// <summary>
    /// Décision d'une règle pour une tâche terminée ; null = pas de règle. Avec « seulement si long », un vrai échec
    /// est quand même signalé si <paramref name="failuresAlways"/> : c'est quand ça casse vite qu'on le rate.
    /// </summary>
    public static bool? Decide(IReadOnlyList<NotifyRule> rules, JobSnapshot j, bool failuresAlways) =>
        Find(rules, j) switch
        {
            null => null,
            { Mode: NotifyMode.Always } => true,
            { Mode: NotifyMode.Never } => false,
            var r => j.Duration.TotalMinutes >= r.Minutes || (failuresAlways && Fmt.IsRealFailure(j)),
        };

    /// <summary>Ajoute, remplace ou (mode null) retire la règle d'une commande ou d'un projet.</summary>
    public static List<NotifyRule> Set(IReadOnlyList<NotifyRule> rules, string kind, string match, NotifyMode? mode, int minutes = 5)
    {
        var list = rules.Where(r => !(r.Kind == kind && string.Equals(r.Match, match, StringComparison.OrdinalIgnoreCase))).ToList();
        if (mode is NotifyMode m) list.Add(new NotifyRule(kind, match, m, minutes));
        // Commandes d'abord, puis projets, par ordre alphabétique : l'ordre affiché dans les réglages.
        return list.OrderBy(r => r.Kind == Command ? 0 : 1).ThenBy(r => r.Match, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
