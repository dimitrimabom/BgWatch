namespace BgWatch;

/// <summary>Conseil « vers qui basculer » : un agent proche de sa limite, un autre qui a de la marge.</summary>
internal sealed record Advice(string FromId, string From, string Window, double FromPercent, DateTime? FromResetsAt, string To, double ToPercent);

/// <summary>
/// Logique pure (sans fenêtre ni horloge) pour être testée. Chaque agent est jugé sur SES propres jauges : on ne compare jamais
/// un pourcentage à un autre, on cherche seulement qui est serré et qui est large. Les chiffres encore non calés (estimation
/// par défaut) ne comptent pas : un conseil faux est pire que pas de conseil.
/// </summary>
internal static class QuotaAdvice
{
    public const double TightPercent = 80;
    public const double RoomyPercent = 50;
    /// <summary>Si la fenêtre qui serre se remet à zéro dans ce délai, inutile de changer d'agent : on attend.</summary>
    static readonly TimeSpan ResetSoon = TimeSpan.FromMinutes(20);

    /// <summary>La fenêtre la plus serrée d'un agent (celles qui comptent pour son abonnement), ou null sans chiffre fiable.</summary>
    internal static (QuotaWindowState State, string Label)? Tightest(QuotaReport r)
    {
        if (!r.Calibrated) return null;
        var windows = new List<(QuotaWindowState, string)>();
        if (r.HasFiveHour) windows.Add((r.FiveHour, L.T("5 h", "5 h")));
        windows.Add((r.SevenDay, r.Monthly ? L.T("le mois", "the month") : L.T("la semaine", "the week")));
        var usable = windows.Where(w => w.Item1.Percent != null).ToList();
        if (usable.Count == 0) return null;
        var best = usable.MaxBy(w => w.Item1.Percent!.Value);
        return (best.Item1, best.Item2);
    }

    public static Advice? Compute(IReadOnlyList<QuotaReport> reports, DateTime nowLocal)
    {
        if (reports.Count < 2) return null;
        var tight = reports
            .Select(r => (R: r, T: Tightest(r)))
            .Where(x => x.T is { } t && t.State.Percent >= TightPercent
                        && !(t.State.ResetsAt is DateTime rs && rs.ToLocalTime() - nowLocal <= ResetSoon))
            .OrderByDescending(x => x.T!.Value.State.Percent)
            .FirstOrDefault();
        if (tight.T is not { } from) return null;

        var target = reports
            .Where(r => r.ProviderId != tight.R.ProviderId)
            .Select(r => (R: r, T: Tightest(r)))
            .Where(x => x.T is { } t && t.State.Percent < RoomyPercent)
            .OrderBy(x => x.T!.Value.State.Percent)
            .FirstOrDefault();
        if (target.T is not { } to) return null;

        return new Advice(tight.R.ProviderId, tight.R.Provider, from.Label, from.State.Percent!.Value, from.State.ResetsAt, target.R.Provider, to.State.Percent!.Value);
    }
}
