using System.Security.Cryptography;

namespace BgWatch;

/// <summary>
/// L'APK de l'appli Android, gardée sur ce PC (2.22) : téléchargée avec les Releases GitHub (empreinte SHA-256 vérifiée),
/// puis donnée au téléphone par le lien chiffré quand il a une version plus ancienne. Le téléphone ne contacte jamais Internet.
/// Dossier : %USERPROFILE%\.bgwatch\phone (une seule version gardée, la plus récente).
/// </summary>
internal static class PhoneApk
{
    public sealed record Kept(Version Version, string Path, string Sha, long Size, string Notes);

    /// <summary>Remplace le dossier (tests).</summary>
    internal static string? DirOverride;

    public static string Dir => DirOverride ?? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".bgwatch", "phone");

    static string FileFor(Version v) => System.IO.Path.Combine(Dir, $"BgWatch-Android-{v.ToString(3)}.apk");

    /// <summary>La version la plus récente gardée ici, avec son empreinte recalculée ; null s'il n'y en a pas.</summary>
    public static Kept? Current()
    {
        try
        {
            if (!Directory.Exists(Dir)) return null;
            Kept? best = null;
            foreach (var f in Directory.EnumerateFiles(Dir, "BgWatch-Android-*.apk"))
            {
                string name = System.IO.Path.GetFileNameWithoutExtension(f)["BgWatch-Android-".Length..];
                if (!Version.TryParse(name, out var v)) continue;
                if (best != null && v <= best.Version) continue;
                string notesFile = System.IO.Path.ChangeExtension(f, ".txt");
                best = new Kept(v, f, Sha256(f), new FileInfo(f).Length, File.Exists(notesFile) ? File.ReadAllText(notesFile) : "");
            }
            return best;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error(ex); return null; }
    }

    static string Sha256(string path)
    {
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }

    /// <summary>Vrai si le téléphone (version annoncée dans son « hello ») est plus ancien que l'APK gardée.</summary>
    public static bool IsOutdated(string? phoneVersion, Kept kept) =>
        Version.TryParse(phoneVersion, out var v) && new Version(v.Major, v.Minor, Math.Max(0, v.Build)) < kept.Version;

    /// <summary>
    /// Télécharge l'APK de cette Release si elle est plus récente que celle gardée (empreinte vérifiée), et supprime les anciennes.
    /// Renvoie la version gardée après l'opération (null : aucune APK dans cette Release et rien de gardé).
    /// </summary>
    public static async Task<Kept?> RefreshAsync(Updater.Release r)
    {
        var have = Current();
        if (r.ApkUrl == null || r.ApkShaUrl == null) return have;
        var wanted = new Version(r.Version.Major, r.Version.Minor, Math.Max(0, r.Version.Build));
        if (have != null && have.Version >= wanted) return have;

        Directory.CreateDirectory(Dir);
        string final = FileFor(wanted), part = final + ".part";
        try
        {
            await Updater.DownloadFileAsync(r.ApkUrl, part);
            await Updater.CheckSha256Async(part, r.ApkShaUrl);
            File.Move(part, final, overwrite: true);
        }
        finally { try { File.Delete(part); } catch (IOException) { } }

        string notes = UpdateDialog.CleanNotes(r.Notes).Replace("\r\n", "\n");
        if (notes.Length > 600) notes = notes[..600].TrimEnd() + "…";
        File.WriteAllText(System.IO.Path.ChangeExtension(final, ".txt"), notes);

        foreach (var old in Directory.EnumerateFiles(Dir, "BgWatch-Android-*"))
            if (!System.IO.Path.GetFileNameWithoutExtension(old).Equals(System.IO.Path.GetFileNameWithoutExtension(final), StringComparison.OrdinalIgnoreCase))
                try { File.Delete(old); } catch (IOException) { }
        return Current();
    }
}
