using System.Text.Json;
using System.Text.Json.Serialization;

namespace BgWatch;

/// <summary>Fenêtre de quota d'un abonnement : 5 heures glissantes ou 7 jours.</summary>
internal enum QuotaKind { FiveHour, SevenDay }

/// <summary>Un chiffre réel relevé dans l'application Claude (par une session Claude ou recopié par l'utilisateur).</summary>
internal sealed record QuotaReading(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("percent")] double Percent,
    [property: JsonPropertyName("resetsAt")] DateTime? ResetsAt);

/// <summary>Instantané du quota à un moment donné.</summary>
internal sealed record QuotaSnapshot(
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("takenAt")] DateTime TakenAt,
    [property: JsonPropertyName("plan")] string? Plan,
    [property: JsonPropertyName("source")] string? Source,
    [property: JsonPropertyName("windows")] QuotaReading[] Windows);

/// <summary>
/// État d'une fenêtre, prêt à afficher. Percent : null quand rien ne permet de l'estimer (pas encore calibré).
/// Estimated : faux = chiffre relevé tel quel dans Claude. MeasuredAt : heure du dernier relevé réel pris en compte.
/// LocalCost : consommation lue sur ce PC dans la fenêtre, en dollars équivalent API.
/// LimitAt : à ce rythme, heure à laquelle la limite serait atteinte avant la remise à zéro.
/// </summary>
internal sealed record QuotaWindowState(QuotaKind Kind, double? Percent, bool Estimated, DateTime? ResetsAt,
    DateTime? MeasuredAt, double LocalCost, DateTime? LimitAt);

/// <summary>Conversation dont chaque message relit un très gros contexte.</summary>
internal sealed record HeavySession(string SessionId, string? Project, long ContextTokens, DateTime LastUtc);

/// <summary>Calibrated : faux = conversion % / dollars tirée des valeurs par défaut de l'abonnement, pas encore de relevé réel.</summary>
/// <summary>Provider : nom du fournisseur affiché sur la carte ; ProviderId : son identifiant (« claude », « antigravity »).</summary>
/// <summary>Monthly : la seule fenêtre est le mois (Cursor, Copilot) et non la semaine.</summary>
/// <summary>Unavailable : « planned » (pas encore pris en charge) ou « missing » (pas installé) ; nul = carte normale.</summary>
/// <summary>HasFiveHour : faux pour un abonnement sans fenêtre de 5 h (Antigravity gratuit ou AI Plus : semaine seulement).</summary>
internal sealed record QuotaReport(QuotaWindowState FiveHour, QuotaWindowState SevenDay, HeavySession? Heavy, string? Plan, bool HasLogs,
    bool Calibrated = true, string Provider = "Claude", string ProviderId = "claude", bool HasFiveHour = true, bool Monthly = false,
    string? Unavailable = null)
{
    /// <summary>Unavailable : BgWatch ne sait pas encore lire le quota de cet agent (prévu dans une prochaine version).</summary>
    internal const string Planned = "planned";
    /// <summary>Unavailable : l'agent n'est pas installé sur ce PC.</summary>
    internal const string Missing = "missing";

    /// <summary>Carte sans chiffre : « Indisponible pour le moment ». Rien n'est estimé ni saisi à la main.</summary>
    internal static QuotaReport NotAvailable(string name, string id, string why)
    {
        var none = new QuotaWindowState(QuotaKind.FiveHour, null, false, null, null, 0, null);
        return new(none, none with { Kind = QuotaKind.SevenDay }, null, null, false, false, name, id, HasFiveHour: false, Unavailable: why);
    }
}

