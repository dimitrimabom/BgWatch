//! Le cerveau en marche : à chaque seconde, repère les tâches des shells, mesure leur activité et
//! prépare les lignes que le panneau affiche (tâches + quotas). Aucune écriture dans les fichiers de
//! l'utilisateur : lecture seule pour l'instant (l'enregistrement des durées viendra avec le remplacement).

use std::collections::{HashMap, HashSet};
use std::sync::atomic::{AtomicBool, Ordering};
use std::path::PathBuf;
use std::sync::{Arc, Mutex};

use crate::brain::duration::{self, DurationHistory};
use crate::brain::agent_inbox::{AgentInbox, EndStatus};
use crate::brain::phone_state::{self, PhoneQuota, PhoneTask, PhoneWait};
use crate::phone::PhoneLink;
use crate::brain::hook_inbox::{self, HookInbox};
use crate::brain::scan::ProcLookup;
use crate::brain::{claude_tasks, labeler, notify, progress};
use crate::brain::model::Ts;
use crate::brain::quota::{self, QuotaReport, QuotaSnapshot, QuotaWindow, UsageEntry};
use crate::brain::scan::{self, Host, HostKind, Rates, Tree};
use crate::brain::settings::Settings;
use crate::brain::usage_log::ClaudeUsageLog;
use crate::brain::{codex, shells, snapshots};
use crate::winproc::{self, WinLookup};

#[derive(Debug, Clone, PartialEq, Default)]
pub struct JobRow {
    pub key: String,
    pub pid: u32,
    pub title: String,
    pub time: String,
    /// 0 à 1, ou -1 quand on ne sait pas.
    pub progress: f32,
    pub estimated: bool,
    pub speed: Option<String>,
    pub eta: Option<String>,
    pub server_url: Option<String>,
    /// Première ligne de la commande.
    pub command: String,
    pub builtin: bool,
    pub project: Option<String>,
    pub cwd: Option<String>,
    pub shell: String,
    pub started: Ts,
    pub idle_since: Option<Ts>,
    pub stuck: bool,
    pub cpu: f64,
    pub mem: u64,
    pub io: f64,
    /// Annoncée par un agent (serveur MCP).
    pub agent: bool,
    /// Commande lancée par Claude Code.
    pub from_claude: bool,
}

/// Une réponse que Claude ou un agent attend.
#[derive(Debug, Clone, PartialEq)]
pub struct WaitRow {
    pub agent: String,
    pub project: Option<String>,
    pub text: String,
    pub since: Ts,
}

/// Une tâche terminée, pour la rubrique « Terminées » et l'historique.
#[derive(Debug, Clone, PartialEq)]
pub struct FinishedRow {
    pub title: String,
    pub text: String,
    pub failed: bool,
    pub ended_at: Ts,
    pub project: Option<String>,
    pub secs: i64,
    pub code: Option<u32>,
    pub interrupted: bool,
}

/// Une alerte à montrer (fenêtre de notification, téléphone).
#[derive(Debug, Clone, PartialEq)]
pub struct Notice {
    pub title: String,
    pub text: String,
    pub failed: bool,
    /// Demandée explicitement (« me prévenir ») : sans attente de 30 s, même si l'on est au PC.
    pub force: bool,
}

/// « Quand cette tâche finit, lance ça » : en mémoire seulement, comme dans la 2.29.
struct Chain {
    always: bool,
    plan: crate::brain::rerun::Plan,
}

struct RunMeta {
    title: String,
    history_key: Option<String>,
    cwd: Option<String>,
    started: Ts,
    pid: u32,
    exe: String,
    cmdline: String,
    shell: String,
    server: bool,
}

#[derive(Debug, Clone, PartialEq)]
pub struct QuotaRow {
    pub name: String,
    pub pct: String,
    pub value: f32,
    pub detail: String,
}

#[derive(Debug, Clone, Default)]
pub struct View {
    pub finished: Vec<FinishedRow>,
    /// Terminées depuis peu (selon le réglage), 5 au plus : la rubrique « Vient de se terminer ».
    pub recent: Vec<FinishedRow>,
    pub waits: Vec<WaitRow>,
    pub last_end: Option<Ts>,
    pub notices: Vec<Notice>,
    pub update_note: Option<String>,
    pub jobs: Vec<JobRow>,
    pub quotas: Vec<QuotaRow>,
    pub headline: String,
    /// Claude a changé sa façon de faire : (phrase, adresse du signalement), si on le voit.
    pub claude_warning: Option<(String, String)>,
}

// ── Mise en forme ────────────────────────────────────────────────────────────────────────────────

pub fn clock(secs: i64) -> String {
    let s = secs.max(0);
    if s >= 3600 { format!("{}:{:02}:{:02}", s / 3600, s % 3600 / 60, s % 60) } else { format!("{}:{:02}", s / 60, s % 60) }
}

/// « 1 h 59 », « 42 min », « 3 j » : le temps restant avant une remise à zéro.
pub fn remaining(secs: i64) -> String {
    let m = (secs.max(0) + 59) / 60;
    if m >= 48 * 60 {
        format!("{} j", m / (24 * 60))
    } else if m >= 60 {
        format!("{} h {:02}", m / 60, m % 60)
    } else {
        format!("{} min", m.max(1))
    }
}

/// Titre court : 90 caractères au plus.
fn clip(s: &str) -> String {
    if s.chars().count() > 90 { format!("{}…", s.chars().take(89).collect::<String>()) } else { s.to_string() }
}

pub fn headline(n: usize) -> String {
    match n {
        0 => "Rien en cours".into(),
        1 => "1 en cours".into(),
        n => format!("{n} en cours"),
    }
}

pub fn megabytes(b: u64) -> String {
    let mo = b as f64 / 1_048_576.0;
    if mo >= 1024.0 { format!("{:.1} Go", mo / 1024.0).replace('.', ",") } else { format!("{mo:.0} Mo") }
}

fn percent_text(p: f64, estimated: bool) -> String {
    format!("{}{:.0} %", if estimated { "≈ " } else { "" }, p)
}

/// Fenêtre de quota → ligne du panneau ; None si la fenêtre n'a aucun chiffre.
pub fn quota_row(name: &str, _report: &QuotaReport, w: &QuotaWindow, now: Ts) -> Option<QuotaRow> {
    let p = w.percent?;
    let detail = match w.resets_at.filter(|&r| r > now) {
        Some(r) => format!("Se renouvelle dans {}", remaining(r - now)),
        None if w.estimated => "Estimation".to_string(),
        None => "Relevé réel".to_string(),
    };
    Some(QuotaRow { name: name.into(), pct: percent_text(p, w.estimated), value: (p / 100.0).clamp(0.0, 1.0) as f32, detail })
}

/// Les lignes d'un fournisseur : 5 heures (si elle existe) puis semaine ou mois.
pub fn report_rows(report: &QuotaReport, now: Ts) -> Vec<QuotaRow> {
    if report.unavailable.is_some() {
        return Vec::new();
    }
    let who = &report.provider;
    let mut rows = Vec::new();
    if report.has_five_hour {
        rows.extend(quota_row(&format!("{who}, 5 heures"), report, &report.five_hour, now));
    }
    let long = if report.monthly { "mois" } else { "semaine" };
    rows.extend(quota_row(&format!("{who}, {long}"), report, &report.seven_day, now));
    rows
}

