using System.Text.Json;

namespace BgWatch;

/// <summary>
/// État en direct envoyé à l'appli Android (2.21) : tâches en cours, réponses attendues et quotas. Jamais la ligne de commande ni
/// le contenu d'une conversation : seulement ce que le panneau affiche déjà (titre, projet, avancement). Logique pure, testée.
/// </summary>
internal static class PhoneState
{
    public const int MaxTasks = 20, MaxWaiting = 5, MaxQuotas = 6;

    /// <summary>
    /// <c>Key</c> : le contenu sans l'heure, pour n'envoyer que ce qui change ; <c>Json</c> : le message complet.
    /// Les durées ne sont pas renvoyées : le téléphone les calcule depuis l'heure de départ (et l'heure du PC jointe au message).
    /// </summary>
    public sealed record Payload(string Key, string Json);

    public static Payload Build(IReadOnlyList<JobSnapshot> running, IReadOnlyList<ClaudeAttention> waiting,
        IReadOnlyList<QuotaReport> quotas, int stuckMinutes, DateTime now)
    {
        var tasks = running.OrderBy(j => j.StartedAt).Take(MaxTasks).Select(j => new
        {
            title = Clip(j.DisplayTitle, 80),
            project = j.ProjectName is string p ? Clip(p, 40) : null,
            start = Epoch(j.StartedAt),
            pct = j.Progress?.Percent is double d ? (int?)Math.Clamp((int)Math.Round(d), 0, 100) : null,
            stuck = j.IsStuck(stuckMinutes, now),
            agent = j.FromClaude || j.FromAgent,
        }).ToList();
        var wait = waiting.OrderBy(a => a.TimeUtc).Take(MaxWaiting).Select(a => new
        {
            agent = Clip(a.Agent, 30),
            project = a.Project is string p ? Clip(p, 40) : null,
            text = Clip(TrayApp.WaitingText(a), 120),
            since = Epoch(a.TimeUtc.ToLocalTime()),
        }).ToList();
        var q = quotas.Take(MaxQuotas).Select(r => new
        {
            name = Clip(r.Provider, 30),
            h5 = r.HasFiveHour ? Pct(r.FiveHour.Percent) : null,
            r5 = r.HasFiveHour && r.FiveHour.ResetsAt is DateTime a ? (long?)Epoch(a) : null,
            wk = Pct(r.SevenDay.Percent),
            rw = r.SevenDay.ResetsAt is DateTime b ? (long?)Epoch(b) : null,
            monthly = r.Monthly,
        }).ToList();
        string Json(long at) => JsonSerializer.Serialize(new { t = "state", now = at, tasks, waiting = wait, quotas = q });
        return new Payload(Json(0), Json(Epoch(now)));
    }

    static int? Pct(double? p) => p is double d ? (int)Math.Clamp(Math.Round(d), 0, 999) : null;

    static long Epoch(DateTime local) => new DateTimeOffset(local.Kind == DateTimeKind.Utc ? local.ToLocalTime() : local).ToUnixTimeMilliseconds();

    static string Clip(string s, int n)
    {
        s = s.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return s.Length > n ? s[..(n - 1)] + "…" : s;
    }
}
