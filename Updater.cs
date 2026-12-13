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
    public sealed record Release(Version Version, string Tag, string SetupUrl, string ShaUrl, string PageUrl);

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"BgWatch/{AppInfo.VersionText}");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    public static bool IsNewer(Release r) => Normalize(r.Version) > AppInfo.Version;

    public static async Task<Release?> GetLatestAsync()
    {
        if (!AppInfo.RepoConfigured) return null;
        var json = await Http.GetStringAsync($"https://api.github.com/repos/{AppInfo.Repo}/releases/latest");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return null;

        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;

        string? setup = null, sha = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            string name = a.GetProperty("name").GetString() ?? "";
            string url = a.GetProperty("browser_download_url").GetString() ?? "";
            if (name.StartsWith("BgWatch-Setup-", StringComparison.OrdinalIgnoreCase))
            {
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) setup = url;
                else if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase)) sha = url;
            }
        }
        // Sans empreinte, on n'installe rien.
        if (setup == null || sha == null) return null;
        return new Release(version, tag, setup, sha, root.GetProperty("html_url").GetString() ?? AppInfo.ReleasesUrl);
    }

    public static async Task<string> DownloadAndVerifyAsync(Release r)
    {
        var dir = Path.Combine(Path.GetTempPath(), "BgWatch-update");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"BgWatch-Setup-{r.Version.ToString(3)}.exe");

        await using (var s = await Http.GetStreamAsync(r.SetupUrl))
        await using (var f = File.Create(path))
            await s.CopyToAsync(f);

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

    /// <summary>L'installateur ferme BgWatch, remplace l'exe et le relance (voir installer\BgWatch.iss).</summary>
    public static void RunInstaller(string path) =>
        Process.Start(new ProcessStartInfo(path, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true });

    public static void OpenUrl(string url) =>
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