fn phone_quota(r: &QuotaReport) -> Option<PhoneQuota> {
    if r.unavailable.is_some() {
        return None;
    }
    let ms = |t: Option<Ts>| t.map(|x| x * 1000);
    Some(PhoneQuota {
        name: r.provider.clone(),
        h5: if r.has_five_hour { r.five_hour.percent } else { None },
        r5_ms: if r.has_five_hour { ms(r.five_hour.resets_at) } else { None },
        wk: r.seven_day.percent,
        rw_ms: ms(r.seven_day.resets_at),
        monthly: r.monthly,
    })
}

/// Texte court d'une attente de Claude (même sens que le panneau Windows).
pub fn waiting_text(kind: &str, message: &str) -> String {
    match kind {
        "permission_prompt" => {
            if !message.is_empty() && !message.to_lowercase().starts_with("claude needs your permission") {
                message.to_string()
            } else {
                match message.split_once(" use ") {
                    Some((_, tool)) if !tool.is_empty() => format!("Une autorisation est demandée : {tool}"),
                    _ => "Une autorisation est demandée".into(),
                }
            }
        }
        "elicitation_dialog" | "elicitation_url_dialog" => "Une question vous est posée".into(),
        "agent_needs_input" if message.is_empty() => "Un agent a besoin de vous".into(),
        _ if message.is_empty() => "Une réponse est attendue".into(),
        _ => message.to_string(),
    }
}

// ── Le moteur ────────────────────────────────────────────────────────────────────────────────────

/// Ce qu'il faut pour recalculer les quotas ; vit dans un fil à part (la lecture des journaux est longue la première fois).
struct QuotaWorker {
    claude_log: Option<ClaudeUsageLog>,
    entries: Vec<UsageEntry>,
    snaps: Vec<QuotaSnapshot>,
    plan: Option<String>,
}

impl QuotaWorker {
    fn compute(&mut self, now: Ts) -> (Vec<QuotaRow>, Vec<PhoneQuota>) {
        let mut rows = Vec::new();
        let mut phone = Vec::new();
        if let Some(log) = self.claude_log.as_mut() {
            self.entries = log.refresh(now);
            let claude_snaps: Vec<QuotaSnapshot> = self.snaps.iter().filter(|s| s.provider == "claude").cloned().collect();
            let report = quota::compute(&self.entries, &claude_snaps, now, self.plan.as_deref());
            if report.has_logs {
                rows.extend(report_rows(&report, now));
                phone.extend(phone_quota(&report));
            }
        }
        if let Some(root) = codex::default_root() {
            let limits = codex::latest(&root, now);
            if limits.is_some() {
                let report = codex::build(limits.as_ref(), now);
                rows.extend(report_rows(&report, now));
                phone.extend(phone_quota(&report));
            }
        }
        (rows, phone)
    }
}

/// Ce qu'on retient d'une tâche d'un passage à l'autre.
#[derive(Default)]
struct Track {
    output: Option<PathBuf>,
    search_ticks: u32,
    server_url: Option<String>,
    label: Option<String>,
    weak_seen: Option<f64>,
    weak_confirmed: bool,
    idle_since: Option<Ts>,
    last_tick: Option<Ts>,
    last_tail: Option<String>,
}

pub struct Live {
    lookup: WinLookup,
    rates: HashMap<u32, Rates>,
    cwd: HashMap<String, Option<String>>,
    tracks: HashMap<String, Track>,
    adopted: HashMap<u32, (i64, ())>,
    hooks: HookInbox,
    hooks_dir: Option<PathBuf>,
    meta: HashMap<String, RunMeta>,
    phone: Option<PhoneLink>,
    waiting: HashMap<String, PhoneWait>,
    phone_key: Option<String>,
    phone_at: f64,
    phone_last: Option<String>,
    phone_quotas: Arc<Mutex<Vec<PhoneQuota>>>,
    finished: Vec<FinishedRow>,
    pub settings_dir: Option<PathBuf>,
    pub alone: bool,
    agents: AgentInbox,
    agents_dir: Option<PathBuf>,
    out_files: Vec<(PathBuf, f64)>,
    out_files_shared: Arc<Mutex<Vec<(PathBuf, f64)>>>,
    out_files_busy: Arc<AtomicBool>,
    out_files_at: f64,
    history: DurationHistory,
    settings: Settings,
    quota: Arc<Mutex<QuotaWorker>>,
    quotas: Arc<Mutex<Vec<QuotaRow>>>,
    quota_busy: Arc<AtomicBool>,
    quota_at: Option<Ts>,
    cpus: usize,
    self_pid: u32,
    watched: HashSet<String>,
    chains: HashMap<String, Chain>,
    /// L'historique lu une fois et rafraîchi en arrière-plan : changer d'onglet ne relit plus le fichier.
    hist_cache: Arc<Mutex<Option<Vec<serde_json::Value>>>>,
    hist_busy: Arc<AtomicBool>,
    hist_at: f64,
    compat: crate::brain::compat::Compat,
    pending: Vec<Notice>,
    last_notify: Ts,
}

/// FILETIME (100 ns depuis 1601) → secondes Unix.
pub fn unix_from_filetime(ft: i64) -> Ts {
    ft / 10_000_000 - 11_644_473_600
}

impl Live {
    pub fn new() -> Self {
        let dir = Settings::default_dir();
        let settings = dir.as_deref().map(Settings::load).unwrap_or_default();
        let plan = settings.plan_for("claude", None);
        let worker = QuotaWorker {
            claude_log: ClaudeUsageLog::default_root().map(ClaudeUsageLog::new),
            entries: Vec::new(),
            snaps: dir.as_deref().map(snapshots::load).unwrap_or_default(),
            plan: if plan.is_empty() { None } else { Some(plan) },
        };
        Self {
            lookup: WinLookup::new(),
            rates: HashMap::new(),
            cwd: HashMap::new(),
            tracks: HashMap::new(),
            adopted: HashMap::new(),
            hooks: HookInbox::new(),
            hooks_dir: dir.as_ref().map(|d| d.join("hooks")),
            meta: HashMap::new(),
            phone: None,
            waiting: HashMap::new(),
            phone_key: None,
            phone_at: 0.0,
            phone_last: None,
            phone_quotas: Arc::new(Mutex::new(Vec::new())),
            finished: Vec::new(),
            settings_dir: dir.clone(),
            alone: false,
            agents: AgentInbox::new(),
            agents_dir: dir.as_ref().map(|d| d.join("agents")),
            out_files: Vec::new(),
            out_files_shared: Arc::new(Mutex::new(Vec::new())),
            out_files_busy: Arc::new(AtomicBool::new(false)),
            out_files_at: 0.0,
            history: dir.as_deref().map(DurationHistory::load).unwrap_or_else(|| DurationHistory::load(std::path::Path::new("."))),
            settings,
            quota: Arc::new(Mutex::new(worker)),
            quotas: Arc::new(Mutex::new(Vec::new())),
            quota_busy: Arc::new(AtomicBool::new(false)),
            quota_at: None,
            cpus: std::thread::available_parallelism().map(|n| n.get()).unwrap_or(1),
            self_pid: std::process::id(),
            watched: HashSet::new(),
            chains: HashMap::new(),
            hist_cache: Arc::new(Mutex::new(None)),
            hist_busy: Arc::new(AtomicBool::new(false)),
            hist_at: 0.0,
            compat: crate::brain::compat::Compat::new(now_unix_f()),
            pending: Vec::new(),
            last_notify: 0,
        }
    }

