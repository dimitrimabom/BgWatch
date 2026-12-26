namespace BgWatch;

/// <summary>
/// Un agent dont BgWatch ne sait pas encore lire le quota (Cursor, GitHub Copilot, Gemini CLI). Sa carte du panneau dit
/// « Indisponible pour le moment » : rien n'est estimé, rien n'est à saisir. Chacun aura son propre lecteur dans une version à venir.
/// </summary>
internal sealed class PlannedQuotaProvider : IQuotaProvider
{
    public PlannedQuotaProvider(string id, string name) { Id = id; Name = name; }

    public string Id { get; }
    public string Name { get; }
    public bool IsAvailable => true;

    public static PlannedQuotaProvider Cursor() => new("cursor", "Cursor");
    public static PlannedQuotaProvider Copilot() => new("copilot", "Copilot");
    public static PlannedQuotaProvider Gemini() => new("gemini", "Gemini CLI");

    public QuotaReport Read(IReadOnlyList<QuotaSnapshot> snapshots, DateTime nowUtc, string? plan) =>
        QuotaReport.NotAvailable(Name, Id, QuotaReport.Planned);
}
