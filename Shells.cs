using System.Text;

namespace BgWatch;

/// <summary>Reconnaît les shells, distingue interactif / non interactif et fabrique un titre lisible.</summary>
internal static class Shells
{
    static readonly HashSet<string> ShellNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "powershell.exe", "pwsh.exe", "cmd.exe", "bash.exe", "sh.exe", "zsh.exe", "fish.exe", "nu.exe",
    };

    static readonly HashSet<string> IgnoredChildren = new(StringComparer.OrdinalIgnoreCase)
    {
        "conhost.exe", "OpenConsole.exe",
    };

    public static bool IsShell(string exe) => ShellNames.Contains(exe);

    /// <summary>Shell par lequel Claude Code exécute une commande (outils PowerShell et Bash).</summary>
    public static bool IsClaudeLauncher(string? cmdline) =>
        cmdline != null && (cmdline.Contains("__claudeCodeScript", StringComparison.Ordinal)
                            || cmdline.Contains("__claude_line", StringComparison.Ordinal));
    public static bool IsIgnoredChild(string exe) => IgnoredChildren.Contains(exe);

    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "brave.exe", "firefox.exe", "opera.exe", "vivaldi.exe",
        "helium.exe", "chromium.exe", "arc.exe", "thorium.exe", "librewolf.exe", "waterfox.exe",
    };

    /// <summary>
    /// Passerelle d'une extension de navigateur (« native messaging host », ex. IDMMsgHost pour Internet Download Manager) :
    /// le navigateur la lance via cmd et elle attend tant qu'il est ouvert. Ce n'est pas une tâche à suivre.
    /// </summary>
    public static bool IsBrowserHelper(string? cmdline, string? parentExe = null) =>
        (parentExe != null && Browsers.Contains(parentExe))
        || (cmdline != null && (cmdline.Contains("chrome-extension://", StringComparison.OrdinalIgnoreCase)
                                || cmdline.Contains("moz-extension://", StringComparison.OrdinalIgnoreCase)));

    public static string Pretty(string exe) => Path.GetFileNameWithoutExtension(exe).ToLowerInvariant() switch
    {
        "powershell" => "PowerShell 5",
        "pwsh" => "PowerShell",
        "cmd" => "cmd",
        var s => s,
    };

    /// <summary>Vrai si le shell attend des commandes tapées par quelqu'un (pas « -c … », « /c … », un script…).</summary>
    public static bool IsInteractive(string exe, string? cmdline)
    {
        if (cmdline is null) return true;
        var args = Split(cmdline).Skip(1).ToList();
        string name = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();

        if (name == "cmd")
        {
            foreach (var a in args)
            {
                var l = a.ToLowerInvariant();
                if (l.StartsWith("/k")) return true;
                if (l.StartsWith("/c") || l.StartsWith("/r")) return false;
            }
            return true;
        }

        if (name is "powershell" or "pwsh")
        {
            string[] nonInteractive = ["-c", "-command", "-f", "-file", "-e", "-ec", "-encodedcommand", "-noninteractive", "-noni", "-cwa", "-commandwithargs"];
            string[] withValue = ["-executionpolicy", "-ep", "-ex", "-exec", "-workingdirectory", "-wd", "-windowstyle", "-w", "-win",
                                  "-outputformat", "-of", "-o", "-inputformat", "-if", "-configurationname", "-config", "-settingsfile",
                                  "-version", "-v", "-psconsolefile", "-custompipename"];
            bool sawNonInteractive = false;
            for (int i = 0; i < args.Count; i++)
            {
                var l = args[i].ToLowerInvariant();
                if (l.StartsWith('/')) l = "-" + l[1..];
                if (!l.StartsWith('-')) return false; // script positionnel
                if (l.StartsWith("-noe")) return true; // -NoExit
                if (l is "-i" or "-interactive") return true;
                if (nonInteractive.Contains(l)) { sawNonInteractive = true; break; }
                if (withValue.Contains(l)) i++;
            }
            return !sawNonInteractive;
        }

        // bash, sh, zsh, fish, nu
        foreach (var a in args)
        {
            if (a == "-i" || a == "--interactive") return true;
            if (a.StartsWith("--")) continue;
            if (a.StartsWith('-')) { if (a.Contains('c')) return false; continue; }
            return false; // script
        }
        return true;
    }

    static readonly HashSet<string> Interpreters = new(StringComparer.OrdinalIgnoreCase)
    {
        "node", "python", "python3", "pythonw", "py", "ruby", "perl", "php", "bun", "deno",
    };

    static readonly HashSet<string> GenericScriptNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cli", "index", "main", "run", "bin", "__main__", "entry",
    };

    /// <summary>« node C:\...\npm-cli.js install » → « npm install ».</summary>
    public static string Title(string exe, string cmdline)
    {
        var t = Split(cmdline);
        string name = Path.GetFileNameWithoutExtension(exe);
        if (t.Count == 0) return name;
        var rest = t.Skip(1).ToList();
        string lower = name.ToLowerInvariant();
        string result;

        if (Interpreters.Contains(lower) && rest.Count > 0)
        {
            int idx = 0;
            while (idx < rest.Count && rest[idx].StartsWith('-') && rest[idx] is not ("-m" or "-c" or "-e")) idx++;
            if (idx < rest.Count && rest[idx] is "-c" or "-e")
                result = $"{name} {rest[idx]} {Join(rest.Skip(idx + 1))}";
            else if (idx < rest.Count && rest[idx] == "-m" && idx + 1 < rest.Count)
                result = Join(rest.Skip(idx + 1));
            else if (idx < rest.Count)
            {
                string script = Path.GetFileNameWithoutExtension(rest[idx]);
                if (GenericScriptNames.Contains(script))
                {
                    var dir = Path.GetDirectoryName(rest[idx]);
                    while (dir != null && (GenericScriptNames.Contains(Path.GetFileName(dir)) || Path.GetFileName(dir) is "dist" or "lib" or "src" or "build"))
                        dir = Path.GetDirectoryName(dir);
                    if (dir != null) script = Path.GetFileName(dir);
                }
                script = script switch { "npm-cli" => "npm", "npx-cli" => "npx", _ => script };
                result = script + " " + Join(rest.Skip(idx + 1));
            }
            else result = name + " " + Join(rest);
        }
        else if (lower == "cmd")
        {
            int i = rest.FindIndex(a => a.StartsWith("/c", StringComparison.OrdinalIgnoreCase));
            result = i >= 0 ? Join(rest.Skip(i + 1)) : "cmd";
            if (i >= 0 && rest[i].Length > 2) result = rest[i][2..] + " " + result;
        }
        else if (lower is "powershell" or "pwsh")
        {
            int i = rest.FindIndex(a => a.ToLowerInvariant() is "-c" or "-command" or "-f" or "-file" or "/c" or "/command");
            result = i >= 0 ? Join(rest.Skip(i + 1)) : Join(rest.Where(a => !a.StartsWith('-')));
            if (string.IsNullOrWhiteSpace(result)) result = Pretty(exe);
        }
        else if (lower is "bash" or "sh" or "zsh")
        {
            int i = rest.FindIndex(a => a.StartsWith('-') && !a.StartsWith("--") && a.Contains('c'));
            result = i >= 0 ? Join(rest.Skip(i + 1)) : name + " " + Join(rest);
        }
        else result = name + " " + Join(rest);

        result = Collapse(result.Trim().Trim('"').Trim());
        // « C:\...\flutter.bat build apk » → « flutter build apk »
        var parts = Split(result);
        if (parts.Count > 0 && (parts[0].Contains('\\') || parts[0].Contains('/')))
        {
            parts[0] = Path.GetFileNameWithoutExtension(parts[0].Trim('"'));
            result = Join(parts);
        }
        if (result.Length == 0) result = name;
        return result.Length > 90 ? result[..89] + "…" : result;
    }

    static string Join(IEnumerable<string> parts) => string.Join(' ', parts.Select(p => p.Contains(' ') ? $"\"{p}\"" : p));

    static string Collapse(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool space = false;
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c)) { if (!space) sb.Append(' '); space = true; }
            else { sb.Append(c); space = false; }
        }
        return sb.ToString();
    }

    /// <summary>Découpage simplifié façon Windows (guillemets, \").</summary>
    public static List<string> Split(string cmdline)
    {
        var res = new List<string>();
        var cur = new StringBuilder();
        bool inQ = false, any = false;
        for (int i = 0; i < cmdline.Length; i++)
        {
            char c = cmdline[i];
            if (c == '\\' && i + 1 < cmdline.Length && cmdline[i + 1] == '"') { cur.Append('"'); i++; any = true; }
            else if (c == '"') { inQ = !inQ; any = true; }
            else if (char.IsWhiteSpace(c) && !inQ) { if (any) { res.Add(cur.ToString()); cur.Clear(); any = false; } }
            else { cur.Append(c); any = true; }
        }
        if (any) res.Add(cur.ToString());
        return res;
    }
}
