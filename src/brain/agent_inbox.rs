//! Ce qu'un agent annonce à BgWatch par le serveur MCP : début, avancement, fin d'une tâche, ou attente
//! de l'utilisateur. Un fichier par message dans `~/.bgwatch/agents`. Portage de `AgentInbox.cs`.

use std::collections::HashMap;
use std::path::{Path, PathBuf};

use serde_json::Value;

use super::model::Ts;
use super::secrets;

const MAX_TITLE: usize = 120;
const MAX_DETAIL: usize = 200;
const MAX_ID: usize = 64;
/// Sans nouvelle de l'agent depuis ce délai, la tâche est considérée comme abandonnée.
const ABANDONED_SECS: i64 = 30 * 60;
/// Un fichier plus vieux que cela (BgWatch n'était pas ouvert) n'est plus d'actualité.
const STALE_SECS: i64 = 10 * 60;

#[derive(Debug, Clone, PartialEq)]
pub struct AgentEvent {
    pub op: String,
    pub id: String,
    pub agent: String,
    pub time: Ts,
    pub title: Option<String>,
    pub detail: Option<String>,
    pub percent: Option<f64>,
    pub status: Option<String>,
    pub project: Option<String>,
}

#[derive(Debug, Clone, PartialEq)]
pub struct AgentTask {
    pub id: String,
    pub agent: String,
    pub title: String,
    pub detail: Option<String>,
    pub project: Option<String>,
    pub percent: Option<f64>,
    pub started_at: Ts,
    pub last_seen: Ts,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum EndStatus {
    Success,
    Failure,
    Cancelled,
}

#[derive(Debug, Clone, PartialEq)]
pub struct EndedTask {
    pub task: AgentTask,
    pub ended_at: Ts,
    pub status: EndStatus,
    pub summary: Option<String>,
}

#[derive(Debug, Clone, PartialEq)]
pub struct AgentWaiting {
    pub key: String,
    pub agent: String,
    pub project: Option<String>,
    pub message: String,
    pub time: Ts,
}

#[derive(Debug, Default)]
pub struct Polled {
    pub running: Vec<AgentTask>,
    pub finished: Vec<EndedTask>,
    pub attention: Vec<AgentWaiting>,
    pub answered: Vec<String>,
}

/// Texte court, sans caractères de contrôle, sans secret reconnaissable ; None s'il est vide.
pub fn clean(s: Option<&str>, max: usize) -> Option<String> {
    let s = s?;
    if s.trim().is_empty() {
        return None;
    }
    let flat: String = s.chars().map(|c| if c.is_control() { ' ' } else { c }).collect();
    let t = secrets::redact(flat.trim());
    Some(if t.chars().count() <= max { t } else { format!("{}…", t.chars().take(max - 1).collect::<String>()) })
}

/// Lit un message ; None s'il est mal formé (jamais de panique).
pub fn parse(json: &str, time: Ts) -> Option<AgentEvent> {
    let v: Value = serde_json::from_str(json).ok()?;
    let obj = v.as_object()?;
    let s = |k: &str| obj.get(k).and_then(|x| x.as_str());
    let op = s("op")?;
    if !matches!(op, "start" | "update" | "end" | "needs_input") {
        return None;
    }
    let id: String = s("id").unwrap_or("").chars().filter(|c| c.is_alphanumeric() || *c == '-' || *c == '_').take(MAX_ID).collect();
    if id.is_empty() {
        return None;
    }
    let percent = obj.get("percent").and_then(|p| p.as_f64()).filter(|d| !d.is_nan()).map(|d| d.clamp(0.0, 100.0));
    let status = match s("status") {
        Some(x @ ("failure" | "cancelled")) => x,
        _ => "success",
    };
    Some(AgentEvent {
        op: op.into(),
        id,
        agent: clean(s("agent"), 40).unwrap_or_else(|| "Agent".into()),
        time,
        title: clean(s("title"), MAX_TITLE),
        detail: clean(s("detail"), MAX_DETAIL),
        percent,
        status: (op == "end").then(|| status.to_string()),
        project: clean(s("project"), 60),
    })
}

#[derive(Default)]
pub struct AgentInbox {
    tasks: HashMap<String, AgentTask>,
    ended: Vec<EndedTask>,
    waiting: HashMap<String, AgentWaiting>,
    new_attention: Vec<AgentWaiting>,
    answered: Vec<String>,
    pub last_message: Option<Ts>,
    pub last_agent: Option<String>,
    seen: std::collections::HashSet<PathBuf>,
}

impl AgentInbox {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn apply(&mut self, e: AgentEvent) {
        self.last_message = Some(e.time);
        self.last_agent = Some(e.agent.clone());
        let wait_key = format!("agent:{}", e.id);
        // Tout nouveau message de l'agent prouve qu'il a repris : il n'attend plus.
        if self.waiting.remove(&wait_key).is_some() && e.op != "needs_input" {
            self.answered.push(wait_key.clone());
        }
        let default_title = "Tâche d'un agent".to_string();
        match e.op.as_str() {
            "start" => {
                self.tasks.insert(
                    e.id.clone(),
                    AgentTask {
                        id: e.id,
                        agent: e.agent,
                        title: e.title.unwrap_or(default_title),
                        detail: e.detail,
                        project: e.project,
                        percent: e.percent,
                        started_at: e.time,
                        last_seen: e.time,
                    },
                );
            }
            "update" => {
                // Mise à jour d'une tâche jamais annoncée (BgWatch lancé entre-temps) : on la crée.
                let t = self.tasks.entry(e.id.clone()).or_insert_with(|| AgentTask {
                    id: e.id.clone(),
                    agent: e.agent.clone(),
                    title: e.title.clone().unwrap_or(default_title),
                    detail: None,
                    project: e.project.clone(),
                    percent: None,
                    started_at: e.time,
                    last_seen: e.time,
                });
                if let Some(x) = e.title {
                    t.title = x;
                }
                if e.detail.is_some() {
                    t.detail = e.detail;
                }
                if e.percent.is_some() {
                    t.percent = e.percent;
                }
                t.last_seen = e.time;
            }
            "end" => {
                if let Some(task) = self.tasks.remove(&e.id) {
                    let status = match e.status.as_deref() {
                        Some("failure") => EndStatus::Failure,
                        Some("cancelled") => EndStatus::Cancelled,
                        _ => EndStatus::Success,
                    };
                    self.ended.push(EndedTask { task, ended_at: e.time, status, summary: e.detail });
                }
            }
            "needs_input" => {
                let w = AgentWaiting {
                    key: wait_key.clone(),
                    agent: e.agent,
                    project: e.project,
                    message: e.detail.or(e.title).unwrap_or_default(),
                    time: e.time,
                };
                self.waiting.insert(wait_key, w.clone());
                self.new_attention.push(w);
            }
            _ => {}
        }
    }

