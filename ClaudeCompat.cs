using System.Text.RegularExpressions;

namespace BgWatch;

public enum ClaudeCompatState { Ok, CommandsNotRecognized, OutputNotFound }

/// <summary>
/// Vérifie que BgWatch comprend toujours la façon dont Claude Code lance ses commandes.
/// Deux signaux, indépendants des marqueurs internes :
///  - Claude crée des fichiers .output (une commande vient d'être lancée) alors qu'aucun shell lanceur reconnu
///    n'est en vie à ce moment-là → Claude a changé sa façon de lancer les commandes ;
///  - des commandes lancées par Claude tournent, mais BgWatch ne retrouve pas leur fichier .output
///    → Claude a déplacé ou renommé ses fichiers de sortie.
/// Les shells bash de Claude sont préparés à l'avance : on raisonne sur leur durée de vie, pas sur leur heure de démarrage.
/// Il faut 5 échecs de suite pour alerter, et un seul succès pour revenir à la normale.
/// </summary>
internal sealed partial class ClaudeCompat
{
    const int Needed = 5;
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(8);
    static readonly TimeSpan Recent = TimeSpan.FromMinutes(10);

    readonly DateTime _startUtc = DateTime.UtcNow;
    // Shell lanceur → (démarré, vu en vie pour la dernière fois)
    readonly Dictionary<long, (DateTime Created, DateTime LastSeen)> _launchers = new();
    readonly HashSet<string> _seenFiles = new(StringComparer.OrdinalIgnoreCase);
    readonly Queue<DateTime> _pendingFiles = new();
    int _filesWithoutLauncher, _jobsWithoutFile;
    long _tick;

    public ClaudeCompatState State { get; private set; } = ClaudeCompatState.Ok;
    public string? ClaudeCodeVersion { get; private set; }

    [GeneratedRegex(@"claude-code[\\/](\d+\.\d+\.\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionRx();

    /// <summary>Un shell lanceur de Claude est en vie (appelé à chaque passage du scanner).</summary>
    public void NoteLauncher(long creationFileTime)
    {
        var now = DateTime.UtcNow;
        _launchers[creationFileTime] = _launchers.TryGetValue(creationFileTime, out var l)
            ? (l.Created, now)
            : (DateTime.FromFileTimeUtc(creationFileTime), now);
    }

    /// <summary>Une commande de Claude a (ou n'a pas) retrouvé son fichier de sortie.</summary>
    public void NoteJobOutput(bool found)
    {
        _jobsWithoutFile = found ? 0 : _jobsWithoutFile + 1;
        Update();
    }

    /// <summary>Appelé à chaque passage du scanner avec la ligne de commande des processus claude.exe vus.</summary>
    public void Evaluate(IEnumerable<string> claudeCommandLines)
    {
        _tick++;
        if (_tick % 3 != 0) return; // toutes les 3 s suffit

        foreach (var cl in claudeCommandLines)
        {
            var m = VersionRx().Match(cl);
            if (m.Success) { ClaudeCodeVersion = m.Groups[1].Value; break; }
        }

        var now = DateTime.UtcNow;
        foreach (var (path, created) in ClaudeTasks.RecentFiles())
            if (created >= _startUtc && !ClaudeTasks.IsAgentOutput(path) && _seenFiles.Add(path)) _pendingFiles.Enqueue(created);

        // Fichier de sortie créé : un shell lanceur reconnu a-t-il été vu récemment ?
        while (_pendingFiles.Count > 0 && now - _pendingFiles.Peek() > Settle)
        {
            var c = _pendingFiles.Dequeue();
            bool matched = _launchers.Values.Any(l => CoversFile(c, l.Created, l.LastSeen));
            _filesWithoutLauncher = matched ? 0 : _filesWithoutLauncher + 1;
        }

        foreach (var k in _launchers.Where(kv => now - kv.Value.LastSeen > Recent).Select(kv => kv.Key).ToList())
            _launchers.Remove(k);
        Update();
    }

    /// <summary>
    /// Une commande courte peut finir entre deux passages du scanner sans que son shell soit vu : un lanceur reconnu
    /// dans les 10 minutes qui précèdent suffit donc. Si Claude change vraiment sa façon de lancer les commandes,
    /// plus aucun lanceur n'est reconnu et l'alerte part quand même.
    /// </summary>
    internal static bool CoversFile(DateTime file, DateTime created, DateTime lastSeen) =>
        file >= created.AddSeconds(-3) && file <= lastSeen + Recent;

    void Update() =>
        State = _filesWithoutLauncher >= Needed ? ClaudeCompatState.CommandsNotRecognized
              : _jobsWithoutFile >= Needed ? ClaudeCompatState.OutputNotFound
              : ClaudeCompatState.Ok;

    public static string Describe(ClaudeCompatState s, string? claudeVersion)
    {
        string v = claudeVersion != null ? $" {claudeVersion}" : "";
        return s switch
        {
            ClaudeCompatState.CommandsNotRecognized => L.T(
                $"Claude Code{v} lance ses commandes d'une nouvelle façon : BgWatch ne les reconnaît plus.",
                $"Claude Code{v} launches its commands in a new way: BgWatch no longer recognizes them."),
            ClaudeCompatState.OutputNotFound => L.T(
                $"Claude Code{v} range la sortie de ses commandes ailleurs : plus de pourcentages pour Claude.",
                $"Claude Code{v} stores command output somewhere new: no more progress for Claude."),
            _ => "",
        };
    }

    /// <summary>Page « nouveau signalement » GitHub préremplie (versions seulement, aucune donnée personnelle).</summary>
    public static string IssueUrl(ClaudeCompatState s, string? claudeVersion)
    {
        string title = $"Claude Code {claudeVersion ?? "?"} : {s}";
        string body =
            $"BgWatch: {AppInfo.VersionText}\nClaude Code: {claudeVersion ?? "?"}\nWindows: {Environment.OSVersion.Version}\nProblem: {s}\n";
        return $"https://github.com/{AppInfo.Repo}/issues/new?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";
    }
}
