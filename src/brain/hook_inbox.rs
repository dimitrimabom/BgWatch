//! Reçoit ce que le hook PreToolUse de Claude Code dépose dans `~/.bgwatch/hooks` : la commande exacte
//! et sa description, juste avant que Claude ne la lance. Portage de `HookInbox.cs`.
//! Les heures sont des secondes Unix décimales (le C# compare des commandes lancées à 300 ms d'écart).

use std::collections::{HashMap, HashSet};
use std::path::{Path, PathBuf};
use std::sync::LazyLock;

use fancy_regex::Regex;

use super::shells::{file_name, file_stem};

pub const NOTIFICATION_MATCHER: &str = "permission_prompt|elicitation_dialog|elicitation_url_dialog|agent_needs_input";
const RECENT_FOR: f64 = 15.0 * 60.0;

#[derive(Debug, Clone, PartialEq)]
pub struct Event {
    pub time: f64,
    pub command: String,
    pub description: Option<String>,
    pub cwd: Option<String>,
}

impl Event {
    pub fn new(time: f64, command: &str, description: Option<&str>, cwd: Option<&str>) -> Self {
        Self { time, command: command.into(), description: description.map(String::from), cwd: cwd.map(String::from) }
    }

    /// Nom du projet (dossier de travail de Claude), ex. « bgwatch ».
    pub fn project(&self) -> Option<String> {
        let c = self.cwd.as_deref().filter(|c| !c.trim().is_empty())?;
        Some(file_name(c.trim_end_matches(['\\', '/'])).to_string())
    }
}

/// Une session de Claude qui attend l'utilisateur.
#[derive(Debug, Clone, PartialEq)]
pub struct Attention {
    pub session_id: String,
    pub cwd: Option<String>,
    pub message: String,
    pub kind: String,
    pub time: f64,
}

/// Évènement de notification ; None s'il ne signifie pas « Claude attend l'utilisateur ».
pub fn parse_notification(root: &serde_json::Value, time: f64) -> Option<Attention> {
    if root.get("hook_event_name")?.as_str()? != "Notification" {
        return None;
    }
    let kind = root.get("notification_type").and_then(|v| v.as_str()).unwrap_or("");
    let message = root.get("message").and_then(|v| v.as_str()).unwrap_or("");
    let waiting = if kind.is_empty() { message.to_lowercase().contains("permission") } else { NOTIFICATION_MATCHER.split('|').any(|m| m == kind) };
    if !waiting {
        return None;
    }
    Some(Attention {
        session_id: root.get("session_id").and_then(|v| v.as_str()).unwrap_or("").into(),
        cwd: root.get("cwd").and_then(|v| v.as_str()).map(String::from),
        message: message.into(),
        kind: kind.into(),
        time,
    })
}

/// Premier mot de chaque commande d'une ligne (« sleep 40; python x.py | tee » → sleep, python, tee).
pub fn command_words(command: &str) -> Vec<String> {
    static SEP: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"[;&|\n]+|\$\(").unwrap());
    let mut out = Vec::new();
    let mut last = 0;
    let mut segs: Vec<&str> = Vec::new();
    for m in SEP.find_iter(command).flatten() {
        segs.push(&command[last..m.start()]);
        last = m.end();
    }
    segs.push(&command[last..]);
    for seg in segs {
        let first = seg.trim().split(' ').next().unwrap_or("").trim_matches(['(', '"', '\'']);
        if !first.is_empty() {
            out.push(file_stem(first).to_string());
        }
    }
    out
}

/// « bash "/c/Program Files/nodejs/npm" run build » → « npm run build ».
fn simplify(command: &str) -> String {
    static SH: LazyLock<Regex> = LazyLock::new(|| Regex::new(r#"^(?:ba)?sh\s+(?:"[^"]*/([^"/]+)"|\S*/(\S+))"#).unwrap());
    static SPACES: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"[ \t]+").unwrap());
    let t = command.trim();
    let s = match SH.captures(t) {
        Ok(Some(c)) => {
            let whole = c.get(0).unwrap();
            let name = c.get(1).or_else(|| c.get(2)).map(|m| m.as_str()).unwrap_or("");
            format!("{name}{}", &t[whole.end()..])
        }
        _ => t.to_string(),
    };
    SPACES.replace_all(&s, " ").into_owned()
}

