using System.Text;
using System.Text.Json;

namespace BgWatch;

/// <summary>Ce qu'un agent annonce à BgWatch par le serveur MCP (2.12) : début, avancement, fin d'une tâche, ou attente de l'utilisateur.</summary>
internal sealed record AgentEvent(string Op, string Id, string Agent, DateTime TimeUtc,
    string? Title = null, string? Detail = null, double? Percent = null, string? Status = null, string? Project = null);

/// <summary>
/// Reçoit les annonces des agents, déposées par <see cref="McpServer"/> dans %USERPROFILE%\.bgwatch\agents (un fichier par
/// message, lu puis supprimé), et en tient la liste des tâches annoncées. Tout reste sur ce PC.
/// </summary>
internal sealed class AgentInbox
{
    /// <summary>Réservé aux tests : un autre dossier, pour qu'ils n'écrivent jamais dans la vraie boîte de BgWatch.</summary>
    internal static string? DirOverride;
    public static string Dir => DirOverride ?? Path.Combine(Settings.Dir, "agents");

    /// <summary>Sans nouvelle de l'agent depuis ce délai, la tâche est considérée comme abandonnée.</summary>
    static readonly TimeSpan Abandoned = TimeSpan.FromMinutes(30);
    /// <summary>Un fichier plus vieux que cela (BgWatch n'était pas ouvert) n'est plus d'actualité.</summary>
    static readonly TimeSpan Stale = TimeSpan.FromMinutes(10);

    internal sealed class Task
    {
        public required string Id, Agent, Title;
        public string? Detail, Project;
        public double? Percent;
        public DateTime StartedAt, LastSeenUtc;
    }

    readonly Dictionary<string, Task> _tasks = new();
    readonly List<JobSnapshot> _ended = new();
    readonly Dictionary<string, ClaudeAttention> _waiting = new();
    /// <summary>Dernier message reçu (affiché dans les réglages pour vérifier que le branchement marche).</summary>
    public DateTime? LastMessageUtc { get; private set; }
    public string? LastAgent { get; private set; }

    public sealed record Result(List<JobSnapshot> Running, List<JobSnapshot> Finished, List<ClaudeAttention> Attention, List<string> Answered);

    // ── Lecture d'un message ────────────────────────────────────────────────────────────────────────

    const int MaxTitle = 120, MaxDetail = 200, MaxMessage = 300, MaxId = 64;

    /// <summary>Texte court, sans caractères de contrôle, sans secret reconnaissable ; null s'il est vide.</summary>
    internal static string? Clean(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var sb = new StringBuilder(s.Length);
        foreach (char c in s) sb.Append(char.IsControl(c) ? ' ' : c);
        string t = Secrets.Redact(sb.ToString().Trim());
        return t.Length <= max ? t : t[..(max - 1)] + "…";
    }

