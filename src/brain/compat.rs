//! Vérifie que BgWatch comprend toujours la façon dont Claude Code lance ses commandes (comme la 2.29).
//! Deux signaux : des fichiers `.output` apparaissent sans shell lanceur reconnu, ou des commandes de Claude
//! tournent sans qu'on retrouve leur fichier de sortie. 5 échecs de suite pour alerter, un succès pour revenir.

use std::collections::{HashMap, HashSet, VecDeque};
use std::path::PathBuf;
use std::sync::LazyLock;

use fancy_regex::Regex;

const NEEDED: u32 = 5;
const SETTLE: f64 = 8.0;
const RECENT: f64 = 600.0;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum State {
    #[default]
    Ok,
    CommandsNotRecognized,
    OutputNotFound,
}

static VERSION: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?i)claude-code[\\/](\d+\.\d+\.\d+)").unwrap());

#[derive(Default)]
pub struct Compat {
    start: f64,
    launchers: HashMap<i64, (f64, f64)>,
    seen: HashSet<PathBuf>,
    pending: VecDeque<f64>,
    files_without_launcher: u32,
    jobs_without_file: u32,
    tick: u64,
    pub version: Option<String>,
    pub state: State,
}

/// Une commande courte peut finir entre deux passages sans que son shell soit vu : un lanceur reconnu dans
/// les 10 minutes qui précèdent suffit.
pub fn covers_file(file: f64, created: f64, last_seen: f64) -> bool {
    file >= created - 3.0 && file <= last_seen + RECENT
}

impl Compat {
    pub fn new(now: f64) -> Self {
        Compat { start: now, ..Default::default() }
    }

    /// Un shell lanceur de Claude est en vie (`created` : heure de création, secondes Unix).
    pub fn note_launcher(&mut self, id: i64, created: f64, now: f64, cmdline: &str) {
        let e = self.launchers.entry(id).or_insert((created, now));
        e.1 = now;
        if let Ok(Some(m)) = VERSION.captures(cmdline) {
            self.version = Some(m[1].to_string());
        }
    }

    /// Une commande de Claude a (ou n'a pas) retrouvé son fichier de sortie.
    pub fn note_job_output(&mut self, found: bool) {
        self.jobs_without_file = if found { 0 } else { self.jobs_without_file + 1 };
        self.update();
    }

    /// À chaque passage du scanner (un sur trois suffit).
    pub fn evaluate(&mut self, now: f64, files: &[(PathBuf, f64)]) {
        self.tick += 1;
        if self.tick % 3 != 0 {
            return;
        }
        for (p, created) in files {
            let agent = crate::brain::claude_tasks::is_agent_output(&p.to_string_lossy());
            if *created >= self.start && !agent && self.seen.insert(p.clone()) {
                self.pending.push_back(*created);
            }
        }
        while self.pending.front().is_some_and(|c| now - c > SETTLE) {
            let c = self.pending.pop_front().unwrap();
            let matched = self.launchers.values().any(|(created, last)| covers_file(c, *created, *last));
            self.files_without_launcher = if matched { 0 } else { self.files_without_launcher + 1 };
        }
        self.launchers.retain(|_, (_, last)| now - *last <= RECENT);
        self.update();
    }

    fn update(&mut self) {
        self.state = if self.files_without_launcher >= NEEDED {
            State::CommandsNotRecognized
        } else if self.jobs_without_file >= NEEDED {
            State::OutputNotFound
        } else {
            State::Ok
        };
    }
}

pub fn describe(s: State, version: Option<&str>) -> String {
    let v = version.map(|v| format!(" {v}")).unwrap_or_default();
    match s {
        State::CommandsNotRecognized => format!("Claude Code{v} lance ses commandes d'une nouvelle façon : BgWatch ne les reconnaît plus."),
        State::OutputNotFound => format!("Claude Code{v} range la sortie de ses commandes ailleurs : plus de pourcentages pour Claude."),
        State::Ok => String::new(),
    }
}

/// Page « nouveau signalement » GitHub préremplie : versions seulement, aucune donnée personnelle.
pub fn issue_url(s: State, version: Option<&str>, app_version: &str) -> String {
    let enc = |t: &str| t.bytes().map(|b| if b.is_ascii_alphanumeric() || b"-_.~".contains(&b) { (b as char).to_string() } else { format!("%{b:02X}") }).collect::<String>();
    let v = version.unwrap_or("?");
    let name = format!("{s:?}");
    let title = format!("Claude Code {v} : {name}");
    let body = format!("BgWatch: {app_version}\nClaude Code: {v}\nProblem: {name}\n");
    format!("https://github.com/dimitrimabom/BgWatch/issues/new?title={}&body={}", enc(&title), enc(&body))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn file(n: u32, at: f64) -> (PathBuf, f64) {
        (PathBuf::from(format!("/t/{n}.output")), at)
    }

    #[test]
    fn covers_window() {
        assert!(covers_file(100.0, 100.0, 120.0));
        assert!(covers_file(98.0, 100.0, 120.0));
        assert!(!covers_file(90.0, 100.0, 120.0));
        assert!(covers_file(700.0, 100.0, 120.0));
        assert!(!covers_file(721.0, 100.0, 120.0));
    }

    #[test]
    fn alerts_after_five_unmatched_files_and_recovers() {
        let mut c = Compat::new(0.0);
        let mut now = 1000.0;
        for n in 0..5 {
            let f = [file(n, now)];
            now += 20.0;
            for _ in 0..3 {
                c.evaluate(now, &f);
            }
        }
        assert_eq!(c.state, State::CommandsNotRecognized);
        c.note_launcher(1, now - 5.0, now, "");
        let f = [file(99, now - 1.0)];
        now += 20.0;
        for _ in 0..3 {
            c.evaluate(now, &f);
        }
        assert_eq!(c.state, State::Ok);
    }

    #[test]
    fn alerts_when_outputs_are_missing() {
        let mut c = Compat::new(0.0);
        for _ in 0..5 {
            c.note_job_output(false);
        }
        assert_eq!(c.state, State::OutputNotFound);
        c.note_job_output(true);
        assert_eq!(c.state, State::Ok);
    }

    #[test]
    fn version_and_url() {
        let mut c = Compat::new(0.0);
        c.note_launcher(1, 0.0, 1.0, r"C:\x\claude-code\2.1.5\claude.exe");
        assert_eq!(c.version.as_deref(), Some("2.1.5"));
        let u = issue_url(State::OutputNotFound, Some("2.1.5"), "3.0.5");
        assert!(u.starts_with("https://github.com/") && u.contains("2.1.5") && !u.contains(' '));
    }
}