/// <summary>
/// Estimation du quota Claude sans accès direct au chiffre : la consommation lue dans les journaux est convertie en
/// pourcentage grâce aux relevés réels (rapport « % du quota / dollars équivalent API » mesuré à chaque relevé).
/// Logique pure, sans fichiers ni horloge, pour être testée.
/// </summary>
internal static class QuotaEstimator
{
    public const long HeavyContextTokens = 150_000;
    static readonly TimeSpan HeavyRecent = TimeSpan.FromMinutes(30);
    /// <summary>
    /// En dessous (dollars équivalent API consommés sur ce PC dans la fenêtre), un relevé ne sert pas au calibrage :
    /// son % vient alors surtout d'ailleurs (claude.ai, téléphone, chat de l'appli), et le rapport % / dollar serait
    /// faussé. Cas réel : 12 % pour 0,51 $ → 23 %/$ au lieu d'environ 3, soit ≈ 100 % affiché pour 14 % réels.
    /// </summary>
    internal static double MinCalibrationCost(QuotaKind k) => k == QuotaKind.FiveHour ? 1 : 2;
    /// <summary>Le % hebdomadaire monte lentement : un relevé de 1 % suffit déjà à donner un ordre de grandeur.</summary>
    static double MinCalibrationPercent(QuotaKind k) => k == QuotaKind.FiveHour ? 3 : 1;

    public static TimeSpan Length(QuotaKind k) => k == QuotaKind.FiveHour ? TimeSpan.FromHours(5) : TimeSpan.FromDays(7);
    public static string Key(QuotaKind k) => k == QuotaKind.FiveHour ? "five_hour" : "seven_day";

    /// <param name="provider">Seuls les relevés de ce fournisseur comptent.</param>
    /// <param name="defaults">Rapport % / dollar sans relevé ; null = celui de Claude (<see cref="DefaultRatio"/>).</param>
    public static QuotaReport Compute(IReadOnlyList<UsageEntry> entries, IReadOnlyList<QuotaSnapshot> snapshots, DateTime nowUtc, bool hasLogs = true, string? plan = null,
        string provider = "claude", Func<QuotaKind, string?, double?>? defaults = null)
    {
        var mine = snapshots.Where(s => s.Provider == provider).OrderBy(s => s.TakenAt).ToList();
        plan = mine.LastOrDefault(s => s.Plan != null)?.Plan ?? plan;
        defaults ??= DefaultRatio;
        bool calibrated = Ratio(QuotaKind.FiveHour, entries, mine) != null || Ratio(QuotaKind.SevenDay, entries, mine) != null;
        return new QuotaReport(
            Window(QuotaKind.FiveHour, entries, mine, nowUtc, defaults(QuotaKind.FiveHour, plan)),
            Window(QuotaKind.SevenDay, entries, mine, nowUtc, defaults(QuotaKind.SevenDay, plan)),
            Heavy(entries, nowUtc),
            plan,
            hasLogs,
            calibrated,
            ProviderId: provider);
    }

    /// <summary>
    /// Points de % par dollar équivalent API quand aucun relevé réel ne permet encore de calibrer.
    /// Mesuré sur un abonnement Pro (décembre 2026) ; Max 5x et 20x ont des limites 5 et 20 fois plus hautes.
    /// Ordre de grandeur seulement : le premier relevé réel le remplace.
    /// </summary>
    internal static double? DefaultRatio(QuotaKind kind, string? plan)
    {
        double pro = kind == QuotaKind.FiveHour ? 4.6 : 0.77;
        return plan switch
        {
            null => null,
            "Max 5x" => pro / 5,
            "Max 20x" => pro / 20,
            _ => pro,
        };
    }

    static double CostBetween(IReadOnlyList<UsageEntry> entries, DateTime fromUtc, DateTime toUtc, bool fromExclusive = false) =>
        entries.Where(e => (fromExclusive ? e.Utc > fromUtc : e.Utc >= fromUtc) && e.Utc <= toUtc).Sum(e => e.Cost);

