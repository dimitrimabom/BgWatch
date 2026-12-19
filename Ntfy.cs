using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BgWatch;

/// <summary>
/// Notifications sur le téléphone via ntfy (2.9), désactivées par défaut. Seuls partent le titre affiché, le résultat
/// et la durée : jamais la ligne de commande, le dossier ni la sortie. Le sujet, tiré au hasard sur le PC, sert de secret.
/// </summary>
internal static class Ntfy
{
    public const string DefaultServer = "https://ntfy.sh";

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"BgWatch/{AppInfo.VersionText}");
        return c;
    }

    /// <summary>Sujet difficile à deviner : « bgwatch- » + 20 caractères aléatoires (≈ 100 bits).</summary>
    public static string NewTopic()
    {
        const string abc = "abcdefghijklmnopqrstuvwxyz0123456789";
        var sb = new StringBuilder("bgwatch-");
        for (int i = 0; i < 20; i++) sb.Append(abc[RandomNumberGenerator.GetInt32(abc.Length)]);
        return sb.ToString();
    }

    /// <summary>Serveur accepté : https, ou http seulement sur cette machine (serveur ntfy local).</summary>
    public static bool ValidServer(string? server) =>
        Uri.TryCreate(server, UriKind.Absolute, out var u)
        && (u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback))
        && string.IsNullOrEmpty(u.Query) && string.IsNullOrEmpty(u.Fragment);

    public static bool ValidTopic(string? topic) =>
        !string.IsNullOrEmpty(topic) && topic.Length <= 64 && topic.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Adresse à ouvrir ou à saisir dans l'appli ntfy pour s'abonner.</summary>
    public static string SubscribeUrl(string server, string topic) => server.TrimEnd('/') + "/" + topic;

    /// <summary>Corps JSON publié à la racine du serveur (titre et message tronqués : rien de plus que le nécessaire).</summary>
    public static string Payload(string topic, string title, string message, bool failed) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["topic"] = topic,
            ["title"] = Clip(title, 120),
            ["message"] = Clip(message, 300),
            ["tags"] = new[] { failed ? "x" : "white_check_mark" },
            ["priority"] = failed ? 4 : 3,
        });

    static string Clip(string s, int n) => s.Length > n ? s[..(n - 1)] + "…" : s;

    /// <summary>Publie le message ; vrai si le serveur l'a accepté. Ne lève jamais d'exception.</summary>
    public static async Task<bool> SendAsync(string server, string topic, string title, string message, bool failed)
    {
        if (!ValidServer(server) || !ValidTopic(topic)) return false;
        try
        {
            using var content = new StringContent(Payload(topic, title, message, failed), Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(server.TrimEnd('/') + "/", content).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) Log.Info($"ntfy : réponse {(int)resp.StatusCode}");
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) { Log.Info("ntfy : " + ex.Message); return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    /// <summary>Temps depuis la dernière action au clavier ou à la souris.</summary>
    public static TimeSpan IdleTime()
    {
        var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref li)) return TimeSpan.Zero;
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - li.dwTime));
    }

    /// <summary>« Pas au PC » : rien touché depuis 2 minutes (ou session verrouillée, qui ne reçoit plus d'entrées).</summary>
    public static bool UserAway() => IdleTime() >= TimeSpan.FromMinutes(2);
}
