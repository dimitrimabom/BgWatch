using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace BgWatch;

/// <summary>
/// Mises à jour depuis les Releases GitHub : lit la dernière Release publique, télécharge l'installateur,
/// vérifie son empreinte SHA-256 publiée à côté, puis le lance en mode silencieux.
/// Seul le numéro de version est demandé à GitHub : aucune donnée n'est envoyée.
/// </summary>
internal static class Updater
{
    public sealed record Release(Version Version, string Tag, string SetupUrl, string ShaUrl, string PageUrl, string Notes = "", DateTime? Published = null,
        string? ApkUrl = null, string? ApkShaUrl = null);

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        // Pas de délai global : un téléchargement lent mais vivant ne doit pas être coupé.
        // Les blocages sont détectés lecture par lecture (StallTimeout).
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"BgWatch/{AppInfo.VersionText}");
        return c;
    }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    public static bool IsNewer(Release r) => Normalize(r.Version) > AppInfo.Version;

    public static async Task<Release?> GetLatestAsync()
    {
        if (!AppInfo.RepoConfigured) return null;
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{AppInfo.Repo}/releases/latest");
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await Http.SendAsync(req);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return null;

        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;

        // Le nom exact de l'installateur qui correspond à ce Windows (64 bits, ou 32 bits), et son empreinte.
        string wanted = SetupName(version.ToString(3), Environment.Is64BitOperatingSystem);
        string? setup = null, sha = null, apk = null, apkSha = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            string name = a.GetProperty("name").GetString() ?? "";
            string url = a.GetProperty("browser_download_url").GetString() ?? "";
            if (name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) setup = url;
            else if (name.Equals(wanted + ".sha256", StringComparison.OrdinalIgnoreCase)) sha = url;
            else if (name.Equals(ApkName, StringComparison.OrdinalIgnoreCase)) apk = url;
            else if (name.Equals(ApkName + ".sha256", StringComparison.OrdinalIgnoreCase)) apkSha = url;
        }
        // Sans empreinte, on n'installe rien.
        if (setup == null || sha == null) return null;
        string notes = root.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() ?? "" : "";
        DateTime? published = root.TryGetProperty("published_at", out var pa) && pa.ValueKind == JsonValueKind.String
            && DateTime.TryParse(pa.GetString(), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var pd) ? pd : null;
        return new Release(version, tag, setup, sha, root.GetProperty("html_url").GetString() ?? AppInfo.ReleasesUrl, notes, published,
            apk != null && apkSha != null ? apk : null, apk != null && apkSha != null ? apkSha : null);
    }

    /// <summary>Nom fixe de l'appli Android dans chaque Release.</summary>
    internal const string ApkName = "BgWatch-Android.apk";

    /// <summary>Vérifie l'empreinte SHA-256 publiée à côté d'un fichier ; supprime le fichier et lève une erreur si elle diffère.</summary>
    internal static async Task CheckSha256Async(string path, string shaUrl)
    {
        string expected = (await Http.GetStringAsync(shaUrl)).Trim().Split([' ', '\t', '\r', '\n'], 2)[0].ToLowerInvariant();
        string actual;
        await using (var f = File.OpenRead(path))
            actual = Convert.ToHexString(await SHA256.HashDataAsync(f)).ToLowerInvariant();
        if (expected.Length != 64 || actual != expected)
        {
            File.Delete(path);
            throw new InvalidDataException(L.T("L'empreinte SHA-256 du fichier téléchargé ne correspond pas.",
                                               "The SHA-256 checksum of the downloaded file does not match."));
        }
    }

    /// <summary>« BgWatch-Setup-2.1.0.exe » (64 bits) ou « BgWatch-x86-Setup-2.1.0.exe » (32 bits).</summary>
    internal static string SetupName(string version, bool is64BitWindows) =>
        (is64BitWindows ? "BgWatch-Setup-" : "BgWatch-x86-Setup-") + version + ".exe";

    /// <summary>Durée sans aucun octet reçu au-delà de laquelle la connexion est jugée bloquée (réglable par les tests).</summary>
    internal static TimeSpan StallTimeout { get; set; } = TimeSpan.FromSeconds(30);
    internal static TimeSpan RetryPause { get; set; } = TimeSpan.FromSeconds(2);
    const int MaxAttempts = 4;

    /// <param name="progress">Octets reçus et taille totale (si GitHub l'annonce), pour la barre du panneau.</param>
    /// <param name="retrying">Appelé avec le numéro du nouvel essai quand la connexion se bloque ou se coupe.</param>
    public static async Task<string> DownloadAndVerifyAsync(Release r, IProgress<(long Read, long? Total)>? progress = null,
        Action? verifying = null, Action<int, int>? retrying = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "BgWatch-update");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"BgWatch-Setup-{r.Version.ToString(3)}.exe");
        await DownloadFileAsync(r.SetupUrl, path, progress, retrying);
        verifying?.Invoke();

        string expected = (await Http.GetStringAsync(r.ShaUrl)).Trim().Split([' ', '\t', '\r', '\n'], 2)[0].ToLowerInvariant();
        string actual;
        await using (var f = File.OpenRead(path))
            actual = Convert.ToHexString(await SHA256.HashDataAsync(f)).ToLowerInvariant();

        if (expected.Length != 64 || actual != expected)
        {
            File.Delete(path);
            throw new InvalidDataException(L.T("L'empreinte SHA-256 du fichier téléchargé ne correspond pas.",
                                               "The SHA-256 checksum of the downloaded file does not match."));
        }
        return path;
    }

    /// <summary>Téléchargement avec reprise : jusqu'à 4 essais si la connexion se bloque ou se coupe.</summary>
    internal static async Task DownloadFileAsync(string url, string path, IProgress<(long Read, long? Total)>? progress = null,
        Action<int, int>? retrying = null)
    {
        if (File.Exists(path)) File.Delete(path);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await DownloadOnceAsync(url, path, progress);
                return;
            }
            catch (Exception ex) when (attempt < MaxAttempts && ex is OperationCanceledException or IOException or HttpRequestException)
            {
                // Connexion bloquée ou coupée : on reprend où on en était (en-tête Range), après une courte pause.
                retrying?.Invoke(attempt + 1, MaxAttempts);
                await Task.Delay(RetryPause * attempt);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException(L.T("Le téléchargement ne progresse plus (connexion bloquée).",
                                               "The download stopped progressing (connection stalled)."));
            }
        }
    }

    /// <summary>Télécharge (ou reprend) le fichier. Une lecture qui ne reçoit rien pendant 30 s est abandonnée.</summary>
    static async Task DownloadOnceAsync(string url, string path, IProgress<(long Read, long? Total)>? progress)
    {
        long have = File.Exists(path) ? new FileInfo(path).Length : 0;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (have > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(have, null);

        using var cts = new CancellationTokenSource(StallTimeout);
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        resp.EnsureSuccessStatusCode();
        bool resumed = have > 0 && resp.StatusCode == System.Net.HttpStatusCode.PartialContent;
        if (!resumed) have = 0; // le serveur renvoie tout : on repart de zéro
        long? total = resp.Content.Headers.ContentLength is long len ? have + len : null;

        await using var s = await resp.Content.ReadAsStreamAsync(cts.Token);
        await using var f = new FileStream(path, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None);
        var buf = new byte[81920];
        long read = have, lastReport = 0;
        progress?.Report((read, total));
        while (true)
        {
            cts.CancelAfter(StallTimeout); // chaque lecture a droit à 30 s
            int n = await s.ReadAsync(buf, cts.Token);
            if (n == 0) break;
            await f.WriteAsync(buf.AsMemory(0, n), CancellationToken.None);
            read += n;
            if (read - lastReport > 256 * 1024) { lastReport = read; progress?.Report((read, total)); }
        }
        progress?.Report((read, total));
        if (total is long t && read < t) throw new IOException("incomplete download");
    }

    /// <summary>L'installateur ferme BgWatch, remplace l'exe et le relance (voir installer\BgWatch.iss).</summary>
    public static void RunInstaller(string path) =>
        Process.Start(new ProcessStartInfo(path, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true });

    public static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