fn word_rx(word: &str, after: &str) -> Regex {
    Regex::new(&format!(r"(?i)(?<![\w.-]){}(?!{after})", fancy_regex::escape(word))).unwrap()
}

#[derive(Default)]
pub struct HookInbox {
    events: Vec<Event>,
    /// Gardés plus longtemps et jamais consommés : une même commande de Claude peut lancer plusieurs processus.
    recent: Vec<Event>,
    assigned: HashMap<String, (Event, f64)>,
    attention: Vec<Attention>,
    active_sessions: HashSet<String>,
    read: HashSet<PathBuf>,
}

impl HookInbox {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn add(&mut self, ev: Event) {
        self.events.push(ev.clone());
        self.recent.push(ev);
    }

    pub fn take_attention(&mut self) -> Vec<Attention> {
        std::mem::take(&mut self.attention)
    }

    /// Sessions qui ont lancé un outil depuis le dernier appel : elles n'attendent plus.
    pub fn take_active_sessions(&mut self) -> Vec<String> {
        self.active_sessions.drain().collect()
    }

    /// Évènements pas encore rattachés à un processus (pour retrouver les commandes orphelines).
    pub fn unassigned(&self) -> &[Event] {
        &self.events
    }

    /// Lit un fichier du hook déjà complet.
    pub fn ingest(&mut self, json: &str, created: f64) {
        let Ok(doc) = serde_json::from_str::<serde_json::Value>(json) else { return };
        if let Some(att) = parse_notification(&doc, created) {
            self.attention.push(att);
        } else if let Some(sid) = doc.get("session_id").and_then(|v| v.as_str()).filter(|s| !s.is_empty()) {
            self.active_sessions.insert(sid.into());
        }
        if let Some(command) = doc.get("tool_input").and_then(|i| i.get("command")).and_then(|c| c.as_str()) {
            let desc = doc["tool_input"].get("description").and_then(|d| d.as_str()).map(|d| d.trim()).filter(|d| !d.is_empty());
            let cwd = doc.get("cwd").and_then(|c| c.as_str());
            self.add(Event::new(created, command, desc, cwd));
        }
    }

    /// Lit les fichiers `*.json` du dossier. `delete` : supprimer chaque fichier après lecture, comme le
    /// fait BgWatch ; à `false`, ils restent pour l'autre programme (les deux ne tournent jamais ensemble).
    pub fn poll(&mut self, dir: &Path, now: f64, delete: bool) {
        if let Ok(rd) = std::fs::read_dir(dir) {
            for e in rd.flatten() {
                let path = e.path();
                if path.extension().is_none_or(|x| x != "json") || (!delete && self.read.contains(&path)) {
                    continue;
                }
                let Ok(meta) = e.metadata() else { continue };
                let secs = |t: std::io::Result<std::time::SystemTime>| t.ok().and_then(|t| t.duration_since(std::time::UNIX_EPOCH).ok()).map(|d| d.as_secs_f64());
                let (Some(modified), Some(created)) = (secs(meta.modified()), secs(meta.created())) else { continue };
                if now - modified < 0.4 {
                    continue; // encore en cours d'écriture
                }
                if now - created < 300.0 {
                    if let Ok(text) = std::fs::read_to_string(&path) {
                        self.ingest(&text, created);
                    }
                }
                if delete {
                    let _ = std::fs::remove_file(&path);
                } else {
                    self.read.insert(path);
                }
            }
        }
        self.read.retain(|p| p.exists());
        self.events.retain(|e| now - e.time <= 180.0);
        self.recent.retain(|e| now - e.time <= RECENT_FOR);
        self.assigned.retain(|_, (_, used)| now - *used <= 1800.0);
    }

