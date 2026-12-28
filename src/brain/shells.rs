//! Reconnaît les shells, distingue interactif / non interactif et fabrique un titre lisible.
//! Portage de `Shells.cs`.

const SHELL_NAMES: [&str; 8] = ["powershell.exe", "pwsh.exe", "cmd.exe", "bash.exe", "sh.exe", "zsh.exe", "fish.exe", "nu.exe"];
const IGNORED_CHILDREN: [&str; 2] = ["conhost.exe", "openconsole.exe"];
const BROWSERS: [&str; 12] = [
    "chrome.exe", "msedge.exe", "brave.exe", "firefox.exe", "opera.exe", "vivaldi.exe",
    "helium.exe", "chromium.exe", "arc.exe", "thorium.exe", "librewolf.exe", "waterfox.exe",
];
const INTERPRETERS: [&str; 10] = ["node", "python", "python3", "pythonw", "py", "ruby", "perl", "php", "bun", "deno"];
const GENERIC_SCRIPT_NAMES: [&str; 7] = ["cli", "index", "main", "run", "bin", "__main__", "entry"];

fn is_in(list: &[&str], s: &str) -> bool {
    list.iter().any(|x| x.eq_ignore_ascii_case(s))
}

// ── Chemins façon Windows : « / » et « \ » séparent ──────────────────────────────────────────────

/// Dernier élément du chemin (vide si le chemin finit par un séparateur).
pub fn file_name(p: &str) -> &str {
    p.rsplit(['\\', '/']).next().unwrap_or("")
}

/// Nom du fichier sans sa dernière extension.
pub fn file_stem(p: &str) -> &str {
    let n = file_name(p);
    match n.rfind('.') {
        Some(i) => &n[..i],
        None => n,
    }
}

/// Dossier qui contient l'élément ; Some("") pour un nom seul, None à la racine d'un disque.
pub fn dir_name(p: &str) -> Option<String> {
    if p.is_empty() {
        return None;
    }
    match p.rfind(['\\', '/']) {
        None => Some(String::new()),
        Some(i) => {
            let d = &p[..i];
            if d.is_empty() || (d.len() == 2 && d.ends_with(':')) {
                // racine d'un disque : « C:\x.js » → « C:\ », mais « C:\ » seul n'a pas de dossier
                (p.len() > i + 1).then(|| p[..=i].to_string())
            } else {
                Some(d.to_string())
            }
        }
    }
}

pub fn is_shell(exe: &str) -> bool {
    is_in(&SHELL_NAMES, exe)
}

/// Shell par lequel Claude Code exécute une commande (outils PowerShell et Bash).
pub fn is_claude_launcher(cmdline: Option<&str>) -> bool {
    cmdline.is_some_and(|c| c.contains("__claudeCodeScript") || c.contains("__claude_line"))
}

pub fn is_ignored_child(exe: &str) -> bool {
    is_in(&IGNORED_CHILDREN, exe)
}

/// Passerelle d'une extension de navigateur (« native messaging host ») : le navigateur la lance et
/// elle attend tant qu'il est ouvert. Ce n'est pas une tâche à suivre.
pub fn is_browser_helper(cmdline: Option<&str>, parent_exe: Option<&str>) -> bool {
    parent_exe.is_some_and(|p| is_in(&BROWSERS, p))
        || cmdline.is_some_and(|c| {
            let l = c.to_lowercase();
            l.contains("chrome-extension://") || l.contains("moz-extension://")
        })
}

pub fn pretty(exe: &str) -> String {
    let s = file_stem(exe).to_lowercase();
    match s.as_str() {
        "powershell" => "PowerShell 5".into(),
        "pwsh" => "PowerShell".into(),
        _ => s,
    }
}

/// Vrai si le shell attend des commandes tapées par quelqu'un (pas « -c … », « /c … », un script…).
pub fn is_interactive(exe: &str, cmdline: Option<&str>) -> bool {
    let Some(cmdline) = cmdline else { return true };
    let args: Vec<String> = split(cmdline).into_iter().skip(1).collect();
    let name = file_stem(exe).to_lowercase();

    if name == "cmd" {
        for a in &args {
            let l = a.to_lowercase();
            if l.starts_with("/k") {
                return true;
            }
            if l.starts_with("/c") || l.starts_with("/r") {
                return false;
            }
        }
        return true;
    }

    if name == "powershell" || name == "pwsh" {
        const NON_INTERACTIVE: [&str; 10] = ["-c", "-command", "-f", "-file", "-e", "-ec", "-encodedcommand", "-noninteractive", "-noni", "-cwa"];
        const WITH_VALUE: [&str; 20] = [
            "-executionpolicy", "-ep", "-ex", "-exec", "-workingdirectory", "-wd", "-windowstyle", "-w", "-win",
            "-outputformat", "-of", "-o", "-inputformat", "-if", "-configurationname", "-config", "-settingsfile",
            "-version", "-v", "-psconsolefile",
        ];
        let mut saw_non_interactive = false;
        let mut i = 0;
        while i < args.len() {
            let mut l = args[i].to_lowercase();
            if let Some(rest) = l.strip_prefix('/') {
                l = format!("-{rest}");
            }
            if !l.starts_with('-') {
                return false; // script positionnel
            }
            if l.starts_with("-noe") {
                return true; // -NoExit
            }
            if l == "-i" || l == "-interactive" {
                return true;
            }
            if NON_INTERACTIVE.contains(&l.as_str()) || l == "-commandwithargs" {
                saw_non_interactive = true;
                break;
            }
            if WITH_VALUE.contains(&l.as_str()) || l == "-custompipename" {
                i += 1;
            }
            i += 1;
        }
        return !saw_non_interactive;
    }

    // bash, sh, zsh, fish, nu
    for a in &args {
        if a == "-i" || a == "--interactive" {
            return true;
        }
        if a.starts_with("--") {
            continue;
        }
        if a.starts_with('-') {
            if a.contains('c') {
                return false;
            }
            continue;
        }
        return false; // script
    }
    true
}

