//! L'historique rangé : un intitulé par jour, un par projet, les commandes répétées fusionnées.
//! Portage de `HistoryView.cs` et des textes de `Fmt` (durée, « il y a 3 min », résultat).

use std::collections::HashSet;

use chrono::{Datelike, Local, NaiveDate, TimeZone};

/// « 4 min 12 s », « 41 s », « 2 h 05 min ».
pub fn duration(secs: i64) -> String {
    let s = secs.max(0);
    if s < 60 {
        format!("{s} s")
    } else if s < 3600 {
        format!("{} min {:02} s", s / 60, s % 60)
    } else {
        format!("{} h {:02} min", s / 3600, s % 3600 / 60)
    }
}

/// « à l'instant », « il y a 3 min », « il y a 2 h ».
pub fn ago(secs: i64) -> String {
    let s = secs.max(0);
    if s < 45 {
        "à l'instant".into()
    } else if s < 3600 {
        format!("il y a {} min", (s as f64 / 60.0).round() as i64)
    } else {
        format!("il y a {} h", s / 3600)
    }
}

/// « réussi », « échec (code 1) », « interrompu (Ctrl+C) », « terminé ».
pub fn exit_text(code: Option<u32>) -> String {
    match code {
        None => "terminé".into(),
        Some(0) => "réussi".into(),
        Some(0xC000013A) => "interrompu (Ctrl+C)".into(),
        Some(1073807364) => "interrompu".into(),
        Some(c) if c > 0x7FFF_FFFF => format!("échec (0x{c:08X})"),
        Some(c) => format!("échec (code {c})"),
    }
}

pub fn is_interrupted(code: Option<u32>) -> bool {
    matches!(code, Some(0xC000013A | 1073807364 | 130 | 137 | 143 | 0xFFFF_FFFF))
}

/// « 16:05 » aujourd'hui, « hier 16:05 », sinon « 12/12 16:05 ».
pub fn when_text(t: i64, today: NaiveDate) -> String {
    let Some(d) = Local.timestamp_opt(t, 0).single() else { return String::new() };
    let day = d.date_naive();
    if day == today {
        d.format("%H:%M").to_string()
    } else if today.pred_opt() == Some(day) {
        format!("hier {}", d.format("%H:%M"))
    } else {
        d.format("%d/%m %H:%M").to_string()
    }
}

/// Une tâche terminée, telle que l'historique la montre.
#[derive(Debug, Clone, PartialEq)]
pub struct HJob {
    pub key: String,
    pub title: String,
    pub command: String,
    pub project: Option<String>,
    pub shell: String,
    pub cwd: Option<String>,
    pub from_claude: bool,
    pub code: Option<u32>,
    pub failed: bool,
    pub started: i64,
    pub ended: i64,
}

