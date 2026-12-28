//! Codex (l'agent d'OpenAI) écrit dans chacune de ses sessions (`~/.codex/sessions/AAAA/MM/JJ/rollout-*.jsonl`)
//! les limites que le serveur lui renvoie : % utilisé, durée de la fenêtre, remise à zéro. C'est le chiffre
//! exact. On ne lit que ces compteurs, jamais le texte des conversations. Portage de `CodexQuota.cs`.

use std::fs::File;
use std::io::{Read, Seek, SeekFrom};
use std::path::{Path, PathBuf};

use serde_json::Value;

use super::model::Ts;
use super::quota::{limit_at, QuotaKind, QuotaReport, QuotaWindow};
use super::snapshots::parse_ts;

#[derive(Debug, Clone, PartialEq)]
pub struct CodexWindow {
    pub used_percent: f64,
    pub minutes: i64,
    pub resets_at: Option<Ts>,
}

#[derive(Debug, Clone, PartialEq)]
pub struct CodexLimits {
    pub at: Ts,
    pub windows: Vec<CodexWindow>,
    pub plan: Option<String>,
}

const TAIL_BYTES: u64 = 512 * 1024;
const KEEP_SECS: i64 = 8 * 86400;

pub fn default_root() -> Option<PathBuf> {
    let home = std::env::var_os("USERPROFILE").or_else(|| std::env::var_os("HOME"))?;
    Some(PathBuf::from(home).join(".codex").join("sessions"))
}

/// Les limites les plus récentes parmi les 6 dernières sessions des derniers jours.
pub fn latest(root: &Path, now: Ts) -> Option<CodexLimits> {
    if !root.is_dir() {
        return None;
    }
    let mut files = Vec::new();
    collect(root, &mut files);
    let mut recent: Vec<(i64, PathBuf)> = files
        .into_iter()
        .filter_map(|p| {
            let m = std::fs::metadata(&p).ok()?.modified().ok()?;
            let secs = m.duration_since(std::time::UNIX_EPOCH).ok()?.as_secs() as i64;
            (secs >= now - KEEP_SECS).then_some((secs, p))
        })
        .collect();
    recent.sort_by(|a, b| b.0.cmp(&a.0));
    let mut best: Option<CodexLimits> = None;
    for (_, p) in recent.into_iter().take(6) {
        if let Some(l) = last_in(&p) {
            if best.as_ref().is_none_or(|b| l.at > b.at) {
                best = Some(l);
            }
        }
    }
    best
}

fn collect(dir: &Path, out: &mut Vec<PathBuf>) {
    let Ok(rd) = std::fs::read_dir(dir) else { return };
    for e in rd.flatten() {
        let p = e.path();
        if p.is_dir() {
            collect(&p, out);
        } else if let Some(n) = p.file_name().and_then(|n| n.to_str()) {
            if n.starts_with("rollout-") && n.ends_with(".jsonl") {
                out.push(p);
            }
        }
    }
}

fn last_in(path: &Path) -> Option<CodexLimits> {
    let mut f = File::open(path).ok()?;
    let len = f.metadata().ok()?.len();
    f.seek(SeekFrom::Start(len.saturating_sub(TAIL_BYTES))).ok()?;
    let mut buf = Vec::new();
    f.read_to_end(&mut buf).ok()?;
    let key = b"\"rate_limits\"";
    let mut last = None;
    for line in buf.split(|&b| b == b'\n') {
        if line.windows(key.len()).any(|w| w == key) {
            if let Some(l) = try_parse(line) {
                last = Some(l);
            }
        }
    }
    last
}

/// Une ligne de journal ; None si elle ne porte pas de limites exploitables.
pub fn try_parse(line: &[u8]) -> Option<CodexLimits> {
    let root: Value = serde_json::from_slice(line).ok()?;
    if !root.is_object() {
        return None;
    }
    let rl = root
        .get("payload")
        .filter(|p| p.is_object())
        .and_then(|p| p.get("rate_limits"))
        .or_else(|| root.get("rate_limits"))
        .filter(|r| r.is_object())?;
    let at = parse_ts(root.get("timestamp")?.as_str()?)?;
    let mut windows = Vec::new();
    for name in ["primary", "secondary"] {
        let Some(w) = rl.get(name).filter(|w| w.is_object()) else { continue };
        let Some(up) = w.get("used_percent").and_then(Value::as_f64) else { continue };
        windows.push(CodexWindow {
            used_percent: up.clamp(0.0, 1000.0),
            minutes: w.get("window_minutes").and_then(Value::as_i64).unwrap_or(0),
            resets_at: w.get("resets_at").and_then(Value::as_i64),
        });
    }
    if windows.is_empty() {
        return None;
    }
    let plan = rl.get("plan_type").and_then(Value::as_str).map(String::from);
    Some(CodexLimits { at, windows, plan })
}

/// Carte de Codex : fenêtres rangées par durée, chiffres exacts.
pub fn build(l: Option<&CodexLimits>, now: Ts) -> QuotaReport {
    let five = l.and_then(|l| l.windows.iter().filter(|w| w.minutes > 0 && w.minutes <= 360).min_by_key(|w| w.minutes));
    let week = l.and_then(|l| l.windows.iter().filter(|w| w.minutes > 360 || w.minutes == 0).max_by_key(|w| w.minutes));
    let plan = l.and_then(|l| l.plan.as_deref()).filter(|p| !p.is_empty()).map(|p| {
        let mut c = p.chars();
        c.next().map(|f| f.to_uppercase().collect::<String>() + c.as_str()).unwrap_or_default()
    });
    QuotaReport {
        five_hour: state(QuotaKind::FiveHour, five, l, now, 5 * 3600),
        seven_day: state(QuotaKind::SevenDay, week, l, now, 7 * 86400),
        heavy: None,
        plan: Some(plan.unwrap_or_else(|| "chiffres exacts".into())),
        has_logs: l.is_some(),
        calibrated: true,
        provider: "Codex".into(),
        provider_id: "codex".into(),
        has_five_hour: five.is_some(),
        monthly: false,
        unavailable: None,
    }
}

