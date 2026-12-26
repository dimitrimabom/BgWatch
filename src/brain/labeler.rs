//! Étiquette explicite d'une commande : l'action et son objet (« Installation de torch »,
//! « Compilation de l'APK Android (release) »). Tirée des arguments de la commande, du dossier de
//! travail (nom du projet) et de ce que la commande affiche. Ne devine jamais : une commande
//! inconnue n'a pas d'étiquette. Textes en français seulement pour l'instant. Portage de `Labeler.cs`.

use std::sync::LazyLock;

use fancy_regex::Regex;

use super::shells::{self, file_name, file_stem};

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct LabelResult {
    pub label: Option<String>,
    pub server_url: Option<String>,
    pub tool: Option<String>,
}

const NOISE: [&str; 17] = [
    "cd", "set-location", "sl", "pushd", "echo", "export", "set", "source", ".", "chcp", "cls", "clear", "true",
    "write-host", "write-output", "sleep", "start-sleep",
];
const NOT_PROJECTS: [&str; 9] = ["system32", "windows", "temp", "tmp", "desktop", "bureau", "downloads", "téléchargements", "documents"];

fn rx(p: &str) -> Regex {
    Regex::new(p).expect("expression invalide")
}

static URL_RX: LazyLock<Regex> =
    LazyLock::new(|| rx(r#"(?i)https?://(?:localhost|127\.0\.0\.1|0\.0\.0\.0|\[::1?\]|[\w.-]+):\d{2,5}(?:/[^\s"'<>]*)?"#));
static SERVER_WORDS: LazyLock<Regex> = LazyLock::new(|| {
    rx(r"(?i)local:|listening|running (?:on|at)|serving|server (?:is )?(?:running|started|ready)|ready (?:in|on)|started server|available on|now listening|dev server|➜")
});

/// `command` : commande normalisée (« npm install react ») ou texte exact donné par le hook de Claude.
/// `cwd` : dossier de travail, pour nommer le projet. `output` : dernières lignes affichées.
pub fn label(command: Option<&str>, cwd: Option<&str>, output: Option<&[&str]>) -> LabelResult {
    let words = main_command(command);
    let tool = words.first().map(|w| tool_name(w));
    let project = project_name(cwd);
    let mut label = tool.as_deref().and_then(|t| for_tool(t, &words[1..], project.as_deref()));

    let url = output.and_then(server_url);
    if url.is_some() && (label.is_none() || is_serverish(&words)) {
        label = Some(match &project {
            Some(p) => format!("Serveur de développement de {p}"),
            None => "Serveur de développement".into(),
        });
    }
    LabelResult { label, server_url: url, tool }
}

// ── Découpage ────────────────────────────────────────────────────────────────────────────────────

/// Sépare sur « && », « || », « ; » et « | ».
fn segments(line: &str) -> Vec<&str> {
    let b = line.as_bytes();
    let mut out = Vec::new();
    let (mut start, mut i) = (0, 0);
    while i < b.len() {
        let two = i + 1 < b.len() && ((b[i] == b'&' && b[i + 1] == b'&') || (b[i] == b'|' && b[i + 1] == b'|'));
        if two {
            out.push(&line[start..i]);
            i += 2;
            start = i;
        } else if b[i] == b';' || b[i] == b'|' {
            out.push(&line[start..i]);
            i += 1;
            start = i;
        } else {
            i += 1;
        }
    }
    out.push(&line[start..]);
    out
}

/// « cd x && npm run build | tee log » → [npm, run, build] : la commande qui fait le vrai travail.
pub fn main_command(command: Option<&str>) -> Vec<String> {
    let Some(command) = command.filter(|c| !c.trim().is_empty()) else { return Vec::new() };
    let first_line = command.split('\n').next().unwrap_or("");
    let mut best: Option<Vec<String>> = None;
    for seg in segments(first_line) {
        let mut t = shells::split(seg.trim());
        while !t.is_empty() && ((t[0].contains('=') && !t[0].starts_with('-')) || matches!(t[0].as_str(), "sudo" | "time" | "&")) {
            t.remove(0);
        }
        if t.is_empty() {
            continue;
        }
        let name = tool_name(&t[0]);
        if NOISE.contains(&name.as_str()) || name == "timeout" || matches!(name.as_str(), "tee" | "head" | "tail" | "grep" | "select-string" | "out-null" | "out-file") {
            continue;
        }
        best = Some(t);
        break; // la première vraie commande de la ligne
    }
    let Some(mut best) = best else { return Vec::new() };
    // npx / python -m / uv run : l'outil est le mot suivant.
    let first = tool_name(&best[0]);
    if matches!(first.as_str(), "npx" | "pnpx" | "bunx") && best.len() > 1 {
        best.remove(0);
    } else if matches!(first.as_str(), "python" | "python3" | "py") && best.len() > 2 && best[1] == "-m" {
        best.drain(..2);
    } else if first == "uv" && best.len() > 2 && matches!(best[1].as_str(), "pip" | "run") {
        let n = if best[1] == "pip" { 1 } else { 2 };
        best.drain(..n);
    }
    best
}

fn tool_name(word: &str) -> String {
    file_stem(word.trim_matches(['"', '\''])).to_lowercase()
}

pub fn project_name(cwd: Option<&str>) -> Option<String> {
    let cwd = cwd.filter(|c| !c.trim().is_empty())?;
    let c = cwd.trim().trim_end_matches(['\\', '/']);
    if c.chars().count() <= 3 {
        return None; // racine d'un disque
    }
    if let Some(home) = std::env::var_os("USERPROFILE") {
        if c.eq_ignore_ascii_case(home.to_string_lossy().trim_end_matches('\\')) {
            return None;
        }
    }
    let name = file_name(c);
    if name.is_empty() || NOT_PROJECTS.iter().any(|n| n.eq_ignore_ascii_case(name)) {
        None
    } else {
        Some(name.to_string())
    }
}

// ── Règles par outil ─────────────────────────────────────────────────────────────────────────────

struct Ctx<'a> {
    project: Option<&'a str>,
}

impl Ctx<'_> {
    fn of(&self, fr: &str) -> String {
        match self.project {
            Some(p) => format!("{fr} de {p}"),
            None => fr.to_string(),
        }
    }
    fn deps(&self) -> String {
        self.of("Installation des dépendances")
    }
}

