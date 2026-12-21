using System.Text;
using System.Text.Json;

namespace BgWatch;

/// <summary>Une fenêtre de limite que Codex a écrite dans son journal : % utilisé, durée en minutes, remise à zéro.</summary>
internal sealed record CodexWindow(double UsedPercent, int Minutes, DateTime? ResetsAt);

/// <summary>Les limites de Codex à un instant donné, telles qu'il les a lui-même notées dans la session.</summary>
internal sealed record CodexLimits(DateTime At, CodexWindow[] Windows, string? Plan);

/// <summary>
/// Codex (l'agent d'OpenAI) écrit dans chacune de ses sessions (<c>~/.codex/sessions/AAAA/MM/JJ/rollout-*.jsonl</c>) les
/// limites que le serveur lui renvoie : % utilisé, durée de la fenêtre, heure de remise à zéro. C'est le chiffre exact,
/// sans estimation et sans rien saisir. On ne lit que ces compteurs, jamais le texte des conversations.
/// </summary>
internal sealed class CodexUsageLog
{
    readonly string _root;
    public CodexUsageLog(string? root = null) =>
        _root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "sessions");

    public bool Exists => Directory.Exists(_root);

    const int TailBytes = 512 * 1024;
    static readonly byte[] Key = Encoding.UTF8.GetBytes("\"rate_limits\"");

    /// <summary>Les limites les plus récentes parmi les sessions des derniers jours, ou null.</summary>
    public CodexLimits? Latest(DateTime utcNow)
    {
        if (!Exists) return null;
        CodexLimits? best = null;
        try
        {
            var files = new DirectoryInfo(_root).EnumerateFiles("rollout-*.jsonl", SearchOption.AllDirectories)
                .Where(f => f.LastWriteTimeUtc >= utcNow.AddDays(-8)).OrderByDescending(f => f.LastWriteTimeUtc).Take(6);
            foreach (var f in files)
            {
                var l = LastIn(f.FullName);
                if (l != null && (best == null || l.At > best.At)) best = l;
            }
        }
        catch (Exception ex) { Log.Error(ex); }
        return best;
    }

    static CodexLimits? LastIn(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long start = Math.Max(0, fs.Length - TailBytes);
            fs.Seek(start, SeekOrigin.Begin);
            var buf = new byte[fs.Length - start];
            int read = 0, n;
            while (read < buf.Length && (n = fs.Read(buf, read, buf.Length - read)) > 0) read += n;
            var span = buf.AsSpan(0, read);
            CodexLimits? last = null;
            int from = 0;
            while (from < span.Length)
            {
                int nl = span[from..].IndexOf((byte)'\n');
                var line = nl < 0 ? span[from..] : span.Slice(from, nl);
                from += nl < 0 ? span.Length - from : nl + 1;
                if (line.IndexOf(Key) < 0) continue;
                var l = TryParse(line);
                if (l != null) last = l;
            }
            return last;
        }
        catch (IOException) { return null; }
    }

    /// <summary>Une ligne de journal ; null si elle ne porte pas de limites exploitables.</summary>
    internal static CodexLimits? TryParse(ReadOnlySpan<byte> line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line.ToArray());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            JsonElement rl;
            if (root.TryGetProperty("payload", out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("rate_limits", out rl)) { }
            else if (!root.TryGetProperty("rate_limits", out rl)) return null;
            if (rl.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("timestamp", out var ts) || !DateTime.TryParse(ts.GetString(), null,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at)) return null;
            var ws = new List<CodexWindow>();
            foreach (var name in new[] { "primary", "secondary" })
            {
                if (!rl.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object) continue;
                if (!w.TryGetProperty("used_percent", out var up) || up.ValueKind != JsonValueKind.Number) continue;
                int minutes = w.TryGetProperty("window_minutes", out var wm) && wm.ValueKind == JsonValueKind.Number ? wm.GetInt32() : 0;
                DateTime? reset = w.TryGetProperty("resets_at", out var ra) && ra.ValueKind == JsonValueKind.Number
                    ? DateTimeOffset.FromUnixTimeSeconds(ra.GetInt64()).UtcDateTime : null;
                ws.Add(new CodexWindow(Math.Clamp(up.GetDouble(), 0, 1000), minutes, reset));
            }
            if (ws.Count == 0) return null;
            string? plan = rl.TryGetProperty("plan_type", out var pt) && pt.ValueKind == JsonValueKind.String ? pt.GetString() : null;
            return new CodexLimits(at, ws.ToArray(), plan);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentOutOfRangeException or FormatException or InvalidOperationException) { return null; }
    }
}

/// <summary>Codex : les limites exactes lues dans ses sessions. Aucun relevé à saisir, aucun calibrage.</summary>
internal sealed class CodexQuotaProvider : IQuotaProvider
{
    readonly CodexUsageLog _log;
    public CodexQuotaProvider(CodexUsageLog? log = null) => _log = log ?? new CodexUsageLog();

    public string Id => "codex";
    public string Name => "Codex";
    public bool IsAvailable => _log.Exists;

    public QuotaReport Read(IReadOnlyList<QuotaSnapshot> snapshots, DateTime nowUtc, string? plan) => Build(_log.Latest(nowUtc), nowUtc);

    internal static QuotaReport Build(CodexLimits? l, DateTime now)
    {
        var five = l?.Windows.Where(w => w.Minutes is > 0 and <= 360).OrderBy(w => w.Minutes).FirstOrDefault();
        var week = l?.Windows.Where(w => w.Minutes > 360 || w.Minutes == 0).OrderByDescending(w => w.Minutes).FirstOrDefault();
        string? plan = l?.Plan is { Length: > 0 } p ? char.ToUpperInvariant(p[0]) + p[1..] : null;
        return new QuotaReport(State(QuotaKind.FiveHour, five, l, now, TimeSpan.FromHours(5)),
            State(QuotaKind.SevenDay, week, l, now, TimeSpan.FromDays(7)), null,
            plan ?? L.T("chiffres exacts", "exact figures"), l != null, true, "Codex", "codex", five != null);
    }

    static QuotaWindowState State(QuotaKind kind, CodexWindow? w, CodexLimits? l, DateTime now, TimeSpan len)
    {
        if (w == null || l == null) return new QuotaWindowState(kind, null, false, null, null, 0, null);
        if (w.ResetsAt is DateTime r && r <= now)   // la fenêtre est finie depuis le dernier relevé : on repart de zéro
            return new QuotaWindowState(kind, 0, true, null, null, 0, null);
        TimeSpan span = w.Minutes > 0 ? TimeSpan.FromMinutes(w.Minutes) : len;
        DateTime? limit = w.ResetsAt is DateTime reset ? QuotaEstimator.LimitAt(w.UsedPercent, reset - span, now, reset) : null;
        return new QuotaWindowState(kind, w.UsedPercent, false, w.ResetsAt, l.At, 0, limit);
    }
}