impl HJob {
    pub fn secs(&self) -> i64 {
        (self.ended - self.started).max(0)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Kind {
    Day,
    Project,
    Merged,
    Row,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Source {
    #[default]
    All,
    Claude,
    Terminal,
}

#[derive(Debug, Clone, Default, PartialEq)]
pub struct Filter {
    pub failed_only: bool,
    pub source: Source,
    pub query: String,
}

impl Filter {
    pub fn narrowing(&self) -> bool {
        self.source != Source::All || !self.query.trim().is_empty()
    }
}

#[derive(Debug, Clone, PartialEq)]
pub struct Entry {
    pub kind: Kind,
    pub key: String,
    pub label: String,
    pub job: Option<HJob>,
    pub count: usize,
    pub failed: usize,
    pub open: bool,
    pub child: bool,
}

fn fold(s: &str) -> String {
    s.chars()
        .map(|c| match c {
            'à' | 'â' | 'ä' | 'À' | 'Â' => 'a',
            'é' | 'è' | 'ê' | 'ë' | 'É' | 'È' => 'e',
            'î' | 'ï' | 'Î' => 'i',
            'ô' | 'ö' | 'Ô' => 'o',
            'ù' | 'û' | 'ü' | 'Ù' => 'u',
            'ç' | 'Ç' => 'c',
            c => c.to_ascii_lowercase(),
        })
        .collect()
}

pub fn is_claude(j: &HJob) -> bool {
    j.from_claude || j.shell.starts_with("Claude")
}

pub fn matches(j: &HJob, f: &Filter) -> bool {
    if f.failed_only && !j.failed {
        return false;
    }
    if f.source == Source::Claude && !is_claude(j) || f.source == Source::Terminal && is_claude(j) {
        return false;
    }
    let hay = fold(&format!("{}\n{}\n{}\n{}\n{}", j.title, j.command, j.project.as_deref().unwrap_or(""), j.shell, exit_text(j.code)));
    f.query.split_whitespace().all(|w| hay.contains(&fold(w)))
}

fn day_of(t: i64) -> NaiveDate {
    Local.timestamp_opt(t, 0).single().map(|d| d.date_naive()).unwrap_or_default()
}

const DAYS: [&str; 7] = ["Lundi", "Mardi", "Mercredi", "Jeudi", "Vendredi", "Samedi", "Dimanche"];
const MONTHS: [&str; 12] = ["janvier", "février", "mars", "avril", "mai", "juin", "juillet", "août", "septembre", "octobre", "novembre", "décembre"];

pub fn day_label(day: NaiveDate, today: NaiveDate) -> String {
    match (today - day).num_days() {
        0 => "Aujourd'hui".into(),
        1 => "Hier".into(),
        _ => {
            let name = DAYS[day.weekday().num_days_from_monday() as usize];
            if day.year() == today.year() {
                format!("{name} {} {}", day.day(), MONTHS[day.month0() as usize])
            } else {
                format!("{} {} {}", day.day(), MONTHS[day.month0() as usize], day.year())
            }
        }
    }
}

/// Aujourd'hui est déplié, les jours passés sont repliés ; `flipped` inverse l'état d'une clé.
/// Avec une recherche ou un filtre de source, tout est déplié.
pub fn build(jobs: &[HJob], f: &Filter, flipped: &HashSet<String>, today: NaiveDate) -> Vec<Entry> {
    let mut src: Vec<&HJob> = jobs.iter().filter(|j| matches(j, f)).collect();
    src.sort_by_key(|j| std::cmp::Reverse(j.ended));
    let mut days: Vec<(NaiveDate, Vec<&HJob>)> = Vec::new();
    for j in src {
        let d = day_of(j.ended);
        match days.iter_mut().find(|(k, _)| *k == d) {
            Some((_, v)) => v.push(j),
            None => days.push((d, vec![j])),
        }
    }
    let show_days = days.len() > 1 || days.iter().any(|(d, _)| *d != today);
    let mut list = Vec::new();
    for (day, items) in &days {
        let is_today = *day == today;
        let ymd = day.format("%Y%m%d").to_string();
        if show_days {
            list.push(Entry { kind: Kind::Day, key: format!("d|{ymd}"), label: day_label(*day, today), job: None, count: items.len(), failed: items.iter().filter(|j| j.failed).count(), open: true, child: false });
        }
        let mut projects: Vec<(String, Vec<&HJob>)> = Vec::new();
        for j in items {
            let name = j.project.clone().unwrap_or_default();
            match projects.iter_mut().find(|(k, _)| k.eq_ignore_ascii_case(&name)) {
                Some((_, v)) => v.push(j),
                None => projects.push((name, vec![j])),
            }
        }
        projects.sort_by_key(|(k, _)| k.is_empty());
        let headers = projects.len() >= 2 || !is_today;
        for (proj, pj) in &projects {
            let pkey = format!("p|{ymd}|{}", proj.to_lowercase());
            let open = !headers || f.narrowing() || (is_today ^ flipped.contains(&pkey));
            if headers {
                list.push(Entry { kind: Kind::Project, key: pkey.clone(), label: proj.clone(), job: None, count: pj.len(), failed: pj.iter().filter(|j| j.failed).count(), open, child: false });
            }
            if !open {
                continue;
            }
            let mut same: Vec<(String, Vec<&HJob>)> = Vec::new();
            for j in pj {
                match same.iter_mut().find(|(k, _)| k.eq_ignore_ascii_case(&j.title)) {
                    Some((_, v)) => v.push(j),
                    None => same.push((j.title.clone(), vec![j])),
                }
            }
            for (title, group) in same {
                if group.len() == 1 {
                    let j = group[0];
                    list.push(Entry { kind: Kind::Row, key: j.key.clone(), label: j.title.clone(), job: Some(j.clone()), count: 1, failed: usize::from(j.failed), open: false, child: false });
                    continue;
                }
                let mkey = format!("m|{ymd}|{}|{}", proj.to_lowercase(), title.to_lowercase());
                let expanded = flipped.contains(&mkey);
                list.push(Entry { kind: Kind::Merged, key: mkey, label: title, job: Some(group[0].clone()), count: group.len(), failed: group.iter().filter(|j| j.failed).count(), open: expanded, child: false });
                if expanded {
                    for j in group {
                        list.push(Entry { kind: Kind::Row, key: j.key.clone(), label: j.title.clone(), job: Some(j.clone()), count: 1, failed: usize::from(j.failed), open: false, child: true });
                    }
                }
            }
        }
    }
    list
}

#[cfg(test)]
mod tests {
    use super::*;

    fn at(day: NaiveDate, h: u32) -> i64 {
        Local.from_local_datetime(&day.and_hms_opt(h, 0, 0).unwrap()).single().unwrap().timestamp()
    }

    fn job(key: &str, title: &str, project: Option<&str>, ended: i64, failed: bool) -> HJob {
        HJob { key: key.into(), title: title.into(), command: title.into(), project: project.map(String::from), shell: "PowerShell".into(), cwd: None, from_claude: false, code: Some(u32::from(failed)), failed, started: ended - 60, ended }
    }

    #[test]
    fn texts_read_like_the_csharp_version() {
        assert_eq!(duration(252), "4 min 12 s");
        assert_eq!(duration(41), "41 s");
        assert_eq!(duration(7500), "2 h 05 min");
        assert_eq!(ago(10), "à l'instant");
        assert_eq!(ago(240), "il y a 4 min");
        assert_eq!(exit_text(Some(1)), "échec (code 1)");
        assert_eq!(exit_text(Some(0xC0000005)), "échec (0xC0000005)");
    }

    #[test]
    fn today_is_open_and_flat_with_one_project() {
        let today = NaiveDate::from_ymd_opt(2026, 12, 28).unwrap();
        let jobs = vec![job("a", "git pull", Some("web"), at(today, 10), false), job("b", "npm test", Some("web"), at(today, 11), true)];
        let list = build(&jobs, &Filter::default(), &HashSet::new(), today);
        assert!(list.iter().all(|e| e.kind == Kind::Row));
        assert_eq!(list[0].label, "npm test"); // la plus récente d'abord
    }

    #[test]
    fn repeated_commands_merge_and_past_days_fold() {
        let today = NaiveDate::from_ymd_opt(2026, 12, 28).unwrap();
        let yesterday = today.pred_opt().unwrap();
        let jobs = vec![
            job("a", "npm test", Some("web"), at(today, 9), false),
            job("b", "npm test", Some("web"), at(today, 10), true),
            job("c", "build", Some("api"), at(yesterday, 10), false),
        ];
        let list = build(&jobs, &Filter::default(), &HashSet::new(), today);
        assert_eq!(list[0].kind, Kind::Day);
        assert_eq!(list[0].label, "Aujourd'hui");
        assert!(list.iter().any(|e| e.kind == Kind::Merged && e.count == 2 && e.failed == 1));
        // hier : un intitulé de projet replié, sa tâche cachée
        let p = list.iter().find(|e| e.kind == Kind::Project && e.label == "api").unwrap();
        assert!(!p.open);
        assert!(!list.iter().any(|e| e.label == "build" && e.kind == Kind::Row));
        // une recherche déplie tout
        let f = Filter { query: "BUILD".into(), ..Default::default() };
        assert!(build(&jobs, &f, &HashSet::new(), today).iter().any(|e| e.label == "build" && e.kind == Kind::Row));
    }

    #[test]
    fn filters_failed_and_source() {
        let today = NaiveDate::from_ymd_opt(2026, 12, 28).unwrap();
        let mut c = job("c", "claude cmd", None, at(today, 9), false);
        c.from_claude = true;
        let jobs = vec![job("a", "ok", None, at(today, 10), false), job("b", "ko", None, at(today, 11), true), c];
        assert_eq!(build(&jobs, &Filter { failed_only: true, ..Default::default() }, &HashSet::new(), today).len(), 1);
        assert_eq!(build(&jobs, &Filter { source: Source::Claude, ..Default::default() }, &HashSet::new(), today).len(), 1);
        assert_eq!(build(&jobs, &Filter { source: Source::Terminal, ..Default::default() }, &HashSet::new(), today).len(), 2);
    }
}
