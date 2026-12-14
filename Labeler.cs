using System.Text.RegularExpressions;

namespace BgWatch;

/// <summary>
/// Étiquette explicite d'une commande : l'action et son objet (« Installation de torch », « Compilation de l'APK Android (release) »).
/// Tirée des arguments de la commande, du dossier de travail (nom du projet) et de ce que la commande affiche.
/// Ne devine jamais : une commande inconnue n'a pas d'étiquette.
/// </summary>
internal static partial class Labeler
{
    public sealed record Result(string? Label, string? ServerUrl, string? Tool);

    /// <param name="command">Commande normalisée (« npm install react ») ou texte exact donné par le hook de Claude.</param>
    /// <param name="cwd">Dossier de travail, pour nommer le projet.</param>
    /// <param name="output">Dernières lignes affichées (pour reconnaître un serveur de développement).</param>
    public static Result Label(string? command, string? cwd, IReadOnlyList<string>? output = null)
    {
        var words = MainCommand(command);
        string? tool = words.Count > 0 ? ToolName(words[0]) : null;
        string? project = ProjectName(cwd);
        string? label = tool == null ? null : ForTool(tool, words.Skip(1).ToList(), project);

        string? url = output != null ? ServerUrl(output) : null;
        if (url != null && (label == null || IsServerish(words)))
            label = project != null ? L.T($"Serveur de développement de {project}", $"{project} dev server")
                                    : L.T("Serveur de développement", "Dev server");
        return new Result(label, url, tool);
    }

    // ── Découpage ────────────────────────────────────────────────────────────────────────────────────

