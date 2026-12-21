using System.Text.Json;

namespace BgWatch;

/// <summary>
/// Consommation par jour de chaque agent (coût équivalent au tarif API), gardée sur ce PC bien au-delà des 8 jours que
/// BgWatch relit dans les journaux : <c>%USERPROFILE%\.bgwatch\usage-history.json</c>. Seuls des totaux par jour
/// (jamais le texte, le dossier ni le modèle) ; 13 mois au plus.
/// </summary>
internal static class UsageHistory
{
    public const int KeepDays = 400;
    static readonly object Gate = new();
    /// <summary>Dossier du fichier (réglable par les tests, pour ne jamais toucher au vrai).</summary>
    internal static string Dir { get; set; } = Settings.Dir;
    static string FilePath => Path.Combine(Dir, "usage-history.json");

    /// <summary>agent → (jour « yyyy-MM-dd » en heure locale → coût).</summary>
    static Dictionary<string, SortedDictionary<string, double>>? _data;

    static Dictionary<string, SortedDictionary<string, double>> Data()
    {
        if (_data != null) return _data;
        try
        {
            _data = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Dictionary<string, SortedDictionary<string, double>>>(File.ReadAllText(FilePath)) ?? new()
                : new();
        }
        catch (Exception ex) { Log.Error(ex); _data = new(); }
        return _data;
    }

    /// <summary>Ne plus rien charger en mémoire (tests).</summary>
    internal static void Reset() { lock (Gate) _data = null; }

    static string Day(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd");

    /// <summary>
    /// Range les réponses lues. Le total d'un jour ne peut que croître : un jour à moitié couvert par la fenêtre de lecture
    /// ne fait jamais baisser un total déjà connu. Renvoie vrai si quelque chose a changé.
    /// </summary>
    public static bool Record(string provider, IEnumerable<UsageEntry> entries, DateTime? nowUtc = null)
    {
        lock (Gate)
        {
            var perDay = entries.GroupBy(e => Day(e.Utc)).ToDictionary(g => g.Key, g => g.Sum(e => e.Cost));
            if (perDay.Count == 0) return false;
            var data = Data();
            if (!data.TryGetValue(provider, out var days)) data[provider] = days = new();
            bool changed = false;
            foreach (var (day, cost) in perDay)
                if (!days.TryGetValue(day, out var old) || cost > old + 1e-9) { days[day] = cost; changed = true; }
            var limit = (nowUtc ?? DateTime.UtcNow).ToLocalTime().Date.AddDays(-KeepDays).ToString("yyyy-MM-dd");
            foreach (var d in days.Keys.Where(d => string.CompareOrdinal(d, limit) < 0).ToList()) { days.Remove(d); changed = true; }
            if (changed) Save();
            return changed;
        }
    }

    /// <summary>Coût des <paramref name="days"/> derniers jours, aujourd'hui compris.</summary>
    public static double Total(string provider, int days, DateTime? nowLocal = null)
    {
        lock (Gate)
        {
            if (!Data().TryGetValue(provider, out var d)) return 0;
            var from = (nowLocal ?? DateTime.Now).Date.AddDays(-(Math.Max(1, days) - 1)).ToString("yyyy-MM-dd");
            return d.Where(kv => string.CompareOrdinal(kv.Key, from) >= 0).Sum(kv => kv.Value);
        }
    }

    /// <summary>Premier jour connu pour cet agent (null s'il n'y a rien).</summary>
    public static DateTime? Since(string provider)
    {
        lock (Gate)
            return Data().TryGetValue(provider, out var d) && d.Count > 0
                && DateTime.TryParse(d.Keys.First(), out var t) ? t : null;
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_data));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    /// <summary>Première utilisation : reprend jusqu'à 90 jours déjà présents dans les journaux de l'agent.</summary>
    public static bool NeedsBackfill => !File.Exists(FilePath);
}