    /// Coche ou décoche « me prévenir quand elle se termine » ; vrai si elle est maintenant suivie.
    pub fn toggle_watch(&mut self, key: &str) -> bool {
        if !self.watched.remove(key) {
            self.watched.insert(key.to_string());
            return true;
        }
        false
    }

    /// La commande enchaînée à une tâche en cours, s'il y en a une.
    pub fn chained(&self, key: &str) -> Option<String> {
        self.chains.get(key).map(|c| c.plan.command.clone())
    }

    pub fn chain_cancel(&mut self, key: &str) {
        self.chains.remove(key);
    }

    /// Enchaîne `command` à la tâche `key` : même dossier, même shell. Erreur lisible si on ne sait pas.
    pub fn chain_set(&mut self, key: &str, command: &str, always: bool) -> Result<(), &'static str> {
        let Some(m) = self.meta.get(key) else { return Err("Cette tâche est déjà terminée : rien n'a été enchaîné.") };
        let bash = crate::brain::rerun::find_git_bash();
        let plan = crate::brain::rerun::plan(command, &m.shell, m.cwd.as_deref(), false, bash.as_deref(), |d| std::path::Path::new(d).is_dir());
        match plan {
            Some(plan) => {
                self.chains.insert(key.to_string(), Chain { always, plan });
                Ok(())
            }
            None => Err("Impossible d'enchaîner ici : le dossier ou le shell de cette tâche n'est pas géré."),
        }
    }

    fn claude_warning(&self) -> Option<(String, String)> {
        use crate::brain::compat::{describe, issue_url, State};
        let c = &self.compat;
        (self.settings.show_claude && self.settings.show_quota && c.state != State::Ok)
            .then(|| (describe(c.state, c.version.as_deref()), issue_url(c.state, c.version.as_deref(), env!("CARGO_PKG_VERSION"))))
    }

    pub fn is_watched(&self, key: &str) -> bool {
        self.watched.contains(key)
    }

    /// Règle de notification (type « command » ou « project ») : `mode` 1 toujours, 2 jamais, 3 au-delà de 5 min, None la retire.
    pub fn set_notify_rule(&mut self, kind: &str, key: &str, mode: Option<i32>) {
        let mut rules = self.settings.notify_rules.clone();
        rules.retain(|r| !(r.kind == kind && r.matching.eq_ignore_ascii_case(key)));
        if let Some(m) = mode {
            rules.push(crate::brain::settings::RuleDto { kind: kind.into(), matching: key.into(), mode: m - 1, minutes: 5 });
        }
        self.settings.notify_rules = rules;
        if let (true, Some(d)) = (self.alone, self.settings_dir.as_deref()) {
            self.settings.save(d);
        }
    }

    /// Règle en vigueur : 0 réglage général, 1 toujours, 2 jamais, 3 au-delà de 5 min.
    pub fn notify_rule(&self, kind: &str, key: &str) -> i32 {
        self.settings.notify_rules.iter().find(|r| r.kind == kind && r.matching.eq_ignore_ascii_case(key)).map_or(0, |r| r.mode + 1)
    }

    /// Les deux clés de règle d'une tâche : sa commande et son projet.
    pub fn rule_keys(&self, key: &str) -> (Option<String>, Option<String>) {
        match self.meta.get(key) {
            Some(m) => {
                let cmd = m.history_key.as_deref().map(|k| k.trim().to_lowercase()).filter(|k| !k.is_empty());
                let proj = m.cwd.as_deref().map(|c| c.trim_end_matches(['\\', '/'])).and_then(|c| c.rsplit(['\\', '/']).next()).filter(|x| !x.is_empty()).map(String::from);
                (cmd, proj)
            }
            None => (None, None),
        }
    }

    /// Arrête la tâche et tous ses sous-processus, si c'est toujours le même processus (même heure de départ).
    pub fn kill(&mut self, key: &str) -> bool {
        let Some((pid, creation)) = key.split_once(':').and_then(|(p, c)| Some((p.parse::<u32>().ok()?, c.parse::<i64>().ok()?))) else { return false };
        let entries = winproc::snapshot();
        let Some(e) = entries.iter().find(|e| e.pid == pid) else { return false };
        if self.lookup.info(e).is_none_or(|i| i.creation != creation) {
            return false;
        }
        use std::os::windows::process::CommandExt;
        std::process::Command::new("taskkill").args(["/PID", &pid.to_string(), "/T", "/F"]).creation_flags(0x0800_0000).status().is_ok_and(|s| s.success())
    }

    /// `now` : secondes Unix ; `t` : horloge continue en secondes (pour les débits).
    /// L'écran de bienvenue a été vu : on ne le remontre plus.
    pub fn welcome_done(&mut self) {
        self.settings.welcome_shown = true;
        if self.alone {
            if let Some(d) = self.settings_dir.as_deref() {
                self.settings.save(d);
            }
        }
    }

    pub fn settings(&self) -> &Settings {
        &self.settings
    }

    /// Un réglage change : pris en compte tout de suite, écrit sur disque seulement si aucun autre BgWatch ne tourne.
    pub fn set_setting(&mut self, id: &str, on: bool) {
        if crate::brain::settings_ui::set(&mut self.settings, id, on) && self.alone {
            if let Some(d) = self.settings_dir.as_deref() {
                self.settings.save(d);
            }
        }
    }

    /// Automatique, sombre, clair : le bouton du panneau passe au suivant et le retient.
    pub fn cycle_theme(&mut self) -> i32 {
        self.settings.theme = (self.settings.theme + 1) % 3;
        if self.alone {
            if let Some(d) = self.settings_dir.as_deref() {
                self.settings.save(d);
            }
        }
        self.settings.theme
    }

    pub fn finished_snapshot(&self) -> Vec<FinishedRow> {
        self.finished.clone()
    }

    pub fn history_entries(&self) -> Vec<serde_json::Value> {
        if let Ok(c) = self.hist_cache.lock() {
            if let Some(v) = c.as_ref() {
                return v.clone();
            }
        }
        let v = match self.settings_dir.as_deref() {
            Some(d) => crate::brain::history::load(d, self.settings.history_days.max(1), chrono::Local::now()),
            None => Vec::new(),
        };
        if let Ok(mut c) = self.hist_cache.lock() {
            *c = Some(v.clone());
        }
        v
    }

    /// Relit le fichier d'historique dans un autre fil, au plus toutes les 10 secondes.
    fn refresh_history(&mut self, now_f: f64) {
        if now_f - self.hist_at < 10.0 || self.hist_busy.swap(true, Ordering::AcqRel) {
            return;
        }
        self.hist_at = now_f;
        let Some(dir) = self.settings_dir.clone() else {
            self.hist_busy.store(false, Ordering::Release);
            return;
        };
        let (cache, busy, days) = (self.hist_cache.clone(), self.hist_busy.clone(), self.settings.history_days.max(1));
        std::thread::spawn(move || {
            let v = crate::brain::history::load(&dir, days, chrono::Local::now());
            if let Ok(mut c) = cache.lock() {
                *c = Some(v);
            }
            busy.store(false, Ordering::Release);
        });
    }

    /// Toutes les tâches terminées connues (fichier d'historique, puis celles de cette session), pour l'onglet Historique.
    pub fn history_jobs(&self) -> Vec<crate::brain::histview::HJob> {
        use crate::brain::histview::{is_interrupted, HJob};
        let project = |cwd: &str| cwd.trim_end_matches(['\\', '/']).rsplit(['\\', '/']).next().filter(|x| !x.is_empty()).map(String::from);
        let mut seen: HashSet<String> = HashSet::new();
        let mut out: Vec<HJob> = Vec::new();
        for f in &self.finished {
            seen.insert(format!("{}|{}", f.title, f.ended_at));
            out.push(HJob { key: format!("s{}{}", f.title, f.ended_at), title: f.title.clone(), command: f.title.clone(), project: f.project.clone(), shell: String::new(), cwd: None, from_claude: false, code: f.code, failed: f.failed, started: f.ended_at - f.secs, ended: f.ended_at });
        }
        for j in self.history_entries() {
            let title = j["Title"].as_str().unwrap_or("").to_string();
            let ended = j["EndedAt"].as_str().and_then(snapshots::parse_ts).unwrap_or(0);
            if !seen.insert(format!("{title}|{ended}")) {
                continue;
            }
            let code = j["ExitCode"].as_u64().map(|c| c as u32);
            let shell = j["ShellName"].as_str().unwrap_or("").to_string();
            out.push(HJob {
                key: j["Key"].as_str().unwrap_or("").to_string() + &ended.to_string(),
                command: j["CommandLine"].as_str().unwrap_or("").lines().next().unwrap_or("").trim().to_string(),
                project: j["Cwd"].as_str().and_then(project),
                cwd: j["Cwd"].as_str().map(String::from),
                from_claude: j["FromClaude"].as_bool().unwrap_or(false) || j["FromAgent"].as_bool().unwrap_or(false),
                failed: j["State"].as_i64() == Some(2) && !is_interrupted(code),
                started: j["StartedAt"].as_str().and_then(snapshots::parse_ts).unwrap_or(ended),
                title,
                shell,
                code,
                ended,
            });
        }
        out
    }

    /// Les dernières lignes affichées par une tâche en cours, secrets masqués.
    pub fn tail_of(&self, key: &str) -> Option<String> {
        self.tracks.get(key).and_then(|t| t.last_tail.clone()).map(|t| crate::brain::secrets::redact(&t))
    }

    pub fn clear_history(&mut self) {
        self.finished.clear();
        if self.alone {
            if let Some(d) = self.settings_dir.as_deref() {
                crate::brain::history::clear(d);
            }
        }
    }

    pub fn tick(&mut self, now: Ts, t: f64) -> View {
        let now_f = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs_f64()).unwrap_or(now as f64);
        let entries = winproc::snapshot();
        // Tant qu'un autre BgWatch tourne, on ne fait que lire : ses fichiers (hooks, agents) lui restent.
        let alone = !entries.iter().any(|e| e.pid != self.self_pid && e.name.eq_ignore_ascii_case("bgwatch.exe"));
        if let Some(d) = self.hooks_dir.clone() {
            self.hooks.poll(&d, now_f, alone);
        }
        self.alone = alone;
        let agent_state = self.agents_dir.clone().map(|d| self.agents.poll(&d, now, alone)).unwrap_or_default();
        // Le parcours des dossiers de Claude peut durer plus d'une seconde : en arrière-plan, jamais dans l'interface.
        if let Ok(f) = self.out_files_shared.lock() {
            if !f.is_empty() || self.out_files.is_empty() {
                self.out_files = f.clone();
            }
        }
        if now_f - self.out_files_at >= 2.0 && !self.out_files_busy.swap(true, Ordering::AcqRel) {
            self.out_files_at = now_f;
            let (out, busy) = (self.out_files_shared.clone(), self.out_files_busy.clone());
            std::thread::spawn(move || {
                let files = claude_tasks::recent_files(now_f);
                if let Ok(mut o) = out.lock() {
                    *o = files;
                }
                busy.store(false, Ordering::Release);
            });
        }
        let tree = Tree::new(entries.clone());
        let hosts = scan::find_hosts(&tree, &mut self.lookup, self.self_pid, self.settings.include_non_interactive, self.settings.show_claude);

        let mut jobs: Vec<(Ts, JobRow)> = Vec::new();
        let mut live_keys: HashSet<String> = HashSet::new();
        self.refresh_history(now as f64);
        if self.settings.show_claude {
            for h in hosts.iter().filter(|h| h.kind == HostKind::Claude) {
                let id = h.info.creation;
                self.compat.note_launcher(id, unix_from_filetime(id) as f64, now as f64, &h.info.cmdline);
            }
            self.compat.evaluate(now as f64, &self.out_files);
        }
        for host in &hosts {
            let launcher_pending = host.kind == HostKind::Claude;
            let found = scan::host_jobs(host, &tree, &mut self.lookup);
            if launcher_pending && found.jobs.is_empty() {
                // Commande interne PowerShell lancée par Claude (pas de processus enfant). Les shells bash
                // de Claude sont préparés à l'avance : sans enfant, ils attendent, ce n'est pas une tâche.
                let n = host.entry.name.to_lowercase();
                let started = unix_from_filetime(host.info.creation);
                if found.launcher_children == 0 && (n.starts_with("powershell") || n.starts_with("pwsh")) && now - started >= 3 {
                    live_keys.insert(scan::job_key(host.entry.pid, host.info.creation));
                    let row = self.job_row(host, &host.entry.clone(), &host.info.clone(), &tree, now, t, true);
                    jobs.push(row);
                }
                continue;
            }
            for (e, info) in &found.jobs {
                live_keys.insert(scan::job_key(e.pid, info.creation));
                let row = self.job_row(host, e, info, &tree, now, t, false);
                jobs.push(row);
            }
        }
        if self.settings.show_claude {
            self.adopt_orphans(&tree, now, t, &mut live_keys, &mut jobs);
        }
        for a in &agent_state.running {
            let mut detail = a.detail.clone().unwrap_or_default();
            if let Some(p) = &a.project {
                detail = if detail.is_empty() { p.clone() } else { format!("{p} · {detail}") };
            }
            let title = format!("{} · {}", a.agent, a.title);
            jobs.push((a.started_at, JobRow {
                key: format!("agent:{}", a.id),
                pid: 0,
                title,
                time: clock(now - a.started_at),
                progress: a.percent.map(|p| (p / 100.0) as f32).unwrap_or(-1.0),
                estimated: false,
                speed: None,
                eta: None,
                server_url: None,
                command: detail,
                builtin: false,
                project: a.project.clone(),
                cwd: None,
                shell: a.agent.clone(),
                started: a.started_at,
                idle_since: None,
                stuck: false,
                cpu: 0.0,
                mem: 0,
                io: 0.0,
                agent: true,
                from_claude: false,
            }));
        }
        jobs.sort_by_key(|(started, _)| *started);

        // Tâches disparues : terminées (le code de sortie se lit tant que le handle est gardé).
        let gone: Vec<String> = self.meta.keys().filter(|k| !live_keys.contains(*k)).cloned().collect();
        let mut notices = Vec::new();
        for k in gone {
            if let Some(m) = self.meta.remove(&k) {
                let code = self.lookup.handle(m.pid).and_then(|h| h.exit_code());
                if let Some(c) = self.chains.remove(&k) {
                    let (stopped, ok) = (crate::brain::histview::is_interrupted(code), code == Some(0));
                    notices.push(if !stopped && (c.always || ok) {
                        crate::winui::start_plan(&c.plan);
                        Notice { title: "Commande enchaînée lancée".into(), text: c.plan.command.clone(), failed: false, force: true }
                    } else {
                        let why = if stopped { "La tâche a été interrompue : " } else { "La tâche a échoué : " };
                        Notice { title: "Enchaînement annulé".into(), text: format!("{why}{} n'a pas été lancée", c.plan.command), failed: true, force: true }
                    });
                }
                if let Some(n) = self.finish(&k, m, code, now, alone) {
                    if n.force {
                        notices.push(n);
                    } else {
                        self.pending.push(n);
                    }
                }
            }
        }
        // Ménage : mesures des processus disparus, dossiers de tâches terminées.
        self.lookup.retain(&entries);
        self.rates.retain(|pid, _| entries.iter().any(|e| e.pid == *pid));
        self.cwd.retain(|k, _| live_keys.contains(k));
        self.tracks.retain(|k, _| live_keys.contains(k));

        if !self.settings.show_quota {
            // Quotas non surveillés : aucune lecture, rien à montrer.
            if let Ok(mut o) = self.quotas.lock() {
                o.clear();
            }
            if let Ok(mut o) = self.phone_quotas.lock() {
                o.clear();
            }
        } else if self.quota_at.is_none_or(|at| now - at >= 30) && !self.quota_busy.swap(true, Ordering::AcqRel) {
            self.quota_at = Some(now);
            let (worker, out, busy, pq) = (self.quota.clone(), self.quotas.clone(), self.quota_busy.clone(), self.phone_quotas.clone());
            std::thread::spawn(move || {
                let (rows, phone) = worker.lock().map(|mut w| w.compute(now)).unwrap_or_default();
                if let Ok(mut o) = out.lock() {
                    *o = rows;
                }
                if let Ok(mut o) = pq.lock() {
                    *o = phone;
                }
                busy.store(false, Ordering::Release);
            });
        }
        let rows: Vec<JobRow> = jobs.into_iter().map(|(_, r)| r).collect();
        for a in &agent_state.finished {
            let failed = a.status == EndStatus::Failure;
            let title = format!("{} {}", if failed { "Échec :" } else { "Terminé :" }, a.task.title);
            self.finished.insert(0, FinishedRow { title: a.task.title.clone(), text: a.summary.clone().unwrap_or_default(), failed, ended_at: a.ended_at, project: a.task.project.clone(), secs: a.ended_at - a.task.started_at, code: None, interrupted: a.status == EndStatus::Cancelled });
            if self.settings.notify && a.status != EndStatus::Cancelled {
                notices.push(Notice { title, text: a.summary.clone().unwrap_or_else(|| format!("durée {}", clock(a.ended_at - a.task.started_at))), failed, force: false });
            }
        }
        for w in &agent_state.attention {
            if self.settings.notify_claude_waiting {
                notices.push(Notice { title: format!("{} attend votre réponse", w.agent), text: w.message.clone(), failed: false, force: false });
            }
        }
        self.finished.truncate(30);
        // Au plus une alerte de fin toutes les 30 s : plusieurs fins rapprochées sont résumées en une seule.
        if !self.pending.is_empty() && now - self.last_notify >= 30 {
            self.last_notify = now;
            let list = std::mem::take(&mut self.pending);
            if list.len() == 1 {
                notices.extend(list);
            } else {
                let failed = list.iter().filter(|n| n.failed).count();
                let title = format!("{} tâches terminées{}", list.len(), if failed > 0 { format!(", dont {failed} en échec") } else { String::new() });
                let names: Vec<String> = list.iter().take(3).map(|n| {
                    let t = n.title.split_once(" : ").map(|x| x.1).unwrap_or(&n.title);
                    if t.chars().count() > 30 { format!("{}…", t.chars().take(29).collect::<String>()) } else { t.to_string() }
                }).collect();
                notices.push(Notice { title, text: names.join(", ") + if list.len() > 3 { "…" } else { "" }, failed: failed > 0, force: false });
            }
        }
        // Réponses attendues : agents (MCP) et sessions de Claude (hook).
        for w in &agent_state.attention {
            self.waiting.insert(w.key.clone(), PhoneWait { agent: w.agent.clone(), project: w.project.clone(), text: w.message.clone(), since_ms: w.time * 1000 });
        }
        for k in &agent_state.answered {
            self.waiting.remove(k);
        }
        for a in self.hooks.take_attention() {
            let text = waiting_text(&a.kind, &a.message);
            if self.settings.notify_claude_waiting {
                notices.push(Notice { title: "Claude attend votre réponse".into(), text: text.clone(), failed: false, force: false });
            }
            let project = a.cwd.as_deref().and_then(|c| c.trim_end_matches(['\\', '/']).rsplit(['\\', '/']).next()).map(String::from);
            self.waiting.insert(format!("claude:{}", a.session_id), PhoneWait { agent: "Claude".into(), project, text, since_ms: (a.time * 1000.0) as i64 });
        }
        for sid in self.hooks.take_active_sessions() {
            self.waiting.remove(&format!("claude:{sid}"));
        }
        self.waiting.retain(|_, w| now * 1000 - w.since_ms < 20 * 60 * 1000);
        self.drive_phone(&rows, &notices, now);
        let linger = self.settings.finished_linger_seconds as i64;
        let recent: Vec<FinishedRow> = self.finished.iter().filter(|f| now - f.ended_at <= linger).take(5).cloned().collect();
        let mut waits: Vec<WaitRow> = self.waiting.values().map(|w| WaitRow { agent: w.agent.clone(), project: w.project.clone(), text: w.text.clone(), since: w.since_ms / 1000 }).collect();
        waits.sort_by_key(|w| w.since);
        let last_end = self.finished.first().map(|f| f.ended_at);
        View { finished: self.finished.clone(), recent, waits, last_end, notices, update_note: None, headline: headline(rows.len()), claude_warning: self.claude_warning(), jobs: rows, quotas: self.quotas.lock().map(|q| q.clone()).unwrap_or_default() }
    }

    /// Démarre, arrête ou alimente le lien avec l'appli Android selon les réglages (clé et identifiant créés au besoin).
    fn drive_phone(&mut self, rows: &[JobRow], notices: &[Notice], now: Ts) {
        let enabled = self.settings.phone_enabled;
        if !enabled || self.phone_key != self.settings.phone_key {
            self.phone = None;
            self.phone_key = None;
        }
        if enabled && self.phone.is_none() {
            let mut key = self.settings.phone_key.as_deref().and_then(crate::phone::key_from_base64);
            if key.is_none() || self.settings.phone_id.as_deref().is_none_or(str::is_empty) {
                let k = crate::phone::new_key();
                self.settings.phone_key = Some(crate::phone::key_to_base64(&k));
                self.settings.phone_id = Some(crate::phone::new_id());
                if let (true, Some(d)) = (self.alone, &self.settings_dir) {
                    self.settings.save(d);
                }
                key = Some(k);
            }
            let name = std::env::var("COMPUTERNAME").unwrap_or_else(|_| "PC".into());
            let port = u16::try_from(self.settings.phone_port).unwrap_or(crate::phone::DEFAULT_PORT);
            self.phone = Some(PhoneLink::start(key.unwrap(), port, self.settings.phone_id.as_deref().unwrap_or(""), &name));
            self.phone_key = self.settings.phone_key.clone();
            self.phone_at = 0.0;
        }
        let Some(link) = &self.phone else { return };
        // Notifications : seulement si l'utilisateur est ailleurs quand le réglage « absent seulement » est actif.
        let away = !self.settings.phone_only_away || crate::winproc::idle_seconds() >= 120;
        for n in notices {
            if away || n.force {
                link.send(&n.title, &n.text, n.failed);
            }
        }
        if !self.settings.phone_mirror {
            if self.phone_at >= 0.0 {
                self.phone_at = -1.0;
                link.set_state(&phone_state::build(&[], &[], &[], now * 1000).json);
            }
            return;
        }
        let now_f = now as f64;
        if self.phone_at >= 0.0 && now_f - self.phone_at < 2.0 {
            return;
        }
        self.phone_at = now_f;
        let tasks: Vec<PhoneTask> = rows
            .iter()
            .map(|r| PhoneTask { title: r.title.clone(), project: r.project.clone(), start_ms: r.started * 1000, pct: (r.progress >= 0.0).then(|| r.progress as f64 * 100.0), stuck: r.stuck, agent: r.agent || r.from_claude })
            .collect();
        let waiting: Vec<PhoneWait> = self.waiting.values().cloned().collect();
        let quotas = if self.settings.show_quota { self.phone_quotas.lock().map(|q| q.clone()).unwrap_or_default() } else { Vec::new() };
        let p = phone_state::build(&tasks, &waiting, &quotas, now * 1000);
        if self.phone_last.as_deref() != Some(p.key.as_str()) {
            self.phone_last = Some(p.key.clone());
            link.set_state(&p.json);
        }
    }

    /// Les téléphones connectés (noms), pour la fenêtre d'association.
    pub fn phones(&self) -> (Vec<String>, Option<String>) {
        match &self.phone {
            Some(l) => (l.connected(), l.error.clone()),
            None => (Vec::new(), None),
        }
    }

    /// Lien du QR code d'association : active le lien avec le téléphone et crée la clé au besoin.
    pub fn pair_link(&mut self) -> Option<String> {
        let mut changed = false;
        if !self.settings.phone_enabled {
            self.settings.phone_enabled = true;
            changed = true;
        }
        let mut key = self.settings.phone_key.as_deref().and_then(crate::phone::key_from_base64);
        if key.is_none() || self.settings.phone_id.as_deref().is_none_or(str::is_empty) {
            let k = crate::phone::new_key();
            self.settings.phone_key = Some(crate::phone::key_to_base64(&k));
            self.settings.phone_id = Some(crate::phone::new_id());
            key = Some(k);
            changed = true;
        }
        if let (true, true, Some(d)) = (changed, self.alone, &self.settings_dir) {
            self.settings.save(d);
        }
        let id = self.settings.phone_id.clone()?;
        let hosts: Vec<String> = crate::phone::local_addresses().iter().map(|a| a.to_string()).collect();
        let name = std::env::var("COMPUTERNAME").unwrap_or_else(|_| "PC".into());
        let port = u16::try_from(self.settings.phone_port).unwrap_or(crate::phone::DEFAULT_PORT);
        Some(crate::phone::pair_link(&id, &name, port, &hosts, &key?))
    }

    /// Nouvelle clé : tous les téléphones doivent scanner à nouveau.
    pub fn unpair_all(&mut self) {
        self.settings.phone_key = None;
        if let (true, Some(d)) = (self.alone, &self.settings_dir) {
            self.settings.save(d);
        }
        self.phone = None;
        self.phone_key = None;
    }

    /// Commandes de Claude devenues orphelines (tâche de fond dont le shell a déjà quitté) : le hook a dit
    /// quelle commande partait, on retrouve le processus par son nom et son heure de départ.
    fn adopt_orphans(&mut self, tree: &Tree, now: Ts, t: f64, live_keys: &mut HashSet<String>, jobs: &mut Vec<(Ts, JobRow)>) {
        let now_f = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs_f64()).unwrap_or(now as f64);
        let mut pending: Vec<_> = self.hooks.unassigned().iter().filter(|e| now_f - e.time > 2.0).cloned().collect();
        if !pending.is_empty() {
            let entries = tree.entries.clone();
            for e in &entries {
                let parent = tree.get(e.ppid);
                if self.adopted.contains_key(&e.pid)
                    || !scan::can_adopt(parent.is_some(), parent.is_some_and(|p| shells::is_shell(&p.name)))
                    || shells::is_shell(&e.name)
                    || shells::is_ignored_child(&e.name)
                    || e.pid == self.self_pid
                {
                    continue;
                }
                let Some(info) = self.lookup.info(e) else { continue };
                let key = scan::job_key(e.pid, info.creation);
                if live_keys.contains(&key) {
                    continue;
                }
                if parent.is_some() {
                    let parent_of = |pid: u32| tree.get(pid).and_then(|x| tree.get(x.ppid).map(|p| p.pid));
                    let tracked = |pid: u32| live_keys.iter().any(|k| k.starts_with(&format!("{pid}:")));
                    if scan::under_tracked_job(e.pid, &parent_of, &tracked) {
                        continue;
                    }
                }
                let created = info.creation as f64 / 1e7 - 11_644_473_600.0;
                let exe = shells::file_stem(&e.name).to_string();
                let found = pending.iter().position(|h| {
                    let d = created - h.time;
                    (-1.0..=8.0).contains(&d) && hook_inbox::command_words(&h.command).iter().any(|w| w.eq_ignore_ascii_case(&exe))
                });
                if let Some(i) = found {
                    let ev = pending.remove(i);
                    self.hooks.assign(&format!("{}:{}", e.pid, info.creation), &ev, now_f);
                    self.adopted.insert(e.pid, (info.creation, ()));
                }
            }
        }
        let adopted: Vec<(u32, i64)> = self.adopted.iter().map(|(p, (c, _))| (*p, *c)).collect();
        for (pid, creation) in adopted {
            let Some(e) = tree.get(pid).cloned() else { self.adopted.remove(&pid); continue };
            match self.lookup.info(&e) {
                Some(info) if info.creation == creation => {
                    let key = scan::job_key(pid, creation);
                    if live_keys.contains(&key) {
                        continue;
                    }
                    live_keys.insert(key);
                    let host = Host { entry: e.clone(), info: info.clone(), kind: HostKind::Claude };
                    let row = self.job_row(&host, &e, &info, tree, now, t, false);
                    jobs.push(row);
                }
                _ => {
                    self.adopted.remove(&pid);
                }
            }
        }
    }

    /// Une tâche vient de se terminer : mémoire, durées, historique (si on est seul) et alerte éventuelle.
    fn finish(&mut self, key: &str, m: RunMeta, code: Option<u32>, now: Ts, alone: bool) -> Option<Notice> {
        use crate::brain::model::{Job, JobState};
        let mut job = Job::new(key, &m.title, m.started);
        job.ended_at = Some(now);
        job.exit_code = code;
        job.cwd = m.cwd.clone();
        job.history_key = m.history_key.clone();
        job.state = match code {
            Some(0) => JobState::Succeeded,
            Some(_) => JobState::Failed,
            None => JobState::Unknown,
        };
        let secs = (now - m.started).max(0);
        let text = match code {
            Some(0) => format!("réussi · durée {}", clock(secs)),
            Some(c) => format!("code {c} · durée {}", clock(secs)),
            None => format!("durée {}", clock(secs)),
        };
        let failed = job.is_real_failure();
        let project = job.project_name();
        self.finished.insert(0, FinishedRow { title: m.title.clone(), text: text.clone(), failed, ended_at: now, project, secs, code, interrupted: job.is_interrupted() });
        if alone {
            if let (Some(k), JobState::Succeeded, false) = (&m.history_key, job.state, m.server) {
                self.history.record(k, secs as f64);
            }
            self.save_history(&job, &m, secs);
        }
        if self.watched.remove(key) {
            let head = if job.is_interrupted() { "Interrompu :" } else if failed { "Échec :" } else { "Terminé :" };
            return Some(Notice { title: format!("{head} {}", m.title), text, failed, force: true });
        }
        let s = &self.settings;
        let rules = s.rules();
        let long = secs as f64 >= s.notify_min_seconds as f64;
        let wanted = s.notify
            && job.state != JobState::Unknown
            && !job.is_interrupted()
            && notify::decide(&rules, &job, s.notify_failures_always).unwrap_or(long || (s.notify_failures_always && failed));
        wanted.then(|| Notice { title: format!("{} {}", if failed { "Échec :" } else { "Terminé :" }, m.title), text, failed, force: false })
    }

    fn save_history(&self, job: &crate::brain::model::Job, m: &RunMeta, secs: i64) {
        use chrono::{Local, TimeZone};
        let Some(dir) = self.settings_dir.as_deref() else { return };
        let iso = |t: Ts| Local.timestamp_opt(t, 0).single().map(|d| d.format("%Y-%m-%dT%H:%M:%S%:z").to_string()).unwrap_or_default();
        let state = match job.state {
            crate::brain::model::JobState::Running => 0,
            crate::brain::model::JobState::Succeeded => 1,
            crate::brain::model::JobState::Failed => 2,
            crate::brain::model::JobState::Unknown => 3,
        };
        let entry = serde_json::json!({
            "Key": job.key, "Pid": m.pid, "Title": m.title, "CommandLine": m.cmdline, "ExeName": m.exe, "ShellName": m.shell,
            "StartedAt": iso(m.started), "EndedAt": iso(m.started + secs), "ExitCode": job.exit_code, "State": state,
            "CpuPercent": 0.0, "MemoryBytes": 0, "IoBytesPerSec": 0.0, "PeakMemoryBytes": 0, "AvgCpuPercent": 0.0, "IoTotalBytes": 0,
            "ProcessCount": 1, "Progress": null, "IsBuiltin": false, "FromClaude": m.shell.starts_with("Claude"), "FromAgent": false,
            "HistoryKey": m.history_key, "Cwd": m.cwd, "HasDescription": false,
        });
        let mut list = crate::brain::history::load(dir, self.settings.history_days.max(1), Local::now());
        list.insert(0, entry);
        crate::brain::history::save(dir, &list);
    }

    fn job_row(&mut self, host: &Host, e: &scan::ProcEntry, info: &scan::ProcInfo, tree: &Tree, now: Ts, t: f64, builtin: bool) -> (Ts, JobRow) {
        let members = scan::job_tree(e, info, tree, &mut self.lookup);
        let (mut cpu, mut mem) = (0.0, 0u64);
        for m in &members {
            if let Some(h) = self.lookup.handle(m.pid) {
                let s = h.sample();
                let r = self.rates.entry(m.pid).or_default();
                r.update(s.cpu_100ns, s.io_bytes, t, self.cpus);
                cpu += r.cpu_percent;
                mem += s.memory;
            }
        }
        let key = scan::job_key(e.pid, info.creation);
        let cwd = self
            .cwd
            .entry(key)
            .or_insert_with(|| self.lookup.handle(e.pid).and_then(|h| h.current_directory()).or_else(|| self.lookup.handle(host.entry.pid).and_then(|h| h.current_directory())))
            .clone();

        let cmdline = if info.cmdline.trim().is_empty() { e.name.clone() } else { info.cmdline.clone() };
        let mut title = if builtin { format!("Commande {} de Claude", shells::pretty(&e.name)) } else { shells::title(&e.name, &cmdline) };
        let mut label_command = title.clone();
        let mut described = false;
        let mut cwd = cwd;
        let mut shell_name = if host.kind == HostKind::Claude { "Claude".to_string() } else { shells::pretty(&host.entry.name) };
        let started = unix_from_filetime(info.creation);
        let started_f = info.creation as f64 / 1e7 - 11_644_473_600.0;
        let elapsed = (now - started).max(0);
        let key = scan::job_key(e.pid, info.creation);
        let meta_key = key.clone();
        let meta_key2 = key.clone();
        let mut described_cmd = String::new();

        // Ce que la commande affiche : l'écran de sa console, ou pour Claude le fichier de sortie de sa tâche.
        let tail = if host.kind == HostKind::Claude {
            let now_f = now as f64;
            let taken: HashSet<PathBuf> = self.tracks.values().filter_map(|t| t.output.clone()).collect();
            let track = self.tracks.entry(key.clone()).or_default();
            if track.output.is_none() && track.search_ticks < 10 {
                track.search_ticks += 1;
                track.output = claude_tasks::find_output(&self.out_files, started_f, &taken);
                if track.output.is_some() {
                    self.compat.note_job_output(true);
                } else if track.search_ticks == 10 {
                    self.compat.note_job_output(false);
                }
            }
            // La description que Claude a donnée à sa commande (si le hook est installé).
            let host_key = format!("{}:{}", host.entry.pid, host.info.creation);
            if let Some(ev) = self.hooks.match_event(&host_key, started_f, if builtin { None } else { Some(&e.name) }, now_f) {
                described = ev.description.is_some();
                title = clip(ev.description.as_deref().unwrap_or_else(|| ev.command.lines().next().unwrap_or("").trim()));
                label_command = ev.command.clone();
                described_cmd = ev.command.lines().next().unwrap_or("").trim().to_string();
                if ev.cwd.is_some() {
                    cwd = ev.cwd.clone();
                }
                if let Some(p) = ev.project() {
                    shell_name = format!("Claude · {p}");
                }
            }
            self.tracks.get(&key).and_then(|t| t.output.as_deref()).and_then(claude_tasks::read_tail)
        } else {
            winproc::read_console(e.pid, 30, 6).or_else(|| winproc::read_console(host.entry.pid, 30, 6))
        };
        let lines: Vec<&str> = tail.as_ref().map(|t| t.lines.iter().map(|l| l.as_str()).collect()).unwrap_or_default();
        let lab = labeler::label(Some(&label_command), cwd.as_deref(), tail.as_ref().map(|_| lines.as_slice()));
        let io: f64 = members.iter().map(|m| self.rates.get(&m.pid).map(|r| r.io_per_sec).unwrap_or(0.0)).sum();
        let track = self.tracks.entry(key).or_default();
        {
            let tail_text = tail.as_ref().map(|t| t.lines.join("\n"));
            let changed = tail_text.is_some() && track.last_tail != tail_text;
            if tail_text.is_some() {
                track.last_tail = tail_text;
            }
            track.idle_since = crate::brain::stuck::track(track.idle_since, crate::brain::stuck::is_quiet(cpu, io), changed, now, track.last_tick);
            track.last_tick = Some(now);
        }
        if track.server_url.is_none() {
            track.server_url = lab.server_url.clone(); // l'adresse n'est affichée qu'au démarrage : on la garde
        }
        if lab.label.is_some() {
            track.label = lab.label.clone();
        }
        let shown = if described { title.clone() } else { track.label.clone().unwrap_or_else(|| title.clone()) };

        let mut p = tail.as_ref().map(|t| progress::parse_for(t, lab.tool.as_deref()));
        // Un « 45 % » isolé n'est cru qu'après l'avoir vu changer une fois.
        if let Some(pi) = p.as_mut() {
            if let (Some(v), false, false) = (pi.percent, pi.strong, track.weak_confirmed) {
                if track.weak_seen.is_some_and(|seen| (seen - v).abs() > 0.01) {
                    track.weak_confirmed = true;
                } else {
                    track.weak_seen = Some(v);
                    pi.percent = None;
                }
            }
        }
        let mut percent = p.as_ref().and_then(|x| x.percent);
        let mut eta = p.as_ref().and_then(|x| x.eta.clone());
        let speed = p.as_ref().and_then(|x| x.speed.clone());
        let mut estimated = false;

        // Durée habituelle : avancement estimé, sauf pour un serveur (il tourne jusqu'à l'arrêt).
        if percent.is_none() && track.server_url.is_none() {
            if let Some(typ) = duration::key_for(Some(&title)).and_then(|k| self.history.typical(&k)) {
                let pct = elapsed as f64 / typ * 100.0;
                estimated = true;
                if pct <= 97.0 {
                    percent = Some(pct);
                    eta = eta.or_else(|| Some(format!("≈ {}", clock((typ - elapsed as f64) as i64))));
                } else {
                    eta = Some("plus long que d'habitude".into());
                }
            }
        }

        let shell = shell_name.clone();
        let progress = percent.map(|v| (v / 100.0).clamp(0.0, 1.0) as f32).unwrap_or(-1.0);
        let server = track.server_url.is_some();
        let server_url = track.server_url.clone();
        let idle_since = track.idle_since;
        let minutes = self.settings.stuck_minutes as i64;
        let stuck = minutes > 0 && !server && idle_since.is_some_and(|t| now - t >= minutes * 60);
        self.meta.insert(
            meta_key,
            RunMeta { title: shown.clone(), history_key: duration::key_for(Some(&title)), cwd: cwd.clone(), started, pid: e.pid, exe: e.name.clone(), cmdline: cmdline.clone(), shell, server },
        );
        let project = cwd.as_deref().map(|c| c.trim_end_matches(['\\', '/'])).and_then(|c| c.rsplit(['\\', '/']).next()).filter(|x| !x.is_empty()).map(String::from);
        let command = cmdline.lines().next().unwrap_or("").trim().to_string();
        (
            started,
            JobRow {
                key: meta_key2,
                pid: e.pid,
                title: shown,
                time: clock(elapsed),
                progress,
                estimated,
                speed,
                eta,
                server_url,
                command: if described_cmd.is_empty() { command } else { described_cmd },
                builtin,
                project,
                cwd,
                shell: shell_name,
                started,
                idle_since,
                stuck,
                cpu,
                mem,
                io,
                agent: false,
                from_claude: host.kind == HostKind::Claude,
            },
        )
    }
}

