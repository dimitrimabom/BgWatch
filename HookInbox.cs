using System.Text.Json;

namespace BgWatch;

/// <summary>
/// Reçoit ce que le hook PreToolUse de Claude Code dépose dans %USERPROFILE%\.bgwatch\hooks :
/// la commande exacte et sa description, juste avant que Claude ne la lance.
/// Chaque fichier est lu puis supprimé aussitôt. Voir ClaudeHooks pour l'installation du hook.
/// </summary>
internal sealed class HookInbox
{
    public sealed record Event(DateTime TimeUtc, string Command, string? Description, string? Cwd = null)
    {
        /// <summary>Nom du projet (dossier de travail de Claude), ex. « bgwatch ».</summary>
        public string? Project => string.IsNullOrWhiteSpace(Cwd) ? null : Path.GetFileName(Cwd.TrimEnd('\\', '/'));
    }

    public static string Dir => Path.Combine(Settings.Dir, "hooks");

    readonly List<Event> _events = new();
    readonly Dictionary<string, (Event Event, DateTime Used)> _assigned = new();

    public void Poll()
    {
        if (!Directory.Exists(Dir)) return;
        var now = DateTime.UtcNow;
        foreach (var path in Directory.EnumerateFiles(Dir, "*.json"))
        {
            try
            {
                var fi = new FileInfo(path);
                if (now - fi.LastWriteTimeUtc < TimeSpan.FromMilliseconds(400)) continue; // encore en cours d'écriture
                if (now - fi.CreationTimeUtc < TimeSpan.FromMinutes(5))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    if (doc.RootElement.TryGetProperty("tool_input", out var input)
                        && input.TryGetProperty("command", out var cmd) && cmd.GetString() is string command)
                    {
                        string? desc = input.TryGetProperty("description", out var d) ? d.GetString() : null;
                        string? cwd = doc.RootElement.TryGetProperty("cwd", out var cw) ? cw.GetString() : null;
                        var ev = new Event(fi.CreationTimeUtc, command, string.IsNullOrWhiteSpace(desc) ? null : desc.Trim(), cwd);
                        _events.Add(ev);
                        Seen.Add(ev);
                        if (Seen.Count > 50) Seen.RemoveAt(0);
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
            try { File.Delete(path); } catch { }
        }
        _events.RemoveAll(e => now - e.TimeUtc > TimeSpan.FromMinutes(3));
        foreach (var k in _assigned.Where(kv => now - kv.Value.Used > TimeSpan.FromMinutes(30)).Select(kv => kv.Key).ToList())
            _assigned.Remove(k);
    }

    /// <summary>Évènements pas encore rattachés à un processus (pour retrouver les commandes orphelines).</summary>
    public IReadOnlyList<Event> Unassigned => _events;

    /// <summary>Diagnostic (--dump) : tous les évènements reçus.</summary>
    internal readonly List<Event> Seen = new();

    public void Assign(string key, Event e)
    {
        _events.Remove(e);
        _assigned[key] = (e, DateTime.UtcNow);
    }

    /// <summary>L'évènement du hook qui correspond au shell lanceur de Claude créé à cet instant (le plus proche, une seule fois).</summary>
    /// <param name="programExe">Programme réellement lancé (ex. « python.exe ») : l'évènement retenu doit le citer.
    /// null pour une commande interne du shell, qu'on ne peut pas vérifier.</param>
    public Event? Match(string hostKey, long hostCreationFileTime, string? programExe = null)
    {
        if (_assigned.TryGetValue(hostKey, out var a))
        {
            _assigned[hostKey] = (a.Event, DateTime.UtcNow);
            return a.Event;
        }
        var t = DateTime.FromFileTimeUtc(hostCreationFileTime);
        Event? best = null;
        double bestD = double.MaxValue;
        foreach (var e in _events)
        {
            double d = (t - e.TimeUtc).TotalSeconds; // le hook part juste avant le lancement de la commande
            if (d is not (>= -4 and <= 8) || Math.Abs(d) >= bestD) continue;
            // Plusieurs commandes peuvent démarrer ensemble : on n'attribue jamais une description qui ne cite pas le programme.
            if (programExe != null && !Scanner.CommandWords(e.Command)
                    .Contains(Path.GetFileNameWithoutExtension(programExe), StringComparer.OrdinalIgnoreCase)) continue;
            best = e; bestD = Math.Abs(d);
        }
        if (best != null)
        {
            _events.Remove(best);
            _assigned[hostKey] = (best, DateTime.UtcNow);
        }
        return best;
    }
}