fn pkgs(p: &[String]) -> String {
    let names: Vec<String> = p.iter().map(|x| clean_package(x)).filter(|x| !x.is_empty()).take(3).collect();
    format!("{}{}", names.join(", "), if p.len() > 3 { "…" } else { "" })
}

fn script_label(script: &str, project: Option<&str>) -> String {
    let c = Ctx { project };
    let s = script.to_lowercase();
    if s == "build" || s == "compile" || s.starts_with("build:") {
        return c.of("Compilation");
    }
    if matches!(s.as_str(), "test" | "t" | "tests") || s.starts_with("test:") {
        return c.of("Tests");
    }
    if matches!(s.as_str(), "dev" | "start" | "serve") || s.starts_with("dev:") {
        return c.of("Serveur de développement");
    }
    if matches!(s.as_str(), "lint" | "format" | "typecheck" | "check") {
        return c.of("Vérification du code");
    }
    match project {
        Some(p) => format!("Script « {script} » de {p}"),
        None => format!("Script « {script} »"),
    }
}

fn for_tool(tool: &str, a: &[String], project: Option<&str>) -> Option<String> {
    let c = Ctx { project };
    let mut args: Vec<String> = a.iter().filter(|x| !x.starts_with('-')).cloned().collect();
    let mut sub: Option<String> = args.first().map(|s| s.to_lowercase());
    let sub_is = |s: &Option<String>, names: &[&str]| s.as_deref().is_some_and(|x| names.contains(&x));
    let arg1_is = |args: &[String], names: &[&str]| args.len() > 1 && names.contains(&args[1].as_str());
    let installing = |p: &[String]| format!("Installation de {}", pkgs(p));

    match tool {
        "git" => match sub.as_deref() {
            Some("clone") if args.len() > 1 => Some(format!("Téléchargement du dépôt {}", repo_name(&args[1]))),
            Some("pull") => Some(match project {
                Some(p) => format!("Mise à jour du dépôt {p}"),
                None => "Mise à jour du dépôt".into(),
            }),
            Some("fetch") => Some(match project {
                Some(p) => format!("Récupération des nouveautés du dépôt {p}"),
                None => "Récupération des nouveautés du dépôt".into(),
            }),
            Some("push") => Some(match project {
                Some(p) => format!("Envoi du dépôt {p}"),
                None => "Envoi du dépôt".into(),
            }),
            Some("lfs") if arg1_is(&args, &["pull", "fetch"]) => Some("Téléchargement des fichiers Git LFS".into()),
            Some("submodule") => Some("Mise à jour des sous-modules Git".into()),
            Some("gc") => Some("Nettoyage du dépôt Git".into()),
            _ => None,
        },

        "npm" | "pnpm" | "yarn" | "bun" => {
            let Some(s) = sub.clone() else { return (tool == "yarn").then(|| c.deps()) }; // « yarn » seul = install
            if matches!(s.as_str(), "install" | "i" | "add" | "ci") {
                let pk = &args[1..];
                return Some(if pk.is_empty() { c.deps() } else { installing(pk) });
            }
            if matches!(s.as_str(), "uninstall" | "remove" | "rm") && args.len() > 1 {
                return Some(format!("Désinstallation de {}", pkgs(&args[1..])));
            }
            if matches!(s.as_str(), "update" | "upgrade") {
                return Some(c.of("Mise à jour des dépendances"));
            }
            let script: Option<String> = if matches!(s.as_str(), "run" | "run-script") {
                args.get(1).cloned()
            } else if matches!(s.as_str(), "test" | "t" | "start") {
                Some(s.clone())
            } else if matches!(tool, "yarn" | "pnpm" | "bun") {
                Some(s.clone())
            } else {
                None
            };
            script.map(|sc| script_label(&sc, project))
        }

        "pip" | "pip3" => {
            if sub.as_deref() == Some("install") {
                if a.iter().any(|x| x == "-r" || x == "--requirement") {
                    return Some(c.deps());
                }
                let pk: Vec<String> = args[1..].iter().filter(|x| x.as_str() != ".").cloned().collect();
                if pk.is_empty() {
                    return Some(c.of("Installation"));
                }
                return Some(installing(&pk));
            }
            if sub.as_deref() == Some("uninstall") && args.len() > 1 {
                return Some(format!("Désinstallation de {}", pkgs(&args[1..])));
            }
            if sub.as_deref() == Some("download") && args.len() > 1 {
                return Some(format!("Téléchargement de {}", pkgs(&args[1..])));
            }
            None
        }

        "poetry" | "pipenv" => {
            if sub.is_none() || sub_is(&sub, &["install", "sync"]) {
                Some(c.deps())
            } else if sub.as_deref() == Some("add") && args.len() > 1 {
                Some(installing(&args[1..]))
            } else {
                None
            }
        }

        "pytest" => Some(c.of("Tests")),

        "docker" | "podman" => {
            if sub_is(&sub, &["compose", "container", "image"]) {
                args.remove(0);
                sub = args.first().map(|s| s.to_lowercase());
            }
            let tag = value(a, &["-t", "--tag"]);
            match sub.as_deref() {
                Some("pull") if args.len() > 1 => Some(format!("Téléchargement de l'image {}", args[1])),
                Some("push") if args.len() > 1 => Some(format!("Envoi de l'image {}", args[1])),
                Some("build") => Some(match tag {
                    Some(t) => format!("Construction de l'image {t}"),
                    None => c.of("Construction de l'image"),
                }),
                Some("up") => Some(c.of("Démarrage des conteneurs")),
                Some("down") => Some(c.of("Arrêt des conteneurs")),
                Some("run") if args.len() > 1 => Some(format!("Exécution du conteneur {}", image_of(a))),
                _ => None,
            }
        }

        "flutter" => {
            if sub.as_deref() == Some("build") && args.len() > 1 {
                let mode = if a.iter().any(|x| x == "--debug") {
                    "debug"
                } else if a.iter().any(|x| x == "--profile") {
                    "profile"
                } else {
                    "release"
                };
                let target = match args[1].to_lowercase().as_str() {
                    "apk" => "l'APK Android".to_string(),
                    "appbundle" => "l'App Bundle Android".into(),
                    "ios" | "ipa" => "l'appli iOS".into(),
                    "web" => "la version web".into(),
                    "windows" => "l'appli Windows".into(),
                    "macos" => "l'appli macOS".into(),
                    "linux" => "l'appli Linux".into(),
                    t => t.to_string(),
                };
                let of = project.map(|p| format!(" de {p}")).unwrap_or_default();
                return Some(format!("Compilation de {target}{of} ({mode})"));
            }
            match sub.as_deref() {
                Some("pub") if arg1_is(&args, &["get", "upgrade"]) => Some(c.deps()),
                Some("run") => Some(c.of("Lancement de l'appli")),
                Some("test") => Some(c.of("Tests")),
                Some("clean") => Some(c.of("Nettoyage")),
                Some("upgrade") => Some("Mise à jour de Flutter".into()),
                Some("create") if args.len() > 1 => Some(format!("Création du projet {}", args[1])),
                _ => None,
            }
        }

        "dart" => {
            if sub.as_deref() == Some("pub") && args.len() > 1 && args[1] == "get" {
                Some(c.deps())
            } else if sub.as_deref() == Some("test") {
                Some(c.of("Tests"))
            } else {
                None
            }
        }

        "dotnet" => match sub.as_deref() {
            Some("build") => Some(c.of("Compilation")),
            Some("publish") => Some(c.of("Publication")),
            Some("test") => Some(c.of("Tests")),
            Some("restore") => Some(c.deps()),
            Some("run") => Some(c.of("Exécution")),
            Some("add") if args.len() > 2 && args[1] == "package" => Some(format!("Installation de {}", args[2])),
            Some("tool") if args.len() > 2 && args[1] == "install" => Some(format!("Installation de {}", args[2])),
            _ => None,
        },

        "cargo" => match sub.as_deref() {
            Some("build") => Some(c.of("Compilation")),
            Some("test") => Some(c.of("Tests")),
            Some("run") => Some(c.of("Exécution")),
            Some("install") if args.len() > 1 => Some(format!("Installation de {}", args[1])),
            Some("fetch") => Some(c.deps()),
            _ => None,
        },

        "go" => match sub.as_deref() {
            Some("build") => Some(c.of("Compilation")),
            Some("test") => Some(c.of("Tests")),
            Some("run") => Some(c.of("Exécution")),
            Some("mod") if arg1_is(&args, &["download", "tidy"]) => Some(c.deps()),
            Some("install") | Some("get") if args.len() > 1 => Some(format!("Installation de {}", clean_package(&args[1]))),
            _ => None,
        },

        "gradlew" | "gradle" => {
            let task = args.first().cloned().unwrap_or_default();
            let tl = task.to_lowercase();
            if tl.starts_with("assemble") || tl.starts_with("bundle") {
                let variant = tl.trim_start_matches("assemble").trim_start_matches("bundle").to_string();
                let suffix = if variant.is_empty() { String::new() } else { format!(" ({variant})") };
                return Some(c.of("Compilation") + &suffix);
            }
            match tl.as_str() {
                "build" => Some(c.of("Compilation")),
                "test" | "check" => Some(c.of("Tests")),
                "clean" => Some(c.of("Nettoyage")),
                _ => None,
            }
        }

        "mvn" => {
            if args.iter().any(|x| x == "package" || x == "install") {
                Some(c.of("Compilation"))
            } else if args.iter().any(|x| x == "test") {
                Some(c.of("Tests"))
            } else {
                None
            }
        }

        "make" | "cmake" | "msbuild" | "ninja" => Some(c.of("Compilation")),
        "tsc" => Some(c.of("Compilation TypeScript")),

        "vite" | "next" | "nuxt" | "astro" => {
            if sub.as_deref() == Some("build") {
                Some(c.of("Compilation"))
            } else if sub.is_none() || sub_is(&sub, &["dev", "serve", "preview"]) {
                Some(c.of("Serveur de développement"))
            } else {
                None
            }
        }

        "jest" | "vitest" | "mocha" | "playwright" => Some(c.of("Tests")),

        "curl" | "wget" | "invoke-webrequest" | "iwr" | "invoke-restmethod" | "irm" | "start-bitstransfer" | "aria2c" | "yt-dlp" => {
            let url = a.iter().find(|x| x.contains("://")).cloned();
            let mut file = value(a, &["-o", "--output", "-OutFile", "-O", "-Destination"]).map(|o| file_name(o.trim_matches('"')).to_string());
            if file.is_none() {
                file = url.as_deref().and_then(file_from_url);
            }
            match (file, url) {
                (Some(f), _) => Some(format!("Téléchargement de {f}")),
                (None, Some(u)) => Some(format!("Téléchargement depuis {}", host(&u))),
                _ => None,
            }
        }

        "winget" | "choco" | "scoop" => {
            if sub_is(&sub, &["install", "upgrade"]) && args.len() > 1 {
                let what = value(a, &["--id", "-e"]).unwrap_or_else(|| args[args.len() - 1].clone());
                Some(format!("Installation de {what}"))
            } else {
                None
            }
        }

        "copy-item" | "robocopy" | "xcopy" | "cp" => args
            .first()
            .map(|f| format!("Copie de {}", file_name(f.trim_matches('"').trim_end_matches(['\\', '/'])))),

        "expand-archive" | "tar" | "unzip" | "7z" => {
            static ARCHIVE: LazyLock<Regex> = LazyLock::new(|| rx(r"(?i)\.(zip|tar|gz|tgz|7z|rar|xz)\b"));
            args.iter()
                .find(|x| ARCHIVE.is_match(x).unwrap_or(false))
                .map(|f| format!("Extraction de {}", file_name(f.trim_matches('"'))))
        }

        "ping" => args.last().map(|h| format!("Test de connexion à {h}")),
        "iscc" => Some("Compilation de l'installateur".into()),
        _ => None,
    }
}

