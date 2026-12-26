//! Règles de notification par commande ou par projet. Portage de `NotifyRules.cs`.

use super::model::Job;

/// Ce qu'une règle demande : toujours prévenir, jamais, ou seulement si la tâche a duré assez longtemps.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum NotifyMode {
    Always,
    Never,
    Long,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RuleKind {
    Command,
    Project,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct NotifyRule {
    pub kind: RuleKind,
    pub matching: String,
    pub mode: NotifyMode,
    /// Durée minimale pour `Long`.
    pub minutes: u32,
}

impl NotifyRule {
    pub fn new(kind: RuleKind, matching: &str, mode: NotifyMode, minutes: u32) -> Self {
        Self { kind, matching: matching.into(), mode, minutes }
    }
}

/// Clé de commande d'une tâche (la même que pour l'historique des durées), None si trop vague.
pub fn command_key(j: &Job) -> Option<String> {
    j.history_key.as_deref().filter(|k| !k.trim().is_empty()).map(|k| k.trim().to_lowercase())
}

pub fn key_for(kind: RuleKind, j: &Job) -> Option<String> {
    match kind {
        RuleKind::Command => command_key(j),
        RuleKind::Project => j.project_name(),
    }
}

pub fn get<'a>(rules: &'a [NotifyRule], kind: RuleKind, matching: Option<&str>) -> Option<&'a NotifyRule> {
    let m = matching?;
    rules.iter().find(|r| r.kind == kind && r.matching.eq_ignore_ascii_case(m))
}

/// La règle qui s'applique : commande avant projet ; None = réglage général.
pub fn find<'a>(rules: &'a [NotifyRule], j: &Job) -> Option<&'a NotifyRule> {
    get(rules, RuleKind::Command, command_key(j).as_deref())
        .or_else(|| get(rules, RuleKind::Project, j.project_name().as_deref()))
}

/// Décision d'une règle pour une tâche terminée ; None = pas de règle. Avec « seulement si long »,
/// un vrai échec est quand même signalé si `failures_always`.
pub fn decide(rules: &[NotifyRule], j: &Job, failures_always: bool) -> Option<bool> {
    let r = find(rules, j)?;
    Some(match r.mode {
        NotifyMode::Always => true,
        NotifyMode::Never => false,
        NotifyMode::Long => {
            let duration = (j.ended_at.unwrap_or(j.started_at) - j.started_at) as f64 / 60.0;
            duration >= r.minutes as f64 || (failures_always && j.is_real_failure())
        }
    })
}

/// Ajoute, remplace ou (mode None) retire la règle d'une commande ou d'un projet.
pub fn set(rules: &[NotifyRule], kind: RuleKind, matching: &str, mode: Option<NotifyMode>, minutes: u32) -> Vec<NotifyRule> {
    let mut list: Vec<NotifyRule> = rules
        .iter()
        .filter(|r| !(r.kind == kind && r.matching.eq_ignore_ascii_case(matching)))
        .cloned()
        .collect();
    if let Some(m) = mode {
        list.push(NotifyRule::new(kind, matching, m, minutes));
    }
    // Commandes d'abord, puis projets, par ordre alphabétique : l'ordre affiché dans les réglages.
    list.sort_by_key(|r| (if r.kind == RuleKind::Command { 0 } else { 1 }, r.matching.to_lowercase()));
    list
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::brain::model::JobState;

    const END: i64 = 1_800_000_000;

    fn job(key: Option<&str>, cwd: Option<&str>, minutes: f64, exit: u32) -> Job {
        let mut j = Job::new("k", key.unwrap_or("x"), END - (minutes * 60.0) as i64);
        j.history_key = key.map(|s| s.to_string());
        j.cwd = cwd.map(|s| s.to_string());
        j.ended_at = Some(END);
        j.exit_code = Some(exit);
        j.state = if exit == 0 { JobState::Succeeded } else { JobState::Failed };
        j
    }

    fn default_job() -> Job {
        job(Some("npm test"), Some(r"C:\a\web"), 1.0, 0)
    }

    fn r(kind: RuleKind, m: &str, mode: NotifyMode, minutes: u32) -> NotifyRule {
        NotifyRule::new(kind, m, mode, minutes)
    }

    #[test]
    fn without_a_rule_the_general_setting_decides() {
        assert_eq!(decide(&[], &default_job(), true), None);
        let rules = [r(RuleKind::Project, "api", NotifyMode::Never, 5)];
        assert_eq!(decide(&rules, &default_job(), true), None);
    }

    #[test]
    fn always_and_never_apply_whatever_the_duration() {
        let a = [r(RuleKind::Command, "npm test", NotifyMode::Always, 5)];
        assert_eq!(decide(&a, &job(Some("npm test"), Some(r"C:\a\web"), 0.05, 0), false), Some(true));
        let n = [r(RuleKind::Project, "web", NotifyMode::Never, 5)];
        assert_eq!(decide(&n, &job(Some("npm test"), Some(r"C:\a\web"), 90.0, 1), true), Some(false));
    }

    #[test]
    fn long_needs_the_duration_but_a_failure_still_counts_if_asked() {
        let rules = [r(RuleKind::Command, "npm test", NotifyMode::Long, 5)];
        let j = |m, e| job(Some("npm test"), Some(r"C:\a\web"), m, e);
        assert_eq!(decide(&rules, &j(2.0, 0), true), Some(false));
        assert_eq!(decide(&rules, &j(6.0, 0), false), Some(true));
        assert_eq!(decide(&rules, &j(0.1, 1), true), Some(true));
        assert_eq!(decide(&rules, &j(0.1, 1), false), Some(false));
    }

    #[test]
    fn the_command_rule_wins_over_the_project_rule() {
        let rules = [
            r(RuleKind::Project, "web", NotifyMode::Never, 5),
            r(RuleKind::Command, "npm test", NotifyMode::Always, 5),
        ];
        assert_eq!(decide(&rules, &default_job(), false), Some(true));
        assert_eq!(decide(&rules, &job(Some("npm run lint"), Some(r"C:\a\web"), 1.0, 0), false), Some(false));
    }

    #[test]
    fn matching_ignores_case_and_a_task_without_keys_has_no_rule() {
        let rules = [
            r(RuleKind::Project, "WEB", NotifyMode::Never, 5),
            r(RuleKind::Command, "NPM TEST", NotifyMode::Always, 5),
        ];
        assert_eq!(decide(&rules, &default_job(), false), Some(true));
        assert_eq!(decide(&rules, &job(None, Some(r"C:\a\web"), 1.0, 0), false), Some(false));
        assert_eq!(decide(&rules, &job(None, None, 1.0, 0), false), None);
    }

    #[test]
    fn set_replaces_removes_and_sorts_commands_before_projects() {
        let mut v = set(&[], RuleKind::Project, "web", Some(NotifyMode::Never), 5);
        v = set(&v, RuleKind::Command, "npm test", Some(NotifyMode::Always), 5);
        v = set(&v, RuleKind::Project, "WEB", Some(NotifyMode::Long), 15);
        assert_eq!(v.len(), 2);
        assert_eq!(v[0].kind, RuleKind::Command);
        assert_eq!(v[1], r(RuleKind::Project, "WEB", NotifyMode::Long, 15));
        v = set(&v, RuleKind::Command, "npm test", None, 5);
        assert_eq!(v.len(), 1);
    }
}
