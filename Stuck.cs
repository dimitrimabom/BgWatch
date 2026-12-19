namespace BgWatch;

/// <summary>
/// Détection d'une tâche « peut-être bloquée » : plus de CPU, plus de disque, et plus aucune nouvelle ligne
/// affichée depuis un moment. Un serveur de développement (qui attend des requêtes) n'est jamais signalé.
/// </summary>
internal static class Stuck
{
    /// <summary>Seuils sous lesquels une commande est considérée comme à l'arrêt.</summary>
    public const double QuietCpuPercent = 0.5;
    public const double QuietIoBytesPerSec = 1024;
    /// <summary>Au-delà, le programme a probablement dormi (veille du PC) : on repart de zéro.</summary>
    public static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(15);

    public static bool IsQuiet(double cpuPercent, double ioBytesPerSec) =>
        cpuPercent < QuietCpuPercent && ioBytesPerSec < QuietIoBytesPerSec;

    /// <summary>Nouvelle valeur de « à l'arrêt depuis » : conservée tant que rien ne bouge, effacée dès qu'il y a de l'activité.</summary>
    public static DateTime? Track(DateTime? since, bool quiet, bool outputChanged, DateTime now, DateTime? lastTick)
    {
        if (!quiet || outputChanged) return null;
        if (lastTick is DateTime t && now - t > MaxGap) return now;
        return since ?? now;
    }
}