    /// <summary>
    /// Rapport « points de % par dollar » des derniers relevés utilisables, pondéré par leur consommation
    /// (Σ % / Σ $) : un relevé où ce PC a beaucoup consommé pèse plus qu'un relevé presque vide. Null si aucun.
    /// </summary>
    internal static double? Ratio(QuotaKind kind, IReadOnlyList<UsageEntry> entries, IReadOnlyList<QuotaSnapshot> snapshots)
    {
        var used = new List<(double pct, double cost)>();
        foreach (var s in snapshots)
        {
            var w = s.Windows.FirstOrDefault(x => x.Kind == Key(kind));
            if (w?.ResetsAt is not DateTime reset || w.Percent < MinCalibrationPercent(kind)) continue;
            DateTime start = reset - Length(kind);
            double cost = CostBetween(entries, start, s.TakenAt);
            if (cost < MinCalibrationCost(kind)) continue;
            used.Add((w.Percent, cost));
        }
        if (used.Count == 0) return null;
        var last = used.TakeLast(5).ToList();
        return last.Sum(u => u.pct) / last.Sum(u => u.cost);
    }

    /// <summary>Claude fait démarrer la fenêtre de 5 h à l'heure pile qui précède le premier message.</summary>
    internal static DateTime FloorHour(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Kind);

    static QuotaWindowState Window(QuotaKind kind, IReadOnlyList<UsageEntry> entries, List<QuotaSnapshot> snaps, DateTime now, double? fallback)
    {
        double? ratio = Ratio(kind, entries, snaps) ?? fallback;
        var latest = snaps.LastOrDefault(s => s.Windows.Any(w => w.Kind == Key(kind)));
        var reading = latest?.Windows.First(w => w.Kind == Key(kind));
        var len = Length(kind);

        // Dernier relevé encore valable : on part de son chiffre et on ajoute ce qui a été consommé depuis.
        if (latest != null && reading!.ResetsAt is DateTime r0 && now < r0)
        {
            double since = CostBetween(entries, latest.TakenAt, now, fromExclusive: true);
            bool added = since > 0 && ratio != null;
            double pct = reading.Percent + (added ? ratio!.Value * since : 0);
            DateTime start = r0 - len;
            return new QuotaWindowState(kind, pct, added, r0, latest.TakenAt, CostBetween(entries, start, now),
                LimitAt(pct, start, now, r0));
        }

        // Relevé de l'appli de bureau sans heure de remise à zéro : le chiffre est exact, on l'affiche tel quel (6 h au plus).
        if (latest is { Source: "desktop" } && reading!.ResetsAt == null && now - latest.TakenAt < TimeSpan.FromHours(6))
            return new QuotaWindowState(kind, reading.Percent, false, null, latest.TakenAt, CostBetween(entries, now - len, now), null);

        // Sinon, la fenêtre en cours est déduite des journaux.
        DateTime? anchor = reading?.ResetsAt;
        DateTime wStart; DateTime? wEnd;
        if (kind == QuotaKind.SevenDay)
        {
            if (anchor is DateTime a)
            {
                var r = a;
                while (r <= now) r += len;
                wStart = r - len; wEnd = r;
            }
            else { wStart = now - len; wEnd = null; }
        }
        else
        {
            // La fenêtre de 5 h démarre au premier message qui suit la fin de la précédente.
            DateTime t = anchor ?? now - len;
            wStart = now; wEnd = null;
            while (true)
            {
                var first = entries.FirstOrDefault(e => e.Utc >= t && e.Utc <= now);
                if (first == null) break;
                var start = FloorHour(first.Utc);
                var end = start + len;
                if (end > now) { wStart = start; wEnd = end; break; }
                t = end;
            }
        }
        double cost = CostBetween(entries, wStart, now);
        // Semaine sans date de remise à zéro connue : la fenêtre est fixe, pas glissante ; 7 jours glissants
        // mêleraient la semaine précédente. On montre alors la consommation, pas un pourcentage.
        if (kind == QuotaKind.SevenDay && anchor == null) ratio = null;
        double? p = ratio is double k ? k * cost : (cost == 0 && anchor != null ? 0 : null);
        // Le dernier relevé appartient à une fenêtre terminée : rien n'a été mesuré dans celle-ci.
        return new QuotaWindowState(kind, p, true, wEnd, null, cost,
            p is double pp && wEnd is DateTime we ? LimitAt(pp, wStart, now, we) : null);
    }

