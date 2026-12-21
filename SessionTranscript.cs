using System.Text.Json;

namespace BgWatch;

/// <summary>
/// Dernier signe de vie d'une conversation Claude Code d'après son journal (<c>~/.claude/projects/*/&lt;session&gt;.jsonl</c>) :
/// date de la dernière entrée « user » ou « assistant » (réponse à une question, résultat d'un outil autorisé…).
/// Ne lit que la fin du fichier et seulement les champs « type » et « timestamp », jamais le texte.
/// Sert à retirer « Claude attend votre réponse » dès que l'utilisateur a répondu, sans attendre la fin du travail de Claude.
/// </summary>
internal static class SessionTranscript
{
    const int TailBytes = 96 * 1024;
    internal static string? RootOverride; // tests

    static string Root => RootOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
    static readonly Dictionary<string, string> Paths = new();

    static string? Find(string sessionId)
    {
        if (sessionId.Length == 0 || sessionId.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0) return null;
        if (Paths.TryGetValue(sessionId, out var p) && File.Exists(p)) return p;
        try
        {
            if (!Directory.Exists(Root)) return null;
            foreach (var dir in Directory.EnumerateDirectories(Root))
            {
                string f = Path.Combine(dir, sessionId + ".jsonl");
                if (File.Exists(f)) { Paths[sessionId] = f; return f; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Date (UTC) de la dernière entrée user/assistant de la conversation ; null si le journal est introuvable.</summary>
    public static DateTime? LastActivityUtc(string sessionId)
    {
        string? path = Find(sessionId);
        if (path == null) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long start = Math.Max(0, fs.Length - TailBytes);
            fs.Seek(start, SeekOrigin.Begin);
            using var sr = new StreamReader(fs);
            string text = sr.ReadToEnd();
            DateTime? last = null;
            var lines = text.Split('\n');
            for (int i = start > 0 ? 1 : 0; i < lines.Length; i++) // la première ligne peut être coupée
            {
                string l = lines[i];
                if (l.Length < 2 || l[0] != '{') continue;
                try
                {
                    using var doc = JsonDocument.Parse(l);
                    var r = doc.RootElement;
                    if (!r.TryGetProperty("type", out var t) || t.GetString() is not ("user" or "assistant")) continue;
                    if (!r.TryGetProperty("timestamp", out var ts) || !ts.TryGetDateTime(out var dt)) continue;
                    dt = dt.ToUniversalTime();
                    if (last == null || dt > last) last = dt;
                }
                catch (JsonException) { }
            }
            return last;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
