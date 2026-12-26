//! Relevés réels du quota, dans `quota-snapshots.json` (même format que la version C#).
//! Un relevé déposé par un autre outil dans `quota-snapshot.json` est fusionné puis supprimé.

use std::path::Path;

use chrono::{DateTime, NaiveDateTime, SecondsFormat, Utc};
use serde::{Deserialize, Serialize};

use super::model::Ts;
use super::quota::{QuotaReading, QuotaSnapshot};

const MAX_SNAPSHOTS: usize = 50;

#[derive(Serialize, Deserialize)]
struct ReadingDto {
    kind: String,
    percent: f64,
    #[serde(rename = "resetsAt", default)]
    resets_at: Option<String>,
}

#[derive(Serialize, Deserialize)]
struct SnapshotDto {
    provider: String,
    #[serde(rename = "takenAt")]
    taken_at: String,
    #[serde(default)]
    plan: Option<String>,
    #[serde(default)]
    source: Option<String>,
    #[serde(default)]
    windows: Vec<ReadingDto>,
}

pub fn parse_ts(s: &str) -> Option<Ts> {
    if let Ok(d) = DateTime::parse_from_rfc3339(s) {
        return Some(d.timestamp());
    }
    // Sans fuseau : on le prend pour de l'UTC.
    NaiveDateTime::parse_from_str(s, "%Y-%m-%dT%H:%M:%S%.f").ok().map(|n| n.and_utc().timestamp())
}

fn format_ts(t: Ts) -> String {
    DateTime::<Utc>::from_timestamp(t, 0).unwrap_or_default().to_rfc3339_opts(SecondsFormat::Secs, true)
}

fn from_dto(d: SnapshotDto) -> Option<QuotaSnapshot> {
    Some(QuotaSnapshot {
        provider: d.provider,
        taken_at: parse_ts(&d.taken_at)?,
        plan: d.plan,
        source: d.source,
        windows: d
            .windows
            .into_iter()
            .map(|w| QuotaReading { kind: w.kind, percent: w.percent, resets_at: w.resets_at.as_deref().and_then(parse_ts) })
            .collect(),
    })
}

fn to_dto(s: &QuotaSnapshot) -> SnapshotDto {
    SnapshotDto {
        provider: s.provider.clone(),
        taken_at: format_ts(s.taken_at),
        plan: s.plan.clone(),
        source: s.source.clone(),
        windows: s
            .windows
            .iter()
            .map(|w| ReadingDto { kind: w.kind.clone(), percent: w.percent, resets_at: w.resets_at.map(format_ts) })
            .collect(),
    }
}

fn valid(s: &QuotaSnapshot) -> bool {
    !s.provider.is_empty() && !s.windows.is_empty() && s.windows.iter().all(|w| (0.0..=1000.0).contains(&w.percent))
}

/// Ajoute un relevé : remplace celui du même fournisseur à la même heure, trie, garde les 50 derniers.
pub fn add(list: &mut Vec<QuotaSnapshot>, s: QuotaSnapshot) {
    list.retain(|x| !(x.provider == s.provider && x.taken_at == s.taken_at));
    list.push(s);
    list.sort_by_key(|x| x.taken_at);
    if list.len() > MAX_SNAPSHOTS {
        list.drain(0..list.len() - MAX_SNAPSHOTS);
    }
}

/// Dépose un relevé dans la boîte `quota-snapshot.json` (fichier temporaire puis renommage) ;
/// BgWatch le fusionne à sa prochaine lecture.
pub fn drop_inbox(dir: &Path, s: &QuotaSnapshot) -> std::io::Result<()> {
    std::fs::create_dir_all(dir)?;
    let tmp = dir.join(format!("quota-snapshot.json.{}.tmp", std::process::id()));
    std::fs::write(&tmp, serde_json::to_string_pretty(&to_dto(s)).unwrap_or_default())?;
    std::fs::rename(tmp, dir.join("quota-snapshot.json"))
}

pub fn save(dir: &Path, list: &[QuotaSnapshot]) {
    let _ = std::fs::create_dir_all(dir);
    let dtos: Vec<SnapshotDto> = list.iter().map(to_dto).collect();
    if let Ok(text) = serde_json::to_string_pretty(&dtos) {
        let _ = std::fs::write(dir.join("quota-snapshots.json"), text);
    }
}