    /// Description pour un processus détaché de Claude (Git Bash casse le lien de parenté) : la commande
    /// de Claude doit contenir celle du processus, dans le même projet, peu avant son démarrage.
    pub fn describe(&self, title: &str, cwd: Option<&str>, started: f64) -> Option<Event> {
        let wanted = simplify(title);
        let cwd = cwd.filter(|c| !c.trim().is_empty())?;
        if !wanted.contains(' ') {
            return None; // « node » seul : trop vague
        }
        let dir = cwd.trim_end_matches(['\\', '/']);
        let folder = file_name(dir);
        let rx = word_rx(&wanted, r"[\w:.-]");
        let folder_rx = (!folder.is_empty()).then(|| word_rx(folder, r"[\w.-]"));
        let mut best: Option<&Event> = None;
        for e in &self.recent {
            if e.description.is_none() || e.time > started + 4.0 || started - e.time > RECENT_FOR {
                continue;
            }
            if !rx.is_match(&simplify(&e.command)).unwrap_or(false) {
                continue;
            }
            let same_project = e.cwd.as_deref().is_some_and(|c| c.trim_end_matches(['\\', '/']).eq_ignore_ascii_case(dir))
                || folder_rx.as_ref().is_some_and(|r| r.is_match(&e.command).unwrap_or(false));
            if same_project && best.is_none_or(|b| e.time > b.time) {
                best = Some(e);
            }
        }
        best.cloned()
    }

    pub fn assign(&mut self, key: &str, e: &Event, now: f64) {
        self.events.retain(|x| x != e);
        self.assigned.insert(key.into(), (e.clone(), now));
    }

