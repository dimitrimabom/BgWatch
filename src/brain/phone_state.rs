//! État en direct envoyé à l'appli Android : tâches en cours, réponses attendues et quotas. Jamais la ligne de
//! commande ni le contenu d'une conversation : seulement ce que le panneau affiche déjà. Portage de `PhoneState.cs`.

use serde_json::{json, Value};

pub const MAX_TASKS: usize = 20;
pub const MAX_WAITING: usize = 5;
pub const MAX_QUOTAS: usize = 6;

#[derive(Debug, Clone, PartialEq)]
pub struct PhoneTask {
    pub title: String,
    pub project: Option<String>,
    pub start_ms: i64,
    pub pct: Option<f64>,
    pub stuck: bool,
    pub agent: bool,
}

#[derive(Debug, Clone, PartialEq)]
pub struct PhoneWait {
    pub agent: String,
    pub project: Option<String>,
    pub text: String,
    pub since_ms: i64,
}

#[derive(Debug, Clone, PartialEq)]
pub struct PhoneQuota {
    pub name: String,
    pub h5: Option<f64>,
    pub r5_ms: Option<i64>,
    pub wk: Option<f64>,
    pub rw_ms: Option<i64>,
    pub monthly: bool,
}

/// `key` : le contenu sans l'heure, pour n'envoyer que ce qui change ; `json` : le message complet.
#[derive(Debug, Clone, PartialEq)]
pub struct Payload {
    pub key: String,
    pub json: String,
}

pub fn clip(s: &str, n: usize) -> String {
    let flat: String = s.replace(['\r', '\n'], " ");
    let s = flat.trim();
    if s.chars().count() > n { format!("{}…", s.chars().take(n - 1).collect::<String>()) } else { s.to_string() }
}

fn pct(p: Option<f64>) -> Value {
    p.map(|d| json!(d.round().clamp(0.0, 999.0) as i64)).unwrap_or(Value::Null)
}

pub fn build(tasks: &[PhoneTask], waiting: &[PhoneWait], quotas: &[PhoneQuota], now_ms: i64) -> Payload {
    let mut t: Vec<&PhoneTask> = tasks.iter().collect();
    t.sort_by_key(|x| x.start_ms);
    let tasks: Vec<Value> = t
        .iter()
        .take(MAX_TASKS)
        .map(|j| {
            json!({
                "title": clip(&j.title, 80),
                "project": j.project.as_deref().map(|p| clip(p, 40)),
                "start": j.start_ms,
                "pct": j.pct.map(|d| d.round().clamp(0.0, 100.0) as i64),
                "stuck": j.stuck,
                "agent": j.agent,
            })
        })
        .collect();
    let mut w: Vec<&PhoneWait> = waiting.iter().collect();
    w.sort_by_key(|x| x.since_ms);
    let wait: Vec<Value> = w
        .iter()
        .take(MAX_WAITING)
        .map(|a| json!({"agent": clip(&a.agent, 30), "project": a.project.as_deref().map(|p| clip(p, 40)), "text": clip(&a.text, 120), "since": a.since_ms}))
        .collect();
    let q: Vec<Value> = quotas
        .iter()
        .take(MAX_QUOTAS)
        .map(|r| json!({"name": clip(&r.name, 30), "h5": pct(r.h5), "r5": r.r5_ms, "wk": pct(r.wk), "rw": r.rw_ms, "monthly": r.monthly}))
        .collect();
    let msg = |at: i64| json!({"t": "state", "now": at, "tasks": tasks, "waiting": wait, "quotas": q}).to_string();
    Payload { key: msg(0), json: msg(now_ms) }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn task(title: &str, start: i64) -> PhoneTask {
        PhoneTask { title: title.into(), project: Some("bgwatch".into()), start_ms: start, pct: Some(46.4), stuck: false, agent: false }
    }

    #[test]
    fn tasks_are_ordered_clipped_and_rounded() {
        let long = "x".repeat(200);
        let p = build(&[task("B", 2000), task(&long, 1000)], &[], &[], 5000);
        let v: Value = serde_json::from_str(&p.json).unwrap();
        assert_eq!(v["t"], "state");
        assert_eq!(v["now"], 5000);
        assert_eq!(v["tasks"][0]["title"].as_str().unwrap().chars().count(), 80);
        assert_eq!(v["tasks"][1]["title"], "B");
        assert_eq!(v["tasks"][1]["pct"], 46);
    }

    #[test]
    fn the_key_ignores_the_clock() {
        let a = build(&[task("A", 1)], &[], &[], 1000);
        let b = build(&[task("A", 1)], &[], &[], 9000);
        assert_eq!(a.key, b.key);
        assert_ne!(a.json, b.json);
        assert_ne!(a.key, build(&[task("A", 2)], &[], &[], 1000).key);
    }

    #[test]
    fn quotas_and_waiting_are_limited() {
        let q: Vec<PhoneQuota> = (0..9).map(|i| PhoneQuota { name: format!("Q{i}"), h5: Some(23.6), r5_ms: None, wk: None, rw_ms: None, monthly: false }).collect();
        let w: Vec<PhoneWait> = (0..9).map(|i| PhoneWait { agent: "Claude".into(), project: None, text: "Autorisation".into(), since_ms: i }).collect();
        let v: Value = serde_json::from_str(&build(&[], &w, &q, 1).json).unwrap();
        assert_eq!(v["quotas"].as_array().unwrap().len(), MAX_QUOTAS);
        assert_eq!(v["waiting"].as_array().unwrap().len(), MAX_WAITING);
        assert_eq!(v["quotas"][0]["h5"], 24);
        assert!(v["quotas"][0]["wk"].is_null());
    }
}