fn is_serverish(words: &[String]) -> bool {
    words.iter().any(|w| matches!(w.to_lowercase().as_str(), "dev" | "start" | "serve" | "preview" | "runserver" | "up" | "watch"))
}

// ── Petits extracteurs ───────────────────────────────────────────────────────────────────────────

fn value(a: &[String], names: &[&str]) -> Option<String> {
    for i in 0..a.len() {
        for n in names {
            if a[i].eq_ignore_ascii_case(n) && i + 1 < a.len() {
                return Some(a[i + 1].trim_matches(['"', '\'']).to_string());
            }
            let eq = format!("{n}=");
            if a[i].len() >= eq.len() && a[i].is_char_boundary(eq.len()) && a[i][..eq.len()].eq_ignore_ascii_case(&eq) {
                return Some(a[i][eq.len()..].trim_matches(['"', '\'']).to_string());
            }
        }
    }
    None
}

/// « torch==2.5.1 » → torch ; « requests[socks]>=2 » → requests ; « @types/node@20 » → @types/node.
pub fn clean_package(p: &str) -> String {
    static VERSION_AT: LazyLock<Regex> = LazyLock::new(|| rx(r"(?<=.)@[^/@]*$"));
    let mut p = p.trim_matches(['"', '\'']).to_string();
    if p.contains("://") || p.contains('\\') || p.contains(".whl") {
        return file_name(p.split('?').next().unwrap_or("")).to_string(); // npm : adresse ou fichier
    }
    p = VERSION_AT.replace(&p, "").into_owned(); // version après le dernier @ (pas le @ initial d'un scope)
    p = p.split(['=', '<', '>', '!', '~', '[', ';']).next().unwrap_or("").to_string();
    if p.starts_with("github.com/") || (p.matches('/').count() >= 2 && !p.starts_with('@')) {
        p = p.rsplit('/').next().unwrap_or("").to_string();
    }
    p
}

