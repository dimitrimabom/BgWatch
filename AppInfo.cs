using System.Reflection;

namespace BgWatch;

internal static class AppInfo
{
    /// <summary>Dépôt GitHub public (« propriétaire/nom ») qui publie les Releases et reçoit les signalements.</summary>
    public const string Repo = "dimitrimabom/BgWatch";

    public static bool RepoConfigured => !Repo.StartsWith("OWNER/", StringComparison.Ordinal);

    public static Version Version
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    /// <summary>Entreprise qui développe BgWatch (toujours en minuscules, comme sur son logo).</summary>
    public const string Company = "altplus";
    public const string CompanyUrl = "https://www.altplus.dev/";

    public static string VersionText => Version.ToString(3);

    public static string ReleasesUrl => $"https://github.com/{Repo}/releases";
}