fn state(kind: QuotaKind, w: Option<&CodexWindow>, l: Option<&CodexLimits>, now: Ts, len: i64) -> QuotaWindow {
    let (Some(w), Some(l)) = (w, l) else { return QuotaWindow::new(kind, None, None) };
    if w.resets_at.is_some_and(|r| r <= now) {
        // la fenêtre est finie depuis le dernier relevé : on repart de zéro
        return QuotaWindow { estimated: true, ..QuotaWindow::new(kind, Some(0.0), None) };
    }
    let span = if w.minutes > 0 { w.minutes * 60 } else { len };
    let limit = w.resets_at.and_then(|r| limit_at(w.used_percent, r - span, now, r));
    QuotaWindow {
        measured_at: Some(l.at),
        limit_at: limit,
        ..QuotaWindow::new(kind, Some(w.used_percent), w.resets_at)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const LINE: &str = r#"{"timestamp":"2026-12-21T10:00:00.000Z","type":"event_msg","payload":{"type":"token_count","info":null,"rate_limits":{"primary":{"used_percent":12.5,"window_minutes":300,"resets_at":1797850000},"secondary":{"used_percent":41.0,"window_minutes":10080,"resets_at":1798200000},"plan_type":"plus"}}}"#;
    const NOW: Ts = 1_797_847_500; // 2026-12-21 10:05 UTC

    #[test]
    fn reads_both_windows_and_the_plan() {
        let l = try_parse(LINE.as_bytes()).unwrap();
        assert_eq!(l.windows.len(), 2);
        assert_eq!(l.windows[0].used_percent, 12.5);
        assert_eq!(l.windows[0].minutes, 300);
        assert_eq!(l.plan.as_deref(), Some("plus"));
        assert_eq!(l.at, 1_797_847_200); // 2026-12-21 10:00 UTC
    }

    #[test]
    fn lines_without_usable_limits_are_ignored() {
        for j in [
            "not json",
            r#"{"timestamp":"2026-12-21T10:00:00Z","payload":{"type":"token_count","rate_limits":null}}"#,
            r#"{"timestamp":"2026-12-21T10:00:00Z","payload":{"rate_limits":{}}}"#,
            r#"{"payload":{"rate_limits":{"primary":{"used_percent":5}}}}"#,
        ] {
            assert!(try_parse(j.as_bytes()).is_none(), "{j}");
        }
    }

    fn win(p: f64, minutes: i64, reset: Ts) -> CodexWindow {
        CodexWindow { used_percent: p, minutes, resets_at: Some(reset) }
    }

    #[test]
    fn build_maps_windows_by_length_and_shows_exact_figures() {
        let l = CodexLimits {
            at: NOW - 120,
            windows: vec![win(12.0, 300, NOW + 3 * 3600), win(41.0, 10080, NOW + 2 * 86400)],
            plan: Some("plus".into()),
        };
        let q = build(Some(&l), NOW);
        assert_eq!(q.provider_id, "codex");
        assert!(q.has_five_hour);
        assert_eq!(q.five_hour.percent, Some(12.0));
        assert_eq!(q.seven_day.percent, Some(41.0));
        assert!(!q.five_hour.estimated);
        assert_eq!(q.plan.as_deref(), Some("Plus"));
    }

    #[test]
    fn a_single_long_window_is_the_week_and_hides_the_five_hour_gauge() {
        let l = CodexLimits { at: NOW, windows: vec![win(30.0, 10080, NOW + 86400)], plan: None };
        let q = build(Some(&l), NOW);
        assert!(!q.has_five_hour);
        assert_eq!(q.seven_day.percent, Some(30.0));
    }

    #[test]
    fn a_window_that_already_reset_starts_again_at_zero_as_an_estimate() {
        let l = CodexLimits { at: NOW - 6 * 3600, windows: vec![win(90.0, 300, NOW - 3600)], plan: None };
        let q = build(Some(&l), NOW);
        assert_eq!(q.five_hour.percent, Some(0.0));
        assert!(q.five_hour.estimated);
    }

    #[test]
    fn latest_reads_the_newest_limits_from_session_files() {
        let nanos = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap().as_nanos();
        let dir = std::env::temp_dir().join(format!("bgwatch-rs-codex-{}-{nanos}", std::process::id()));
        let day = dir.join("2026").join("12").join("21");
        std::fs::create_dir_all(&day).unwrap();
        std::fs::write(day.join("rollout-a.jsonl"), format!("{}\n{LINE}\n{{\"truncated", LINE.replace("12.5", "3"))).unwrap();
        let now = chrono::Utc::now().timestamp();
        let l = latest(&dir, now).unwrap();
        assert_eq!(l.windows[0].used_percent, 12.5);
        std::fs::remove_dir_all(dir).ok();
    }

    #[test]
    fn latest_is_none_without_the_folder() {
        assert!(latest(Path::new(r"C:\n-existe\pas\codex"), 0).is_none());
    }
}
