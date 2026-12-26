using System.Text.Json;

namespace BgWatch;

/// <summary>
/// Quota exact de Claude sans terminal : l'appli de bureau Claude écrit elle-même <c>plan-usage-history.json</c>
/// (un relevé toutes les 15 min environ tant qu'elle est ouverte : heure, % de la session de 5 h, % de la semaine).
/// BgWatch le lit, sans rien écrire ni envoyer, ni jeton ni connexion. Le fichier ne donne pas l'heure de remise à zéro :
/// on la déduit (début de la session de 5 h) ou on reprend celle d'un relevé précédent (barre d'état). Format non
/// documenté par Anthropic : en cas de changement, la lecture s'arrête sans rien inventer.
/// </summary>
internal static class ClaudeDesktopUsage
{
    internal const string Source = "desktop";
    const string FileName = "plan-usage-history.json";

    /// <summary>Pour les tests : fichier à la place de celui de l'appli de bureau.</summary>
    internal static string? PathOverride;

    static string? FindFile()
    {
        if (PathOverride != null) return File.Exists(PathOverride) ? PathOverride : null;
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var found = new List<string> { Path.Combine(roaming, "Claude", FileName) };
        try
        {
            var data = Path.Combine(local, "Claude-Data");
            if (Directory.Exists(data))
                found.AddRange(Directory.GetDirectories(data).Select(d => Path.Combine(d, FileName)));
        }
        catch { /* dossier illisible : on passe */ }
        return found.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    /// <summary>Dernier relevé de l'appli de bureau, prêt à fusionner ; null si le fichier manque ou n'a plus la forme attendue.</summary>
    public static QuotaSnapshot? Read(IReadOnlyList<QuotaSnapshot> prior, DateTime nowUtc)
    {
        try
        {
            if (FindFile() is not { } path) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            return Parse(sr.ReadToEnd(), prior, nowUtc);
        }
        catch { return null; }
    }

    record Sample(DateTime At, double? Five, double? Week);

    internal static QuotaSnapshot? Parse(string json, IReadOnlyList<QuotaSnapshot> prior, DateTime nowUtc)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("samples", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var s = new List<Sample>();
        foreach (var e in arr.EnumerateArray())
        {
            if (!e.TryGetProperty("t", out var t) || !t.TryGetDouble(out double ms)) continue;
            if (!e.TryGetProperty("u", out var u) || u.ValueKind != JsonValueKind.Object) continue;
            s.Add(new Sample(DateTime.UnixEpoch.AddMilliseconds(ms), Num(u, "fh"), Num(u, "sd")));
        }
        s.Sort((a, b) => a.At.CompareTo(b.At));
        if (s.Count == 0 || s[^1].At > nowUtc.AddMinutes(5)) return null;
        var last = s[^1];
        var windows = new List<QuotaReading>();

        // Session de 5 h : elle démarre à l'heure pile qui précède le premier message. Le premier relevé non nul de la
        // série qui monte est le plus proche de ce premier message.
        if (last.Five is double fh)
        {
            int i = s.Count - 1;
            while (i > 0 && s[i - 1].Five is double p && p <= s[i].Five) i--;
            int j = i;
            while (j < s.Count && (s[j].Five ?? 0) <= 0) j++;
            if (fh > 0 && j < s.Count)
            {
                var reset = QuotaEstimator.FloorHour(s[j].At.AddMinutes(-7)) + TimeSpan.FromHours(5);
                if (reset > nowUtc) windows.Add(new QuotaReading("five_hour", fh, reset));
            }
        }

        // Semaine : la remise à zéro d'un relevé précédent (barre d'état) fait foi, avancée de 7 jours en 7 jours.
        if (last.Week is double sd)
        {
            DateTime? reset = null;
            var anchor = prior.Where(x => x.Provider == "claude" && x.Source != Source)
                .SelectMany(x => x.Windows.Where(w => w.Kind == "seven_day" && w.ResetsAt != null))
                .Select(w => w.ResetsAt!.Value).DefaultIfEmpty().Max();
            if (anchor != default)
            {
                var r = anchor.ToUniversalTime();
                while (r <= last.At) r += TimeSpan.FromDays(7);
                reset = r;
            }
            windows.Add(new QuotaReading("seven_day", sd, reset));
        }
        return windows.Count == 0 ? null : new QuotaSnapshot("claude", last.At, null, Source, windows.ToArray());
    }

    static double? Num(JsonElement o, string k) =>
        o.TryGetProperty(k, out var v) && v.TryGetDouble(out double d) && d is >= 0 and <= 1000 ? d : null;
}
