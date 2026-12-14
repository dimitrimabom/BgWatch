using System.Text.Json;

namespace BgWatch;

/// <summary>
/// Durée des dernières exécutions réussies de chaque commande, pour estimer l'avancement de celles qui n'affichent rien.
/// Clé courte et sans données sensibles (« flutter build apk », jamais d'URL, de chemin ni d'argument « clé=valeur »).
/// Fichier : %USERPROFILE%\.bgwatch\durations.json
/// </summary>
internal sealed class DurationHistory
{
    const int Keep = 10;
    static string FilePath => Path.Combine(Settings.Dir, "durations.json");

    readonly Dictionary<string, List<double>> _seconds;

    public DurationHistory()
    {
        try
        {
            _seconds = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Dictionary<string, List<double>>>(File.ReadAllText(FilePath)) ?? new()
                : new();
        }
        catch (Exception ex) { Log.Error(ex); _seconds = new(); }
    }

    public void Record(string key, TimeSpan duration)
    {
        if (duration.TotalSeconds < 5) return;
        if (!_seconds.TryGetValue(key, out var list)) _seconds[key] = list = new();
        list.Add(Math.Round(duration.TotalSeconds, 1));
        if (list.Count > Keep) list.RemoveRange(0, list.Count - Keep);
        if (_seconds.Count > 500) // borne : on oublie les commandes les moins utilisées
            foreach (var k in _seconds.OrderBy(kv => kv.Value.Count).Take(100).Select(kv => kv.Key).ToList()) _seconds.Remove(k);
        Save();
    }

    /// <summary>Durée habituelle (médiane), dès 2 exécutions réussies.</summary>
    public TimeSpan? Typical(string key)
    {
        if (!_seconds.TryGetValue(key, out var list) || list.Count < 2) return null;
        var s = list.OrderBy(x => x).ToList();
        double median = s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
        return TimeSpan.FromSeconds(median);
    }

    public void Clear()
    {
        _seconds.Clear();
        try { File.Delete(FilePath); } catch (Exception ex) { Log.Error(ex); }
    }

    void Save()
    {
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_seconds));
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "python", "python3", "py", "node", "cmd", "powershell", "pwsh", "bash", "sh", "ruby", "perl", "php", "java",
    };

    /// <summary>« flutter build apk --debug C:\x » → « flutter build apk » ; null si la commande est trop vague.</summary>
    public static string? KeyFor(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var tokens = Shells.Split(title);
        if (tokens.Count == 0) return null;
        string first = Path.GetFileNameWithoutExtension(tokens[0]).ToLowerInvariant();
        if (first.Length == 0 || first.Length > 30) return null;
        var parts = new List<string> { first };
        foreach (var t in tokens.Skip(1))
        {
            if (parts.Count >= 3) break;
            if (t.StartsWith('-') || t.StartsWith('/')) break; // options : la suite est souvent leur valeur (-c Release)
            if (t.Length is > 0 and <= 6 && t.All(char.IsDigit)) { parts.Add(t); continue; } // « sleep 120 » ≠ « sleep 30 »
            if (!IsPlainWord(t)) break;                            // chemin, URL, valeur : on s'arrête
            parts.Add(t.ToLowerInvariant());
        }
        if (parts.Count == 1 && Generic.Contains(first)) return null;
        return string.Join(' ', parts);
    }

    static bool IsPlainWord(string t) =>
        t.Length is > 0 and <= 24 && char.IsLetter(t[0]) && t.All(c => char.IsLetterOrDigit(c) || c is ':' or '_' or '-' or '.')
        && !t.Contains("://");
}
