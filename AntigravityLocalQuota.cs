using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace BgWatch;

/// <summary>
/// Quota exact d'Antigravity : quand l'IDE ou <c>agy</c> tourne, il garde sur ce PC un serveur local (adresse 127.0.0.1) dont
/// l'adresse est notée dans <c>~/.gemini/antigravity/daemon/hub_*.json</c>. Sa réponse « GetUserStatus » donne, pour chaque
/// modèle, la part qui reste et l'heure du renouvellement. Rien ne sort du PC et le jeton local du fichier n'est ni affiché,
/// ni copié. Interface non documentée par Google : si elle change, la lecture s'arrête sans rien inventer.
/// </summary>
internal static class AntigravityLocalQuota
{
    internal const string Source = "local";
    static readonly TimeSpan Every = TimeSpan.FromSeconds(60);

    /// <summary>Pour les tests : dossier à la place de ~/.gemini/antigravity/daemon.</summary>
    internal static string? DaemonDirOverride;
    static string DaemonDir => DaemonDirOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity", "daemon");

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };
    static DateTime _next = DateTime.MinValue;

    internal sealed record Hub(int Pid, int HttpPort, string Csrf);

    /// <summary>Le serveur local en marche le plus récent ; les fichiers des anciennes sessions (processus disparu) sont ignorés.</summary>
    internal static Hub? FindHub()
    {
        try
        {
            if (!Directory.Exists(DaemonDir)) return null;
            foreach (var f in new DirectoryInfo(DaemonDir).EnumerateFiles("hub_*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(5))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(f.FullName));
                    var r = doc.RootElement;
                    if (!r.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out int p)) continue;
                    if (!r.TryGetProperty("httpPort", out var hp) || !hp.TryGetInt32(out int port)) continue;
                    if (!r.TryGetProperty("csrfToken", out var cs) || cs.GetString() is not { Length: > 0 } csrf) continue;
                    if (!Alive(p)) continue;
                    return new Hub(p, port, csrf);
                }
                catch { /* fichier illisible : on passe au suivant */ }
            }
        }
        catch { }
        return null;
    }

    static bool Alive(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    /// <summary>
    /// Relevé tiré de la réponse. Pour chaque modèle : % utilisé = 1 − part restante. On garde le modèle le plus entamé de chaque
    /// fenêtre : renouvellement dans 5 h au plus = fenêtre de 5 h, sinon la semaine. Null si aucun modèle n'a de quota.
    /// </summary>
    internal static QuotaSnapshot? Parse(string json, DateTime nowUtc)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("userStatus", out var us)
            || !us.TryGetProperty("cascadeModelConfigData", out var cd)
            || !cd.TryGetProperty("clientModelConfigs", out var models) || models.ValueKind != JsonValueKind.Array) return null;
        QuotaReading? five = null, week = null;
        foreach (var m in models.EnumerateArray())
        {
            if (!m.TryGetProperty("quotaInfo", out var q) || q.ValueKind != JsonValueKind.Object) continue;
            if (!q.TryGetProperty("remainingFraction", out var rf) || !rf.TryGetDouble(out double left) || left is < 0 or > 1) continue;
            if (!q.TryGetProperty("resetTime", out var rt) || !DateTime.TryParse(rt.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var reset) || reset <= nowUtc) continue;
            double used = Math.Round((1 - left) * 100, 1);
            bool isFive = reset - nowUtc <= TimeSpan.FromHours(5) + TimeSpan.FromMinutes(5);
            var reading = new QuotaReading(isFive ? "five_hour" : "seven_day", used, reset);
            if (isFive) { if (five == null || used > five.Percent) five = reading; }
            else if (week == null || used > week.Percent) week = reading;
        }
        var windows = new[] { five, week }.OfType<QuotaReading>().ToArray();
        return windows.Length == 0 ? null : new QuotaSnapshot("antigravity", nowUtc, null, Source, windows);
    }

    /// <summary>Au plus un appel par minute. Null si Antigravity n'est pas ouvert ou ne répond pas.</summary>
    public static QuotaSnapshot? Read(DateTime nowUtc)
    {
        if (nowUtc < _next) return null;
        _next = nowUtc + Every;
        try
        {
            if (FindHub() is not { } hub) return null;
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"http://127.0.0.1:{hub.HttpPort}/exa.language_server_pb.LanguageServerService/GetUserStatus")
            {
                Content = new StringContent("""{"metadata":{"ideName":"antigravity","extensionName":"antigravity","locale":"en"}}""",
                    Encoding.UTF8, new MediaTypeHeaderValue("application/json"))
            };
            req.Headers.Add("X-Codeium-Csrf-Token", hub.Csrf);
            req.Headers.Add("Connect-Protocol-Version", "1");
            using var resp = Http.Send(req);
            if (!resp.IsSuccessStatusCode) return null;
            using var body = new StreamReader(resp.Content.ReadAsStream());
            return Parse(body.ReadToEnd(), nowUtc);
        }
        catch { return null; }
    }
}