/// « node C:\...\npm-cli.js install » → « npm install ».
pub fn title(exe: &str, cmdline: &str) -> String {
    let t = split(cmdline);
    let name = file_stem(exe).to_string();
    if t.is_empty() {
        return name;
    }
    let rest: Vec<String> = t.into_iter().skip(1).collect();
    let lower = name.to_lowercase();
    let mut result: String;

    if is_in(&INTERPRETERS, &lower) && !rest.is_empty() {
        let mut idx = 0;
        while idx < rest.len() && rest[idx].starts_with('-') && !matches!(rest[idx].as_str(), "-m" | "-c" | "-e") {
            idx += 1;
        }
        if idx < rest.len() && matches!(rest[idx].as_str(), "-c" | "-e") {
            result = format!("{name} {} {}", rest[idx], join(&rest[idx + 1..]));
        } else if idx < rest.len() && rest[idx] == "-m" && idx + 1 < rest.len() {
            result = join(&rest[idx + 1..]);
        } else if idx < rest.len() {
            let mut script = file_stem(&rest[idx]).to_string();
            if is_in(&GENERIC_SCRIPT_NAMES, &script) {
                let mut dir = dir_name(&rest[idx]);
                while let Some(d) = &dir {
                    let n = file_name(d);
                    if is_in(&GENERIC_SCRIPT_NAMES, n) || matches!(n, "dist" | "lib" | "src" | "build") {
                        dir = dir_name(d);
                    } else {
                        break;
                    }
                }
                if let Some(d) = dir {
                    script = file_name(&d).to_string();
                }
            }
            let script = match script.as_str() {
                "npm-cli" => "npm".to_string(),
                "npx-cli" => "npx".to_string(),
                _ => script,
            };
            result = format!("{script} {}", join(&rest[idx + 1..]));
        } else {
            result = format!("{name} {}", join(&rest));
        }
    } else if lower == "cmd" {
        let i = rest.iter().position(|a| a.to_lowercase().starts_with("/c"));
        result = match i {
            Some(i) => join(&rest[i + 1..]),
            None => "cmd".into(),
        };
        if let Some(i) = i {
            if rest[i].len() > 2 {
                result = format!("{} {result}", &rest[i][2..]);
            }
        }
    } else if lower == "powershell" || lower == "pwsh" {
        let i = rest.iter().position(|a| matches!(a.to_lowercase().as_str(), "-c" | "-command" | "-f" | "-file" | "/c" | "/command"));
        result = match i {
            Some(i) => join(&rest[i + 1..]),
            None => join(&rest.iter().filter(|a| !a.starts_with('-')).cloned().collect::<Vec<_>>()),
        };
        if result.trim().is_empty() {
            result = pretty(exe);
        }
    } else if matches!(lower.as_str(), "bash" | "sh" | "zsh") {
        let i = rest.iter().position(|a| a.starts_with('-') && !a.starts_with("--") && a.contains('c'));
        result = match i {
            Some(i) => join(&rest[i + 1..]),
            None => format!("{name} {}", join(&rest)),
        };
    } else {
        result = format!("{name} {}", join(&rest));
    }

    result = collapse(result.trim().trim_matches('"').trim());
    // « C:\...\flutter.bat build apk » → « flutter build apk »
    let mut parts = split(&result);
    if !parts.is_empty() && (parts[0].contains('\\') || parts[0].contains('/')) {
        parts[0] = file_stem(parts[0].trim_matches('"')).to_string();
        result = join(&parts);
    }
    if result.is_empty() {
        result = name;
    }
    if result.chars().count() > 90 {
        let cut: String = result.chars().take(89).collect();
        return format!("{cut}…");
    }
    result
}

fn join(parts: &[String]) -> String {
    parts.iter().map(|p| if p.contains(' ') { format!("\"{p}\"") } else { p.clone() }).collect::<Vec<_>>().join(" ")
}

fn collapse(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    let mut space = false;
    for c in s.chars() {
        if c.is_whitespace() {
            if !space {
                out.push(' ');
            }
            space = true;
        } else {
            out.push(c);
            space = false;
        }
    }
    out
}