    /// Lit les nouveaux messages et rend l'état courant. `delete` : supprimer chaque fichier lu (sinon il reste
    /// pour un autre BgWatch qui tourne, et on ne le lit qu'une fois).
    pub fn poll(&mut self, dir: &Path, now: Ts, delete: bool) -> Polled {
        if let Ok(rd) = std::fs::read_dir(dir) {
            let mut files: Vec<PathBuf> = rd.flatten().map(|e| e.path()).filter(|p| p.extension().is_some_and(|x| x == "json")).collect();
            files.sort();
            for path in files.into_iter().take(200) {
                if !delete && self.seen.contains(&path) {
                    continue;
                }
                let Ok(meta) = std::fs::metadata(&path) else { continue };
                let secs = |t: std::io::Result<std::time::SystemTime>| t.ok().and_then(|t| t.duration_since(std::time::UNIX_EPOCH).ok()).map(|d| d.as_secs_f64());
                let (Some(modified), Some(created)) = (secs(meta.modified()), secs(meta.created())) else { continue };
                if now as f64 - modified < 0.3 {
                    continue; // encore en cours d'écriture
                }
                if now as f64 - created < STALE_SECS as f64 && meta.len() <= 8192 {
                    if let Some(ev) = std::fs::read_to_string(&path).ok().and_then(|t| parse(&t, created as Ts)) {
                        self.apply(ev);
                    }
                }
                if delete {
                    let _ = std::fs::remove_file(&path);
                } else {
                    self.seen.insert(path);
                }
            }
            self.seen.retain(|p| p.exists());
        }
        // Un agent qui ne donne plus signe de vie : tâche abandonnée.
        let gone: Vec<String> = self.tasks.values().filter(|t| now - t.last_seen > ABANDONED_SECS).map(|t| t.id.clone()).collect();
        for id in gone {
            if let Some(task) = self.tasks.remove(&id) {
                self.ended.push(EndedTask { task, ended_at: now, status: EndStatus::Cancelled, summary: Some("Plus de nouvelles de l'agent".into()) });
            }
        }
        let old: Vec<String> = self.waiting.iter().filter(|(_, w)| now - w.time > 20 * 60).map(|(k, _)| k.clone()).collect();
        for k in old {
            self.waiting.remove(&k);
            self.answered.push(k);
        }
        let mut running: Vec<AgentTask> = self.tasks.values().cloned().collect();
        running.sort_by_key(|t| t.started_at);
        Polled {
            running,
            finished: std::mem::take(&mut self.ended),
            attention: std::mem::take(&mut self.new_attention),
            answered: std::mem::take(&mut self.answered),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn ev(op: &str, id: &str) -> AgentEvent {
        AgentEvent { op: op.into(), id: id.into(), agent: "Claude Code".into(), time: 1000, title: None, detail: None, percent: None, status: None, project: None }
    }

    #[test]
    fn messages_are_read_and_cleaned() {
        let e = parse(r#"{"op":"start","id":"a b!c-1","agent":"Claude Code","title":"Refonte\n  du site","percent":140}"#, 5).unwrap();
        assert_eq!(e.id, "abc-1");
        assert_eq!(e.title.as_deref(), Some("Refonte   du site"));
        assert_eq!(e.percent, Some(100.0));
        assert!(parse(r#"{"op":"nope","id":"x"}"#, 5).is_none());
        assert!(parse(r#"{"op":"start","id":"!!"}"#, 5).is_none());
        assert!(parse("pas du json", 5).is_none());
        let end = parse(r#"{"op":"end","id":"x","status":"bizarre"}"#, 5).unwrap();
        assert_eq!(end.status.as_deref(), Some("success"));
    }

    #[test]
    fn secrets_never_reach_the_panel() {
        let e = parse(r#"{"op":"start","id":"x","title":"deploy avec ghp_abcdefghijklmnop12345"}"#, 5).unwrap();
        assert!(!e.title.unwrap().contains("ghp_abcdefghijklmnop12345"));
    }

    #[test]
    fn a_task_lives_from_start_to_end() {
        let mut i = AgentInbox::new();
        let mut s = ev("start", "t1");
        s.title = Some("Build".into());
        i.apply(s);
        let mut u = ev("update", "t1");
        u.percent = Some(40.0);
        u.detail = Some("étape 2".into());
        u.time = 1010;
        i.apply(u);
        let p = i.poll(Path::new("inexistant"), 1020, false);
        assert_eq!(p.running.len(), 1);
        assert_eq!((p.running[0].percent, p.running[0].detail.as_deref()), (Some(40.0), Some("étape 2")));
        let mut e = ev("end", "t1");
        e.status = Some("failure".into());
        e.time = 1030;
        i.apply(e);
        let p = i.poll(Path::new("inexistant"), 1040, false);
        assert!(p.running.is_empty());
        assert_eq!(p.finished[0].status, EndStatus::Failure);
    }

    #[test]
    fn waiting_stops_when_the_agent_speaks_again() {
        let mut i = AgentInbox::new();
        let mut n = ev("needs_input", "w1");
        n.detail = Some("Valider ?".into());
        i.apply(n);
        let p = i.poll(Path::new("x"), 1001, false);
        assert_eq!(p.attention.len(), 1);
        i.apply(ev("update", "w1"));
        let p = i.poll(Path::new("x"), 1002, false);
        assert_eq!(p.answered, vec!["agent:w1".to_string()]);
    }

    #[test]
    fn silent_agents_are_given_up_after_thirty_minutes() {
        let mut i = AgentInbox::new();
        i.apply(ev("start", "t"));
        let p = i.poll(Path::new("x"), 1000 + 31 * 60, false);
        assert!(p.running.is_empty());
        assert_eq!(p.finished[0].status, EndStatus::Cancelled);
    }
}
