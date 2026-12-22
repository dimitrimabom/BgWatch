using System.Text;
using System.Text.RegularExpressions;

namespace BgWatch;

/// <summary>
/// Les tâches de fond de Claude Code écrivent leur sortie dans
/// %TEMP%\claude\&lt;projet&gt;\&lt;session&gt;\tasks\&lt;id&gt;.output.
/// Le fichier est créé juste avant le shell qui exécute la commande : on les associe par l'heure.
/// </summary>
internal static partial class ClaudeTasks
{
    static List<(string Path, DateTime Created)> _files = new();
    static DateTime _lastScan;

    static IEnumerable<string> Roots()
    {
        yield return Path.Combine(Path.GetTempPath(), "claude");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var packages = Path.Combine(local, "Packages");
        if (Directory.Exists(packages))
            foreach (var d in Directory.EnumerateDirectories(packages, "Claude_*"))
                yield return Path.Combine(d, "LocalCache", "Local", "Temp", "claude");
    }

    [GeneratedRegex("^a[0-9a-f]{16}$")]
    private static partial Regex AgentIdRx();

    /// <summary>Sortie d'un sous-agent (a + 16 chiffres hexa) : aucun shell ne l'accompagne.</summary>
    public static bool IsAgentOutput(string path) => AgentIdRx().IsMatch(Path.GetFileNameWithoutExtension(path));

    static void Refresh()
    {
        if ((DateTime.UtcNow - _lastScan).TotalSeconds < 2) return;
        _lastScan = DateTime.UtcNow;
        var list = new List<(string, DateTime)>();
        try
        {
            foreach (var root in Roots().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(root)) continue;
                foreach (var f in Directory.EnumerateFiles(root, "*.output", SearchOption.AllDirectories))
                {
                    var c = File.GetCreationTimeUtc(f);
                    if ((DateTime.UtcNow - c).TotalDays < 3) list.Add((f, c));
                }
            }
        }
        catch (Exception ex) { Log.Error(ex); }
        _files = list;
    }

    public static IReadOnlyList<(string Path, DateTime Created)> RecentFiles()
    {
        Refresh();
        return _files;
    }

    /// <summary>Fichier de sortie créé dans les secondes qui précèdent le lancement du shell.</summary>
    public static string? FindOutput(long startFileTime, IReadOnlySet<string>? taken = null)
    {
        Refresh();
        var t = DateTime.FromFileTimeUtc(startFileTime);
        // Le fichier est créé juste AVANT le lancement : on préfère le plus récent créé avant,
        // sinon (horloges très proches) un fichier créé dans la seconde qui suit. Jamais un fichier déjà attribué.
        string? before = null, after = null;
        double bestBefore = double.MaxValue, bestAfter = double.MaxValue;
        foreach (var (p, c) in _files)
        {
            if (taken?.Contains(p) == true) continue;
            double d = (t - c).TotalSeconds;
            if (d is >= 0 and <= 6 && d < bestBefore) { before = p; bestBefore = d; }
            else if (d is < 0 and >= -1 && -d < bestAfter) { after = p; bestAfter = -d; }
        }
        return before ?? after;
    }


    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)|\x1B[()][A-Za-z0-9]")]
    private static partial Regex AnsiRx();

    /// <summary>Dernières lignes du fichier, telles qu'un terminal les afficherait (\r = retour en début de ligne).</summary>
    public static ConsoleTail? ReadTail(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length == 0) return null;
            long start = Math.Max(0, fs.Length - 16384);
            fs.Seek(start, SeekOrigin.Begin);
            var buf = new byte[fs.Length - start];
            int n = fs.Read(buf, 0, buf.Length);
            string text = AnsiRx().Replace(Encoding.UTF8.GetString(buf, 0, n), "");

            var lines = text.Split('\n')
                .Select(l => { var segs = l.TrimEnd('\r').Split('\r'); return segs.LastOrDefault(s => s.Trim().Length > 0) ?? ""; })
                .Select(l => l.TrimEnd())
                .ToList();
            while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
            if (lines.Count == 0) return null;
            var tail = lines.Skip(Math.Max(0, lines.Count - 40)).ToArray(); // assez pour toutes les couches d'un docker pull
            return new ConsoleTail(tail, tail.Length - 1, []);
        }
        catch { return null; }
    }
}
