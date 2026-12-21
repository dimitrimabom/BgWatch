namespace BgWatch;

/// <summary>
/// Un agent dont le quota se renouvelle chaque MOIS et que BgWatch ne peut pas lire sur le PC (Cursor, GitHub Copilot) :
/// le chiffre vient de ce que vous saisissez depuis le compte de l'agent. Rien n'est estimé et rien ne quitte le PC.
/// Après la remise à zéro, la jauge repart de 0 jusqu'à la prochaine saisie.
/// </summary>
internal sealed class ManualMonthlyQuotaProvider : IQuotaProvider
{
    readonly Func<bool> _installed;

    public ManualMonthlyQuotaProvider(string id, string name, Func<bool> installed) { Id = id; Name = name; _installed = installed; }

    public string Id { get; }
    public string Name { get; }
    public bool IsAvailable => _installed();

    public static ManualMonthlyQuotaProvider Cursor() => new("cursor", "Cursor", () =>
        Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Cursor")));

    public static ManualMonthlyQuotaProvider Copilot() => new("copilot", "GitHub Copilot", () =>
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try
        {
            string ext = Path.Combine(home, ".vscode", "extensions");
            return Directory.Exists(Path.Combine(home, ".copilot"))
                || Directory.Exists(ext) && Directory.EnumerateDirectories(ext, "github.copilot*").Any();
        }
        catch (IOException) { return false; }
    });

    public QuotaReport Read(IReadOnlyList<QuotaSnapshot> snapshots, DateTime nowUtc, string? plan)
    {
        var snap = snapshots.Where(s => s.Provider == Id).OrderBy(s => s.TakenAt)
            .LastOrDefault(s => s.Windows.Any(w => w.Kind == QuotaEstimator.Key(QuotaKind.SevenDay)));
        return Build(Name, Id, snap, nowUtc);
    }

    internal static QuotaReport Build(string name, string id, QuotaSnapshot? snap, DateTime now)
    {
        var none = new QuotaWindowState(QuotaKind.FiveHour, null, false, null, null, 0, null);
        string sub = L.T("saisie manuelle", "manual entry");
        var w = snap?.Windows.FirstOrDefault(x => x.Kind == QuotaEstimator.Key(QuotaKind.SevenDay));
        if (snap == null || w?.ResetsAt is not DateTime reset)
            return Report(new QuotaWindowState(QuotaKind.SevenDay, null, false, null, null, 0, null));

        QuotaWindowState month;
        if (now < reset)
            month = new QuotaWindowState(QuotaKind.SevenDay, w.Percent, false, reset, snap.TakenAt, 0,
                QuotaEstimator.LimitAt(w.Percent, reset.AddMonths(-1), now, reset));
        else
        {
            // Renouvelé depuis la saisie : on repart de zéro jusqu'à la prochaine.
            var next = reset;
            while (next <= now) next = next.AddMonths(1);
            month = new QuotaWindowState(QuotaKind.SevenDay, 0, true, next, null, 0, null);
        }
        return Report(month);

        QuotaReport Report(QuotaWindowState m) => new(none, m, null, sub, snap != null, true, name, id, HasFiveHour: false, Monthly: true);
    }
}
