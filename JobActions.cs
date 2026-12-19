using System.Diagnostics;
using System.Text;

namespace BgWatch;

/// <summary>Actions proposées sur une tâche : ouvrir son dossier ou un terminal, copier un rapport d'échec.</summary>
internal static class JobActions
{
    public static bool HasFolder(JobSnapshot j) => !string.IsNullOrWhiteSpace(j.Cwd) && Directory.Exists(j.Cwd);

    public static void OpenFolder(string folder)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error(ex); }
    }

    /// <summary>Terminal Windows s'il est installé, sinon PowerShell, ouvert dans le dossier de la tâche.</summary>
    public static void OpenTerminal(string folder)
    {
        try { Process.Start(new ProcessStartInfo("wt.exe", $"-d \"{folder}\"") { UseShellExecute = true }); return; }
        catch (Exception) { /* pas de Terminal Windows : repli ci-dessous */ }
        try { Process.Start(new ProcessStartInfo("powershell.exe", "-NoExit") { WorkingDirectory = folder, UseShellExecute = true }); }
        catch (Exception ex) { Log.Error(ex); }
    }

    /// <summary>
    /// Rapport prêt à coller dans Claude. Les secrets sont masqués (déjà dans la tâche, puis une seconde fois sur
    /// le texte final) et le dossier personnel est remplacé par « ~ ».
    /// </summary>
    public static string FailureReport(JobSnapshot j, string? home = null)
    {
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string Tidy(string s) => string.IsNullOrEmpty(home) ? s : s.Replace(home, "~", StringComparison.OrdinalIgnoreCase);

        var sb = new StringBuilder();
        string project = j.ProjectName is { } p ? L.T($" (projet « {p} »)", $" (project \"{p}\")") : "";
        sb.AppendLine(L.T($"Une commande a échoué{project}.", $"A command failed{project}."));
        sb.AppendLine();
        sb.AppendLine(L.T("Commande : ", "Command: ") + j.CommandLine.Split('\n', 2)[0].Trim());
        if (!string.IsNullOrWhiteSpace(j.Cwd)) sb.AppendLine(L.T("Dossier : ", "Folder: ") + j.Cwd);
        sb.AppendLine(L.T("Résultat : ", "Result: ") + Fmt.Exit(j));
        sb.AppendLine(L.T("Durée : ", "Duration: ") + Fmt.Duration(j.Duration));
        sb.AppendLine(L.T("Lancée depuis : ", "Started from: ") + j.ShellName);
        sb.AppendLine();
        sb.AppendLine(L.T("Dernières lignes affichées :", "Last lines shown:"));
        sb.AppendLine("```");
        if (j.LastLines is { Length: > 0 } lines) foreach (var l in lines) sb.AppendLine(l.TrimEnd());
        else sb.AppendLine(L.T("(aucune sortie récupérée)", "(no output captured)"));
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine(L.T("Peux-tu trouver la cause et proposer un correctif ?", "Can you find the cause and suggest a fix?"));
        return Secrets.Redact(Tidy(sb.ToString()));
    }
}
