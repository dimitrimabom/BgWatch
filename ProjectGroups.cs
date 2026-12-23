namespace BgWatch;

/// <summary>Les tâches en cours d'un même projet, avec l'état global du projet.</summary>
/// <param name="Name">Nom du dossier du projet ; vide = tâches sans dossier connu.</param>
internal sealed record ProjectGroup(string Name, List<JobSnapshot> Jobs, int Stuck, int Failed);

internal static class ProjectGroups
{
    /// <summary>
    /// Regroupe les tâches en cours par projet (ordre d'apparition, « sans projet » en dernier).
    /// Les échecs récents (« vient de se terminer ») comptent dans l'état de leur projet.
    /// </summary>
    public static List<ProjectGroup> Build(IReadOnlyList<JobSnapshot> running, IReadOnlyList<JobSnapshot> finished,
        int stuckMinutes, DateTime now)
    {
        var groups = running
            .GroupBy(j => j.ProjectName ?? "", StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key.Length == 0 ? 1 : 0)
            .Select(g => new ProjectGroup(g.Key, g.ToList(),
                g.Count(j => j.IsStuck(stuckMinutes, now)),
                g.Key.Length == 0 ? 0 : finished.Count(f => Fmt.IsRealFailure(f)
                    && string.Equals(f.ProjectName, g.Key, StringComparison.OrdinalIgnoreCase))))
            .ToList();
        return groups;
    }

    /// <summary>
    /// Faut-il afficher des intitulés de projet ? Dès qu'un projet est connu, même s'il est seul : l'affichage ne doit pas
    /// changer selon le nombre de projets. Seules des tâches sans aucun projet connu restent sans intitulé.
    /// </summary>
    public static bool Worthwhile(List<ProjectGroup> groups) => groups.Any(g => g.Name.Length > 0) || groups.Count >= 2;
}