    static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "cd", "set-location", "sl", "pushd", "echo", "export", "set", "source", ".", "chcp", "cls", "clear", "true",
        "write-host", "write-output", "sleep", "start-sleep", "timeout",
    };

    /// <summary>« cd x && npm run build | tee log » → [npm, run, build] : la commande qui fait le vrai travail.</summary>
    internal static List<string> MainCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return [];
        var segments = Regex.Split(command.Split('\n')[0], @"&&|\|\||;|\|");
        List<string>? best = null;
        foreach (var seg in segments)
        {
            var t = Shells.Split(seg.Trim());
            while (t.Count > 0 && (t[0].Contains('=') && !t[0].StartsWith('-') || t[0] is "sudo" or "time" or "&")) t.RemoveAt(0);
            if (t.Count == 0) continue;
            string name = ToolName(t[0]);
            if (Noise.Contains(name) || name is "tee" or "head" or "tail" or "grep" or "select-string" or "out-null" or "out-file") continue;
            best = t;
            break; // la première vraie commande de la ligne
        }
        if (best == null) return [];
        // npx / python -m / uv run : l'outil est le mot suivant.
        string first = ToolName(best[0]);
        if (first is "npx" or "pnpx" or "bunx" && best.Count > 1) best = best.Skip(1).ToList();
        else if (first is "python" or "python3" or "py" && best.Count > 2 && best[1] == "-m") best = best.Skip(2).ToList();
        else if (first is "uv" && best.Count > 2 && best[1] is "pip" or "run") best = best.Skip(best[1] == "pip" ? 1 : 2).ToList();
        return best;
    }

    static string ToolName(string word)
    {
        var w = word.Trim('"', '\'').Replace('/', '\\');
        try { w = Path.GetFileNameWithoutExtension(w); } catch { }
        return w.ToLowerInvariant();
    }

    static readonly string[] NotProjects = ["system32", "windows", "temp", "tmp", "desktop", "bureau", "downloads", "téléchargements", "documents"];

    internal static string? ProjectName(string? cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd)) return null;
        var c = cwd.Trim().TrimEnd('\\', '/');
        if (c.Length <= 3) return null; // racine d'un disque
        if (string.Equals(c, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return null;
        string name = Path.GetFileName(c.Replace('/', '\\'));
        return name.Length == 0 || NotProjects.Contains(name, StringComparer.OrdinalIgnoreCase) ? null : name;
    }

    // ── Règles par outil ─────────────────────────────────────────────────────────────────────────────

    static string? ForTool(string tool, List<string> a, string? project)
    {
        var args = a.Where(x => !x.StartsWith('-')).ToList();
        string? sub = args.Count > 0 ? args[0].ToLowerInvariant() : null;
        string Of(string fr, string en) => project != null ? L.T($"{fr} de {project}", $"{en} {project}") : L.T(fr, en);
        string Deps() => project != null ? L.T($"Installation des dépendances de {project}", $"Installing {project} dependencies")
                                         : L.T("Installation des dépendances", "Installing dependencies");
        string Pkgs(IEnumerable<string> p) => string.Join(", ", p.Select(CleanPackage).Where(x => x.Length > 0).Take(3))
                                              + (p.Count() > 3 ? "…" : "");

        switch (tool)
        {
            case "git":
                return sub switch
                {
                    "clone" when args.Count > 1 => L.T($"Téléchargement du dépôt {RepoName(args[1])}", $"Cloning repository {RepoName(args[1])}"),
                    "pull" => project != null ? L.T($"Mise à jour du dépôt {project}", $"Updating repository {project}") : L.T("Mise à jour du dépôt", "Updating repository"),
                    "fetch" => project != null ? L.T($"Récupération des nouveautés du dépôt {project}", $"Fetching repository {project}") : L.T("Récupération des nouveautés du dépôt", "Fetching repository"),
                    "push" => project != null ? L.T($"Envoi du dépôt {project}", $"Pushing repository {project}") : L.T("Envoi du dépôt", "Pushing repository"),
                    "lfs" when args.Count > 1 && args[1] is "pull" or "fetch" => L.T("Téléchargement des fichiers Git LFS", "Downloading Git LFS files"),
                    "submodule" => L.T("Mise à jour des sous-modules Git", "Updating Git submodules"),
                    "gc" => L.T("Nettoyage du dépôt Git", "Cleaning up Git repository"),
                    _ => null,
                };

            case "npm" or "pnpm" or "yarn" or "bun":
            {
                if (sub is null) return tool == "yarn" ? Deps() : null; // « yarn » seul = install
                if (sub is "install" or "i" or "add" or "ci")
                {
                    var pk = args.Skip(1).ToList();
                    return pk.Count > 0 ? L.T($"Installation de {Pkgs(pk)}", $"Installing {Pkgs(pk)}") : Deps();
                }
                if (sub is "uninstall" or "remove" or "rm" && args.Count > 1)
                    return L.T($"Désinstallation de {Pkgs(args.Skip(1))}", $"Uninstalling {Pkgs(args.Skip(1))}");
                if (sub is "update" or "upgrade") return Of("Mise à jour des dépendances", "Updating dependencies of");
                string? script = sub is "run" or "run-script" ? (args.Count > 1 ? args[1] : null) : sub is "test" or "t" or "start" ? sub : (tool is "yarn" or "pnpm" or "bun" ? sub : null);
                return script == null ? null : Script(script, project);
            }

            case "pip" or "pip3":
                if (sub is "install")
                {
                    int r = a.FindIndex(x => x is "-r" or "--requirement");
                    if (r >= 0) return Deps();
                    var pk = args.Skip(1).Where(x => x != ".").ToList();
                    if (pk.Count == 0) return Of("Installation", "Installing");
                    return L.T($"Installation de {Pkgs(pk)}", $"Installing {Pkgs(pk)}");
                }
                if (sub is "uninstall" && args.Count > 1) return L.T($"Désinstallation de {Pkgs(args.Skip(1))}", $"Uninstalling {Pkgs(args.Skip(1))}");
                if (sub is "download" && args.Count > 1) return L.T($"Téléchargement de {Pkgs(args.Skip(1))}", $"Downloading {Pkgs(args.Skip(1))}");
                return null;

            case "poetry" or "pipenv":
                return sub is "install" or "sync" or null ? Deps() : sub == "add" && args.Count > 1 ? L.T($"Installation de {Pkgs(args.Skip(1))}", $"Installing {Pkgs(args.Skip(1))}") : null;

            case "pytest":
                return Of("Tests", "Testing");

            case "docker" or "podman":
            {
                if (sub == "compose" || sub == "container" || sub == "image") { args = args.Skip(1).ToList(); sub = args.Count > 0 ? args[0] : null; }
                string? tag = Value(a, "-t", "--tag");
                return sub switch
                {
                    "pull" when args.Count > 1 => L.T($"Téléchargement de l'image {args[1]}", $"Pulling image {args[1]}"),
                    "push" when args.Count > 1 => L.T($"Envoi de l'image {args[1]}", $"Pushing image {args[1]}"),
                    "build" => tag != null ? L.T($"Construction de l'image {tag}", $"Building image {tag}") : Of("Construction de l'image", "Building image of"),
                    "up" => Of("Démarrage des conteneurs", "Starting containers of"),
                    "down" => Of("Arrêt des conteneurs", "Stopping containers of"),
                    "run" when args.Count > 1 => L.T($"Exécution du conteneur {ImageOf(a)}", $"Running container {ImageOf(a)}"),
                    _ => null,
                };
            }

            case "flutter":
                if (sub == "build" && args.Count > 1)
                {
                    string mode = a.Contains("--debug") ? "debug" : a.Contains("--profile") ? "profile" : "release";
                    string target = args[1].ToLowerInvariant() switch
                    {
                        "apk" => L.T("l'APK Android", "the Android APK"),
                        "appbundle" => L.T("l'App Bundle Android", "the Android App Bundle"),
                        "ios" or "ipa" => L.T("l'appli iOS", "the iOS app"),
                        "web" => L.T("la version web", "the web version"),
                        "windows" => L.T("l'appli Windows", "the Windows app"),
                        "macos" => L.T("l'appli macOS", "the macOS app"),
                        "linux" => L.T("l'appli Linux", "the Linux app"),
                        var t => t,
                    };
                    string of = project != null ? L.T($" de {project}", $" of {project}") : "";
                    return L.T($"Compilation de {target}{of} ({mode})", $"Building {target}{of} ({mode})");
                }
                return sub switch
                {
                    "pub" when args.Count > 1 && args[1] is "get" or "upgrade" => Deps(),
                    "run" => Of("Lancement de l'appli", "Running app"),
                    "test" => Of("Tests", "Testing"),
                    "clean" => Of("Nettoyage", "Cleaning"),
                    "upgrade" => L.T("Mise à jour de Flutter", "Upgrading Flutter"),
                    "create" when args.Count > 1 => L.T($"Création du projet {args[1]}", $"Creating project {args[1]}"),
                    _ => null,
                };

            case "dart":
                return sub == "pub" && args.Count > 1 && args[1] == "get" ? Deps() : sub == "test" ? Of("Tests", "Testing") : null;

            case "dotnet":
                return sub switch
                {
                    "build" => Of("Compilation", "Building"),
                    "publish" => Of("Publication", "Publishing"),
                    "test" => Of("Tests", "Testing"),
                    "restore" => Deps(),
                    "run" => Of("Exécution", "Running"),
                    "add" when args.Count > 2 && args[1] == "package" => L.T($"Installation de {args[2]}", $"Installing {args[2]}"),
                    "tool" when args.Count > 2 && args[1] == "install" => L.T($"Installation de {args[2]}", $"Installing {args[2]}"),
                    _ => null,
                };

            case "cargo":
                return sub switch
                {
                    "build" => Of("Compilation", "Building"),
                    "test" => Of("Tests", "Testing"),
                    "run" => Of("Exécution", "Running"),
                    "install" when args.Count > 1 => L.T($"Installation de {args[1]}", $"Installing {args[1]}"),
                    "fetch" => Deps(),
                    _ => null,
                };

            case "go":
                return sub switch
                {
                    "build" => Of("Compilation", "Building"),
                    "test" => Of("Tests", "Testing"),
                    "run" => Of("Exécution", "Running"),
                    "mod" when args.Count > 1 && args[1] is "download" or "tidy" => Deps(),
                    "install" or "get" when args.Count > 1 => L.T($"Installation de {CleanPackage(args[1])}", $"Installing {CleanPackage(args[1])}"),
                    _ => null,
                };

            case "gradlew" or "gradle":
            {
                var task = args.FirstOrDefault() ?? "";
                if (task.StartsWith("assemble", StringComparison.OrdinalIgnoreCase) || task.StartsWith("bundle", StringComparison.OrdinalIgnoreCase))
                {
                    string variant = Regex.Replace(task, "^(assemble|bundle)", "", RegexOptions.IgnoreCase).ToLowerInvariant();
                    string suffix = variant.Length > 0 ? $" ({variant})" : "";
                    return Of("Compilation", "Building") + suffix;
                }
                return task.ToLowerInvariant() switch
                {
                    "build" => Of("Compilation", "Building"),
                    "test" or "check" => Of("Tests", "Testing"),
                    "clean" => Of("Nettoyage", "Cleaning"),
                    _ => null,
                };
            }

            case "mvn":
                return args.Contains("package") || args.Contains("install") ? Of("Compilation", "Building") : args.Contains("test") ? Of("Tests", "Testing") : null;

            case "make" or "cmake" or "msbuild" or "ninja":
                return Of("Compilation", "Building");

            case "tsc":
                return Of("Compilation TypeScript", "TypeScript build of");

            case "vite" or "next" or "nuxt" or "astro":
                return sub is "build" ? Of("Compilation", "Building") : sub is null or "dev" or "serve" or "preview" ? Of("Serveur de développement", "Dev server of") : null;

            case "jest" or "vitest" or "mocha" or "playwright":
                return Of("Tests", "Testing");

            case "curl" or "wget" or "invoke-webrequest" or "iwr" or "invoke-restmethod" or "irm" or "start-bitstransfer" or "aria2c" or "yt-dlp":
            {
                string? file = Value(a, "-o", "--output", "-OutFile", "-O", "-Destination") is string o ? Path.GetFileName(o.Trim('"')) : null;
                string? url = a.FirstOrDefault(x => x.Contains("://"));
                file ??= url != null ? FileFromUrl(url) : null;
                return file != null ? L.T($"Téléchargement de {file}", $"Downloading {file}")
                     : url != null ? L.T($"Téléchargement depuis {Host(url)}", $"Downloading from {Host(url)}") : null;
            }

            case "winget" or "choco" or "scoop":
                return sub is "install" or "upgrade" && args.Count > 1
                    ? L.T($"Installation de {Value(a, "--id", "-e") ?? args[^1]}", $"Installing {Value(a, "--id", "-e") ?? args[^1]}")
                    : null;

            case "copy-item" or "robocopy" or "xcopy" or "cp":
                return args.Count > 0 ? L.T($"Copie de {Path.GetFileName(args[0].Trim('"').TrimEnd('\\', '/'))}", $"Copying {Path.GetFileName(args[0].Trim('"').TrimEnd('\\', '/'))}") : null;

            case "expand-archive" or "tar" or "unzip" or "7z":
            {
                var f = args.FirstOrDefault(x => Regex.IsMatch(x, @"\.(zip|tar|gz|tgz|7z|rar|xz)\b", RegexOptions.IgnoreCase));
                return f != null ? L.T($"Extraction de {Path.GetFileName(f.Trim('"'))}", $"Extracting {Path.GetFileName(f.Trim('"'))}") : null;
            }

            case "ping":
                return args.Count > 0 ? L.T($"Test de connexion à {args[^1]}", $"Pinging {args[^1]}") : null;

            case "iscc":
                return L.T("Compilation de l'installateur", "Building the installer");

            default:
                return null;
        }
    }

    static string Script(string script, string? project)
    {
        string Of(string fr, string en) => project != null ? L.T($"{fr} de {project}", $"{en} {project}") : L.T(fr, en);
        string s = script.ToLowerInvariant();
        if (s is "build" or "compile" || s.StartsWith("build:")) return Of("Compilation", "Building");
        if (s is "test" or "t" or "tests" || s.StartsWith("test:")) return Of("Tests", "Testing");
        if (s is "dev" or "start" or "serve" || s.StartsWith("dev:")) return Of("Serveur de développement", "Dev server of");
        if (s is "lint" or "format" or "typecheck" or "check") return Of("Vérification du code", "Checking code of");
        return project != null ? L.T($"Script « {script} » de {project}", $"\"{script}\" script of {project}") : L.T($"Script « {script} »", $"\"{script}\" script");
    }

    static bool IsServerish(List<string> words) =>
        words.Any(w => w.ToLowerInvariant() is "dev" or "start" or "serve" or "preview" or "runserver" or "up" or "watch");

    // ── Petits extracteurs ───────────────────────────────────────────────────────────────────────────

    static string? Value(List<string> a, params string[] names)
    {
        for (int i = 0; i < a.Count; i++)
        {
            foreach (var n in names)
            {
                if (string.Equals(a[i], n, StringComparison.OrdinalIgnoreCase) && i + 1 < a.Count) return a[i + 1].Trim('"', '\'');
                if (a[i].StartsWith(n + "=", StringComparison.OrdinalIgnoreCase)) return a[i][(n.Length + 1)..].Trim('"', '\'');
            }
        }
        return null;
    }

    /// <summary>« torch==2.5.1 » → torch ; « requests[socks]>=2 » → requests ; « @types/node@20 » → @types/node.</summary>
    internal static string CleanPackage(string p)
    {
        p = p.Trim('"', '\'');
        if (p.Contains("://") || p.Contains('\\') || p.Contains(".whl")) return Path.GetFileName(p.Split('?')[0]);
        p = Regex.Replace(p, @"(?<=.)@[^/@]*$", ""); // npm : version après le dernier @ (pas le @ initial d'un scope)
        p = Regex.Split(p, @"[=<>!~\[;]")[0];
        if (p.StartsWith("github.com/") || p.Count(c => c == '/') >= 2 && !p.StartsWith('@')) p = p.Split('/')[^1];
        return p;
    }

    internal static string RepoName(string url)
    {
        var u = url.Trim('"', '\'').TrimEnd('/');
        if (u.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) u = u[..^4];
        return u.Split('/', ':', '\\')[^1];
    }

    static string? FileFromUrl(string url)
    {
        try
        {
            var name = Path.GetFileName(new Uri(url.Trim('"', '\'')).AbsolutePath);
            return name.Length > 0 && name.Contains('.') ? Uri.UnescapeDataString(name) : null;
        }
        catch { return null; }
    }

    static string Host(string url)
    {
        try { return new Uri(url.Trim('"', '\'')).Host; } catch { return url; }
    }

    static string ImageOf(List<string> a)
    {
        // docker run [options] image [cmd] : la première valeur qui n'est ni une option ni la valeur d'une option.
        var withValue = new HashSet<string> { "-p", "-v", "-e", "--name", "-w", "--network", "--env-file", "-u", "--entrypoint", "--mount", "--platform" };
        for (int i = a.IndexOf("run") + 1; i < a.Count; i++)
        {
            if (withValue.Contains(a[i])) { i++; continue; }
            if (a[i].StartsWith('-')) continue;
            return a[i];
        }
        return "";
    }

    [GeneratedRegex(@"https?://(?:localhost|127\.0\.0\.1|0\.0\.0\.0|\[::1?\]|[\w.-]+):\d{2,5}(?:/[^\s""'<>]*)?", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRx();

    [GeneratedRegex(@"(?i)local:|listening|running (?:on|at)|serving|server (?:is )?(?:running|started|ready)|ready (?:in|on)|started server|available on|now listening|dev server|➜")]
    private static partial Regex ServerWordsRx();

    /// <summary>Adresse d'un serveur de développement annoncée dans la sortie (« Local: http://localhost:5173/ »).</summary>
    internal static string? ServerUrl(IReadOnlyList<string> lines)
    {
        foreach (var l in lines.Reverse())
        {
            var m = UrlRx().Match(l);
            if (m.Success && ServerWordsRx().IsMatch(l))
                return m.Value.Replace("0.0.0.0", "localhost").Replace("[::]", "localhost").Replace("[::1]", "localhost").TrimEnd('/', '.', ',', ')', ']', ';').TrimEnd('/');
        }
        return null;
    }
}
