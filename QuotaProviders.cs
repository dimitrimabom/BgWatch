namespace BgWatch;

/// <summary>
/// Source du quota d'un abonnement d'IA. Claude est le premier module ; chaque autre fournisseur (Gemini…) en
/// ajoute un, sans toucher à la carte ni aux alertes. Un fournisseur ne lit que des données locales et n'appelle
/// aucun modèle : il ne consomme jamais de quota.
/// </summary>
internal interface IQuotaProvider
{
    /// <summary>Identifiant stocké dans les relevés (<see cref="QuotaSnapshot.Provider"/>), ex. « claude ».</summary>
    string Id { get; }
    /// <summary>Nom affiché sur la carte, ex. « Claude ».</summary>
    string Name { get; }
    /// <summary>Faux si l'outil n'est pas installé sur ce PC : pas de carte.</summary>
    bool IsAvailable { get; }
    /// <summary>Calcule l'état du quota. <paramref name="snapshots"/> : tous les relevés, le fournisseur garde les siens.</summary>
    QuotaReport Read(IReadOnlyList<QuotaSnapshot> snapshots, DateTime nowUtc, string? plan);
}

/// <summary>Claude : journaux de Claude Code + relevés réels (saisis ou transmis par la barre d'état).</summary>
internal sealed class ClaudeQuotaProvider : IQuotaProvider
{
    readonly ClaudeUsageLog _log;

    public ClaudeQuotaProvider(ClaudeUsageLog? log = null) => _log = log ?? new ClaudeUsageLog();

    public string Id => "claude";
    public string Name => "Claude";
    public bool IsAvailable => _log.Exists;

    /// <summary>Heure de la dernière réponse de chaque conversation, d'après la dernière lecture (sert aux sessions en attente).</summary>
    public IReadOnlyDictionary<string, DateTime> LastReplies { get; private set; } = new Dictionary<string, DateTime>();

    public QuotaReport Read(IReadOnlyList<QuotaSnapshot> snapshots, DateTime nowUtc, string? plan)
    {
        var entries = _log.Refresh(nowUtc);
        UsageHistory.Record(Id, entries, nowUtc);
        LastReplies = entries.Where(e => e.SessionId.Length > 0).GroupBy(e => e.SessionId).ToDictionary(g => g.Key, g => g.Max(e => e.Utc));
        return QuotaEstimator.Compute(entries, snapshots, nowUtc, plan: plan, provider: Id) with { Provider = Name };
    }
}

/// <summary>
/// Antigravity (l'agent de Google, modèles Gemini) : transcriptions locales + relevés saisis depuis l'écran d'usage
/// d'Antigravity. Google ne publie pas la taille des quotas : pas d'estimation tant qu'aucun relevé n'est saisi,
/// seulement la consommation sur ce PC. AI Pro et AI Ultra ont une fenêtre de 5 h et une semaine ; gratuit et
/// AI Plus, la semaine seulement.
/// </summary>
internal sealed class AntigravityQuotaProvider : IQuotaProvider
{
    readonly AntigravityUsageLog _log;

    public AntigravityQuotaProvider(AntigravityUsageLog? log = null) => _log = log ?? new AntigravityUsageLog();

    public string Id => "antigravity";
    public string Name => "Antigravity";
    public bool IsAvailable => _log.Exists;

    /// <summary>Du plus petit au plus grand ; « Free » = sans abonnement Google AI.</summary>
    public static readonly string[] Plans = ["Free", "AI Plus", "AI Pro", "AI Ultra"];

    /// <summary>Seuls AI Pro et AI Ultra ont une recharge toutes les 5 heures (en plus de la limite de la semaine).</summary>
    public static bool HasFiveHour(string? plan) => plan is "AI Pro" or "AI Ultra";

    public QuotaReport Read(IReadOnlyList<QuotaSnapshot> snapshots, DateTime nowUtc, string? plan)
    {
        var entries = _log.Refresh(nowUtc);
        UsageHistory.Record(Id, entries, nowUtc);
        var q = QuotaEstimator.Compute(entries, snapshots, nowUtc, plan: plan, provider: Id, defaults: (_, _) => null);
        // L'alerte « conversation lourde » parle de /compact : elle est propre à Claude Code.
        return q with { Provider = Name, Heavy = null, HasFiveHour = HasFiveHour(q.Plan) };
    }
}
