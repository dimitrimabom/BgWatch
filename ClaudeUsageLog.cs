using System.Text;
using System.Text.Json;

namespace BgWatch;

/// <summary>Une réponse de Claude lue dans les journaux de Claude Code.</summary>
internal sealed record UsageEntry(string Id, DateTime Utc, string SessionId, string? Project, string Model, double Cost, long ContextTokens);

/// <summary>
/// Lecture incrémentale de journaux JSONL : chaque fichier est repris là où il s'était arrêté, seules les lignes
/// complètes sont lues, et l'on ne garde que les réponses des derniers jours. Partagé par Claude et Antigravity.
/// </summary>
internal abstract class JsonlUsageLog
{
    protected readonly string Root;
    readonly TimeSpan _keep;
    readonly Dictionary<string, long> _offsets = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, UsageEntry> _entries = new();

    protected JsonlUsageLog(string root, TimeSpan? keep)
    {
        Root = root;
        _keep = keep ?? TimeSpan.FromDays(8);
    }

    public bool Exists => Directory.Exists(Root);

    /// <summary>Fichiers à lire sous <see cref="Root"/>.</summary>
    protected abstract IEnumerable<string> Files();

    /// <summary>Une ligne de journal ; <paramref name="path"/> sert d'identifiant de conversation si besoin.</summary>
    protected abstract UsageEntry? Parse(ReadOnlySpan<byte> line, string path);

    /// <summary>Lit ce qui a été ajouté depuis le dernier appel et renvoie les réponses des derniers jours.</summary>
    public IReadOnlyList<UsageEntry> Refresh(DateTime utcNow)
    {
        if (!Exists) return [];
        DateTime since = utcNow - _keep;
        IEnumerable<string> files;
        try { files = Files().ToList(); }
        catch (Exception ex) { Log.Error(ex); return Snapshot(since); }

        foreach (var f in files)
        {
            try
            {
                if (File.GetLastWriteTimeUtc(f) < since) continue;
                ReadNew(f);
            }
            catch (IOException) { /* fichier en cours d'écriture : on réessaiera */ }
            catch (Exception ex) { Log.Error(ex); }
        }
        foreach (var k in _entries.Where(e => e.Value.Utc < since).Select(e => e.Key).ToList()) _entries.Remove(k);
        return Snapshot(since);
    }

    List<UsageEntry> Snapshot(DateTime since) => _entries.Values.Where(e => e.Utc >= since).OrderBy(e => e.Utc).ToList();

    void ReadNew(string path)
    {
        _offsets.TryGetValue(path, out long offset);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length < offset) offset = 0; // fichier réécrit
        if (fs.Length == offset) return;
        fs.Seek(offset, SeekOrigin.Begin);

        // Lignes complètes seulement : une ligne en cours d'écriture sera relue au prochain passage.
        var buf = new byte[64 * 1024];
        var line = new MemoryStream();
        long pos = offset, lastComplete = offset;
        int n;
        while ((n = fs.Read(buf, 0, buf.Length)) > 0)
        {
            int start = 0;
            for (int i = 0; i < n; i++)
            {
                if (buf[i] != (byte)'\n') continue;
                line.Write(buf, start, i - start);
                // Une même réponse peut être écrite sur plusieurs lignes : la dernière gagne.
                if (Parse(line.GetBuffer().AsSpan(0, (int)line.Length), path) is UsageEntry e) _entries[e.Id] = e;
                line.SetLength(0);
                start = i + 1;
                lastComplete = pos + i + 1;
            }
            line.Write(buf, start, n - start);
            pos += n;
        }
        _offsets[path] = lastComplete;
    }

    protected static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    protected static long Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;
}

/// <summary>
/// Lit la consommation de Claude Code dans ses journaux (<c>~/.claude/projects/**/*.jsonl</c>), sans jamais lire le texte
/// des conversations : seulement l'horodatage, le modèle, le dossier et les compteurs de tokens de chaque réponse.
/// </summary>
internal sealed class ClaudeUsageLog : JsonlUsageLog
{
    public ClaudeUsageLog(string? root = null, TimeSpan? keep = null)
        : base(root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects"), keep) { }

    protected override IEnumerable<string> Files() => Directory.EnumerateFiles(Root, "*.jsonl", SearchOption.AllDirectories);

    static readonly byte[] UsageKey = Encoding.UTF8.GetBytes("\"usage\"");
    static readonly byte[] AssistantKey = Encoding.UTF8.GetBytes("\"assistant\"");

    protected override UsageEntry? Parse(ReadOnlySpan<byte> line, string path) =>
        // Filtre rapide avant d'analyser le JSON : la plupart des lignes ne sont pas des réponses.
        line.IndexOf(UsageKey) < 0 || line.IndexOf(AssistantKey) < 0 ? null : TryParse(line);

    /// <summary>Extrait une réponse d'une ligne de journal ; null si la ligne n'en est pas une.</summary>
    internal static UsageEntry? TryParse(ReadOnlySpan<byte> line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line.ToArray());
            var root = doc.RootElement;
            if (Str(root, "type") != "assistant") return null;
            if (!root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object) return null;
            if (!msg.TryGetProperty("usage", out var u) || u.ValueKind != JsonValueKind.Object) return null;
            string model = Str(msg, "model") ?? "";
            if (model.Length == 0 || model.StartsWith('<')) return null; // <synthetic> : message local, rien de consommé
            if (!DateTime.TryParse(Str(root, "timestamp"), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var ts)) return null;
            string id = Str(msg, "id") ?? Str(root, "requestId") ?? Str(root, "uuid") ?? "";
            if (id.Length == 0) return null;

            long input = Num(u, "input_tokens"), output = Num(u, "output_tokens"), read = Num(u, "cache_read_input_tokens");
            long created = Num(u, "cache_creation_input_tokens"), w5 = created, w1 = 0;
            if (u.TryGetProperty("cache_creation", out var cc) && cc.ValueKind == JsonValueKind.Object)
            {
                w5 = Num(cc, "ephemeral_5m_input_tokens");
                w1 = Num(cc, "ephemeral_1h_input_tokens");
                if (w5 + w1 == 0) w5 = created;
            }
            bool fast = Str(u, "speed") == "fast";
            double cost = QuotaPricing.Cost(model, input, w5, w1, read, output, fast);
            return new UsageEntry(id, ts, Str(root, "sessionId") ?? "", Str(root, "cwd"), model, cost, input + w5 + w1 + read);
        }
        catch (JsonException) { return null; }
    }
}
