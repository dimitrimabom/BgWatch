//! Relancer une tâche terminée dans son dossier d'origine (port de `JobActions.Rerun` de la 2.29).

#[derive(Debug, Clone, PartialEq)]
pub struct Plan {
    pub exe: String,
    pub args: Vec<String>,
    pub command: String,
    pub folder: String,
}

/// Un argument entre guillemets selon les règles de Windows (celles que suit aussi Git Bash).
pub fn quote_arg(s: &str) -> String {
    let mut out = String::from("\"");
    let mut slashes = 0usize;
    for ch in s.chars() {
        match ch {
            '\\' => slashes += 1,
            '"' => {
                out.push_str(&"\\".repeat(slashes * 2 + 1));
                out.push('"');
                slashes = 0;
            }
            c => {
                out.push_str(&"\\".repeat(slashes));
                out.push(c);
                slashes = 0;
            }
        }
    }
    out.push_str(&"\\".repeat(slashes * 2));
    out.push('"');
    out
}

fn base64(bytes: &[u8]) -> String {
    const T: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::new();
    for c in bytes.chunks(3) {
        let n = (u32::from(c[0]) << 16) | (u32::from(*c.get(1).unwrap_or(&0)) << 8) | u32::from(*c.get(2).unwrap_or(&0));
        out.push(T[(n >> 18) as usize & 63] as char);
        out.push(T[(n >> 12) as usize & 63] as char);
        out.push(if c.len() > 1 { T[(n >> 6) as usize & 63] as char } else { '=' });
        out.push(if c.len() > 2 { T[n as usize & 63] as char } else { '=' });
    }
    out
}

/// `shell` : nom du shell d'origine ("PowerShell", "cmd", "bash"…), vide s'il est inconnu.
/// None si on ne connaît pas la commande exacte, si le dossier a disparu ou si Git Bash manque.
pub fn plan(command: &str, shell: &str, cwd: Option<&str>, from_agent: bool, bash: Option<&str>, folder_exists: impl Fn(&str) -> bool) -> Option<Plan> {
    let cwd = cwd.filter(|c| !c.trim().is_empty() && folder_exists(c))?;
    let cmd = command.trim();
    if cmd.is_empty() {
        return None;
    }
    let sh = shell.to_lowercase();
    let sh = sh.trim_end_matches(".exe");
    let p = |exe: &str, args: Vec<String>| Some(Plan { exe: exe.into(), args, command: cmd.into(), folder: cwd.into() });
    match sh {
        "" => {
            if from_agent {
                return None;
            }
            p("cmd.exe", vec!["/s".into(), "/k".into(), format!("\"{cmd}\"")])
        }
        "powershell" | "pwsh" => {
            let utf16: Vec<u8> = cmd.encode_utf16().flat_map(u16::to_le_bytes).collect();
            p(&format!("{sh}.exe"), vec!["-NoExit".into(), "-EncodedCommand".into(), base64(&utf16)])
        }
        "cmd" => p("cmd.exe", vec!["/s".into(), "/k".into(), format!("\"{cmd}\"")]),
        "bash" | "sh" => {
            let b = bash?;
            p(b, vec!["-c".into(), quote_arg(&format!("{cmd}\nexec bash -i"))])
        }
        _ => None,
    }
}

/// Git Bash, comme celui qu'utilise Claude Code. Jamais le bash.exe de System32 (WSL).
pub fn find_git_bash() -> Option<String> {
    let mut c: Vec<std::path::PathBuf> = Vec::new();
    if let Ok(e) = std::env::var("CLAUDE_CODE_GIT_BASH_PATH") {
        c.push(e.into());
    }
    for v in ["ProgramFiles", "ProgramFiles(x86)"] {
        if let Ok(pf) = std::env::var(v) {
            c.push(std::path::Path::new(&pf).join("Git").join("bin").join("bash.exe"));
        }
    }
    if let Ok(l) = std::env::var("LOCALAPPDATA") {
        c.push(std::path::Path::new(&l).join("Programs").join("Git").join("bin").join("bash.exe"));
    }
    if let Ok(path) = std::env::var("PATH") {
        for d in path.split(';').filter(|d| !d.is_empty()) {
            if std::path::Path::new(d).join("git.exe").exists() {
                c.push(std::path::Path::new(d).join("..").join("bin").join("bash.exe"));
            }
        }
    }
    let sys = std::env::var("SystemRoot").unwrap_or_default().to_lowercase();
    c.into_iter().find(|p| p.exists() && !p.to_string_lossy().to_lowercase().starts_with(&sys)).map(|p| p.to_string_lossy().into_owned())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn powershell_is_encoded_utf16() {
        let p = plan("dir", "PowerShell", Some("C:\\x"), false, None, |_| true).unwrap();
        assert_eq!(p.exe, "powershell.exe");
        assert_eq!(p.args, ["-NoExit", "-EncodedCommand", "ZABpAHIA"]);
    }

    #[test]
    fn unknown_or_missing_gives_none() {
        assert!(plan("x", "zsh", Some("C:\\x"), false, None, |_| true).is_none());
        assert!(plan("x", "bash", Some("C:\\x"), false, None, |_| true).is_none());
        assert!(plan("x", "cmd", Some("C:\\gone"), false, None, |_| false).is_none());
        assert!(plan("x", "", Some("C:\\x"), true, None, |_| true).is_none());
        assert!(plan("  ", "cmd", Some("C:\\x"), false, None, |_| true).is_none());
    }

    #[test]
    fn cmd_and_quoting() {
        let p = plan("npm test", "cmd", Some("C:\\x"), false, None, |_| true).unwrap();
        assert_eq!(p.args, ["/s", "/k", "\"npm test\""]);
        assert_eq!(quote_arg("a\"b\\"), "\"a\\\"b\\\\\"");
    }
}
