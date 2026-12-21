namespace BgWatch;

/// <summary>Quand lancer la commande enchaînée.</summary>
internal enum ChainWhen { OnSuccess, Always }

/// <summary>Une commande à lancer quand une tâche en cours se termine (2.19). Gardée en mémoire seulement.</summary>
internal sealed record ChainLink(string Command, ChainWhen When, RerunPlan Plan);

/// <summary>« Quand ce build finit, lance ça » : même dossier et même shell que la tâche d'origine, jamais sans que l'utilisateur ait tapé la commande.</summary>
internal static class JobChain
{
    /// <summary>
    /// Comment lancer <paramref name="command"/> à la fin de <paramref name="running"/> : dans son dossier, avec son shell.
    /// Null si on ne sait pas la lancer (dossier inconnu, shell non géré, commande vide).
    /// </summary>
    public static RerunPlan? Plan(JobSnapshot running, string command, string? bashPath, Func<string, bool>? folderExists = null)
    {
        command = command.Trim();
        if (command.Length == 0) return null;
        return JobActions.Rerun(running with { State = JobState.Succeeded, CommandLine = command }, bashPath, folderExists);
    }

    /// <summary>
    /// La tâche est finie : faut-il lancer la suite ? Jamais après un arrêt voulu (Ctrl+C, fenêtre fermée) ;
    /// « seulement si ça réussit » exige une fin sans erreur.
    /// </summary>
    public static bool ShouldRun(ChainWhen when, JobSnapshot finished)
    {
        if (Fmt.IsInterrupted(finished)) return false;
        return when == ChainWhen.Always ? finished.State != JobState.Running : finished.State == JobState.Succeeded;
    }
}
