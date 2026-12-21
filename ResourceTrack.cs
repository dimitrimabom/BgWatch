namespace BgWatch;

/// <summary>
/// Ce qu'une tâche a consommé depuis son départ (2.11) : pic de mémoire, CPU moyen, volume lu et écrit.
/// Tout vient de mesures déjà faites chaque seconde : rien de plus à lire sur le PC.
/// </summary>
internal sealed class ResourceTrack
{
    /// <summary>Un trou de plus de 5 s (veille du PC) ne compte pas comme du temps d'activité.</summary>
    const double MaxGapSeconds = 5;

    double _cpuSum;
    int _samples;

    public long PeakMemory { get; private set; }
    public double IoTotalBytes { get; private set; }
    public double AverageCpu => _samples == 0 ? 0 : _cpuSum / _samples;
    public int Samples => _samples;

    /// <param name="cpuPercent">CPU de la tâche (0-100).</param>
    /// <param name="memoryBytes">Mémoire occupée.</param>
    /// <param name="ioBytesPerSec">Débit de lecture et d'écriture.</param>
    /// <param name="seconds">Temps écoulé depuis la mesure précédente.</param>
    public void Add(double cpuPercent, long memoryBytes, double ioBytesPerSec, double seconds)
    {
        _samples++;
        _cpuSum += Math.Clamp(cpuPercent, 0, 100);
        if (memoryBytes > PeakMemory) PeakMemory = memoryBytes;
        if (ioBytesPerSec > 0 && seconds > 0) IoTotalBytes += ioBytesPerSec * Math.Min(seconds, MaxGapSeconds);
    }

    /// <summary>
    /// Texte de l'infobulle d'une tâche : le présent et le bilan depuis le départ (tâche en cours), le bilan seul (tâche finie).
    /// Vide tant qu'on n'a rien mesuré.
    /// </summary>
    internal static string Tip(JobSnapshot j)
    {
        if (j.PeakMemoryBytes <= 0) return "";
        bool live = j.EndedAt == null;
        string pct(double v) => Math.Round(v).ToString(L.Culture) + (L.Fr ? " %" : "%");
        var lines = new List<string> { L.T("Ressources depuis le départ", "Resources since the start") };
        lines.Add("CPU  " + (live ? pct(j.CpuPercent) + L.T(" maintenant · ", " now · ") : "") + L.T("moyenne ", "average ") + pct(j.AvgCpuPercent));
        lines.Add("RAM  " + (live ? Fmt.Bytes(j.MemoryBytes) + L.T(" maintenant · ", " now · ") : "") + L.T("pic ", "peak ") + Fmt.Bytes(j.PeakMemoryBytes));
        if (j.IoTotalBytes >= 1024 * 1024)
            lines.Add(L.T("E/S  ", "I/O  ") + Fmt.Bytes(j.IoTotalBytes) + L.T(" lus et écrits", " read and written"));
        return string.Join("\n", lines);
    }
}
