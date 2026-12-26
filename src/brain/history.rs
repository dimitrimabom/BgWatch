//! Historique des tâches terminées, conservé d'un démarrage à l'autre (`~/.bgwatch/history.json`),
//! limité au nombre de jours choisi et à 500 tâches. Les tâches restent du JSON brut : tous les champs
//! de la version C# sont conservés tels quels, seuls les textes sont masqués (secrets) et les mesures
//! du moment retirées. Portage de `HistoryStore.cs`.

use std::path::Path;

use chrono::{DateTime, Duration, Local, NaiveDateTime, TimeZone};
use serde_json::Value;

use super::secrets::redact;

const MAX_ENTRIES: usize = 500;

fn parse_local(s: &str) -> Option<DateTime<Local>> {
    if let Ok(d) = DateTime::parse_from_rfc3339(s) {
        return Some(d.with_timezone(&Local));
    }
    let n = NaiveDateTime::parse_from_str(s, "%Y-%m-%dT%H:%M:%S%.f").ok()?;
    Local.from_local_datetime(&n).earliest()
}

fn when(j: &Value) -> Option<DateTime<Local>> {
    j.get("EndedAt").and_then(Value::as_str).and_then(parse_local).or_else(|| j.get("StartedAt").and_then(Value::as_str).and_then(parse_local))
}

fn redact_field(j: &mut Value, name: &str) {
    if let Some(Value::String(s)) = j.get_mut(name) {
        *s = redact(s);
    }
}

/// Masque les secrets dans tous les textes d'une tâche qui peuvent être affichés ou enregistrés.
pub fn redact_job(j: &mut Value) {
    for f in ["Title", "CommandLine", "LabelCommand", "Label", "ServerUrl"] {
        redact_field(j, f);
    }
    if let Some(Value::Array(lines)) = j.get_mut("LastLines") {
        for l in lines {
            if let Value::String(s) = l {
                *s = redact(s);
            }
        }
    }
    if let Some(p) = j.get_mut("Progress") {
        redact_field(p, "Line");
    }
}

/// Garde les tâches terminées depuis le début du jour J-(days-1) ; days = 1 : aujourd'hui seulement.
/// Les plus récentes d'abord.
pub fn trim(list: Vec<Value>, days: i32, now: DateTime<Local>) -> Vec<Value> {
    let today = now.date_naive().and_hms_opt(0, 0, 0).unwrap();
    let since_naive = today - Duration::days((days.max(1) - 1) as i64);
    let since = Local.from_local_datetime(&since_naive).earliest().unwrap_or(now);
    let mut kept: Vec<(DateTime<Local>, Value)> = list.into_iter().filter_map(|j| when(&j).filter(|t| *t >= since).map(|t| (t, j))).collect();
    kept.sort_by(|a, b| b.0.cmp(&a.0));
    kept.into_iter().take(MAX_ENTRIES).map(|(_, j)| j).collect()
}

pub fn load(dir: &Path, days: i32, now: DateTime<Local>) -> Vec<Value> {
    let file = dir.join("history.json");
    let Ok(text) = std::fs::read_to_string(&file) else { return Vec::new() };
    let Ok(Value::Array(list)) = serde_json::from_str::<Value>(text.trim_start_matches('\u{feff}')) else { return Vec::new() };
    let mut clean = list.clone();
    clean.iter_mut().for_each(redact_job);
    // Des secrets enregistrés par une version précédente : le fichier est réécrit sans eux.
    if clean != list {
        save(dir, &clean);
    }
    trim(clean, days, now)
}

pub fn save(dir: &Path, items: &[Value]) {
    if std::fs::create_dir_all(dir).is_err() {
        return;
    }
    // On n'enregistre que l'utile : pas la progression ni les mesures du moment.
    let slim: Vec<Value> = items
        .iter()
        .take(MAX_ENTRIES)
        .cloned()
        .map(|mut j| {
            if let Value::Object(o) = &mut j {
                o.insert("Progress".into(), Value::Null);
                o.insert("CpuPercent".into(), 0.into());
                o.insert("MemoryBytes".into(), 0.into());
                o.insert("IoBytesPerSec".into(), 0.into());
                o.insert("IdleSince".into(), Value::Null);
            }
            j
        })
        .collect();
    let Ok(text) = serde_json::to_string(&slim) else { return };
    let tmp = dir.join("history.json.tmp");
    if std::fs::write(&tmp, text).is_ok() {
        let _ = std::fs::rename(&tmp, dir.join("history.json"));
    }
}

