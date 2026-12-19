using System.Text.Json;
using System.Text.RegularExpressions;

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
    readonly List<ClaudeAttention> _attention = new();
    readonly HashSet<string> _activeSessions = new();

    /// <summary>Sessions qui attendent l'utilisateur, reçues depuis le dernier appel.</summary>
    public List<ClaudeAttention> TakeAttention() { var l = _attention.ToList(); _attention.Clear(); return l; }

    /// <summary>Sessions qui ont lancé un outil depuis le dernier appel : elles n'attendent plus.</summary>
    public List<string> TakeActiveSessions() { var l = _activeSessions.ToList(); _activeSessions.Clear(); return l; }

    /// <summary>Lit un évènement de notification ; null s'il ne signifie pas « Claude attend l'utilisateur ».</summary>
    internal static ClaudeAttention? ParseNotification(JsonElement root, DateTime timeUtc)
    {
        if (!root.TryGetProperty("hook_event_name", out var ev) || ev.GetString() != "Notification") return null;
        string type = root.TryGetProperty("notification_type", out var t) ? t.GetString() ?? "" : "";
        string message = root.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
        bool waiting = type.Length > 0
            ? ClaudeHooks.NotificationMatcher.Split('|').Contains(type)
            : message.Contains("permission", StringComparison.OrdinalIgnoreCase); // anciennes versions : pas de type
        if (!waiting) return null;
        string session = root.TryGetProperty("session_id", out var s) ? s.GetString() ?? "" : "";
        string? cwd = root.TryGetProperty("cwd", out var c) ? c.GetString() : null;
        return new ClaudeAttention(session, cwd, message, type, timeUtc);
    }
    readonly Dictionary<string, (Event Event, DateTime Used)> _assigned = new();
    // Gardés plus longtemps et jamais consommés : une même commande de Claude peut lancer plusieurs processus.
    readonly List<Event> _recent = new();
    static readonly TimeSpan RecentFor = TimeSpan.FromMinutes(15);

    internal void Add(Event ev)
    {
        _events.Add(ev);
        _recent.Add(ev);
    }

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
                    if (ParseNotification(doc.RootElement, fi.CreationTimeUtc) is { } att) _attention.Add(att);
                    else if (doc.RootElement.TryGetProperty("session_id", out var sid) && sid.GetString() is { Length: > 0 } sids) _activeSessions.Add(sids);
                    if (doc.RootElement.TryGetProperty("tool_input", out var input)
                        && input.TryGetProperty("command", out var cmd) && cmd.GetString() is string command)
                    {
                        string? desc = input.TryGetProperty("description", out var d) ? d.GetString() : null;
                        string? cwd = doc.RootElement.TryGetProperty("cwd", out var cw) ? cw.GetString() : null;
                        var ev = new Event(fi.CreationTimeUtc, command, string.IsNullOrWhiteSpace(desc) ? null : desc.Trim(), cwd);
                        Add(ev);
                        Seen.Add(ev);
                        if (Seen.Count > 50) Seen.RemoveAt(0);
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
            try { File.Delete(path); } catch { }
        }
        _events.RemoveAll(e => now - e.TimeUtc > TimeSpan.FromMinutes(3));
        _recent.RemoveAll(e => now - e.TimeUtc > RecentFor);
        foreach (var k in _assigned.Where(kv => now - kv.Value.Used > TimeSpan.FromMinutes(30)).Select(kv => kv.Key).ToList())
            _assigned.Remove(k);
    }

    /// <summary>
    /// Description pour un processus détaché de Claude (Git Bash casse le lien de parenté) :
    /// la commande de Claude doit contenir celle du processus, dans le même projet, peu avant son démarrage.
    /// </summary>
    /// <param name="title">Commande du processus, ex. « bash "/c/Program Files/nodejs/npm" run build ».</param>
    public Event? Describe(string title, string? cwd, DateTime startedUtc)
    {
        string wanted = Simplify(title);
        if (!wanted.Contains(' ') || string.IsNullOrWhiteSpace(cwd)) return null; // « node » seul : trop vague
        string dir = cwd.TrimEnd('\\', '/');
        string folder = Path.GetFileName(dir);
        var rx = new Regex(@"(?<![\w.-])" + Regex.Escape(wanted) + @"(?![\w:.-])", RegexOptions.IgnoreCase);
        Event? best = null;
        foreach (var e in _recent)
        {
            if (e.Description == null || e.TimeUtc > startedUtc.AddSeconds(4) || startedUtc - e.TimeUtc > RecentFor) continue;
            if (!rx.IsMatch(Simplify(e.Command))) continue;
            bool sameProject = string.Equals(e.Cwd?.TrimEnd('\\', '/'), dir, StringComparison.OrdinalIgnoreCase)
                || (folder.Length > 0 && Regex.IsMatch(e.Command, @"(?<![\w.-])" + Regex.Escape(folder) + @"(?![\w.-])", RegexOptions.IgnoreCase));
            if (sameProject && (best == null || e.TimeUtc > best.TimeUtc)) best = e;
        }
        return best;
    }

    static string Simplify(string command)
    {
        string s = Regex.Replace(command.Trim(), @"^(?:ba)?sh\s+(?:""[^""]*/([^""/]+)""|\S*/(\S+))", "$1$2");
        return Regex.Replace(s, @"[ \t]+", " ");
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
