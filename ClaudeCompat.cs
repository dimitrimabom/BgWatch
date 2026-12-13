using System.Text.RegularExpressions;

namespace BgWatch;

public enum ClaudeCompatState { Ok, CommandsNotRecognized, OutputNotFound }

/// <summary>
/// Vérifie que BgWatch comprend toujours la façon dont Claude Code lance ses commandes.
/// Deux signaux, indépendants des marqueurs internes :
///  - Claude crée des fichiers .output (une commande vient d'être lancée) mais aucun shell lanceur reconnu n'apparaît
///    → Claude a changé sa façon de lancer les commandes ;
///  - des shells lanceurs apparaissent mais plus aucun fichier .output ne leur correspond
///    → Claude a déplacé ou renommé ses fichiers de sortie.
/// Il faut 5 échecs de suite pour alerter, et un seul succès pour revenir à la normale.
/// </summary>
internal sealed partial class ClaudeCompat
{
    const int Needed = 5;
    static readonly TimeSpan Settle = TimeSpan.FromSeconds(8);

    readonly DateTime _startUtc = DateTime.UtcNow;
    readonly List<DateTime> _launchers = new();
    readonly HashSet<long> _seenLaunchers = new();
    readonly Queue<DateTime> _pendingLaunchers = new();
    readonly HashSet<string> _seenFiles = new(StringComparer.OrdinalIgnoreCase);
    readonly Queue<DateTime> _pendingFiles = new();
    int _filesWithoutLauncher, _launchersWithoutFile;
    long _tick;

    public ClaudeCompatState State { get; private set; } = ClaudeCompatState.Ok;
    public string? ClaudeCodeVersion { get; private set; }

    [GeneratedRegex(@"claude-code[\\/](\d+\.\d+\.\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionRx();

    /// <summary>Un shell lanceur de Claude a été vu (appelé une fois par tick et par shell).</summary>
    public void NoteLauncher(long creationFileTime)
    {
        if (!_seenLaunchers.Add(creationFileTime)) return;
        var t = DateTime.FromFileTimeUtc(creationFileTime);
        if (t < _startUtc) return;
        _launchers.Add(t);
        _pendingLaunchers.Enqueue(t);
        if (_launchers.Count > 200) _launchers.RemoveRange(0, 100);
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

        var files = ClaudeTasks.RecentFiles();
        foreach (var (path, created) in files)
            if (created >= _startUtc && _seenFiles.Add(path)) _pendingFiles.Enqueue(created);

        var now = DateTime.UtcNow;

        // Fichier de sortie créé : un lanceur reconnu est-il apparu juste après ?
        while (_pendingFiles.Count > 0 && now - _pendingFiles.Peek() > Settle)
        {
            var c = _pendingFiles.Dequeue();
            bool matched = _launchers.Any(l => (l - c).TotalSeconds is >= -1 and <= 6);
            _filesWithoutLauncher = matched ? 0 : _filesWithoutLauncher + 1;
        }

        // Lanceur reconnu : un fichier de sortie a-t-il été créé juste avant ?
        while (_pendingLaunchers.Count > 0 && now - _pendingLaunchers.Peek() > Settle)
        {
            var l = _pendingLaunchers.Dequeue();
            bool matched = files.Any(f => (l - f.Created).TotalSeconds is >= -1 and <= 5);
            _launchersWithoutFile = matched ? 0 : _launchersWithoutFile + 1;
        }

        State = _filesWithoutLauncher >= Needed ? ClaudeCompatState.CommandsNotRecognized
              : _launchersWithoutFile >= Needed ? ClaudeCompatState.OutputNotFound
              : ClaudeCompatState.Ok;
    }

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
