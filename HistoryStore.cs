using System.Text.Json;

namespace BgWatch;

/// <summary>
/// Historique des tâches terminées, conservé d'un démarrage à l'autre (%USERPROFILE%\.bgwatch\history.json).
/// Limité au nombre de jours choisi dans les réglages et à 500 tâches.
/// </summary>
internal static class HistoryStore
{
    const int MaxEntries = 500;
    /// <summary>Dossier de l'historique (réglable par les tests, pour ne jamais toucher au vrai).</summary>
    internal static string Dir { get; set; } = Settings.Dir;
    static string FilePath => Path.Combine(Dir, "history.json");

    public static List<JobSnapshot> Load(int days)
    {
        try
        {
            if (!File.Exists(FilePath)) return new();
            var list = JsonSerializer.Deserialize<List<JobSnapshot>>(File.ReadAllText(FilePath)) ?? new();
            var clean = list.Select(Secrets.Redact).ToList();
            // Des secrets enregistrés par une version précédente : le fichier est réécrit sans eux.
            if (JsonSerializer.Serialize(clean) != JsonSerializer.Serialize(list)) Save(clean);
            return Trim(clean, days);
        }
        catch (Exception ex) { Log.Error(ex); return new(); }
    }

    public static void Save(IEnumerable<JobSnapshot> items)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            // On n'enregistre que l'utile : pas la progression ni les mesures du moment (les bilans de 2.11, eux, restent).
            var slim = items.Take(MaxEntries).Select(j => j with { Progress = null, CpuPercent = 0, MemoryBytes = 0, IoBytesPerSec = 0, IdleSince = null }).ToList();
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(slim));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    public static void Clear()
    {
        try { File.Delete(FilePath); } catch (Exception ex) { Log.Error(ex); }
    }

    /// <summary>Garde les tâches terminées depuis le début du jour J-(days-1) ; days = 1 : aujourd'hui seulement.</summary>
    public static List<JobSnapshot> Trim(List<JobSnapshot> list, int days)
    {
        var since = DateTime.Today.AddDays(-(Math.Max(1, days) - 1));
        return list.Where(j => (j.EndedAt ?? j.StartedAt) >= since)
                   .OrderByDescending(j => j.EndedAt ?? j.StartedAt)
                   .Take(MaxEntries).ToList();
    }
}