impl Default for Live {
    fn default() -> Self {
        Self::new()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::brain::quota::{QuotaKind, QuotaWindow};

    #[test]
    fn durations_are_shown_like_a_clock() {
        assert_eq!(clock(94), "1:34");
        assert_eq!(clock(3 * 3600 + 5 * 60 + 9), "3:05:09");
        assert_eq!(clock(-4), "0:00");
    }

    #[test]
    fn remaining_time_reads_naturally() {
        assert_eq!(remaining(30), "1 min");
        assert_eq!(remaining(42 * 60), "42 min");
        assert_eq!(remaining(119 * 60), "1 h 59");
        assert_eq!(remaining(3 * 86400), "3 j");
    }

    #[test]
    fn headline_counts_tasks() {
        assert_eq!(headline(0), "Rien en cours");
        assert_eq!(headline(1), "1 en cours");
        assert_eq!(headline(3), "3 en cours");
    }

    #[test]
    fn filetime_converts_to_unix_seconds() {
        // 1970-01-01 en FILETIME
        assert_eq!(unix_from_filetime(116_444_736_000_000_000), 0);
    }

    #[test]
    fn a_quota_window_becomes_a_panel_row() {
        let mut report = quota::compute(&[], &[], 1000, Some("Pro"));
        report.provider = "Claude".into();
        let mut w = QuotaWindow::new(QuotaKind::FiveHour, Some(23.4), Some(1000 + 119 * 60));
        w.estimated = true;
        let row = quota_row("Claude, 5 heures", &report, &w, 1000).unwrap();
        assert_eq!(row.pct, "≈ 23 %");
        assert!((row.value - 0.234).abs() < 1e-6);
        assert_eq!(row.detail, "Se renouvelle dans 1 h 59");
        assert!(quota_row("x", &report, &QuotaWindow::new(QuotaKind::SevenDay, None, None), 1000).is_none());
    }
}

fn now_unix_f() -> f64 {
    std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs_f64()).unwrap_or(0.0)
}