pub fn repo_name(url: &str) -> String {
    let mut u = url.trim_matches(['"', '\'']).trim_end_matches('/').to_string();
    if u.to_lowercase().ends_with(".git") {
        u.truncate(u.len() - 4);
    }
    u.rsplit(['/', ':', '\\']).next().unwrap_or("").to_string()
}

/// Partie « autorité » d'une adresse : (hôte, chemin) ; None si ce n'est pas une adresse.
fn split_url(url: &str) -> Option<(String, String)> {
    let u = url.trim_matches(['"', '\'']);
    let rest = &u[u.find("://")? + 3..];
    let end = rest.find(['/', '?', '#']).unwrap_or(rest.len());
    let (auth, path) = rest.split_at(end);
    let auth = auth.rsplit('@').next().unwrap_or(auth);
    let host = if auth.starts_with('[') {
        auth.split(']').next().map(|h| format!("{h}]")).unwrap_or_default()
    } else {
        auth.split(':').next().unwrap_or("").to_string()
    };
    if host.is_empty() {
        return None;
    }
    let path = path.split(['?', '#']).next().unwrap_or("");
    Some((host.to_lowercase(), path.to_string()))
}

fn percent_decode(s: &str) -> String {
    let b = s.as_bytes();
    let mut out = Vec::with_capacity(b.len());
    let mut i = 0;
    while i < b.len() {
        if b[i] == b'%' && i + 2 < b.len() && s.is_char_boundary(i + 1) && s.is_char_boundary(i + 3) {
            if let Ok(v) = u8::from_str_radix(&s[i + 1..i + 3], 16) {
                out.push(v);
                i += 3;
                continue;
            }
        }
        out.push(b[i]);
        i += 1;
    }
    String::from_utf8_lossy(&out).into_owned()
}