pub fn clear(dir: &Path) {
    let _ = std::fs::remove_file(dir.join("history.json"));
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    use std::path::PathBuf;

    fn temp_dir(name: &str) -> PathBuf {
        let nanos = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap().as_nanos();
        let d = std::env::temp_dir().join(format!("bgwatch-rs-{name}-{}-{nanos}", std::process::id()));
        std::fs::create_dir_all(&d).unwrap();
        d
    }

    fn iso(t: DateTime<Local>) -> String {
        t.naive_local().format("%Y-%m-%dT%H:%M:%S%.6f").to_string()
    }

    fn job(title: &str, ended: DateTime<Local>) -> Value {
        json!({
            "Key": title, "Pid": 0, "Title": title, "CommandLine": title, "ExeName": "x", "ShellName": "PowerShell",
            "StartedAt": iso(ended - Duration::seconds(10)), "EndedAt": iso(ended), "ExitCode": 0, "State": 1,
            "Progress": { "Percent": 50.0, "Speed": "1 MB/s", "Line": "x", "Strong": true, "Estimated": false },
            "CpuPercent": 12.0, "MemoryBytes": 5, "IoBytesPerSec": 1.5, "FromClaude": true
        })
    }

    fn today(h: u32) -> DateTime<Local> {
        Local.from_local_datetime(&Local::now().date_naive().and_hms_opt(h, 0, 0).unwrap()).earliest().unwrap()
    }

    fn titles(v: &[Value]) -> Vec<&str> {
        v.iter().map(|j| j["Title"].as_str().unwrap()).collect()
    }

    #[test]
    fn trim_keeps_only_the_chosen_number_of_days_newest_first() {
        let now = Local::now();
        let list = vec![
            job("ancienne", today(12) - Duration::days(10)),
            job("hier", today(12) - Duration::days(1)),
            job("aujourd'hui", today(0) + Duration::minutes(5)),
        ];
        assert_eq!(titles(&trim(list.clone(), 1, now)), ["aujourd'hui"]);
        assert_eq!(titles(&trim(list.clone(), 7, now)), ["aujourd'hui", "hier"]);
        assert_eq!(trim(list, 30, now).len(), 3);
    }

    #[test]
    fn finished_tasks_survive_a_restart_without_progress_and_keep_unknown_fields() {
        let dir = temp_dir("hist");
        save(&dir, &[job("npm run build", Local::now())]);
        let back = load(&dir, 7, Local::now());
        assert_eq!(back.len(), 1);
        assert_eq!(back[0]["Title"], "npm run build");
        assert_eq!(back[0]["State"], 1);
        assert!(back[0]["Progress"].is_null()); // la progression n'est pas enregistrée
        assert_eq!(back[0]["CpuPercent"], 0);
        assert_eq!(back[0]["FromClaude"], true); // un champ non touché reste
        std::fs::remove_dir_all(dir).ok();
    }

    #[test]
    fn a_whole_task_is_masked_and_old_history_is_cleaned() {
        let s = "Zz9SecretValue123";
        let mut j = job(&format!("tool --password {s}"), Local::now());
        j["Key"] = json!("k");
        j["LastLines"] = json!([format!("error: token={s} refused")]);
        let dir = temp_dir("hist2");
        // comme l'écrivait une version précédente : le secret est dans le fichier
        std::fs::write(dir.join("history.json"), serde_json::to_string(&vec![j]).unwrap()).unwrap();
        let back = load(&dir, 7, Local::now());
        assert!(!back[0].to_string().contains(s));
        assert!(!std::fs::read_to_string(dir.join("history.json")).unwrap().contains(s));
        std::fs::remove_dir_all(dir).ok();
    }

    #[test]
    fn missing_or_broken_file_gives_nothing() {
        let dir = temp_dir("hist3");
        assert!(load(&dir, 7, Local::now()).is_empty());
        std::fs::write(dir.join("history.json"), "pas du json").unwrap();
        assert!(load(&dir, 7, Local::now()).is_empty());
        std::fs::remove_dir_all(dir).ok();
    }
}
