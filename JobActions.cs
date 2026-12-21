using System.Diagnostics;
using System.Text;

namespace BgWatch;

/// <summary>Comment relancer une tâche : programme, arguments bruts, et la commande telle qu'on la montre à l'utilisateur.</summary>
internal sealed record RerunPlan(string Exe, string Arguments, string Command, string Folder);

/// <summary>Actions proposées sur une tâche : ouvrir son dossier ou un terminal, copier un rapport d'échec, relancer.</summary>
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
    /// Comment relancer une tâche terminée dans son dossier d'origine, dans une nouvelle fenêtre qui reste ouverte.
    /// Null si on ne connaît pas la commande exacte (commande de Claude sans le hook, commande interne non lue),
    /// si le dossier n'existe plus, ou si le shell d'origine est introuvable (Git Bash).
    /// <paramref name="bashPath"/> : chemin de Git Bash, null s'il n'est pas installé.
    /// </summary>
    public static RerunPlan? Rerun(JobSnapshot j, string? bashPath, Func<string, bool>? folderExists = null, bool keepOpen = true)
    {
        folderExists ??= Directory.Exists;
        if (j.State == JobState.Running || string.IsNullOrWhiteSpace(j.Cwd) || !folderExists(j.Cwd)) return null;
        string cmd = j.CommandLine.Trim();
        if (cmd.Length == 0) return null;
        string shell = Path.GetFileNameWithoutExtension(j.ShellExe ?? "").ToLowerInvariant();
        string k = keepOpen ? "/k" : "/c";

        if (j.ShellExe == null)
        {
            // Ligne de commande d'un processus, enregistrée par Windows : cmd la relance telle quelle.
            // Une ancienne entrée d'historique sans shell connu n'est relancée que si c'en est une sûrement.
            if (j.FromClaude || j.FromAgent || j.IsBuiltin) return null;
            return new RerunPlan("cmd.exe", $"/s {k} \"" + cmd + "\"", cmd, j.Cwd);
        }
        switch (shell)
        {
            case "powershell" or "pwsh":
                // Encodée : aucun souci de guillemets, quel que soit le texte.
                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(cmd));
                return new RerunPlan(shell + ".exe", (keepOpen ? "-NoExit " : "") + "-EncodedCommand " + encoded, cmd, j.Cwd);
            case "cmd":
                return new RerunPlan("cmd.exe", $"/s {k} \"" + cmd + "\"", cmd, j.Cwd);
            case "bash" or "sh":
                if (bashPath == null) return null;
                // Après la commande, un bash interactif garde la fenêtre ouverte pour lire le résultat.
                return new RerunPlan(bashPath, "-c " + QuoteArg(keepOpen ? cmd + "\nexec bash -i" : cmd), cmd, j.Cwd);
            default:
                return null; // zsh, fish, nu… : pas de relance automatique
        }
    }

    /// <summary>Lance le plan dans une nouvelle fenêtre de console.</summary>
    public static void Start(RerunPlan p)
    {
        try { Process.Start(new ProcessStartInfo(p.Exe, p.Arguments) { WorkingDirectory = p.Folder, UseShellExecute = true }); }
        catch (Exception ex)
        {
            Log.Error(ex);
            MessageBox.Show(L.T("Impossible de relancer la commande : ", "Could not run the command again: ") + ex.Message, "BgWatch");
        }
    }

    /// <summary>
    /// Git Bash, comme celui qu'utilise Claude Code. Jamais le bash.exe de System32 (WSL), qui n'exécuterait pas la
    /// commande dans le même environnement.
    /// </summary>
    public static string? FindGitBash()
    {
        var candidates = new List<string>();
        if (Environment.GetEnvironmentVariable("CLAUDE_CODE_GIT_BASH_PATH") is { Length: > 0 } env) candidates.Add(env);
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            if (Environment.GetFolderPath(root) is { Length: > 0 } pf) candidates.Add(Path.Combine(pf, "Git", "bin", "bash.exe"));
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "bin", "bash.exe"));
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { if (File.Exists(Path.Combine(dir, "git.exe"))) candidates.Add(Path.GetFullPath(Path.Combine(dir, "..", "bin", "bash.exe"))); }
            catch (Exception) { /* entrée de PATH invalide */ }
        }
        string sys = Environment.GetFolderPath(Environment.SpecialFolder.System);
        return candidates.FirstOrDefault(c => File.Exists(c) && !c.StartsWith(sys, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Un argument entre guillemets selon les règles de Windows (celles que suit aussi Git Bash).</summary>
    internal static string QuoteArg(string s)
    {
        var sb = new StringBuilder("\"");
        int slashes = 0;
        foreach (char ch in s)
        {
            if (ch == '\\') { slashes++; continue; }
            if (ch == '"') { sb.Append('\\', slashes * 2 + 1); sb.Append('"'); }
            else { sb.Append('\\', slashes); sb.Append(ch); }
            slashes = 0;
        }
        sb.Append('\\', slashes * 2);
        return sb.Append('"').ToString();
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