    /// <summary>Au rythme moyen depuis le début de la fenêtre, quand la limite serait-elle atteinte (avant la remise à zéro) ?</summary>
    internal static DateTime? LimitAt(double percent, DateTime start, DateTime now, DateTime reset)
    {
        if (percent >= 100) return now;
        double elapsed = (now - start).TotalSeconds;
        // Trop tôt pour parler de rythme : au moins 15 % de la fenêtre écoulée et un quart du quota consommé.
        if (elapsed < 0.15 * (reset - start).TotalSeconds || percent < 25) return null;
        double rate = percent / elapsed;
        var at = now.AddSeconds((100 - percent) / rate);
        return at < reset ? at : null;
    }

    static HeavySession? Heavy(IReadOnlyList<UsageEntry> entries, DateTime now)
    {
        var recent = entries.Where(e => now - e.Utc <= HeavyRecent && e.SessionId.Length > 0)
            .GroupBy(e => e.SessionId)
            .Select(g => g.OrderBy(e => e.Utc).Last())
            .Where(e => e.ContextTokens >= HeavyContextTokens)
            .OrderByDescending(e => e.ContextTokens)
            .FirstOrDefault();
        return recent == null ? null : new HeavySession(recent.SessionId, recent.Project, recent.ContextTokens, recent.Utc);
    }
}

/// <summary>Relevés réels du quota, dans <c>~/.bgwatch/quota-snapshots.json</c>.</summary>
internal static class QuotaSnapshots
{
    /// <summary>Pour les tests : dossier à la place de ~/.bgwatch.</summary>
    internal static string? DirOverride;
    internal static string Dir => DirOverride ?? Settings.Dir;
    public static string FilePath => Path.Combine(Dir, "quota-snapshots.json");
    /// <summary>Fichier qu'une session Claude (ou un autre outil) peut déposer : il est fusionné puis supprimé.</summary>
    public static string InboxPath => Path.Combine(Dir, "quota-snapshot.json");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static List<QuotaSnapshot> Load()
    {
        var list = new List<QuotaSnapshot>();
        try
        {
            if (File.Exists(FilePath))
                list = JsonSerializer.Deserialize<List<QuotaSnapshot>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception ex) { Log.Error(ex); }

        // Relevé déposé par une session Claude : on l'ajoute à l'historique.
        try
        {
            if (File.Exists(InboxPath))
            {
                var s = JsonSerializer.Deserialize<QuotaSnapshot>(File.ReadAllText(InboxPath));
                if (s != null && Valid(s)) { Add(list, s); Save(list); }
                File.Delete(InboxPath);
            }
        }
        catch (Exception ex) { Log.Error(ex); }
        return list;
    }

    /// <summary>Dépose un relevé dans la boîte (fichier temporaire puis renommage) ; le panneau le fusionne au prochain tour.</summary>
    public static void Drop(QuotaSnapshot s)
    {
        Directory.CreateDirectory(Dir);
        var tmp = InboxPath + "." + Environment.ProcessId + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s));
        File.Move(tmp, InboxPath, overwrite: true);
    }

    static bool Valid(QuotaSnapshot s) =>
        s.Provider.Length > 0 && s.Windows.Length > 0 && s.Windows.All(w => w.Percent is >= 0 and <= 1000);

    public static void Add(List<QuotaSnapshot> list, QuotaSnapshot s)
    {
        s = s with { TakenAt = s.TakenAt.ToUniversalTime(), Windows = s.Windows.Select(w => w with { ResetsAt = w.ResetsAt?.ToUniversalTime() }).ToArray() };
        list.RemoveAll(x => x.Provider == s.Provider && x.TakenAt == s.TakenAt);
        list.Add(s);
        list.Sort((a, b) => a.TakenAt.CompareTo(b.TakenAt));
        if (list.Count > 50) list.RemoveRange(0, list.Count - 50);
    }

    public static void Save(List<QuotaSnapshot> list)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(list, Json));
        }
        catch (Exception ex) { Log.Error(ex); }
    }
}