fn file_from_url(url: &str) -> Option<String> {
    let (_, path) = split_url(url)?;
    let name = path.rsplit('/').next().unwrap_or("");
    (!name.is_empty() && name.contains('.')).then(|| percent_decode(name))
}

fn host(url: &str) -> String {
    split_url(url).map(|(h, _)| h).unwrap_or_else(|| url.to_string())
}

fn image_of(a: &[String]) -> String {
    // docker run [options] image [cmd] : la première valeur qui n'est ni une option ni la valeur d'une option.
    const WITH_VALUE: [&str; 11] = ["-p", "-v", "-e", "--name", "-w", "--network", "--env-file", "-u", "--entrypoint", "--mount", "--platform"];
    let mut i = a.iter().position(|x| x == "run").map_or(0, |p| p + 1);
    while i < a.len() {
        if WITH_VALUE.contains(&a[i].as_str()) {
            i += 2;
            continue;
        }
        if a[i].starts_with('-') {
            i += 1;
            continue;
        }
        return a[i].clone();
    }
    String::new()
}

/// Adresse d'un serveur de développement annoncée dans la sortie (« Local: http://localhost:5173/ »).
pub fn server_url(lines: &[&str]) -> Option<String> {
    for l in lines.iter().rev() {
        let Ok(Some(m)) = URL_RX.find(l) else { continue };
        if SERVER_WORDS.is_match(l).unwrap_or(false) {
            let u = m.as_str().replace("0.0.0.0", "localhost").replace("[::]", "localhost").replace("[::1]", "localhost");
            return Some(u.trim_end_matches(['/', '.', ',', ')', ']', ';']).trim_end_matches('/').to_string());
        }
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    const PROJ: &str = r"C:\Users\me\Dev\bgwatch";

    fn lab(cmd: &str) -> Option<String> {
        label(Some(cmd), Some(PROJ), None).label
    }

    #[test]
    fn commands_get_explicit_labels() {
        for (cmd, expected) in [
            ("pip install torch", "Installation de torch"),
            ("pip install torch==2.5.1 numpy>=2", "Installation de torch, numpy"),
            ("pip install -r requirements.txt", "Installation des dépendances de bgwatch"),
            ("python -m pip install requests[socks]", "Installation de requests"),
            ("npm install", "Installation des dépendances de bgwatch"),
            ("npm install react react-dom", "Installation de react, react-dom"),
            ("npm i @types/node@20", "Installation de @types/node"),
            ("npm ci", "Installation des dépendances de bgwatch"),
            ("npm run build", "Compilation de bgwatch"),
            ("npm test", "Tests de bgwatch"),
            ("npm run dev", "Serveur de développement de bgwatch"),
            ("npm run storybook", "Script « storybook » de bgwatch"),
            ("yarn", "Installation des dépendances de bgwatch"),
            ("git clone https://github.com/dimitrimabom/BgWatch.git", "Téléchargement du dépôt BgWatch"),
            ("git clone git@github.com:a/my-repo.git", "Téléchargement du dépôt my-repo"),
            ("git pull", "Mise à jour du dépôt bgwatch"),
            ("git push origin main", "Envoi du dépôt bgwatch"),
            ("docker pull postgres:16", "Téléchargement de l'image postgres:16"),
            ("docker build -t monapp:latest .", "Construction de l'image monapp:latest"),
            ("docker compose up -d", "Démarrage des conteneurs de bgwatch"),
            ("docker run -p 8080:80 --name web nginx", "Exécution du conteneur nginx"),
            ("flutter build apk --release", "Compilation de l'APK Android de bgwatch (release)"),
            ("flutter build appbundle", "Compilation de l'App Bundle Android de bgwatch (release)"),
            ("flutter build web --debug", "Compilation de la version web de bgwatch (debug)"),
            ("flutter pub get", "Installation des dépendances de bgwatch"),
            ("dotnet publish -c Release", "Publication de bgwatch"),
            ("dotnet test", "Tests de bgwatch"),
            ("cargo build --release", "Compilation de bgwatch"),
            ("gradlew assembleDebug", "Compilation de bgwatch (debug)"),
            ("pytest tests/", "Tests de bgwatch"),
            ("curl -L -o setup.zip https://example.com/dl", "Téléchargement de setup.zip"),
            ("Invoke-WebRequest https://example.com/files/data.tar.gz -OutFile x.tgz", "Téléchargement de x.tgz"),
            ("wget https://example.com/files/model.bin", "Téléchargement de model.bin"),
            ("winget install Git.Git", "Installation de Git.Git"),
            (r"Expand-Archive .\pack.zip -DestinationPath out", "Extraction de pack.zip"),
            ("cd /c/x && npm run build 2>&1 | tail -5", "Compilation de bgwatch"),
        ] {
            assert_eq!(lab(cmd).as_deref(), Some(expected), "{cmd}");
        }
    }

    #[test]
    fn unknown_commands_get_no_label() {
        for cmd in ["python train.py", "node server.js", "git status", "monoutil --go"] {
            assert_eq!(lab(cmd), None, "{cmd}");
        }
    }

    #[test]
    fn without_a_project_folder_the_label_stays_correct() {
        assert_eq!(label(Some("npm install"), None, None).label.as_deref(), Some("Installation des dépendances"));
        assert_eq!(label(Some("cargo build"), Some(r"C:\"), None).label.as_deref(), Some("Compilation"));
    }

    #[test]
    fn a_dev_server_is_recognized_from_its_output() {
        let r = label(Some("node server.js"), Some(PROJ), Some(&["Starting...", "Server running at http://0.0.0.0:3000/"]));
        assert_eq!(r.label.as_deref(), Some("Serveur de développement de bgwatch"));
        assert_eq!(r.server_url.as_deref(), Some("http://localhost:3000"));

        let vite = label(Some("npm run dev"), Some(PROJ), Some(&["  VITE v5.0.0  ready in 300 ms", "  ➜  Local:   http://localhost:5173/"]));
        assert_eq!(vite.server_url.as_deref(), Some("http://localhost:5173"));
    }

    #[test]
    fn an_url_in_ordinary_output_is_not_a_server() {
        let r = label(Some("curl https://example.com:8443/x"), Some(PROJ), Some(&["Fetched https://example.com:8443/x"]));
        assert_eq!(r.server_url, None);
    }

    #[test]
    fn url_in_parentheses_is_cleaned() {
        assert_eq!(server_url(&["Serving HTTP on :: port 8765 (http://[::]:8765/) ..."]).as_deref(), Some("http://localhost:8765"));
    }

    #[test]
    fn package_names_are_cleaned() {
        assert_eq!(clean_package("torch==2.5.1"), "torch");
        assert_eq!(clean_package("requests[socks]>=2"), "requests");
        assert_eq!(clean_package("@types/node@20"), "@types/node");
        assert_eq!(repo_name("https://github.com/a/b.git"), "b");
    }
}