/// Découpage simplifié façon Windows (guillemets, \").
pub fn split(cmdline: &str) -> Vec<String> {
    let chars: Vec<char> = cmdline.chars().collect();
    let mut res = Vec::new();
    let mut cur = String::new();
    let (mut in_q, mut any) = (false, false);
    let mut i = 0;
    while i < chars.len() {
        let c = chars[i];
        if c == '\\' && i + 1 < chars.len() && chars[i + 1] == '"' {
            cur.push('"');
            i += 1;
            any = true;
        } else if c == '"' {
            in_q = !in_q;
            any = true;
        } else if c.is_whitespace() && !in_q {
            if any {
                res.push(std::mem::take(&mut cur));
                any = false;
            }
        } else {
            cur.push(c);
            any = true;
        }
        i += 1;
    }
    if any {
        res.push(cur);
    }
    res
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn interactive_detection() {
        for (exe, cmd, expected) in [
            ("pwsh.exe", "pwsh.exe", true),
            ("pwsh.exe", "pwsh.exe -NoLogo", true),
            ("pwsh.exe", "pwsh.exe -NoExit -Command \". shellIntegration.ps1\"", true),
            ("powershell.exe", "powershell.exe -NoProfile -Command Get-Date", false),
            ("powershell.exe", "powershell.exe -NoProfile -NonInteractive -EncodedCommand ZQBjAGgAbwA=", false),
            ("powershell.exe", "powershell.exe script.ps1", false),
            ("cmd.exe", "C:\\WINDOWS\\system32\\cmd.exe", true),
            ("cmd.exe", "cmd.exe /k vcvars64.bat", true),
            ("cmd.exe", "cmd.exe /d /s /c \"npm run build\"", false),
            ("bash.exe", "bash.exe --login -i", true),
            ("bash.exe", "bash.exe -c \"sleep 5\"", false),
            ("bash.exe", "bash.exe -lc \"make\"", false),
            ("bash.exe", "bash.exe build.sh", false),
        ] {
            assert_eq!(is_interactive(exe, Some(cmd)), expected, "{cmd}");
        }
    }

    #[test]
    fn titles() {
        for (exe, cmd, expected_start) in [
            ("node.exe", "\"C:\\Program Files\\nodejs\\node.exe\" \"C:\\Program Files\\nodejs\\node_modules\\npm\\bin\\npm-cli.js\" install", "npm install"),
            ("python.exe", "python.exe -m pip install requests", "pip install requests"),
            ("python.exe", "python -c \"import time; time.sleep(1)\"", "python -c"),
            ("cmd.exe", "C:\\WINDOWS\\system32\\cmd.exe /c \"\"C:\\flutter\\bin\\flutter.bat\" build apk --debug\"", "flutter build apk --debug"),
            ("git.exe", "\"C:\\Program Files\\Git\\cmd\\git.exe\" clone https://github.com/a/b", "git clone https://github.com/a/b"),
        ] {
            let t = title(exe, cmd);
            assert!(t.starts_with(expected_start), "{t} ne commence pas par {expected_start}");
        }
    }

    #[test]
    fn claude_launcher_detection() {
        assert!(is_claude_launcher(Some("powershell.exe -NoProfile -Command \"$__claudeCodeScript = $env:X\"")));
        assert!(is_claude_launcher(Some("bash.exe -c \"... eval \\\"$__claude_line\\\"\"")));
        assert!(!is_claude_launcher(Some("pwsh.exe -NoLogo")));
    }

    #[test]
    fn browser_extension_hosts_are_recognized() {
        for (cmd, parent, expected) in [
            ("\"C:\\Program Files (x86)\\Internet Download Manager\\IDMMsgHost.exe\" chrome-extension://llbjbkhnmlidjebalopleeepgdfgcpec/ --parent-window=0", None, true),
            ("C:\\WINDOWS\\system32\\cmd.exe /d /s /c \"\"C:\\x\\host.exe\" chrome-extension://abc/\"", None, true),
            ("C:\\WINDOWS\\system32\\cmd.exe /d /s /c \"\"C:\\x\\host.bat\" C:\\x\\manifest.json {id}\"", Some("firefox.exe"), true),
            ("C:\\WINDOWS\\system32\\cmd.exe /c npm run build", Some("explorer.exe"), false),
            ("python download.py https://example.com/file.zip", None, false),
        ] {
            assert_eq!(is_browser_helper(Some(cmd), parent), expected, "{cmd}");
        }
    }

    #[test]
    fn path_helpers_follow_windows_rules() {
        assert_eq!(file_name(r"C:\a\b.txt"), "b.txt");
        assert_eq!(file_name("a/b/c"), "c");
        assert_eq!(file_name(r"C:\a\"), "");
        assert_eq!(file_stem("npm-cli.js"), "npm-cli");
        assert_eq!(dir_name(r"C:\a\b\x.js").as_deref(), Some(r"C:\a\b"));
        assert_eq!(dir_name("x.js").as_deref(), Some(""));
    }
}
