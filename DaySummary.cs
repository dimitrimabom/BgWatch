namespace BgWatch;

/// <summary>Bilan d'une journée, montré une fois par jour à l'heure choisie (2.9).</summary>
internal sealed record DayReport(int Total, int Failed, TimeSpan TotalTime, JobSnapshot? Longest, IReadOnlyList<(string Name, int Count)> Projects)
{
    public string Title => L.T($"Votre journée : {Total} tâche{(Total > 1 ? "s" : "")}", $"Your day: {Total} task{(Total > 1 ? "s" : "")}");

    /// <summary>Première ligne : échecs et temps total, sans nom de tâche ni de projet (ce qui part sur le téléphone).</summary>
    public string Counts => (Failed == 0 ? L.T("Aucun échec", "No failure") : L.T($"{Failed} en échec", $"{Failed} failed"))
        + " · " + L.T($"{Fmt.Duration(TotalTime)} au total", $"{Fmt.Duration(TotalTime)} in total");

    /// <summary>Texte de la notification (≤ 255 caractères : limite de Windows).</summary>
    public string Text
    {
        get
        {
            var lines = new List<string> { Counts };
            if (Longest != null)
                lines.Add(L.T("La plus longue : ", "Longest: ") + Clip(Longest.DisplayTitle, 60) + " (" + Fmt.Duration(Longest.Duration) + ")");
            if (Projects.Count > 0)
                lines.Add(L.T("Projets : ", "Projects: ") + string.Join(", ", Projects.Take(3).Select(p => $"{p.Name} ({p.Count})"))
                    + (Projects.Count > 3 ? "…" : ""));
            var t = string.Join("\n", lines);
            return t.Length > 255 ? t[..254] + "…" : t;
        }
    }

    static string Clip(string s, int n) => s.Length > n ? s[..(n - 1)] + "…" : s;
}

internal static class DaySummary
{
    /// <summary>Heures proposées pour le bilan ; 0 = jamais.</summary>
    public static readonly int[] Hours = [0, 17, 18, 19, 20];

    /// <summary>
    /// Bilan des tâches terminées le jour <paramref name="day"/> (interruptions et commandes internes exclues),
    /// null s'il n'y en a aucune : pas de notification pour une journée vide.
    /// </summary>
    public static DayReport? Build(IEnumerable<JobSnapshot> history, DateTime day)
    {
        var jobs = history.Where(j => j.EndedAt?.Date == day.Date && !j.IsBuiltin && !Fmt.IsInterrupted(j)).ToList();
        if (jobs.Count == 0) return null;
        var projects = jobs.Where(j => j.ProjectName != null)
            .GroupBy(j => j.ProjectName!, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, g.Count()))
            .OrderByDescending(p => p.Item2).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var longest = jobs.MaxBy(j => j.Duration);
        return new DayReport(jobs.Count, jobs.Count(Fmt.IsRealFailure),
            TimeSpan.FromTicks(jobs.Sum(j => j.Duration.Ticks)),
            longest!.Duration.TotalSeconds >= 60 ? longest : null, projects);
    }

    /// <summary>Faut-il montrer le bilan maintenant ? Une fois par jour, après l'heure choisie.</summary>
    public static bool Due(int hour, string? lastShown, DateTime now) =>
        hour > 0 && now.Hour >= hour && lastShown != now.ToString("yyyy-MM-dd");
}