    /// <summary>Lit un message ; null s'il est mal formé (jamais d'exception).</summary>
    internal static AgentEvent? Parse(string json, DateTime timeUtc)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            string? Str(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            string op = Str("op") ?? "";
            if (op is not ("start" or "update" or "end" or "needs_input")) return null;
            string id = new string((Str("id") ?? "").Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(MaxId).ToArray());
            if (id.Length == 0) return null;
            double? pct = r.TryGetProperty("percent", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var d) && !double.IsNaN(d)
                ? Math.Clamp(d, 0, 100) : null;
            string status = Str("status") is "failure" or "cancelled" ? Str("status")! : "success";
            return new AgentEvent(op, id, Clean(Str("agent"), 40) ?? "Agent", timeUtc,
                Clean(Str("title"), MaxTitle), Clean(Str("detail"), MaxDetail), pct, op == "end" ? status : null, Clean(Str("project"), 60));
        }
        catch (JsonException) { return null; }
    }

    // ── Effet d'un message ──────────────────────────────────────────────────────────────────────────

    internal void Apply(AgentEvent e)
    {
        LastMessageUtc = e.TimeUtc;
        LastAgent = e.Agent;
        string waitKey = "agent:" + e.Id;
        // Tout nouveau message de l'agent prouve qu'il a repris : il n'attend plus.
        bool answered = _waiting.Remove(waitKey) && e.Op != "needs_input";
        if (answered) _answered.Add(waitKey);
        switch (e.Op)
        {
            case "start":
                _tasks[e.Id] = new Task
                {
                    Id = e.Id, Agent = e.Agent, Title = e.Title ?? L.T("Tâche d'un agent", "Agent task"), Detail = e.Detail,
                    Project = e.Project, Percent = e.Percent, StartedAt = e.TimeUtc.ToLocalTime(), LastSeenUtc = e.TimeUtc,
                };
                break;
            case "update":
                if (!_tasks.TryGetValue(e.Id, out var t))
                {
                    // Mise à jour d'une tâche jamais annoncée (BgWatch lancé entre-temps) : on la crée.
                    t = _tasks[e.Id] = new Task { Id = e.Id, Agent = e.Agent, Title = e.Title ?? L.T("Tâche d'un agent", "Agent task"),
                        Project = e.Project, StartedAt = e.TimeUtc.ToLocalTime(), LastSeenUtc = e.TimeUtc };
                }
                if (e.Title != null) t.Title = e.Title;
                if (e.Detail != null) t.Detail = e.Detail;
                if (e.Percent != null) t.Percent = e.Percent;
                t.LastSeenUtc = e.TimeUtc;
                break;
            case "end":
                if (_tasks.Remove(e.Id, out var done)) _ended.Add(Snapshot(done, e.TimeUtc.ToLocalTime(), e.Status ?? "success", e.Detail));
                break;
            case "needs_input":
                _waiting[waitKey] = new ClaudeAttention(waitKey, e.Project, e.Detail ?? e.Title ?? "", "agent_needs_input", e.TimeUtc) { Agent = e.Agent };
                _newAttention.Add(_waiting[waitKey]);
                break;
        }
    }

    readonly List<ClaudeAttention> _newAttention = new();
    readonly List<string> _answered = new();

    static JobSnapshot Snapshot(Task t, DateTime? ended, string status, string? summary)
    {
        bool failed = status == "failure";
        return new JobSnapshot
        {
            Key = "agent:" + t.Id,
            Title = t.Title,
            CommandLine = t.Detail ?? t.Title,
            ExeName = "agent",
            ShellName = t.Agent + (t.Project is string p ? " · " + p : ""),
            StartedAt = t.StartedAt,
            EndedAt = ended,
            ExitCode = ended == null ? null : failed ? 1u : 0u,
            State = ended == null ? JobState.Running : failed ? JobState.Failed : status == "cancelled" ? JobState.Unknown : JobState.Succeeded,
            Progress = ended == null && (t.Percent != null || t.Detail != null) ? new ProgressInfo(t.Percent, null, null, t.Detail) : null,
            FromAgent = true,
            HasDescription = true,
            Cwd = t.Project,
            LastLines = ended != null && summary != null ? [summary] : null,
        };
    }

    /// <summary>Lit les nouveaux messages et rend l'état courant des tâches annoncées.</summary>
    public Result Poll()
    {
        var now = DateTime.UtcNow;
        if (Directory.Exists(Dir))
        {
            foreach (var path in Directory.EnumerateFiles(Dir, "*.json").OrderBy(p => p, StringComparer.Ordinal).Take(200))
            {
                try
                {
                    var fi = new FileInfo(path);
                    if (now - fi.LastWriteTimeUtc < TimeSpan.FromMilliseconds(300)) continue; // encore en cours d'écriture
                    if (now - fi.CreationTimeUtc < Stale && fi.Length <= 8192 && Parse(File.ReadAllText(path), fi.CreationTimeUtc) is { } ev) Apply(ev);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                try { File.Delete(path); } catch { }
            }
        }
        // Un agent qui ne donne plus signe de vie : tâche abandonnée.
        foreach (var t in _tasks.Values.Where(t => now - t.LastSeenUtc > Abandoned).ToList())
        {
            _tasks.Remove(t.Id);
            _ended.Add(Snapshot(t, now.ToLocalTime(), "cancelled", L.T("Plus de nouvelles de l'agent", "No news from the agent")));
        }
        foreach (var k in _waiting.Where(kv => now - kv.Value.TimeUtc > TimeSpan.FromMinutes(20)).Select(kv => kv.Key).ToList()) { _waiting.Remove(k); _answered.Add(k); }

        var res = new Result(_tasks.Values.OrderBy(t => t.StartedAt).Select(t => Snapshot(t, null, "", null)).ToList(),
            _ended.ToList(), _newAttention.ToList(), _answered.ToList());
        _ended.Clear(); _newAttention.Clear(); _answered.Clear();
        return res;
    }
}