pub fn load(dir: &Path) -> Vec<QuotaSnapshot> {
    let mut list: Vec<QuotaSnapshot> = std::fs::read_to_string(dir.join("quota-snapshots.json"))
        .ok()
        .and_then(|t| serde_json::from_str::<Vec<SnapshotDto>>(&t).ok())
        .map(|v| v.into_iter().filter_map(from_dto).collect())
        .unwrap_or_default();

    // Relevé déposé par une session ou un autre outil : on l'ajoute à l'historique.
    let inbox = dir.join("quota-snapshot.json");
    if inbox.exists() {
        if let Some(s) = std::fs::read_to_string(&inbox)
            .ok()
            .and_then(|t| serde_json::from_str::<SnapshotDto>(&t).ok())
            .and_then(from_dto)
            .filter(valid)
        {
            add(&mut list, s);
            save(dir, &list);
        }
        let _ = std::fs::remove_file(&inbox);
    }
    list
}

#[cfg(test)]
mod tests {
    use super::*;

    const T0: Ts = 1_797_667_200; // 2026-12-19 08:00:00 UTC

    fn snap(at: Ts, five: f64) -> QuotaSnapshot {
        QuotaSnapshot {
            provider: "claude".into(),
            taken_at: at,
            plan: Some("Pro".into()),
            source: Some("manual".into()),
            windows: vec![QuotaReading { kind: "five_hour".into(), percent: five, resets_at: Some(T0) }],
        }
    }

    fn temp_dir(name: &str) -> std::path::PathBuf {
        let nanos = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap().as_nanos();
        let d = std::env::temp_dir().join(format!("bgwatch-rs-{name}-{}-{nanos}", std::process::id()));
        std::fs::create_dir_all(&d).unwrap();
        d
    }

    #[test]
    fn history_is_capped_and_sorted() {
        let mut list = Vec::new();
        for i in (1..=60).rev() {
            add(&mut list, snap(T0 - i * 60, i as f64));
        }
        assert_eq!(list.len(), 50);
        assert!(list.windows(2).all(|p| p[0].taken_at < p[1].taken_at));
    }

    #[test]
    fn same_provider_and_time_replaces() {
        let mut list = Vec::new();
        add(&mut list, snap(T0, 10.0));
        add(&mut list, snap(T0, 20.0));
        assert_eq!(list.len(), 1);
        assert_eq!(list[0].windows[0].percent, 20.0);
    }

    #[test]
    fn reads_the_csharp_file_format() {
        let dir = temp_dir("snap1");
        let json = r#"[{"provider":"claude","takenAt":"2026-12-19T08:00:00.0000000Z","plan":"Pro","source":"manual",
            "windows":[{"kind":"five_hour","percent":12,"resetsAt":"2026-12-19T10:00:00Z"},{"kind":"seven_day","percent":2,"resetsAt":null}]}]"#;
        std::fs::write(dir.join("quota-snapshots.json"), json).unwrap();
        let list = load(&dir);
        assert_eq!(list.len(), 1);
        assert_eq!(list[0].taken_at, T0);
        assert_eq!(list[0].windows[0].resets_at, Some(T0 + 7200));
        assert_eq!(list[0].windows[1].resets_at, None);
        std::fs::remove_dir_all(dir).ok();
    }

    #[test]
    fn save_then_load_round_trips() {
        let dir = temp_dir("snap2");
        let list = vec![snap(T0, 12.0)];
        save(&dir, &list);
        assert_eq!(load(&dir), list);
        let text = std::fs::read_to_string(dir.join("quota-snapshots.json")).unwrap();
        assert!(text.contains("\"takenAt\"") && text.contains("\"resetsAt\"") && text.contains("2026-12-19T08:00:00Z"));
        std::fs::remove_dir_all(dir).ok();
    }

    #[test]
    fn a_dropped_snapshot_is_merged_then_deleted_and_invalid_ones_are_ignored() {
        let dir = temp_dir("snap3");
        std::fs::write(
            dir.join("quota-snapshot.json"),
            r#"{"provider":"claude","takenAt":"2026-12-19T08:00:00Z","windows":[{"kind":"five_hour","percent":23.5}]}"#,
        )
        .unwrap();
        assert_eq!(load(&dir).len(), 1);
        assert!(!dir.join("quota-snapshot.json").exists());
        assert_eq!(load(&dir).len(), 1); // enregistré dans l'historique

        std::fs::write(
            dir.join("quota-snapshot.json"),
            r#"{"provider":"claude","takenAt":"2026-12-19T09:00:00Z","windows":[{"kind":"five_hour","percent":5000}]}"#,
        )
        .unwrap();
        assert_eq!(load(&dir).len(), 1); // pourcentage absurde : refusé
        assert!(!dir.join("quota-snapshot.json").exists());
        std::fs::remove_dir_all(dir).ok();
    }
}
