//! Les données de base : une tâche suivie. Les dates sont des secondes Unix (pas d'horloge cachée :
//! chaque règle reçoit « maintenant », ce qui la rend testable).

pub type Ts = i64;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum JobState {
    Running,
    Succeeded,
    Failed,
    Unknown,
}

#[derive(Debug, Clone)]
pub struct Job {
    pub key: String,
    pub title: String,
    /// Clé courte pour l'historique des durées (« flutter build apk »), None si trop vague.
    pub history_key: Option<String>,
    /// Dossier de travail de la commande.
    pub cwd: Option<String>,
    pub started_at: Ts,
    pub ended_at: Option<Ts>,
    pub exit_code: Option<u32>,
    pub state: JobState,
    /// Adresse annoncée par un serveur de développement.
    pub server_url: Option<String>,
    /// Depuis quand la commande ne fait plus rien ; None = active.
    pub idle_since: Option<Ts>,
}

impl Job {
    pub fn new(key: &str, title: &str, started_at: Ts) -> Self {
        Self {
            key: key.into(),
            title: title.into(),
            history_key: None,
            cwd: None,
            started_at,
            ended_at: None,
            exit_code: None,
            state: JobState::Running,
            server_url: None,
            idle_since: None,
        }
    }

    /// Durée en minutes (jusqu'à `now` si la tâche tourne encore).
    pub fn duration_minutes(&self, now: Ts) -> f64 {
        (self.ended_at.unwrap_or(now) - self.started_at) as f64 / 60.0
    }

    /// Nom du dossier de travail (le « projet »), None si inconnu.
    pub fn project_name(&self) -> Option<String> {
        let cwd = self.cwd.as_deref()?.trim();
        if cwd.is_empty() {
            return None;
        }
        let trimmed = cwd.trim_end_matches(['\\', '/']);
        let name = trimmed.rsplit(['\\', '/']).next().unwrap_or("");
        Some(if name.is_empty() { cwd.to_string() } else { name.to_string() })
    }

    /// À l'arrêt depuis au moins `minutes` (0 = détection coupée). Un serveur qui attend n'est jamais bloqué.
    pub fn is_stuck(&self, minutes: i64, now: Ts) -> bool {
        minutes > 0
            && self.state == JobState::Running
            && self.server_url.is_none()
            && self.idle_since.is_some_and(|t| (now - t) >= minutes * 60)
    }

    /// Arrêt voulu par l'utilisateur (Ctrl+C, fenêtre fermée, kill) : pas un échec.
    pub fn is_interrupted(&self) -> bool {
        matches!(self.exit_code, Some(0xC000013A | 1073807364 | 130 | 137 | 143 | 0xFFFFFFFF))
    }

    /// Vrai échec (code d'erreur), hors arrêt volontaire.
    pub fn is_real_failure(&self) -> bool {
        self.state == JobState::Failed && !self.is_interrupted()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn project_name_is_the_last_folder() {
        let mut j = Job::new("k", "t", 0);
        j.cwd = Some(r"C:\a\web\".into());
        assert_eq!(j.project_name().as_deref(), Some("web"));
        j.cwd = Some("  ".into());
        assert_eq!(j.project_name(), None);
        j.cwd = Some(r"C:\".into());
        assert_eq!(j.project_name().as_deref(), Some("C:"));
    }

    #[test]
    fn interrupted_is_not_a_real_failure() {
        let mut j = Job::new("k", "t", 0);
        j.state = JobState::Failed;
        j.exit_code = Some(1);
        assert!(j.is_real_failure());
        j.exit_code = Some(0xC000013A);
        assert!(!j.is_real_failure());
    }

    #[test]
    fn a_server_waiting_is_never_stuck() {
        let mut j = Job::new("k", "t", 0);
        j.idle_since = Some(0);
        assert!(j.is_stuck(5, 600));
        assert!(!j.is_stuck(0, 600));
        assert!(!j.is_stuck(5, 200));
        j.server_url = Some("http://localhost:5173".into());
        assert!(!j.is_stuck(5, 600));
    }
}
