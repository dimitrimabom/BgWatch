//! Consommation par jour de chaque agent (coût équivalent API), gardée sur ce PC au-delà des 8 jours que
//! l'on relit dans les journaux : `~/.bgwatch/usage-history.json`. Seulement des totaux par jour, 13 mois au plus.
//! Portage de `UsageHistory.cs`.

use std::collections::BTreeMap;
use std::path::{Path, PathBuf};

pub const KEEP_DAYS: i64 = 400;

#[derive(Debug, Default)]
pub struct UsageHistory {
    path: Option<PathBuf>,
    /// agent → (jour « AAAA-MM-JJ » en heure locale → coût).
    data: BTreeMap<String, BTreeMap<String, f64>>,
}

impl UsageHistory {
    pub fn load(dir: &Path) -> Self {
        let path = dir.join("usage-history.json");
        let data = std::fs::read_to_string(&path).ok().and_then(|t| serde_json::from_str(&t).ok()).unwrap_or_default();
        Self { path: Some(path), data }
    }

    /// Première utilisation : le fichier n'existe pas encore.
    pub fn needs_backfill(&self) -> bool {
        self.path.as_ref().is_some_and(|p| !p.exists())
    }

    /// Range des totaux par jour. Le total d'un jour ne peut que croître : un jour à moitié couvert par la
    /// fenêtre de lecture ne fait jamais baisser un total déjà connu. `limit` : plus ancien jour gardé.
    pub fn record(&mut self, provider: &str, per_day: &BTreeMap<String, f64>, limit: &str) -> bool {
        if per_day.is_empty() {
            return false;
        }
        let days = self.data.entry(provider.into()).or_default();
        let mut changed = false;
        for (day, cost) in per_day {
            if days.get(day).is_none_or(|old| *cost > old + 1e-9) {
                days.insert(day.clone(), *cost);
                changed = true;
            }
        }
        let old: Vec<String> = days.keys().filter(|d| d.as_str() < limit).cloned().collect();
        for d in old {
            days.remove(&d);
            changed = true;
        }
        changed
    }

    /// Coût des jours à partir de `from` (« AAAA-MM-JJ »), aujourd'hui compris.
    pub fn total_from(&self, provider: &str, from: &str) -> f64 {
        self.data.get(provider).map(|d| d.iter().filter(|(k, _)| k.as_str() >= from).map(|(_, v)| *v).sum()).unwrap_or(0.0)
    }

    /// Premier jour connu pour cet agent.
    pub fn since(&self, provider: &str) -> Option<&str> {
        self.data.get(provider).and_then(|d| d.keys().next()).map(|s| s.as_str())
    }

    pub fn save(&self) {
        let Some(path) = &self.path else { return };
        if let Some(dir) = path.parent() {
            let _ = std::fs::create_dir_all(dir);
        }
        let tmp = path.with_extension("json.tmp");
        if let Ok(text) = serde_json::to_string(&self.data) {
            if std::fs::write(&tmp, text).is_ok() {
                let _ = std::fs::rename(&tmp, path);
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn days(list: &[(&str, f64)]) -> BTreeMap<String, f64> {
        list.iter().map(|(d, c)| (d.to_string(), *c)).collect()
    }

    #[test]
    fn a_day_total_never_goes_down() {
        let mut h = UsageHistory::default();
        assert!(h.record("claude", &days(&[("2026-12-25", 5.0)]), "2025-01-01"));
        assert!(!h.record("claude", &days(&[("2026-12-25", 2.0)]), "2025-01-01"));
        assert!(h.record("claude", &days(&[("2026-12-25", 6.0), ("2026-12-26", 1.0)]), "2025-01-01"));
        assert_eq!(h.total_from("claude", "2026-12-26"), 1.0);
        assert_eq!(h.total_from("claude", "2026-12-01"), 7.0);
        assert_eq!(h.since("claude"), Some("2026-12-25"));
    }

    #[test]
    fn old_days_are_dropped() {
        let mut h = UsageHistory::default();
        h.record("claude", &days(&[("2020-01-01", 3.0), ("2026-12-26", 1.0)]), "2025-12-01");
        assert_eq!(h.since("claude"), Some("2026-12-26"));
    }

    #[test]
    fn the_file_round_trips() {
        let dir = std::env::temp_dir().join(format!("bgw-uh-{}", std::process::id()));
        let mut h = UsageHistory::load(&dir);
        assert!(h.needs_backfill());
        h.record("claude", &days(&[("2026-12-26", 1.5)]), "2025-01-01");
        h.save();
        let again = UsageHistory::load(&dir);
        assert!(!again.needs_backfill());
        assert_eq!(again.total_from("claude", "2026-12-01"), 1.5);
        let _ = std::fs::remove_dir_all(&dir);
    }
}