    /// L'évènement du hook qui correspond au shell lanceur de Claude créé à cet instant (le plus proche,
    /// une seule fois). `program_exe` : programme réellement lancé (« python.exe ») que l'évènement doit
    /// citer ; None pour une commande interne du shell, qu'on ne peut pas vérifier.
    pub fn match_event(&mut self, host_key: &str, host_created: f64, program_exe: Option<&str>, now: f64) -> Option<Event> {
        if let Some((e, used)) = self.assigned.get_mut(host_key) {
            *used = now;
            return Some(e.clone());
        }
        let mut best: Option<Event> = None;
        let mut best_d = f64::MAX;
        for e in &self.events {
            let d = host_created - e.time; // le hook part juste avant le lancement de la commande
            if !(-4.0..=8.0).contains(&d) || d.abs() >= best_d {
                continue;
            }
            // Plusieurs commandes peuvent démarrer ensemble : jamais une description qui ne cite pas le programme.
            if let Some(exe) = program_exe {
                if !command_words(&e.command).iter().any(|w| w.eq_ignore_ascii_case(file_stem(exe))) {
                    continue;
                }
            }
            best = Some(e.clone());
            best_d = d.abs();
        }
        if let Some(b) = &best {
            self.events.retain(|x| x != b);
            self.assigned.insert(host_key.into(), (b.clone(), now));
        }
        best
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn command_words_extracts_first_word_of_each_command() {
        for (cmd, expected) in [
            ("sleep 40; python x.py | tee", vec!["sleep", "python", "tee"]),
            ("npm run build", vec!["npm"]),
            ("cd /tmp && make -j4", vec!["cd", "make"]),
            ("echo $(date) done", vec!["echo", "date)"]),
            ("\"C:\\Tools\\node.exe\" app.js", vec!["node"]),
            ("/usr/bin/python3 script.py", vec!["python3"]),
            ("(sleep 1)", vec!["sleep"]),
            ("a\nb", vec!["a", "b"]),
        ] {
            assert_eq!(command_words(cmd), expected, "{cmd}");
        }
    }

    #[test]
    fn project_comes_from_the_working_folder() {
        assert_eq!(Event::new(0.0, "x", None, Some(r"C:\Users\me\Dev\bgwatch\")).project().as_deref(), Some("bgwatch"));
        assert_eq!(Event::new(0.0, "x", None, None).project(), None);
    }

    #[test]
    fn description_is_never_given_to_the_wrong_program() {
        let mut inbox = HookInbox::new();
        let now = 1_000_000.0;
        inbox.events.push(Event::new(now, "Start-Sleep 18; Get-Content x", Some("Lire le résultat"), None));
        inbox.events.push(Event::new(now + 0.3, "python -u train.py", Some("Entraîner le modèle"), None));
        let t = now + 0.4;
        assert!(inbox.match_event("a", t, Some("BgWatch.exe"), now).is_none());
        assert_eq!(inbox.match_event("b", t, Some("python.exe"), now).unwrap().description.as_deref(), Some("Entraîner le modèle"));
        assert_eq!(inbox.match_event("c", t, None, now).unwrap().description.as_deref(), Some("Lire le résultat"));
        // déjà attribué : même réponse, sans consommer d'autre évènement
        assert!(inbox.match_event("b", t, Some("python.exe"), now).is_some());
    }

    const DIR: &str = r"C:\Users\me\Dev\portfolio";
    const T0: f64 = 5_000_000.0;

    fn with(command: &str, description: Option<&str>, cwd: &str) -> HookInbox {
        let mut i = HookInbox::new();
        i.add(Event::new(T0, command, description, Some(cwd)));
        i
    }

    #[test]
    fn finds_the_name_claude_gave() {
        for (claude, seen) in [
            ("npm run build", r#"bash "/c/Program Files/nodejs/npm" run build"#),
            ("npm ci && npm run build 2>&1 | tail -5", r#"bash "/c/Program Files/nodejs/npm" ci"#),
            ("npm run lint; npm run build", r#"bash "/c/Program Files/nodejs/npm" run build"#),
            ("next build", "next build"),
        ] {
            let d = with(claude, Some("Compiler le portfolio"), DIR).describe(seen, Some(DIR), T0 + 20.0);
            assert_eq!(d.and_then(|e| e.description).as_deref(), Some("Compiler le portfolio"), "{claude}");
        }
    }

    #[test]
    fn project_can_be_named_in_the_command() {
        let i = with("cd portfolio && npm ci", Some("Compiler le portfolio"), r"C:\Users\me\Dev");
        assert!(i.describe("npm ci", Some(DIR), T0 + 2.0).is_some());
    }

    #[test]
    fn one_command_can_name_several_processes() {
        let i = with("npm run build", Some("Compiler le portfolio"), DIR);
        assert!(i.describe("npm run build", Some(DIR), T0 + 1.0).is_some());
        assert!(i.describe("npm run build", Some(DIR), T0 + 2.0).is_some());
    }

    #[test]
    fn never_guesses() {
        for (claude, seen, cwd, secs) in [
            ("npm run build", "npm run lint", DIR, 10.0),
            ("npm run build:docs", "npm run build", DIR, 10.0),
            ("npm run build", "npm run build", r"C:\Users\me\Dev\autre", 10.0),
            ("npm run build", "npm run build", DIR, 1200.0),
            ("npm run build", "npm run build", DIR, -60.0),
            ("node server.js", "node", DIR, 10.0),
        ] {
            let i = with(claude, Some("Compiler le portfolio"), DIR);
            assert!(i.describe(seen, Some(cwd), T0 + secs).is_none(), "{claude} / {seen} / {cwd} / {secs}");
        }
        assert!(with("npm ci", None, DIR).describe("npm ci", Some(DIR), T0 + 3.0).is_none());
    }

    #[test]
    fn hook_files_become_events_and_attention() {
        let mut i = HookInbox::new();
        i.ingest(r#"{"session_id":"s1","cwd":"C:\\p","tool_input":{"command":"npm ci","description":"  Installer  "}}"#, 10.0);
        assert_eq!(i.unassigned()[0].description.as_deref(), Some("Installer"));
        assert_eq!(i.take_active_sessions(), vec!["s1".to_string()]);
        i.ingest(r#"{"hook_event_name":"Notification","notification_type":"permission_prompt","session_id":"s2","message":"ok"}"#, 11.0);
        let att = i.take_attention();
        assert_eq!(att.len(), 1);
        assert_eq!(att[0].session_id, "s2");
        // notification sans importance : pas d'attente
        i.ingest(r#"{"hook_event_name":"Notification","notification_type":"idle_prompt","session_id":"s3"}"#, 12.0);
        assert!(i.take_attention().is_empty());
        // anciennes versions : pas de type, le mot « permission » suffit
        i.ingest(r#"{"hook_event_name":"Notification","message":"Claude needs your permission","session_id":"s4"}"#, 13.0);
        assert_eq!(i.take_attention().len(), 1);
    }

    #[test]
    fn polling_reads_files_without_deleting_them_when_asked() {
        let dir = std::env::temp_dir().join(format!("bgw-hooks-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        std::fs::write(dir.join("a.json"), r#"{"tool_input":{"command":"npm ci","description":"Installer"}}"#).unwrap();
        let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap().as_secs_f64() + 5.0;
        let mut i = HookInbox::new();
        i.poll(&dir, now, false);
        i.poll(&dir, now, false); // deuxième passage : pas de doublon
        assert_eq!(i.unassigned().len(), 1);
        assert!(dir.join("a.json").exists());
        i.poll(&dir, now, true);
        assert!(!dir.join("a.json").exists());
        let _ = std::fs::remove_dir_all(&dir);
    }
}
