//! Conseil « vers qui basculer » : un agent proche de sa limite, un autre qui a de la marge.
//! Portage de `QuotaAdvice.cs`. Chaque agent est jugé sur SES propres jauges ; les chiffres
//! non calés (estimation par défaut) ne comptent pas.

use super::model::Ts;
use super::quota::{QuotaReport, QuotaWindow};

pub const TIGHT_PERCENT: f64 = 80.0;
pub const ROOMY_PERCENT: f64 = 50.0;
/// Si la fenêtre qui serre se remet à zéro dans ce délai (secondes), on attend au lieu de changer d'agent.
const RESET_SOON_SECS: i64 = 20 * 60;

#[derive(Debug, Clone, PartialEq)]
pub struct Advice {
    pub from_id: String,
    pub from: String,
    pub window: String,
    pub from_percent: f64,
    pub from_resets_at: Option<Ts>,
    pub to: String,
    pub to_percent: f64,
}

/// La fenêtre la plus serrée d'un agent (celles qui comptent pour son abonnement), ou None sans chiffre fiable.
pub fn tightest(r: &QuotaReport) -> Option<(&QuotaWindow, &'static str)> {
    if !r.calibrated {
        return None;
    }
    let mut windows: Vec<(&QuotaWindow, &'static str)> = Vec::new();
    if r.has_five_hour {
        windows.push((&r.five_hour, "5 h"));
    }
    windows.push((&r.seven_day, if r.monthly { "le mois" } else { "la semaine" }));
    let mut best: Option<(&QuotaWindow, &'static str)> = None;
    for w in windows.into_iter().filter(|w| w.0.percent.is_some()) {
        if best.is_none_or(|b| w.0.percent > b.0.percent) {
            best = Some(w);
        }
    }
    best
}

pub fn compute(reports: &[QuotaReport], now: Ts) -> Option<Advice> {
    if reports.len() < 2 {
        return None;
    }
    // L'agent le plus serré (pas sur le point de se remettre à zéro).
    let mut tight: Option<(&QuotaReport, &QuotaWindow, &'static str, f64)> = None;
    for r in reports {
        let Some((w, label)) = tightest(r) else { continue };
        let p = w.percent?;
        if p < TIGHT_PERCENT || w.resets_at.is_some_and(|rs| rs - now <= RESET_SOON_SECS) {
            continue;
        }
        if tight.is_none_or(|t| p > t.3) {
            tight = Some((r, w, label, p));
        }
    }
    let (from_r, from_w, label, from_p) = tight?;

    // L'autre agent le plus large.
    let mut target: Option<(&QuotaReport, f64)> = None;
    for r in reports.iter().filter(|r| r.provider_id != from_r.provider_id) {
        let Some((w, _)) = tightest(r) else { continue };
        let p = w.percent?;
        if p >= ROOMY_PERCENT {
            continue;
        }
        if target.is_none_or(|t| p < t.1) {
            target = Some((r, p));
        }
    }
    let (to_r, to_p) = target?;

    Some(Advice {
        from_id: from_r.provider_id.clone(),
        from: from_r.provider.clone(),
        window: label.to_string(),
        from_percent: from_p,
        from_resets_at: from_w.resets_at,
        to: to_r.provider.clone(),
        to_percent: to_p,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::brain::quota::QuotaKind;

    const NOW: Ts = 1_800_000_000;

    #[allow(clippy::too_many_arguments)]
    fn r(id: &str, name: &str, five: Option<f64>, week: Option<f64>, calibrated: bool, five_reset: Option<Ts>, has_five: bool) -> QuotaReport {
        QuotaReport {
            five_hour: QuotaWindow::new(QuotaKind::FiveHour, five, five_reset),
            seven_day: QuotaWindow::new(QuotaKind::SevenDay, week, Some(NOW + 3 * 86400)),
            plan: Some("Pro".into()),
            heavy: None,
            has_logs: true,
            unavailable: None,
            calibrated,
            provider: name.into(),
            provider_id: id.into(),
            has_five_hour: has_five,
            monthly: false,
        }
    }

    fn rep(id: &str, name: &str, five: f64, week: f64) -> QuotaReport {
        r(id, name, Some(five), Some(week), true, None, true)
    }

    #[test]
    fn suggests_the_roomiest_other_agent_when_one_is_tight() {
        let a = compute(
            &[
                rep("claude", "Claude", 92.0, 30.0),
                rep("codex", "Codex", 12.0, 41.0),
                r("antigravity", "Antigravity", None, Some(20.0), true, None, false),
            ],
            NOW,
        )
        .expect("un conseil était attendu");
        assert_eq!(a.from, "Claude");
        assert_eq!(a.to, "Antigravity"); // 20 % : le plus large
        assert_eq!(a.from_percent, 92.0);
    }

    #[test]
    fn nothing_when_nobody_is_tight_or_nobody_has_room() {
        assert!(compute(&[rep("claude", "Claude", 60.0, 30.0), rep("codex", "Codex", 10.0, 10.0)], NOW).is_none());
        assert!(compute(&[rep("claude", "Claude", 95.0, 30.0), rep("codex", "Codex", 70.0, 10.0)], NOW).is_none());
        assert!(compute(&[rep("claude", "Claude", 95.0, 30.0)], NOW).is_none());
    }

    #[test]
    fn uncalibrated_estimates_never_count_either_way() {
        let un = |id, n, f, w| r(id, n, Some(f), Some(w), false, None, true);
        assert!(compute(&[un("claude", "Claude", 99.0, 30.0), rep("codex", "Codex", 10.0, 10.0)], NOW).is_none());
        assert!(compute(&[rep("claude", "Claude", 95.0, 30.0), un("codex", "Codex", 10.0, 10.0)], NOW).is_none());
    }

    #[test]
    fn no_advice_when_the_tight_window_resets_within_minutes() {
        let with_reset = |t| r("claude", "Claude", Some(95.0), Some(30.0), true, Some(t), true);
        assert!(compute(&[with_reset(NOW + 600), rep("codex", "Codex", 10.0, 10.0)], NOW).is_none());
        assert!(compute(&[with_reset(NOW + 7200), rep("codex", "Codex", 10.0, 10.0)], NOW).is_some());
    }

    #[test]
    fn a_window_that_does_not_exist_is_ignored() {
        // Antigravity gratuit : pas de fenêtre de 5 h, son faux 5 h à 99 % ne doit pas le rendre « serré ».
        let ag = r("antigravity", "Antigravity", Some(99.0), Some(20.0), true, None, false);
        assert!(compute(&[ag, rep("codex", "Codex", 10.0, 10.0)], NOW).is_none());
    }
}
