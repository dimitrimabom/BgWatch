namespace BgWatch;

/// <summary>
/// Journal de diagnostic : note, sur ce PC seulement, quand Claude Code annonce une commande (par le hook)
/// qui tourne bel et bien mais que BgWatch n'a pas su afficher (« Rien ne tourne » à tort).
/// Ne contient jamais la commande ni sa description : seulement le nom du programme, le nom du projet
/// et l'état des shells de Claude. Rien n'est envoyé nulle part.
/// </summary>
internal sealed class MissedCommandLog
{
    public static string FilePath => Path.Combine(Settings.Dir, "claude-missed.log");

    /// <summary>Au-delà de cette taille, le début du fichier est supprimé.</summary>
    const long MaxBytes = 200 * 1024;

    /// <summary>Délai laissé à BgWatch pour retrouver la commande avant de la juger manquée.</summary>
    internal static readonly TimeSpan Grace = TimeSpan.FromSeconds(8);

    public bool Enabled { get; set; } = true;

    readonly HashSet<string> _noted = new();

    /// <summary>
    /// Une commande annoncée, toujours sans tâche affichée après le délai, alors qu'un processus de ce programme tourne : à noter.
    /// Renvoie la ligne du journal, ou null s'il n'y a rien à noter. Une commande n'est notée qu'une fois.
    /// </summary>
    internal string? Evaluate(HookInbox.Event e, DateTime nowUtc, ISet<string> runningPrograms, string launchers, int claudeJobs)
    {
        if (nowUtc - e.TimeUtc < Grace) return null;
        string key = e.TimeUtc.Ticks + "|" + (e.Command.Length);
        if (_noted.Contains(key)) return null;
        string? program = Scanner.CommandWords(e.Command).FirstOrDefault();
        if (program == null) return null;
        // Une commande courte est déjà finie : ce n'est pas un oubli. On ne note que si le programme tourne encore.
        if (!runningPrograms.Contains(program.ToLowerInvariant())) return null;
        _noted.Add(key);
        if (_noted.Count > 500) _noted.Clear();
        string project = e.Project ?? "?";
        return L.T(
            $"commande non affichée depuis {(nowUtc - e.TimeUtc).TotalSeconds:0} s · programme : {Safe(program)} · projet : {Safe(project)} · "
            + $"tâches Claude affichées : {claudeJobs} · shells de Claude : {launchers}",
            $"command not shown for {(nowUtc - e.TimeUtc).TotalSeconds:0} s · program: {Safe(program)} · project: {Safe(project)} · "
            + $"Claude tasks shown: {claudeJobs} · Claude shells: {launchers}");
    }

    /// <summary>Un nom de programme ou de dossier seulement : pas de chemin, pas d'espace, borné.</summary>
    internal static string Safe(string s)
    {
        s = s.Substring(s.LastIndexOfAny(['\\', '/']) + 1);
        s = new string(s.Where(c => !char.IsControl(c) && !char.IsWhiteSpace(c)).ToArray());
        return s.Length > 40 ? s[..40] : s;
    }

    public void Check(IEnumerable<HookInbox.Event> unassigned, ISet<string> runningPrograms, string launchers, int claudeJobs)
    {
        if (!Enabled) return;
        var now = DateTime.UtcNow;
        foreach (var e in unassigned.ToList())
            if (Evaluate(e, now, runningPrograms, launchers, claudeJobs) is { } line) Append(line);
    }

    static void Append(string line)
    {
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            var fi = new FileInfo(FilePath);
            if (fi.Exists && fi.Length > MaxBytes)
            {
                var all = File.ReadAllLines(FilePath);
                File.WriteAllLines(FilePath, all.Skip(all.Length / 2));
            }
            File.AppendAllText(FilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}\n");
        }
        catch { }
    }
}
