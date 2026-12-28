//! Bilan d'une journée, montré une fois par jour à l'heure choisie. Portage de `DaySummary.cs`.

use super::model::{Job, Ts};

/// Heures proposées pour le bilan ; 0 = jamais.
pub const HOURS: [i32; 5] = [0, 17, 18, 19, 20];

#[derive(Debug, Clone, PartialEq)]
pub struct DayReport {
    pub total: usize,
    pub failed: usize,
    pub total_secs: i64,
    /// Nom et durée de la plus longue (seulement si elle dépasse une minute).
    pub longest: Option<(String, i64)>,
    pub projects: Vec<(String, usize)>,
}

fn duration(secs: i64) -> String {
    let (h, m, s) = (secs / 3600, secs % 3600 / 60, secs % 60);
    if h > 0 { format!("{h} h {m:02}") } else if m > 0 { format!("{m} min {s:02} s") } else { format!("{s} s") }
}

fn clip(s: &str, n: usize) -> String {
    if s.chars().count() > n { format!("{}…", s.chars().take(n - 1).collect::<String>()) } else { s.to_string() }
}

impl DayReport {
    pub fn title(&self) -> String {
        format!("Votre journée : {} tâche{}", self.total, if self.total > 1 { "s" } else { "" })
    }

    /// Première ligne : échecs et temps total, sans nom de tâche ni de projet (ce qui part sur le téléphone).
    pub fn counts(&self) -> String {
        let f = if self.failed == 0 { "Aucun échec".to_string() } else { format!("{} en échec", self.failed) };
        format!("{f} · {} au total", duration(self.total_secs))
    }

    /// Texte de la notification (255 caractères au plus : limite de Windows).
    pub fn text(&self) -> String {
        let mut lines = vec![self.counts()];
        if let Some((name, d)) = &self.longest {
            lines.push(format!("La plus longue : {} ({})", clip(name, 60), duration(*d)));
        }
        if !self.projects.is_empty() {
            let p: Vec<String> = self.projects.iter().take(3).map(|(n, c)| format!("{n} ({c})")).collect();
            lines.push(format!("Projets : {}{}", p.join(", "), if self.projects.len() > 3 { "…" } else { "" }));
        }
        let t = lines.join("\n");
        if t.chars().count() > 255 { format!("{}…", t.chars().take(254).collect::<String>()) } else { t }
    }
}

/// Bilan des tâches terminées le jour `[day_start, day_end[` (interruptions exclues), None si aucune :
/// pas de notification pour une journée vide. `builtin` : les commandes internes du shell sont exclues.
pub fn build(history: &[(Job, bool)], day_start: Ts, day_end: Ts) -> Option<DayReport> {
    let jobs: Vec<&Job> = history
        .iter()
        .filter(|(j, builtin)| !builtin && j.ended_at.is_some_and(|e| e >= day_start && e < day_end) && !j.is_interrupted())
        .map(|(j, _)| j)
        .collect();
    if jobs.is_empty() {
        return None;
    }
    let dur = |j: &Job| j.ended_at.unwrap_or(j.started_at) - j.started_at;
    let mut projects: Vec<(String, usize)> = Vec::new();
    for j in &jobs {
        if let Some(p) = j.project_name() {
            match projects.iter_mut().find(|(n, _)| n.eq_ignore_ascii_case(&p)) {
                Some(e) => e.1 += 1,
                None => projects.push((p, 1)),
            }
        }
    }
    projects.sort_by(|a, b| b.1.cmp(&a.1).then_with(|| a.0.to_lowercase().cmp(&b.0.to_lowercase())));
    let longest = jobs.iter().max_by_key(|j| dur(j)).filter(|j| dur(j) >= 60).map(|j| (j.title.clone(), dur(j)));
    Some(DayReport {
        total: jobs.len(),
        failed: jobs.iter().filter(|j| j.is_real_failure()).count(),
        total_secs: jobs.iter().map(|j| dur(j)).sum(),
        longest,
        projects,
    })
}

/// Faut-il montrer le bilan maintenant ? Une fois par jour, après l'heure choisie.
pub fn due(hour: i32, last_shown: Option<&str>, now_hour: i32, today: &str) -> bool {
    hour > 0 && now_hour >= hour && last_shown != Some(today)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::brain::model::JobState;

    fn job(title: &str, cwd: &str, start: Ts, end: Ts, code: u32) -> (Job, bool) {
        let mut j = Job::new(title, title, start);
        j.cwd = Some(cwd.into());
        j.ended_at = Some(end);
        j.exit_code = Some(code);
        j.state = if code == 0 { JobState::Succeeded } else { JobState::Failed };
        (j, false)
    }

    #[test]
    fn an_empty_day_gives_no_report() {
        assert!(build(&[], 0, 1000).is_none());
    }

    #[test]
    fn the_report_counts_failures_and_projects_but_not_interruptions() {
        let h = vec![
            job("build", r"C:\d\web", 0, 300, 0),
            job("test", r"C:\d\web", 400, 460, 1),
            job("lint", r"C:\d\api", 500, 520, 0),
            job("stoppée", r"C:\d\api", 600, 900, 0xC000013A),
            job("hier", r"C:\d\api", -500, -100, 0),
        ];
        let r = build(&h, 0, 1000).unwrap();
        assert_eq!((r.total, r.failed, r.total_secs), (3, 1, 380));
        assert_eq!(r.longest, Some(("build".into(), 300)));
        assert_eq!(r.projects, vec![("web".to_string(), 2), ("api".to_string(), 1)]);
        assert_eq!(r.title(), "Votre journée : 3 tâches");
        assert!(r.text().starts_with("1 en échec · 6 min 20 s au total"));
    }

    #[test]
    fn the_summary_is_due_once_a_day_after_the_hour() {
        assert!(due(18, None, 18, "2026-12-26"));
        assert!(!due(18, Some("2026-12-26"), 19, "2026-12-26"));
        assert!(!due(18, None, 17, "2026-12-26"));
        assert!(!due(0, None, 23, "2026-12-26"));
    }
}
