using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace BgWatch;

/// <summary>
/// Quota exact de Claude sans passer par le terminal : l'adresse <c>api.anthropic.com/api/oauth/usage</c> (non documentée,
/// utilisée par plusieurs outils de la communauté) donne les 5 h et la semaine, en % utilisé et remise à zéro.
/// On y lit avec le jeton que Claude Code garde déjà dans <c>~/.claude/.credentials.json</c> : ce jeton n'est jamais
/// copié, affiché ni écrit ailleurs, et il n'est envoyé qu'à api.anthropic.com. Un jeton expiré est ignoré (Claude Code
/// le renouvelle seul à son prochain lancement). Sans réponse valide, rien n'est inventé : la carte garde ses autres sources.
/// </summary>
internal static class ClaudeOAuthUsage
{
    const string Url = "https://api.anthropic.com/api/oauth/usage";
    internal static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan AfterFailure = TimeSpan.FromMinutes(20);

    /// <summary>Pour les tests : fichier d'identifiants à la place de ~/.claude/.credentials.json.</summary>
    internal static string? CredentialsOverride;
    static string CredentialsPath => CredentialsOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", ".credentials.json");

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    static DateTime _next = DateTime.MinValue;

    /// <summary>Jeton d'accès de Claude Code ; null s'il n'y en a pas (clé API, pas connecté) ou s'il a expiré.</summary>
    internal static string? ReadToken(DateTime nowUtc)
    {
        try
        {
            if (!File.Exists(CredentialsPath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(CredentialsPath));
            if (!doc.RootElement.TryGetProperty("claudeAiOauth", out var o) || o.ValueKind != JsonValueKind.Object) return null;
            if (!o.TryGetProperty("accessToken", out var t) || t.ValueKind != JsonValueKind.String) return null;
            if (o.TryGetProperty("expiresAt", out var e) && e.TryGetDouble(out double ms)
                && DateTime.UnixEpoch.AddMilliseconds(ms) <= nowUtc.AddMinutes(1)) return null;
            return t.GetString() is { Length: > 0 } s ? s : null;
        }
        catch { return null; }
    }

    /// <summary>Relevé tiré de la réponse ; null si ni 5 h ni semaine (compte d'entreprise, réponse inattendue).</summary>
    internal static QuotaSnapshot? Parse(string json, DateTime nowUtc)
    {
        using var doc = JsonDocument.Parse(json);
        var windows = new List<QuotaReading>();
        foreach (var kind in new[] { QuotaKind.FiveHour, QuotaKind.SevenDay })
        {
            string key = QuotaEstimator.Key(kind);
            if (!doc.RootElement.TryGetProperty(key, out var w) || w.ValueKind != JsonValueKind.Object) continue;
            if (!w.TryGetProperty("utilization", out var u) || !u.TryGetDouble(out double pct) || pct is < 0 or > 1000) continue;
            DateTime? reset = null;
            if (w.TryGetProperty("resets_at", out var r) && r.ValueKind == JsonValueKind.String
                && DateTime.TryParse(r.GetString(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)) reset = t;
            windows.Add(new QuotaReading(key, pct, reset));
        }
        return windows.Count == 0 ? null : new QuotaSnapshot("claude", nowUtc, null, "oauth", windows.ToArray());
    }

    /// <summary>Au plus un appel toutes les 5 min (20 min après un échec). Dépose le relevé dans la boîte du panneau.</summary>
    public static void Poll(DateTime nowUtc)
    {
        if (nowUtc < _next) return;
        _next = nowUtc + AfterFailure;
        try
        {
            if (ReadToken(nowUtc) is not { } token) return;
            using var req = new HttpRequestMessage(HttpMethod.Get, Url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.Add("anthropic-beta", "oauth-2025-04-20");
            using var resp = Http.Send(req);
            if (!resp.IsSuccessStatusCode) return;
            using var body = new StreamReader(resp.Content.ReadAsStream());
            if (Parse(body.ReadToEnd(), nowUtc) is not { } snap) return;
            QuotaSnapshots.Drop(snap);
            _next = nowUtc + Every;
        }
        catch (Exception ex) { Log.Error(ex); }
    }
}
