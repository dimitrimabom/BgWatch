//! Les tâches de fond de Claude Code écrivent leur sortie dans
//! `%TEMP%\claude\<projet>\<session>\tasks\<id>.output`. Le fichier est créé juste avant le shell qui
//! exécute la commande : on les associe par l'heure. Portage de `ClaudeTasks.cs`.

use std::collections::HashSet;
use std::io::{Read, Seek, SeekFrom};
use std::path::{Path, PathBuf};
use std::sync::LazyLock;

use fancy_regex::Regex;

use super::progress::ConsoleTail;

static ANSI: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)|\x1B[()][A-Za-z0-9]").unwrap());
static AGENT_ID: LazyLock<Regex> = LazyLock::new(|| Regex::new("^a[0-9a-f]{16}$").unwrap());

/// Sortie d'un sous-agent (a + 16 chiffres hexa) : aucun shell ne l'accompagne.
pub fn is_agent_output(path: &str) -> bool {
    AGENT_ID.is_match(super::shells::file_stem(path)).unwrap_or(false)
}

/// Dossiers où Claude Code (terminal ou appli de bureau) range ses sorties.
pub fn roots() -> Vec<PathBuf> {
    let mut v = vec![std::env::temp_dir().join("claude")];
    if let Some(local) = std::env::var_os("LOCALAPPDATA") {
        if let Ok(rd) = std::fs::read_dir(Path::new(&local).join("Packages")) {
            for d in rd.flatten() {
                if d.file_name().to_string_lossy().starts_with("Claude_") {
                    v.push(d.path().join("LocalCache").join("Local").join("Temp").join("claude"));
                }
            }
        }
    }
    v
}

fn walk(dir: &Path, depth: usize, out: &mut Vec<PathBuf>) {
    if depth > 8 {
        return;
    }
    let Ok(rd) = std::fs::read_dir(dir) else { return };
    for e in rd.flatten() {
        let p = e.path();
        match e.file_type() {
            Ok(t) if t.is_dir() => walk(&p, depth + 1, out),
            Ok(_) if p.extension().is_some_and(|x| x == "output") => out.push(p),
            _ => {}
        }
    }
}

/// Fichiers `.output` créés depuis moins de 3 jours : (chemin, heure de création en secondes Unix).
pub fn recent_files(now: f64) -> Vec<(PathBuf, f64)> {
    let mut all = Vec::new();
    for r in roots() {
        walk(&r, 0, &mut all);
    }
    all.into_iter()
        .filter_map(|p| {
            let c = std::fs::metadata(&p).ok()?.created().ok()?.duration_since(std::time::UNIX_EPOCH).ok()?.as_secs_f64();
            ((now - c) < 3.0 * 86400.0).then_some((p, c))
        })
        .collect()
}

/// Fichier de sortie créé dans les secondes qui précèdent le lancement du shell (`start` : secondes Unix).
/// On préfère le plus récent créé avant ; sinon, horloges très proches, un fichier créé dans la seconde
/// qui suit. Jamais un fichier déjà attribué.
pub fn find_output(files: &[(PathBuf, f64)], start: f64, taken: &HashSet<PathBuf>) -> Option<PathBuf> {
    let (mut before, mut after): (Option<&PathBuf>, Option<&PathBuf>) = (None, None);
    let (mut best_before, mut best_after) = (f64::MAX, f64::MAX);
    for (p, c) in files {
        if taken.contains(p) {
            continue;
        }
        let d = start - c;
        if (0.0..=6.0).contains(&d) && d < best_before {
            before = Some(p);
            best_before = d;
        } else if (-1.0..0.0).contains(&d) && -d < best_after {
            after = Some(p);
            best_after = -d;
        }
    }
    before.or(after).cloned()
}

/// Dernières lignes d'un texte, telles qu'un terminal les afficherait (`\r` = retour en début de ligne).
pub fn tail_from_text(text: &str) -> Option<ConsoleTail> {
    let clean = ANSI.replace_all(text, "");
    let mut lines: Vec<String> = clean
        .split('\n')
        .map(|l| {
            let l = l.trim_end_matches('\r');
            l.split('\r').filter(|s| !s.trim().is_empty()).next_back().unwrap_or("").trim_end().to_string()
        })
        .collect();
    while lines.last().is_some_and(|l| l.is_empty()) {
        lines.pop();
    }
    if lines.is_empty() {
        return None;
    }
    let keep = lines.len().saturating_sub(40); // assez pour toutes les couches d'un docker pull
    let tail: Vec<String> = lines.split_off(keep);
    let cursor = tail.len() - 1;
    Some(ConsoleTail { lines: tail, cursor_index: cursor, top_lines: Vec::new() })
}

/// Lit la fin (16 Ko) d'un fichier de sortie, même s'il est en cours d'écriture.
pub fn read_tail(path: &Path) -> Option<ConsoleTail> {
    let mut f = std::fs::File::open(path).ok()?;
    let len = f.metadata().ok()?.len();
    if len == 0 {
        return None;
    }
    let start = len.saturating_sub(16384);
    f.seek(SeekFrom::Start(start)).ok()?;
    let mut buf = Vec::new();
    f.read_to_end(&mut buf).ok()?;
    tail_from_text(&String::from_utf8_lossy(&buf))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn files(list: &[(&str, f64)]) -> Vec<(PathBuf, f64)> {
        list.iter().map(|(p, c)| (PathBuf::from(p), *c)).collect()
    }

    #[test]
    fn agent_outputs_are_recognized() {
        assert!(is_agent_output(r"C:\t\tasks\a0123456789abcdef.output"));
        assert!(!is_agent_output(r"C:\t\tasks\bq8z2k4x1.output"));
    }

    #[test]
    fn the_output_file_created_just_before_the_shell_is_chosen() {
        let f = files(&[("old", 90.0), ("near", 98.0), ("nearer", 99.5), ("later", 100.5)]);
        let none = HashSet::new();
        assert_eq!(find_output(&f, 100.0, &none), Some(PathBuf::from("nearer")));
        // déjà attribué : on prend le suivant
        let taken: HashSet<PathBuf> = [PathBuf::from("nearer")].into();
        assert_eq!(find_output(&f, 100.0, &taken), Some(PathBuf::from("near")));
        // sinon un fichier créé dans la seconde qui suit
        assert_eq!(find_output(&files(&[("later", 100.5)]), 100.0, &none), Some(PathBuf::from("later")));
        assert_eq!(find_output(&files(&[("too-late", 102.0), ("too-old", 80.0)]), 100.0, &none), None);
    }

    #[test]
    fn terminal_codes_and_carriage_returns_are_resolved() {
        let t = tail_from_text("start\n\x1b[32mdone\x1b[0m\nprogress 10%\rprogress 60%\r\n\n").unwrap();
        assert_eq!(t.lines, vec!["start", "done", "progress 60%"]);
        assert_eq!(t.cursor_index, 2);
        assert!(tail_from_text("\n\n").is_none());
    }

    #[test]
    fn only_the_last_forty_lines_are_kept() {
        let text: String = (0..100).map(|i| format!("l{i}\n")).collect();
        let t = tail_from_text(&text).unwrap();
        assert_eq!(t.lines.len(), 40);
        assert_eq!(t.lines[0], "l60");
    }
}
