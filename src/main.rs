#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use std::cell::Cell;
use std::rc::Rc;
use std::time::{Duration, Instant};

use slint::winit_030::{winit, EventResult, WinitWindowAccessor};
use slint::Model;
use slint::{ComponentHandle, ModelRc, PhysicalPosition, VecModel};
use std::collections::HashSet;
use bgwatch_rs::brain::histview::{self, Filter, HJob, Kind as HKind, Source};
use bgwatch_rs::live::{JobRow, Live, View};
use std::cell::RefCell;
use bgwatch_rs::brain::settings_ui;
use bgwatch_rs::updater;
use tray_icon::{Icon, MouseButton, MouseButtonState, Rect, TrayIconBuilder, TrayIconEvent};
use winit::platform::windows::WindowExtWindows;

slint::include_modules!();

/// « 1 min 34 s », « 41 s », « 2 h 05 min » : depuis quand une tâche tourne.
fn since(secs: i64) -> String {
    histview::duration(secs)
}

fn now_ts() -> i64 {
    std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs() as i64).unwrap_or(0)
}

/// L'état du panneau qui ne se lit pas sur le PC : ce qui est déplié, filtré, le menu ouvert, la dernière vue.
#[derive(Default)]
struct Ui {
    expanded: bool,
    flipped: HashSet<String>,
    filter: Filter,
    notif_open: bool,
    menu_key: String,
    view: View,
    hist: Vec<HJob>,
    hist_at: i64,
    hist_len: usize,
    hist_open: HashSet<String>,
    period: i32,
}

thread_local! {
    static ROWS: Rc<VecModel<Row>> = Rc::new(VecModel::default());
    static HROWS: Rc<VecModel<HistRow>> = Rc::new(VecModel::default());
    static UI: RefCell<Ui> = RefCell::new(Ui::default());
    static MANUAL_CHECK: Cell<bool> = const { Cell::new(false) };
    static TRAY_CHECK: Cell<bool> = const { Cell::new(false) };
    static CHAIN: RefCell<Option<ChainWindow>> = const { RefCell::new(None) };
    static CHAIN_KEY: RefCell<String> = const { RefCell::new(String::new()) };
    static TRAY_PICK: Cell<Option<i32>> = const { Cell::new(None) };
    static QKEY: RefCell<String> = RefCell::new(String::new());
}

/// Met à jour une liste ligne par ligne : seules les lignes qui ont changé sont redessinées.
fn sync<T: Clone + PartialEq + 'static>(m: &VecModel<T>, new: Vec<T>) {
    if m.row_count() != new.len() {
        m.set_vec(new);
        return;
    }
    for (i, x) in new.into_iter().enumerate() {
        if m.row_data(i).as_ref() != Some(&x) {
            m.set_row_data(i, x);
        }
    }
}

fn set_if<T: PartialEq>(cur: T, new: T, set: impl FnOnce(T)) {
    if cur != new {
        set(new);
    }
}

fn plural(n: usize, one: &str, many: &str) -> String {
    if n == 1 { format!("1 {one}") } else { format!("{n} {many}") }
}

/// Carte d'une tâche en cours, comme dans BgWatch 2.29.
fn card(j: &JobRow, now: i64, watched: bool, chained: bool, details: bool) -> Row {
    let dur = since(now - j.started);
    let right = if j.progress >= 0.0 { format!("{}{:.0} %", if j.estimated { "≈ " } else { "" }, j.progress * 100.0) } else { j.time.clone() };
    let (detail, state) = if j.stuck {
        let quiet = j.idle_since.map_or(0, |t| now - t);
        (format!("Depuis {dur} · aucune activité depuis {} : peut-être bloquée", since(quiet)), 1)
    } else {
        let tail = if let Some(u) = &j.server_url {
            format!("actif sur {u}")
        } else if let Some(sp) = &j.speed {
            match &j.eta {
                Some(e) if e.starts_with("plus") => format!("{sp} · {e}"),
                Some(e) => format!("{sp} · reste {e}"),
                None => sp.clone(),
            }
        } else if let Some(e) = &j.eta {
            if e.starts_with("plus") { e.clone() } else { format!("reste {e}") }
        } else if j.builtin {
            "commande interne du shell".to_string()
        } else {
            j.command.lines().next().unwrap_or("").trim().to_string()
        };
        (if tail.is_empty() { format!("Depuis {dur}") } else { format!("Depuis {dur} · {tail}") }, 0)
    };
    let tech = if details {
        let mut p = vec![format!("CPU {:.0} %", j.cpu), format!("RAM {}", bgwatch_rs::live::megabytes(j.mem)), format!("E/S {}/s", bgwatch_rs::live::megabytes(j.io.max(0.0) as u64))];
        if !j.shell.is_empty() {
            p.push(j.shell.clone());
        }
        p.join(" · ")
    } else {
        String::new()
    };
    Row {
        kind: 1,
        key: j.key.as_str().into(),
        title: j.title.as_str().into(),
        right: right.into(),
        right_accent: j.progress >= 0.0,
        note: if j.from_claude && !j.agent { "Lancé par Claude" } else { "" }.into(),
        progress: j.progress.max(0.0),
        bar: j.server_url.is_none() || j.progress >= 0.0,
        indet: j.progress < 0.0,
        stuck: j.stuck,
        detail: detail.into(),
        detail_state: state,
        tech: tech.into(),
        watched,
        chained,
        ..Default::default()
    }
}

fn header(title: &str, right: String, fails: usize, stuck: usize) -> Row {
    Row {
        kind: 0,
        title: title.into(),
        right: right.into(),
        a: if fails > 0 { plural(fails, "échec", "échecs") } else { String::new() }.into(),
        b: if stuck > 0 { plural(stuck, "bloquée ?", "bloquées ?") } else { String::new() }.into(),
        ..Default::default()
    }
}

/// Les lignes de l'onglet Tâches : groupes par projet ou liste, puis « Vient de se terminer ».
fn task_rows(live: &Live, ui: &Ui, now: i64) -> (Vec<Row>, usize) {
    let s = live.settings();
    let jobs = &ui.view.jobs;
    let n = jobs.len();
    let mut rows: Vec<Row> = Vec::new();
    let mut shown = n;
    let mk = |j: &JobRow| card(j, now, live.is_watched(&j.key), live.chained(&j.key).is_some(), s.card_details);
    if n > 0 {
        let mut groups: Vec<(String, Vec<&JobRow>)> = Vec::new();
        for j in jobs {
            let name = j.project.clone().unwrap_or_default();
            match groups.iter_mut().find(|(k, _)| k.eq_ignore_ascii_case(&name)) {
                Some((_, v)) => v.push(j),
                None => groups.push((name, vec![j])),
            }
        }
        groups.sort_by_key(|(k, _)| k.is_empty());
        let worthwhile = groups.iter().any(|(k, _)| !k.is_empty()) || groups.len() >= 2;
        if s.group_by_project && worthwhile {
            for (name, js) in &groups {
                let fails = ui.view.recent.iter().filter(|f| f.failed && !f.interrupted && f.project.as_deref().is_some_and(|p| p.eq_ignore_ascii_case(name)) && !name.is_empty()).count();
                let stuck = js.iter().filter(|j| j.stuck).count();
                rows.push(header(if name.is_empty() { "Sans projet" } else { name }, js.len().to_string(), fails, stuck));
                rows.extend(js.iter().map(|j| mk(j)));
            }
        } else {
            let mut sorted: Vec<&JobRow> = jobs.iter().collect();
            sorted.sort_by_key(|j| j.started);
            let limit = if ui.expanded { n } else { 5 };
            rows.push(header("En cours, les plus anciennes d'abord", n.to_string(), 0, 0));
            rows.extend(sorted.iter().take(limit).map(|j| mk(j)));
            shown = n.min(limit);
            if n > 5 {
                let title = if ui.expanded { "Réduire la liste".to_string() } else if n - 5 == 1 { "Voir la 1 autre".to_string() } else { format!("Voir les {} autres", n - 5) };
                rows.push(Row { kind: 2, key: "more".into(), title: title.into(), open: ui.expanded, ..Default::default() });
            }
        }
    }
    if !ui.view.recent.is_empty() {
        rows.push(Row { kind: 3, title: "Vient de se terminer".into(), ..Default::default() });
        for f in &ui.view.recent {
            let real = f.failed && !f.interrupted;
            rows.push(Row {
                kind: 4,
                key: format!("done:{}:{}", f.title, f.ended_at).into(),
                title: f.title.as_str().into(),
                right: bgwatch_rs::live::clock(f.secs).into(),
                detail: format!("{}, {}", histview::exit_text(f.code), histview::ago(now - f.ended_at)).into(),
                state: if f.code == Some(0) { 0 } else if real { 1 } else { 2 },
                ..Default::default()
            });
        }
    }
    (rows, shown)
}

/// « Claude, 5 heures » → carte « Claude », ligne « Session de 5 h ».
fn quota_groups(rows: &[bgwatch_rs::live::QuotaRow]) -> Vec<QuotaGroup> {
    let mut groups: Vec<(String, Vec<QuotaItem>)> = Vec::new();
    for q in rows {
        let (who, window) = q.name.split_once(", ").unwrap_or((q.name.as_str(), ""));
        let label = match window {
            "5 heures" => "Session de 5 h",
            "semaine" => "Semaine",
            "mois" => "Mois",
            other => other,
        };
        let level = if q.value >= 0.95 { 2 } else if q.value >= 0.8 { 1 } else { 0 };
        let item = QuotaItem { name: label.into(), pct: q.pct.as_str().into(), value: q.value, detail: q.detail.as_str().into(), level };
        match groups.last_mut() {
            Some((g, v)) if g == who => v.push(item),
            _ => groups.push((who.to_string(), vec![item])),
        }
    }
    groups.into_iter().map(|(name, rows)| QuotaGroup { name: name.into(), rows: ModelRc::new(VecModel::from(rows)) }).collect()
}

/// Titre et sous-titre : mêmes règles que l'en-tête de BgWatch 2.29.
fn head_texts(tab: i32, ui: &Ui, shown: usize, now: i64) -> (String, String, bool) {
    let n = ui.view.jobs.len();
    let title = match tab {
        1 => "Quotas IA".to_string(),
        2 => "Historique".to_string(),
        _ => match n {
            0 => "Rien ne tourne".into(),
            1 => "1 tâche en cours".into(),
            n => format!("{n} tâches en cours"),
        },
    };
    let stuck = ui.view.jobs.iter().filter(|j| j.stuck).count();
    let near = ui.view.quotas.iter().filter(|q| q.value >= 0.8).count();
    let waits = ui.view.waits.len();
    let (sub, warn) = if tab == 1 {
        ("Ce qu'il te reste".to_string(), false)
    } else if tab == 2 {
        ("Ce qui a tourné".to_string(), false)
    } else if waits > 0 {
        (if waits == 1 { "1 réponse attendue".to_string() } else { format!("{waits} réponses attendues") }, false)
    } else if stuck > 0 {
        (if stuck == 1 { "1 tâche bloquée ?".to_string() } else { format!("{stuck} tâches bloquées ?") }, true)
    } else if shown < n {
        (format!("{shown} affichées sur {n}"), false)
    } else if near > 0 {
        (if near == 1 { "1 quota presque atteint".to_string() } else { format!("{near} quotas presque atteints") }, false)
    } else if n == 0 && ui.view.last_end.is_some() {
        (format!("Dernière fin {}", histview::ago(now - ui.view.last_end.unwrap_or(now))), false)
    } else {
        ("Tout se passe bien".to_string(), false)
    };
    (title, sub, warn)
}

fn hist_state(j: &HJob) -> i32 {
    if j.code == Some(0) { 0 } else if j.failed { 1 } else { 2 }
}

fn cap(s: &str) -> String {
    let mut c = s.chars();
    c.next().map(|f| f.to_uppercase().collect::<String>() + c.as_str()).unwrap_or_default()
}

/// Les tâches de la période choisie : aujourd'hui, 7 jours ou 30 jours.
fn period_jobs(ui: &Ui, today: chrono::NaiveDate) -> Vec<HJob> {
    use chrono::TimeZone;
    let back = match ui.period {
        1 => 6,
        2 => 29,
        _ => 0,
    };
    let from = today - chrono::Duration::days(back);
    let start = chrono::Local.from_local_datetime(&from.and_hms_opt(0, 0, 0).unwrap_or_default()).earliest().map(|d| d.timestamp()).unwrap_or(0);
    ui.hist.iter().filter(|j| j.ended >= start).cloned().collect()
}

/// Résumé de la période : nombre de tâches, échecs, temps de travail.
fn hist_stats(ui: &Ui) -> (String, String, String) {
    let jobs = period_jobs(ui, chrono::Local::now().date_naive());
    let fails = jobs.iter().filter(|j| j.failed).count();
    let secs: i64 = jobs.iter().map(|j| j.secs()).sum();
    (jobs.len().to_string(), fails.to_string(), if secs < 60 { format!("{secs} s") } else { histview::duration(secs / 60 * 60).replace(" 00 s", "") })
}

/// La carte qui s'ouvre sous une ligne : dossier, heures, source, commande et boutons possibles.
fn detail_row(j: &HJob) -> HistRow {
    use chrono::TimeZone;
    let hm = |t: i64| chrono::Local.timestamp_opt(t, 0).single().map(|d| d.format("%H:%M").to_string()).unwrap_or_default();
    let home = std::env::var("USERPROFILE").unwrap_or_default();
    let hide = |t: &str| {
        let r = bgwatch_rs::brain::secrets::redact(t);
        if home.is_empty() { r } else { r.replace(&home, "~") }
    };
    let mut info = String::new();
    if let Some(c) = &j.cwd {
        info.push_str(&format!("Dossier : {}\n", hide(c)));
    }
    info.push_str(&format!("Lancé à {}, fini à {}\n", hm(j.started), hm(j.ended)));
    let who = if j.from_claude { "lancé par Claude" } else { "lancé dans le terminal" };
    info.push_str(&format!("Shell : {}, {}", if j.shell.is_empty() { "inconnu" } else { j.shell.as_str() }, who));
    HistRow {
        kind: 4,
        key: format!("h:{}", j.key).into(),
        title: hide(&j.command).into(),
        sub: info.into(),
        state: hist_state(j),
        a: if rerun_plan(j).is_some() { "1" } else { "" }.into(),
        b: if j.cwd.as_deref().is_some_and(|d| std::path::Path::new(d).is_dir()) { "1" } else { "" }.into(),
        when: if j.failed { "1" } else { "" }.into(),
        ..Default::default()
    }
}

fn hist_rows(ui: &Ui) -> (Vec<HistRow>, String) {
    use chrono::TimeZone;
    let today = chrono::Local::now().date_naive();
    let in_period = period_jobs(ui, today);
    let list = histview::build(&in_period, &ui.filter, &ui.flipped, today);
    let mut out = Vec::new();
    for e in &list {
        out.push(match e.kind {
            HKind::Day => HistRow { kind: 0, key: e.key.as_str().into(), title: e.label.as_str().into(), sub: plural(e.count, "tâche", "tâches").into(), open: true, ..Default::default() },
            HKind::Project => HistRow {
                kind: 1,
                key: e.key.as_str().into(),
                title: if e.label.is_empty() { "Sans projet".into() } else { e.label.as_str().into() },
                sub: if e.failed > 0 { format!("{} · {}", e.count, plural(e.failed, "échec", "échecs")) } else { e.count.to_string() }.into(),
                a: if e.failed > 0 { "1" } else { "" }.into(),
                open: e.open,
                ..Default::default()
            },
            HKind::Row | HKind::Merged => {
                let Some(j) = &e.job else { continue };
                let one = format!("{}  ·  {}", cap(&histview::exit_text(j.code)), histview::duration(j.secs()));
                let merged = e.kind == HKind::Merged;
                let sub = if merged {
                    let fails = if e.failed > 0 { format!("  ·  {}", plural(e.failed, "échec", "échecs")) } else { String::new() };
                    format!("×{}{}  ·  dernier : {}", e.count, fails, one)
                } else {
                    one
                };
                let _ = chrono::Local.timestamp_opt(j.ended, 0);
                let opened = !merged && ui.hist_open.contains(&format!("h:{}", j.key));
                let row = HistRow {
                    kind: if merged { 3 } else { 2 },
                    key: if merged { e.key.as_str().into() } else { format!("h:{}", j.key).into() },
                    title: e.label.as_str().into(),
                    sub: sub.into(),
                    when: histview::when_text(j.ended, today).into(),
                    state: hist_state(j),
                    open: opened,
                    child: e.child,
                    ..Default::default()
                };
                out.push(row);
                if opened {
                    out.push(detail_row(j));
                }
                continue;
            }
        });
    }
    let empty = if !out.is_empty() {
        String::new()
    } else if ui.filter.narrowing() {
        "Aucun résultat".to_string()
    } else if ui.filter.failed_only {
        "Aucun échec dans l'historique".to_string()
    } else {
        match ui.period {
            0 => "Rien de terminé aujourd'hui. Les tâches terminées apparaissent ici, avec leur durée.",
            1 => "Rien de terminé ces 7 derniers jours.",
            _ => "Rien de terminé ces 30 derniers jours.",
        }
        .to_string()
    };
    (out, empty)
}

/// Tout ce que le panneau montre, calculé depuis la dernière vue : aucun accès au PC ici.
fn render(panel: &Panel, live: &Live) {
    let now = now_ts();
    UI.with(|u| {
        let ui = u.borrow();
        let quotas_on = live.settings().show_quota;
        set_if(panel.get_quotas_on(), quotas_on, |v| panel.set_quotas_on(v));
        if !quotas_on && panel.get_tab() == 1 {
            panel.set_tab(0);
        }
        let tab = panel.get_tab();
        let n = ui.view.jobs.len();
        let (rows, shown) = task_rows(live, &ui, now);
        ROWS.with(|m| {
            if panel.get_rows().row_count() == 0 && m.row_count() == 0 {
                panel.set_rows(ModelRc::from(m.clone()));
            }
            sync(m, rows);
        });
        let (title, sub, warn) = head_texts(tab, &ui, shown, now);
        set_if(panel.get_headline().to_string(), title, |v| panel.set_headline(v.into()));
        set_if(panel.get_subline().to_string(), sub, |v| panel.set_subline(v.into()));
        set_if(panel.get_subline_warn(), warn && tab == 0, |v| panel.set_subline_warn(v));

        // Anneau : part des tâches du jour déjà terminées.
        let today = chrono::Local::now().date_naive();
        let done = ui.hist.iter().filter(|j| {
            use chrono::TimeZone;
            chrono::Local.timestamp_opt(j.ended, 0).single().is_some_and(|d| d.date_naive() == today)
        }).count();
        let ring = if done + n == 0 { 0.0 } else { done as f32 / (done + n) as f32 };
        set_if(panel.get_ring(), ring, |v| panel.set_ring(v));

        let waits: Vec<WaitItem> = ui.view.waits.iter().map(|w| {
            let line = match &w.project { Some(p) => format!("{p} : {}", w.text), None => w.text.clone() };
            WaitItem { title: format!("{} attend votre réponse", w.agent).into(), line: line.into(), since: histview::ago(now - w.since).into() }
        }).collect();
        panel.set_waits(ModelRc::new(VecModel::from(waits)));
        let (cw, cu) = ui.view.claude_warning.clone().unwrap_or_default();
        set_if(panel.get_claude_warn().to_string(), cw.clone(), |v| panel.set_claude_warn(v.into()));
        panel.set_claude_url(cu.into());

        let footer = match tab {
            0 => if n > 0 { "Rien d'autre ne tourne." } else { "Rien ne tourne pour l'instant." },
            1 => "Pas de compte à lier : BgWatch lit ce que tes outils affichent déjà.",
            _ => "",
        };
        set_if(panel.get_footer().to_string(), footer.to_string(), |v| panel.set_footer(v.into()));

        let qkey: String = ui.view.quotas.iter().map(|q| format!("{}|{}|{}|{};", q.name, q.pct, q.value, q.detail)).collect();
        QKEY.with(|k| {
            if *k.borrow() != qkey {
                panel.set_quota_groups(ModelRc::new(VecModel::from(quota_groups(&ui.view.quotas))));
                *k.borrow_mut() = qkey;
            }
        });

        let empty_title = match tab {
            0 if n == 0 => "Aucune tâche en cours".to_string(),
            _ => String::new(),
        };
        if tab == 2 {
            let (h, empty) = hist_rows(&ui);
            HROWS.with(|m| {
                if panel.get_hist().row_count() == 0 && m.row_count() == 0 {
                    panel.set_hist(ModelRc::from(m.clone()));
                }
                sync(m, h);
            });
            set_if(panel.get_empty_title().to_string(), empty, |v| panel.set_empty_title(v.into()));
        } else {
            set_if(panel.get_empty_title().to_string(), empty_title, |v| panel.set_empty_title(v.into()));
        }
        let text = if tab == 0 && n == 0 { "Une commande longue lancée dans un terminal, ou un travail d'un agent IA, apparaît ici dès qu'elle démarre." } else { "" };
        set_if(panel.get_empty_text().to_string(), text.to_string(), |v| panel.set_empty_text(v.into()));
        let (n_all, n_fail, n_time) = hist_stats(&ui);
        set_if(panel.get_hist_n().to_string(), n_all, |v| panel.set_hist_n(v.into()));
        set_if(panel.get_hist_fails().to_string(), n_fail, |v| panel.set_hist_fails(v.into()));
        set_if(panel.get_hist_time().to_string(), n_time, |v| panel.set_hist_time(v.into()));
        panel.set_hist_period(ui.period);
        panel.set_hist_failed(ui.filter.failed_only);
        panel.set_hist_src(match ui.filter.source { Source::All => 0, Source::Claude => 1, Source::Terminal => 2 });
    });
}

/// Un passage du cerveau : tâches et quotas réels du PC, affichés dans le panneau et l'infobulle.
fn refresh(panel: &Panel, live: &mut Live, start: &Instant) -> (String, Vec<bgwatch_rs::live::Notice>) {
    let now = now_ts();
    let t0 = Instant::now();
    let mut view = live.tick(now, start.elapsed().as_secs_f64());
    if std::env::var_os("BGW_TIMING").is_some() {
        eprintln!("tick {} ms", t0.elapsed().as_millis());
    }
    let (headline, notices) = (view.headline.clone(), std::mem::take(&mut view.notices));
    UI.with(|u| {
        let mut ui = u.borrow_mut();
        // L'historique (fichier) se relit toutes les 10 s, ou dès qu'une tâche se termine.
        if now - ui.hist_at >= 10 || ui.hist_len != view.finished.len() {
            ui.hist = live.history_jobs();
            ui.hist_at = now;
            ui.hist_len = view.finished.len();
        }
        ui.view = view;
    });
    render(panel, live);
    (headline, notices)
}

fn setting_rows(live: &Live, page: usize) -> Vec<SettingRow> {
    let quotas_off = !live.settings().show_quota;
    settings_ui::rows(page, live.settings()).into_iter().map(|r| SettingRow { id: r.id.into(), title: r.title.into(), desc: r.desc.into(), on: r.on, disabled: quotas_off && page == 3 && r.id != "show_quota" }).collect()
}

/// Les réglages en un seul écran : Alertes, Téléphone, Application, puis « Avancé » replié.
fn fill_settings(panel: &Panel, live: &Live) {
    let sec = |title: &str, pages: &[usize], advanced: bool, version: bool| SettingSection {
        title: title.into(),
        advanced,
        fold: false,
        version,
        rows: ModelRc::new(VecModel::from(pages.iter().flat_map(|&p| setting_rows(live, p)).collect::<Vec<_>>())),
    };
    let fold = SettingSection { title: "Avancé".into(), advanced: false, fold: true, version: false, rows: ModelRc::new(VecModel::from(Vec::<SettingRow>::new())) };
    let sections = vec![
        sec("Alertes", &[4], false, false),
        sec("Téléphone", &[5], false, false),
        sec("Application", &[7, 0], false, true),
        fold,
        sec("Panneau", &[1], true, false),
        sec("Tâches", &[2], true, false),
        sec("Quotas", &[3], true, false),
        sec("Agents IA", &[6], true, false),
    ];
    panel.set_sections(ModelRc::new(VecModel::from(sections)));
    panel.set_version(format!("Version {}", env!("CARGO_PKG_VERSION")).into());
}

/// Écran téléphone : QR code du lien, téléphones connectés.
fn fill_pair(w: &Panel, live: &mut Live) {
    if let Some(link) = live.pair_link() {
        if let Some((px, side)) = bgwatch_rs::phone::qr_rgba(&link, 6) {
            let buf = slint::SharedPixelBuffer::<slint::Rgba8Pixel>::clone_from_slice(&px, side as u32, side as u32);
            w.set_qr(slint::Image::from_rgba8(buf));
        }
    }
    let (names, err) = live.phones();
    w.set_phone_status(match (err, names.is_empty()) {
        (Some(e), _) => e,
        (None, true) => "Aucun téléphone connecté pour l'instant".to_string(),
        (None, false) => format!("Connecté : {}", names.join(", ")),
    }.into());
}

// ── Menu du clic droit ──────────────────────────────────────────────────────────────────────────

fn entry(id: &str, text: &str, checked: bool) -> MenuEntry {
    MenuEntry { id: id.into(), text: text.into(), checked, sep: false, head: false }
}
fn sep() -> MenuEntry {
    MenuEntry { id: "".into(), text: "".into(), checked: false, sep: true, head: false }
}
fn head(text: &str) -> MenuEntry {
    MenuEntry { id: "".into(), text: text.into(), checked: false, sep: false, head: true }
}

fn build_menu(live: &Live, ui: &Ui, key: &str) -> Vec<MenuEntry> {
    if key == "footer" {
        return vec![entry("clear", "Effacer l'historique du jour", false)];
    }
    let mut m: Vec<MenuEntry> = Vec::new();
    if let Some(j) = ui.view.jobs.iter().find(|j| j.key == key) {
        m.push(entry("watch", "Me prévenir quand elle se termine", live.is_watched(key)));
        if !j.builtin && !j.agent && j.cwd.is_some() {
            m.push(match live.chained(key) {
                Some(c) => {
                    let shown = if c.chars().count() > 40 { format!("{}…", c.chars().take(40).collect::<String>()) } else { c };
                    entry("chain", &format!("Annuler l'enchaînement (« {shown} »)"), false)
                }
                None => entry("chain", "Enchaîner une commande à la fin…", false),
            });
        }
        m.push(entry("notif", if ui.notif_open { "Notifications  ▾" } else { "Notifications  ▸" }, false));
        if ui.notif_open {
            let (cmd, proj) = live.rule_keys(key);
            let modes = [(0, "Réglage général"), (1, "Toujours me prévenir"), (2, "Ne jamais me prévenir"), (3, "Seulement si plus de 5 min")];
            for (kind, k, label) in [("command", cmd, "commande"), ("project", proj, "projet")] {
                let Some(k) = k else { continue };
                m.push(head(&format!("Pour {} « {} »", label, k)));
                let cur = live.notify_rule(kind, &k);
                for (mode, text) in modes {
                    m.push(entry(&format!("rule:{kind}:{mode}"), text, cur == mode));
                }
            }
        }
        m.push(sep());
        m.push(entry("copycmd", "Copier la ligne de commande", false));
        if live.tail_of(key).is_some() {
            m.push(entry("copytail", "Copier les dernières lignes", false));
        }
        if j.cwd.is_some() {
            m.push(entry("folder", "Ouvrir le dossier", false));
            m.push(entry("term", "Ouvrir un terminal ici", false));
        }
        if !j.builtin && !j.agent {
            m.push(sep());
            m.push(entry("kill", "Arrêter le processus…", false));
        }
    } else {
        if let Some(h) = ui.hist.iter().find(|h| key == format!("h:{}", h.key)) {
            if rerun_plan(h).is_some() {
                m.push(entry("rerun", "Relancer…", false));
            }
        }
        m.push(entry("copycmd", "Copier la ligne de commande", false));
        if ui.hist.iter().any(|h| key == format!("h:{}", h.key) && h.failed) {
            m.push(entry("report", "Copier le rapport d'échec (pour Claude)", false));
        }
    }
    m
}

fn show_menu(panel: &Panel, live: &Live) {
    UI.with(|u| {
        let ui = u.borrow();
        let items = build_menu(live, &ui, &ui.menu_key);
        let h: f32 = 12.0 + items.iter().map(|e| if e.sep { 9.0 } else if e.head { 26.0 } else { 32.0 }).sum::<f32>();
        panel.set_menu_h(h);
        panel.set_menu(ModelRc::new(VecModel::from(items)));
    });
}

fn rerun_plan(h: &HJob) -> Option<bgwatch_rs::brain::rerun::Plan> {
    bgwatch_rs::brain::rerun::plan(&h.command, &h.shell, h.cwd.as_deref(), h.from_claude, bgwatch_rs::brain::rerun::find_git_bash().as_deref(), |d| std::path::Path::new(d).is_dir())
}

fn failure_report(j: &HJob) -> String {
    let home = std::env::var("USERPROFILE").unwrap_or_default();
    let hide = |s: &str| {
        let r = bgwatch_rs::brain::secrets::redact(s);
        if home.is_empty() { r } else { r.replace(&home, "~") }
    };
    let mut t = String::from("Une commande a échoué sur mon PC. Aide-moi à comprendre pourquoi.\n\n");
    t.push_str(&format!("Commande : {}\n", hide(&j.command)));
    if let Some(p) = &j.project {
        t.push_str(&format!("Projet : {p}\n"));
    }
    t.push_str(&format!("Résultat : {}\nDurée : {}\n", histview::exit_text(j.code), histview::duration(j.secs())));
    t
}

fn do_menu_action(panel: &Panel, live: &Rc<RefCell<Live>>, id: &str) {
    let key = UI.with(|u| u.borrow().menu_key.clone());
    if id == "notif" {
        UI.with(|u| {
            let mut ui = u.borrow_mut();
            ui.notif_open = !ui.notif_open;
        });
        show_menu(panel, &live.borrow());
        return;
    }
    let mut close = true;
    match id {
        "watch" => {
            live.borrow_mut().toggle_watch(&key);
        }
        "clear" => {
            live.borrow_mut().clear_history();
            UI.with(|u| u.borrow_mut().hist.clear());
        }
        "copycmd" => {
            let text = UI.with(|u| {
                let ui = u.borrow();
                ui.view.jobs.iter().find(|j| j.key == key).map(|j| j.command.clone()).or_else(|| ui.hist.iter().find(|h| key == format!("h:{}", h.key)).map(|h| h.command.clone()))
            });
            if let Some(t) = text {
                bgwatch_rs::winui::copy(&bgwatch_rs::brain::secrets::redact(&t));
            }
        }
        "copytail" => {
            if let Some(t) = live.borrow().tail_of(&key) {
                bgwatch_rs::winui::copy(&t);
            }
        }
        "chain" => {
            panel.invoke_close_menu();
            if live.borrow().chained(&key).is_some() {
                live.borrow_mut().chain_cancel(&key);
            } else {
                let title = UI.with(|u| u.borrow().view.jobs.iter().find(|j| j.key == key).map(|j| (j.title.clone(), j.cwd.clone().unwrap_or_default())));
                if let Some((t, f)) = title {
                    CHAIN.with(|c| {
                        if let Some(w) = c.borrow().as_ref() {
                            w.set_intro(format!("Quand « {t} » se termine, lancer cette commande dans le même dossier ({f}), avec le même shell :").into());
                            w.set_command("".into());
                            w.set_always(false);
                            w.global::<Pal>().set_mode(Pal::get(panel).get_mode());
                            CHAIN_KEY.with(|k| *k.borrow_mut() = key.clone());
                            let _ = w.show();
                        }
                    });
                }
            }
            close = false;
        }
        "rerun" => {
            panel.invoke_close_menu();
            let plan = UI.with(|u| u.borrow().hist.iter().find(|h| key == format!("h:{}", h.key)).and_then(rerun_plan));
            if let Some(pl) = plan {
                let ask = format!("Relancer cette commande ?\n\n{}\n\nDossier : {}", pl.command, pl.folder);
                if bgwatch_rs::winui::confirm("Relancer la commande", &ask) {
                    bgwatch_rs::winui::start_plan(&pl);
                }
            }
            close = false;
        }
        "report" => {
            let rep = UI.with(|u| u.borrow().hist.iter().find(|h| key == format!("h:{}", h.key)).map(failure_report));
            if let Some(r) = rep {
                bgwatch_rs::winui::copy(&r);
            }
        }
        "folder" | "term" => {
            let cwd = UI.with(|u| {
                let ui = u.borrow();
                ui.view.jobs.iter().find(|j| j.key == key).and_then(|j| j.cwd.clone()).or_else(|| ui.hist.iter().find(|h| key == format!("h:{}", h.key)).and_then(|h| h.cwd.clone()))
            });
            if let Some(c) = cwd {
                if id == "folder" { bgwatch_rs::winui::open_folder(&c) } else { bgwatch_rs::winui::open_terminal(&c) }
            }
        }
        "kill" => {
            let info = UI.with(|u| u.borrow().view.jobs.iter().find(|j| j.key == key).map(|j| (j.title.clone(), j.pid)));
            panel.invoke_close_menu();
            if let Some((t, pid)) = info {
                if bgwatch_rs::winui::confirm("Arrêter la tâche", &format!("Arrêter « {t} » (PID {pid}) et tous ses sous-processus ?")) {
                    live.borrow_mut().kill(&key);
                }
            }
            close = false;
        }
        other if other.starts_with("rule:") => {
            let mut p = other.split(':').skip(1);
            let (kind, mode) = (p.next().unwrap_or(""), p.next().and_then(|m| m.parse::<i32>().ok()).unwrap_or(0));
            let (cmd, proj) = live.borrow().rule_keys(&key);
            if let Some(k) = if kind == "command" { cmd } else { proj } {
                live.borrow_mut().set_notify_rule(kind, &k, if mode == 0 { None } else { Some(mode) });
            }
            show_menu(panel, &live.borrow());
            close = false;
        }
        _ => {}
    }
    if close {
        panel.invoke_close_menu();
    }
    render(panel, &live.borrow());
}

/// Données d'exemple (captures publiques : aucune commande réelle du PC).
fn fill_sample(panel: &Panel, live: &Live) {
    use bgwatch_rs::live::{FinishedRow, QuotaRow, WaitRow};
    let now = now_ts();
    let job = |key: &str, title: &str, proj: Option<&str>, secs: i64, progress: f32, est: bool| JobRow {
        key: key.into(),
        pid: 100,
        title: title.into(),
        time: bgwatch_rs::live::clock(secs),
        progress,
        estimated: est,
        project: proj.map(String::from),
        cwd: proj.map(|p| format!("C:\\Dev\\{p}")),
        shell: "PowerShell".into(),
        started: now - secs,
        ..Default::default()
    };
    let mut a = job("1:1", "Téléchargement du dépôt linux", Some("bgwatch"), 94, 0.46, false);
    a.from_claude = true;
    a.speed = Some("12,4 Mio/s".into());
    a.eta = Some("0:58".into());
    let mut b = job("2:2", "Compilation de l'APK Android", Some("bgwatch"), 128, 0.64, true);
    b.eta = Some("≈ 1:12".into());
    let mut c = job("3:3", "Installation de torch", Some("site-web"), 41, 0.72, false);
    c.speed = Some("25,1 Mio/s".into());
    c.eta = Some("0:16".into());
    let mut d = job("4:4", "npm run build", Some("site-web"), 1260, -1.0, false);
    d.stuck = true;
    d.idle_since = Some(now - 780);
    let mut e = job("5:5", "Serveur de développement", None, 754, -1.0, false);
    e.server_url = Some("http://localhost:5173".into());
    let fin = |t: &str, code: u32, ago: i64, secs: i64, proj: &str| FinishedRow {
        title: t.into(),
        text: String::new(),
        failed: code != 0,
        ended_at: now - ago,
        project: Some(proj.into()),
        secs,
        code: Some(code),
        interrupted: false,
    };
    let view = View {
        jobs: vec![a, b, c, d, e],
        recent: vec![fin("npm run test", 1, 240, 48, "site-web"), fin("git pull", 0, 300, 6, "bgwatch")],
        waits: vec![WaitRow { agent: "Claude".into(), project: Some("bgwatch".into()), text: "une autorisation est demandée avant de continuer.".into(), since: now - 140 }],
        last_end: Some(now - 240),
        quotas: vec![
            QuotaRow { name: "Claude, 5 heures".into(), pct: "≈ 23 %".into(), value: 0.23, detail: "Se renouvelle dans 1 h 59".into() },
            QuotaRow { name: "Claude, semaine".into(), pct: "≈ 83 %".into(), value: 0.83, detail: "Se renouvelle dans 4 j".into() },
            QuotaRow { name: "Antigravity, semaine".into(), pct: "≈ 31 %".into(), value: 0.31, detail: "Se renouvelle dans 3 j".into() },
        ],
        headline: "5 en cours".into(),
        claude_warning: std::env::args().any(|a| a == "--warn").then(|| (bgwatch_rs::brain::compat::describe(bgwatch_rs::brain::compat::State::CommandsNotRecognized, Some("2.1.5")), String::new())),
        ..Default::default()
    };
    let h = |key: &str, t: &str, proj: &str, code: u32, ago: i64, secs: i64| HJob {
        key: key.into(),
        title: t.into(),
        command: t.into(),
        project: Some(proj.into()),
        shell: "PowerShell".into(),
        cwd: Some(format!("C:\\Dev\\{proj}")),
        from_claude: key == "a",
        code: Some(code),
        failed: code != 0,
        started: now - ago - secs,
        ended: now - ago,
    };
    let hist = vec![
        h("a", "npm run test", "site-web", 1, 240, 48),
        h("b", "git pull", "bgwatch", 0, 300, 6),
        h("c", "cargo build", "bgwatch", 0, 3000, 252),
        h("d", "cargo build", "bgwatch", 1, 4000, 31),
        h("e", "npm install", "site-web", 0, 90000, 41),
    ];
    UI.with(|u| {
        let mut ui = u.borrow_mut();
        ui.view = view;
        ui.hist = hist;
        if std::env::args().any(|a| a == "--open") {
            ui.hist_open.insert("h:a".into());
            ui.hist_open.insert("h:b".into());
        }
    });
    render(panel, live);
    panel.set_pill("3.0.3 disponible".into());
}


/// Place le panneau au-dessus de l'icône (barre des tâches en bas), collé au bord droit de l'écran.
fn place(panel: &Panel, icon: Option<Rect>) {
    let scale = panel.window().scale_factor() as f64;
    let (pw, ph) = (420.0 * scale, panel.get_target_height() as f64 * scale);
    let (cx, cy) = match icon {
        Some(r) => (r.position.x + r.size.width as f64 / 2.0, r.position.y + r.size.height as f64 / 2.0),
        None => (f64::MAX, f64::MAX),
    };
    // Écran qui contient l'icône (position et taille en pixels physiques), sinon l'écran principal.
    let mon = panel
        .window()
        .with_winit_window(|w| {
            let find = |m: &winit::monitor::MonitorHandle| (m.position().x as f64, m.position().y as f64, m.size().width as f64, m.size().height as f64);
            w.available_monitors().map(|m| find(&m)).find(|&(x, y, w, h)| cx >= x && cx < x + w && cy >= y && cy < y + h).or_else(|| w.primary_monitor().map(|m| find(&m)))
        })
        .flatten()
        .unwrap_or((0.0, 0.0, 1920.0 * scale, 1080.0 * scale));
    let (mx, my, mw, mh) = mon;
    let margin = 12.0 * scale;
    let x = mx + mw - pw - margin;
    let y = match icon {
        Some(r) => {
            let y = r.position.y - ph - margin;
            if y < my + margin { (r.position.y + r.size.height as f64 + margin).min(my + mh - ph - margin) } else { y }
        }
        // Sans icône (menu du clic droit) : au-dessus de la barre des tâches, environ 52 px.
        None => my + mh - ph - 60.0 * scale,
    };
    panel.window().set_position(PhysicalPosition::new(x as i32, y as i32));
}

fn mb(b: u64) -> String {
    format!("{:.1} Mo", b as f64 / 1_048_576.0)
}

/// L'état de la recherche de mise à jour devient une ligne du panneau et le contenu de la fenêtre de mise à jour.
fn show_update(panel: &Panel, win: &UpdateWindow, st: &updater::State) {
    use updater::State;
    let (note, heading, notes, status, progress, can) = match st {
        State::Idle => (String::new(), "Mise à jour".to_string(), String::new(), String::new(), -1.0, false),
        State::Checking => (String::new(), "Recherche des mises à jour".into(), String::new(), "Un instant".into(), -1.0, false),
        State::UpToDate => (String::new(), "BgWatch est à jour".into(), String::new(), format!("Version {}", env!("CARGO_PKG_VERSION")), -1.0, false),
        State::Available(r) => (
            format!("Version {} disponible", r.version_text()),
            format!("BgWatch {} est disponible", r.version_text()),
            r.notes.chars().take(420).collect(),
            "Le téléchargement est vérifié (SHA-256) avant l'installation.".into(),
            -1.0,
            true,
        ),
        State::Downloading { read, total } => (
            "Téléchargement de la mise à jour".into(),
            "Téléchargement".into(),
            String::new(),
            {
                let n = updater::ATTEMPT.load(std::sync::atomic::Ordering::Relaxed);
                let size = if *total > 0 { format!("{} sur {}", mb(*read), mb(*total)) } else { mb(*read) };
                if n > 1 { format!("Connexion interrompue, nouvel essai ({n}/{})… {size}", updater::max_attempts()) } else { size }
            },
            if *total > 0 { (*read as f32 / *total as f32).clamp(0.0, 1.0) } else { -1.0 },
            false,
        ),
        State::Verifying => ("Installation en cours".into(), "Installation".into(), String::new(), "BgWatch va se relancer".into(), -1.0, false),
        State::Ready => ("Installation en cours".into(), "Installation".into(), String::new(), "BgWatch va se relancer".into(), 1.0, false),
        State::Error(e) => (String::new(), "La mise à jour a échoué".into(), String::new(), e.chars().take(200).collect(), -1.0, false),
    };
    let (pill, kind) = match st {
        State::Available(r) => (format!("{} disponible", r.version_text()), 0),
        State::Downloading { read, total } if *total > 0 => (format!("Mise à jour {:.0} %…", *read as f64 * 100.0 / *total as f64), 1),
        State::Downloading { .. } => ("Mise à jour…".to_string(), 1),
        State::Verifying | State::Ready => ("Installation…".to_string(), 1),
        State::Error(_) => ("Échec de la mise à jour".to_string(), 2),
        _ => (String::new(), 0),
    };
    let _ = note;
    let line = match st {
        State::Idle => String::new(),
        State::Checking => "Recherche en cours…".to_string(),
        State::UpToDate => "BgWatch est à jour".to_string(),
        State::Available(r) => format!("Version {} disponible", r.version_text()),
        State::Downloading { read, total } if *total > 0 => format!("Téléchargement de la mise à jour, {:.0} %", *read as f64 * 100.0 / *total as f64),
        State::Downloading { .. } => "Téléchargement de la mise à jour…".to_string(),
        State::Verifying | State::Ready => "Installation, BgWatch va redémarrer…".to_string(),
        State::Error(_) => "La recherche a échoué, réessaie plus tard".to_string(),
    };
    // Bouton de la ligne Version : Chercher, Installer (version trouvée) ou rien pendant le travail.
    let action = match st {
        State::Available(_) => 1,
        State::Checking | State::Downloading { .. } | State::Verifying | State::Ready => 2,
        _ => 0,
    };
    panel.set_update_action(action);
    panel.set_update_progress(match st {
        State::Downloading { read, total } if *total > 0 => (*read as f32 / *total as f32).clamp(0.0, 1.0),
        State::Verifying | State::Ready => 1.0,
        _ => -1.0,
    });
    panel.set_update_line(line.into());
    panel.set_pill(pill.into());
    panel.set_pill_kind(kind);
    win.set_subtitle(if matches!(st, State::Available(_)) { format!("Vous avez la version {}.", env!("CARGO_PKG_VERSION")) } else { String::new() }.into());
    win.set_heading(heading.into());
    win.set_notes(notes.into());
    win.set_status(status.into());
    win.set_progress(progress);
    win.set_can_install(can || matches!(st, State::Error(_)));
    win.set_retry(matches!(st, State::Error(_)));
}

fn snapshot_to(win: &slint::Window, out: &str) {
    match win.take_snapshot() {
        Ok(buf) => {
            let img = image::RgbaImage::from_raw(buf.width(), buf.height(), buf.as_bytes().to_vec()).unwrap();
            img.save(out).unwrap();
            eprintln!("image enregistree : {out}");
        }
        Err(e) => eprintln!("capture impossible : {e}"),
    }
}

/// Place la fenêtre d'alerte en bas à droite de l'écran principal.
fn place_toast(t: &ToastWindow) {
    t.window().with_winit_window(|w| w.set_skip_taskbar(true));
    let scale = t.window().scale_factor() as f64;
    let pos = t
        .window()
        .with_winit_window(|w| w.primary_monitor().map(|m| (m.position().x as f64, m.position().y as f64, m.size().width as f64, m.size().height as f64)))
        .flatten();
    if let Some((mx, my, mw, mh)) = pos {
        t.window().set_position(PhysicalPosition::new((mx + mw - 372.0 * scale) as i32, (my + mh - 150.0 * scale) as i32));
    }
}

fn apply_mode(mode: i32, panel: &Panel, toast: &ToastWindow, update: &UpdateWindow, about: &AboutWindow) {
    Pal::get(panel).set_mode(mode);
    Pal::get(toast).set_mode(mode);
    Pal::get(update).set_mode(mode);
    Pal::get(about).set_mode(mode);
}

fn apply_mode_welcome(mode: i32, w: &WelcomeWindow) {
    Pal::get(w).set_mode(mode);
}

/// Planche de capture : les états de l'icône à 8 fois leur taille, sur le fond de la barre des tâches.
fn trayicon_sheet(out: &str) {
    use bgwatch_rs::trayicon::{Look, render};
    let states = [(0usize, None, 0u32), (1, None, 0), (1, None, 3), (1, Some(60.0), 0), (2, None, 1), (3, Some(30.0), 0), (9, None, 2), (12, None, 4)];
    let z = 8usize;
    let (cw, ch) = (32 * z + 16, 32 * z + 16);
    let mut img = image::RgbaImage::new(cw as u32 * states.len() as u32, ch as u32 * 2);
    for (row, light) in [false, true].into_iter().enumerate() {
        let bg = if light { [243u8, 243, 243, 255] } else { [32u8, 32, 32, 255] };
        for (col, (count, percent, phase)) in states.iter().enumerate() {
            let px = render(Look { count: *count, percent: *percent, phase: *phase, light });
            for y in 0..(ch as u32) {
                for x in 0..(cw as u32) {
                    img.put_pixel(col as u32 * cw as u32 + x, row as u32 * ch as u32 + y, image::Rgba(bg));
                }
            }
            for y in 0..32usize {
                for x in 0..32usize {
                    let i = (y * 32 + x) * 4;
                    let a = px[i + 3] as u32;
                    for dy in 0..z {
                        for dx in 0..z {
                            let (ox, oy) = (col * cw + 8 + x * z + dx, row * ch + 8 + y * z + dy);
                            let b = img.get_pixel(ox as u32, oy as u32).0;
                            let m = |f: u8, t: u8| ((f as u32 * a + t as u32 * (255 - a)) / 255) as u8;
                            img.put_pixel(ox as u32, oy as u32, image::Rgba([m(px[i], b[0]), m(px[i + 1], b[1]), m(px[i + 2], b[2]), 255]));
                        }
                    }
                }
            }
        }
    }
    let _ = img.save(out);
    println!("image enregistree : {out}");
}

fn main() {
    if bgwatch_rs::claude_cli::handle(&std::env::args().collect::<Vec<_>>()) {
        return;
    }
    if std::env::args().any(|a| a == bgwatch_rs::mcp::ARG) {
        bgwatch_rs::mcp::run_stdio();
        return;
    }
    let args: Vec<String> = std::env::args().collect();
    // --render-trayicon sortie.png : tous les états de l'icône, agrandis, sur fond sombre puis clair.
    if let Some(i) = args.iter().position(|a| a == "--render-trayicon") {
        trayicon_sheet(args.get(i + 1).map(String::as_str).unwrap_or("trayicon.png"));
        return;
    }
    // Rendu logiciel : ~35 Mo au repos au lieu de ~150 Mo avec la carte graphique, et rien à charger de plus.
    if slint::BackendSelector::new().backend_name("winit".into()).renderer_name("software".into()).select().is_err() {
        eprintln!("rendu logiciel indisponible, rendu par défaut");
    }
    let panel = Panel::new().unwrap();
    let start = Instant::now();
    let live = Rc::new(RefCell::new(Live::new()));
    let toast = ToastWindow::new().unwrap();
    let update_win = UpdateWindow::new().unwrap();
    let about_win = AboutWindow::new().unwrap();
    let welcome = WelcomeWindow::new().unwrap();
    {
        let chain = ChainWindow::new().unwrap();
        let (live2, weak) = (live.clone(), chain.as_weak());
        chain.on_accepted(move || {
            let Some(w) = weak.upgrade() else { return };
            let key = CHAIN_KEY.with(|k| k.borrow().clone());
            let cmd = w.get_command().to_string();
            if cmd.trim().is_empty() {
                return;
            }
            let _ = w.hide();
            if let Err(e) = live2.borrow_mut().chain_set(&key, &cmd, w.get_always()) {
                bgwatch_rs::winui::info("BgWatch", e);
            }
        });
        let weak = chain.as_weak();
        chain.on_cancelled(move || {
            if let Some(w) = weak.upgrade() {
                let _ = w.hide();
            }
        });
        CHAIN.with(|c| *c.borrow_mut() = Some(chain));
    }
    let mode = if args.iter().any(|a| a == "--light") {
        2
    } else if args.iter().any(|a| a == "--dark") {
        1
    } else {
        live.borrow().settings().theme
    };
    apply_mode(mode, &panel, &toast, &update_win, &about_win);
    apply_mode_welcome(mode, &welcome);
    let sample = args.iter().any(|a| a == "--sample");
    if !sample {
        refresh(&panel, &mut live.borrow_mut(), &start);
    }
    panel.set_pinned(live.borrow().settings().panel_pinned);
    panel.set_theme_choice(live.borrow().settings().theme);
    update_win.set_auto(live.borrow().settings().auto_update);
    about_win.set_version(format!("Version {}", env!("CARGO_PKG_VERSION")).into());
    fill_settings(&panel, &live.borrow());

    let upd: updater::Shared = Default::default();
    {
        let (upd, weak) = (upd.clone(), update_win.as_weak());
        update_win.on_install(move || {
            if let (Some(_), Ok(st)) = (weak.upgrade(), upd.lock().map(|g| g.clone())) {
                match st {
                    updater::State::Available(r) => updater::spawn_install(upd.clone(), r),
                    updater::State::Error(_) => updater::spawn_check(upd.clone()),
                    _ => {}
                }
            }
        });
        let live = live.clone();
        update_win.on_auto_changed(move |v| live.borrow_mut().set_setting("auto_update", v));
        let weak = update_win.as_weak();
        update_win.on_later(move || {
            if let Some(w) = weak.upgrade() {
                let _ = w.hide();
            }
        });
    }
    {
        let weak = toast.as_weak();
        toast.on_clicked(move || {
            if let Some(t) = weak.upgrade() {
                let _ = t.hide();
            }
        });
    }

    // Réglages, téléphone, thème, onglets : tout se passe dans le panneau.
    {
        let live2 = live.clone();
        let weak = panel.as_weak();
        panel.on_toggled(move |id, on| {
            // Quotas non surveillés : leurs autres réglages sont grisés et ne bougent plus.
            let quota_id = bgwatch_rs::brain::settings_ui::rows(3, live2.borrow().settings()).iter().any(|r| r.id == id.as_str());
            if quota_id && id.as_str() != "show_quota" && !live2.borrow().settings().show_quota {
                return;
            }
            live2.borrow_mut().set_setting(id.as_str(), on);
            if let Some(p) = weak.upgrade() {
                fill_settings(&p, &live2.borrow());
            }
        });
        let weak = panel.as_weak();
        panel.on_back(move || {
            if let Some(p) = weak.upgrade() {
                p.set_screen(0);
            }
        });
        let (live2, weak) = (live.clone(), panel.as_weak());
        panel.on_open_url(|u| bgwatch_rs::winui::open_url(u.as_str()));
        panel.on_open_settings(move || {
            if let Some(p) = weak.upgrade() {
                fill_settings(&p, &live2.borrow());
                p.set_screen(1);
            }
        });
        let (live2, weak) = (live.clone(), panel.as_weak());
        panel.on_open_phone(move || {
            if let Some(p) = weak.upgrade() {
                fill_pair(&p, &mut live2.borrow_mut());
                p.set_screen(2);
            }
        });
        let (live2, weak) = (live.clone(), panel.as_weak());
        panel.on_unpair(move || {
            live2.borrow_mut().unpair_all();
            if let Some(p) = weak.upgrade() {
                fill_pair(&p, &mut live2.borrow_mut());
            }
        });
        let (live2, weak) = (live.clone(), panel.as_weak());
        panel.on_clear_history(move || {
            live2.borrow_mut().clear_history();
            UI.with(|u| u.borrow_mut().hist.clear());
            if let Some(p) = weak.upgrade() {
                render(&p, &live2.borrow());
            }
        });
        let (live2, weak) = (live.clone(), panel.as_weak());
        panel.on_tab_changed(move |t| {
            if let Some(p) = weak.upgrade() {
                if t == 2 {
                    UI.with(|u| {
                        let mut ui = u.borrow_mut();
                        ui.hist = live2.borrow().history_jobs();
                        ui.hist_at = now_ts();
                    });
                }
                render(&p, &live2.borrow());
            }
        });
        let (live2, weak) = (live.clone(), panel.as_weak());
        panel.on_row_menu(move |key, _, _| {
            if let Some(p) = weak.upgrade() {
                UI.with(|u| {
                    let mut ui = u.borrow_mut();
                    ui.menu_key = key.to_string();
                    ui.notif_open = false;
                });
                show_menu(&p, &live2.borrow());
                p.invoke_show_menu();
            }
        });
        let (live2, weak) = (live.clone(), panel.as_weak());
        panel.on_menu_action(move |id| {
            if let Some(p) = weak.upgrade() {
                do_menu_action(&p, &live2, id.as_str());
            }
        });
        let (live2, weak) = (live.clone(), panel.as_weak());
        panel.on_activate(move |key| {
            UI.with(|u| {
                let mut ui = u.borrow_mut();
                if key == "more" {
                    ui.expanded = !ui.expanded;
                } else if key.starts_with("h:") {
                    if !ui.hist_open.remove(key.as_str()) {
                        ui.hist_open.insert(key.to_string());
                    }
                } else if !ui.flipped.remove(key.as_str()) {
                    ui.flipped.insert(key.to_string());
                }
            });
            if let Some(p) = weak.upgrade() {
                render(&p, &live2.borrow());
            }
        });
        let (live2, weak) = (live.clone(), panel.as_weak());
        panel.on_period_pick(move |i| {
            UI.with(|u| u.borrow_mut().period = i);
            if let Some(p) = weak.upgrade() {
                render(&p, &live2.borrow());
            }
        });
        let (live2, weak) = (live.clone(), panel.as_weak());
        panel.on_hist_action(move |key, id| {
            if let Some(p) = weak.upgrade() {
                UI.with(|u| u.borrow_mut().menu_key = key.to_string());
                do_menu_action(&p, &live2, id.as_str());
            }
        });
        let (live2, weak) = (live.clone(), panel.as_weak());
        panel.on_hist_filter(move |i| {
            UI.with(|u| {
                let mut ui = u.borrow_mut();
                match i {
                    0 => ui.filter.failed_only = !ui.filter.failed_only,
                    1 => ui.filter.source = if ui.filter.source == Source::Claude { Source::All } else { Source::Claude },
                    _ => ui.filter.source = if ui.filter.source == Source::Terminal { Source::All } else { Source::Terminal },
                }
            });
            if let Some(p) = weak.upgrade() {
                render(&p, &live2.borrow());
            }
        });
        let (live2, weak) = (live.clone(), panel.as_weak());
        panel.on_hist_search(move |q| {
            UI.with(|u| u.borrow_mut().filter.query = q.to_string());
            if let Some(p) = weak.upgrade() {
                render(&p, &live2.borrow());
            }
        });
        let (live2, weak, tw, uw, aw) = (live.clone(), panel.as_weak(), toast.as_weak(), update_win.as_weak(), about_win.as_weak());
        panel.on_toggle_theme(move || {
            let m = live2.borrow_mut().cycle_theme();
            if let Some(p) = weak.upgrade() {
                p.set_theme_choice(live2.borrow().settings().theme);
            }
            if let (Some(p), Some(t), Some(u), Some(a)) = (weak.upgrade(), tw.upgrade(), uw.upgrade(), aw.upgrade()) {
                apply_mode(m, &p, &t, &u, &a);
            }
        });
        let live2 = live.clone();
        let weak = panel.as_weak();
        panel.on_toggle_pin(move || {
            if let Some(p) = weak.upgrade() {
                let on = !p.get_pinned();
                p.set_pinned(on);
                live2.borrow_mut().set_setting("panel_pinned", on);
            }
        });
        let (upd2, weak) = (upd.clone(), update_win.as_weak());
        let _ = weak;
        panel.on_check_updates(move || {
            MANUAL_CHECK.set(true);
            updater::spawn_check(upd2.clone());
        });
        let upd3 = upd.clone();
        panel.on_install_update(move || {
            let st = upd3.lock().map(|g| g.clone()).unwrap_or_default();
            if let updater::State::Available(r) = st {
                updater::spawn_install(upd3.clone(), r);
            }
        });
        let weak = update_win.as_weak();
        panel.on_open_update(move || {
            if let Some(w) = weak.upgrade() {
                let _ = w.show();
            }
        });
    }

    // --render* : enregistre une image d'une fenêtre, sans dépendre de l'écran.
    //   --render sortie.png [--sample] [--light]            panneau (tâches)
    //   --render-quotas | -history | -settings | -pair | -update | -toast
    if let Some(i) = args.iter().position(|a| a.starts_with("--render")) {
        let kind = args[i].trim_start_matches("--render").trim_start_matches('-').to_string();
        let out = args.get(i + 1).cloned().unwrap_or_else(|| "capture.png".into());
        let delay = std::env::var("BGW_RENDER_MS").ok().and_then(|v| v.parse().ok()).unwrap_or(if kind.is_empty() && !sample { 8000 } else { 1500 });
        match kind.as_str() {
            "quotas" => panel.set_tab(1),
            "history" => panel.set_tab(2),
            "settings" => {
                panel.set_screen(1);
                panel.set_adv(args.iter().any(|a| a == "--adv"));
            }
            "pair" => {
                // Exemple : la capture ne touche ni aux réglages ni à la clé réelle.
                let link = bgwatch_rs::phone::pair_link("a1b2c3d4e5f6", "MON-PC", 47821, &["192.168.1.20".to_string()], &[7u8; 32]);
                if let Some((px, side)) = bgwatch_rs::phone::qr_rgba(&link, 6) {
                    let buf = slint::SharedPixelBuffer::<slint::Rgba8Pixel>::clone_from_slice(&px, side as u32, side as u32);
                    panel.set_qr(slint::Image::from_rgba8(buf));
                }
                panel.set_phone_status("Connecté : Pixel 7".into());
                panel.set_screen(2);
            }
            _ => {}
        }
        if sample {
            fill_sample(&panel, &live.borrow());
        }
        let tmenu = TrayMenuWindow::new().unwrap();
        Pal::get(&tmenu).set_mode(if args.iter().any(|a| a == "--light") { 2 } else { 1 });
        match kind.as_str() {
            "traymenu" => {
                let _ = tmenu.show();
            }
            "welcome" => {
                let _ = welcome.show();
            }
            "toast" => {
                toast.set_heading("Terminé : Installation de torch".into());
                toast.set_text("réussi · durée 3:12".into());
                let _ = toast.show();
            }
            "update" => {
                update_win.set_heading("BgWatch 3.0.0 est disponible".into());
                update_win.set_subtitle(format!("Vous avez la version {}.", env!("CARGO_PKG_VERSION")).into());
                update_win.set_notes("Réécrit en Rust : plus léger, plus rapide, sans installation de .NET.\nS'installe par-dessus la version précédente : mêmes réglages, même historique.".into());
                update_win.set_status("Le téléchargement est vérifié (SHA-256) avant l'installation.".into());
                let _ = update_win.show();
            }
            _ => {
                let _ = panel.show();
            }
        }
        let (pw, tw, uw, ww) = (panel.as_weak(), toast.as_weak(), update_win.as_weak(), welcome.as_weak());
        let tmenu_w = tmenu.clone_strong();
        let t = slint::Timer::default();
        t.start(slint::TimerMode::SingleShot, Duration::from_millis(delay), move || {
            match kind.as_str() {
                "toast" => tw.upgrade().map(|w| snapshot_to(w.window(), &out)),
                "update" => uw.upgrade().map(|w| snapshot_to(w.window(), &out)),
                "welcome" => ww.upgrade().map(|w| snapshot_to(w.window(), &out)),
                "traymenu" => Some(snapshot_to(tmenu_w.window(), &out)),
                _ => pw.upgrade().map(|w| snapshot_to(w.window(), &out)),
            };
            let _ = slint::quit_event_loop();
        });
        let live = live.clone();
        let (pw2, startc) = (panel.as_weak(), start);
        let tick = slint::Timer::default();
        if !sample {
            tick.start(slint::TimerMode::Repeated, Duration::from_secs(1), move || {
                if let Some(p) = pw2.upgrade() {
                    refresh(&p, &mut live.borrow_mut(), &startc);
                }
            });
        }
        slint::run_event_loop_until_quit().unwrap();
        return;
    }

    if !bgwatch_rs::winproc::single_instance() {
        return;
    }

    // Le panneau se ferme dès qu'il perd le focus, comme celui de BgWatch (sauf s'il est épinglé).
    let hidden_at = Rc::new(Cell::new(Instant::now() - Duration::from_secs(5)));
    let shown_at = Rc::new(Cell::new(Instant::now() - Duration::from_secs(5)));
    {
        let hidden_at = hidden_at.clone();
        let shown_at = shown_at.clone();
        let weak = panel.as_weak();
        panel.window().on_winit_window_event(move |w, ev| {
            if let winit::event::WindowEvent::Focused(false) = ev {
                // Windows envoie un faux « focus perdu » à l'ouverture : on l'ignore.
                if shown_at.get().elapsed() < Duration::from_millis(600) || weak.upgrade().is_some_and(|p| p.get_pinned()) {
                    return EventResult::Propagate;
                }
                hidden_at.set(Instant::now());
                let _ = w.hide();
            }
            EventResult::Propagate
        });
    }

    // Icône de la barre des tâches : dessinée par BgWatch (anneau, rotation, nombre de tâches), fond transparent.
    let tray_icon = |look: bgwatch_rs::trayicon::Look| Icon::from_rgba(bgwatch_rs::trayicon::render(look), 32, 32).unwrap();
    let icon = tray_icon(bgwatch_rs::trayicon::Look { count: 0, percent: None, phase: 0, light: bgwatch_rs::trayicon::taskbar_is_light() });

    // Menu du clic droit.
    // Menu de l'icône : une fenêtre BgWatch (couleurs de l'app), pas le menu blanc de Windows.
    let tray_menu = TrayMenuWindow::new().unwrap();
    {
        let tw = tray_menu.as_weak();
        tray_menu.on_pick(move |i| {
            TRAY_PICK.set(Some(i));
            if let Some(w) = tw.upgrade() {
                let _ = w.hide();
            }
        });
        let tw = tray_menu.as_weak();
        tray_menu.window().on_winit_window_event(move |_, ev| {
            if let winit::event::WindowEvent::Focused(false) = ev {
                if let Some(w) = tw.upgrade() {
                    let _ = w.hide();
                }
            }
            EventResult::Propagate
        });
    }
    let tray = TrayIconBuilder::new()
        .with_tooltip("BgWatch")
        .with_icon(icon)
        .build()
        .unwrap();

    // Dernière position connue de l'icône : le panneau y reste collé quand sa hauteur change.
    let last_icon: Rc<Cell<Option<Rect>>> = Rc::new(Cell::new(None));
    let open = {
        let weak = panel.as_weak();
        let shown_at = shown_at.clone();
        let last_icon = last_icon.clone();
        move |icon: Option<Rect>| {
            if let Some(p) = weak.upgrade() {
                if icon.is_some() {
                    last_icon.set(icon);
                }
                shown_at.set(Instant::now());
                let _ = p.show();
                p.window().with_winit_window(|w| {
                    w.set_skip_taskbar(true);
                    w.focus_window();
                });
                place(&p, last_icon.get());
            }
        }
    };

    // Bienvenue : une seule fois, un peu après le démarrage.
    {
        let (live2, weak, open2) = (live.clone(), welcome.as_weak(), open.clone());
        let toast2 = toast.as_weak();
        let close = move |example: bool| {
            if let Some(w) = weak.upgrade() {
                let _ = w.hide();
            }
            live2.borrow_mut().welcome_done();
            open2(None);
            if example {
                if let Some(t) = toast2.upgrade() {
                    t.set_heading("Terminé : Installation de torch".into());
                    t.set_text("réussi · durée 3:12 (exemple)".into());
                    let _ = t.show();
                }
            }
        };
        let c1 = close.clone();
        welcome.on_start(move || c1(false));
        welcome.on_example(move || close(true));
    }
    if !live.borrow().settings().welcome_shown && !args.iter().any(|a| a.starts_with("--render")) {
        let weak = welcome.as_weak();
        slint::Timer::single_shot(Duration::from_millis(1500), move || {
            if let Some(w) = weak.upgrade() {
                let _ = w.show();
            }
        });
    }

    // La hauteur suit le contenu : le panneau se recolle au bord tout de suite, sans attendre.
    {
        let (weak, last_icon) = (panel.as_weak(), last_icon.clone());
        panel.on_resized(move || {
            if let Some(p) = weak.upgrade() {
                if p.window().is_visible() {
                    place(&p, last_icon.get());
                }
            }
        });
    }

    // Une fois par seconde : le cerveau regarde ce qui tourne, met le panneau et l'infobulle à jour, montre les alertes.
    // Icône vivante : refaite toutes les 0,27 s seulement quand elle change (rotation, nombre, pourcentage).
    let icon_timer = slint::Timer::default();
    {
        let tray = tray.clone();
        let mut phase = 0u32;
        let mut last: Option<bgwatch_rs::trayicon::Look> = None;
        let mut ticks = 0u32;
        let mut light = bgwatch_rs::trayicon::taskbar_is_light();
        icon_timer.start(slint::TimerMode::Repeated, Duration::from_millis(270), move || {
            ticks += 1;
            if ticks % 11 == 0 {
                light = bgwatch_rs::trayicon::taskbar_is_light();
            }
            let (count, percent) = UI.with(|u| {
                let ui = u.borrow();
                let jobs = &ui.view.jobs;
                let all_known = !jobs.is_empty() && jobs.iter().all(|j| j.progress >= 0.0);
                (jobs.len(), if all_known { Some(jobs.iter().map(|j| j.progress as f64 * 100.0).sum::<f64>() / jobs.len() as f64) } else { None })
            });
            if count > 0 && percent.is_none() {
                phase = phase.wrapping_add(1);
            }
            let look = bgwatch_rs::trayicon::Look { count, percent: percent.map(|p| p.round()), phase: if count > 0 && percent.is_none() { phase } else { 0 }, light };
            if last != Some(look) {
                last = Some(look);
                let _ = tray.set_icon(Some(tray_icon(look)));
            }
        });
    }
    let brain_timer = slint::Timer::default();
    let toast_hide = Rc::new(slint::Timer::default());
    {
        let weak = panel.as_weak();
        let toast_weak = toast.as_weak();
        let live = live.clone();
        let tray = tray.clone();
        let toast_hide = toast_hide.clone();
        let (upd, uwin) = (upd.clone(), update_win.as_weak());
        let mut ticks = 0u64;
        let mut auto_started = false;
        let mut popup_for: Option<String> = None;
        brain_timer.start(slint::TimerMode::Repeated, Duration::from_secs(1), move || {
            if let Some(p) = weak.upgrade() {
                let (headline, notices) = refresh(&p, &mut live.borrow_mut(), &start);
                let _ = tray.set_tooltip(Some(format!("BgWatch : {headline}")));
                ticks += 1;
                // Recherche au démarrage puis toutes les 6 heures.
                if ticks == 5 || ticks % 21_600 == 0 {
                    updater::spawn_check(upd.clone());
                }
                if let (Some(w), Ok(st)) = (uwin.upgrade(), upd.lock().map(|g| g.clone())) {
                    show_update(&p, &w, &st);
                    // Recherche lancée à la main : tout se suit dans le panneau, jamais dans la fenêtre.
                    let mut quiet = false;
                    if MANUAL_CHECK.get() {
                        let tray_msg = match &st {
                            updater::State::Available(r) => Some((format!("Version {} disponible", r.version_text()), "Ouvrez les réglages pour l'installer.".to_string(), false)),
                            updater::State::UpToDate => Some(("BgWatch est à jour".to_string(), format!("Version {}", env!("CARGO_PKG_VERSION")), false)),
                            updater::State::Error(_) => Some(("La recherche a échoué".to_string(), "Réessayez plus tard.".to_string(), true)),
                            _ => None,
                        };
                        if let Some((h, t_, failed)) = tray_msg {
                            MANUAL_CHECK.set(false);
                            quiet = true;
                            if let updater::State::Available(r) = &st {
                                popup_for = Some(r.version_text());
                            }
                            if TRAY_CHECK.replace(false) {
                                if let Some(t) = toast_weak.upgrade() {
                                    t.set_heading(h.as_str().into());
                                    t.set_text(t_.as_str().into());
                                    t.set_failed(failed);
                                    let _ = t.show();
                                    place_toast(&t);
                                    let tw = t.as_weak();
                                    toast_hide.start(slint::TimerMode::SingleShot, Duration::from_secs(7), move || {
                                        if let Some(t) = tw.upgrade() {
                                            let _ = t.hide();
                                        }
                                    });
                                }
                            }
                        }
                    }
                    // Version trouvée toute seule : la fenêtre s'ouvre une fois par version (sauf mise à jour automatique).
                    if let updater::State::Available(r) = &st {
                        if !quiet && !MANUAL_CHECK.get() && popup_for.as_deref() != Some(r.version_text().as_str()) && !live.borrow().settings().auto_update {
                            popup_for = Some(r.version_text());
                            let _ = w.show();
                        }
                    }
                    // Mise à jour automatique : jamais depuis une version de développement.
                    if let updater::State::Available(r) = &st {
                        if !cfg!(debug_assertions) && live.borrow().settings().auto_update && !auto_started {
                            auto_started = true;
                            updater::spawn_install(upd.clone(), r.clone());
                        }
                    }
                }
                if let (Some(n), Some(t)) = (notices.into_iter().next(), toast_weak.upgrade()) {
                    t.set_heading(n.title.as_str().into());
                    t.set_text(n.text.as_str().into());
                    t.set_failed(n.failed);
                    let _ = t.show();
                    place_toast(&t);
                    let tw = t.as_weak();
                    toast_hide.start(slint::TimerMode::SingleShot, Duration::from_secs(7), move || {
                        if let Some(t) = tw.upgrade() {
                            let _ = t.hide();
                        }
                    });
                }
            }
        });
    }

    if args.iter().any(|a| a == "--show") {
        open(None);
    }

    let timer = slint::Timer::default();
    let weak = panel.as_weak();
    let live2 = live.clone();
    let open2 = open.clone();
    let tmw = tray_menu.as_weak();
    let aw = about_win.as_weak();
    let upd2 = upd.clone();
    let mut key_was_down = false;
    let open3 = open2.clone();
    let live3 = live2.clone();
    timer.start(slint::TimerMode::Repeated, Duration::from_millis(60), move || {
        // Ctrl+Alt+B ouvre ou ferme le panneau depuis n'importe où.
        let down = bgwatch_rs::winui::hotkey_down();
        if down && !key_was_down && live3.borrow().settings().hotkey {
            if let Some(p) = weak.upgrade() {
                if p.window().is_visible() {
                    let _ = p.hide();
                } else {
                    p.set_screen(0);
                    open3(None);
                }
            }
        }
        key_was_down = down;
        while let Ok(ev) = TrayIconEvent::receiver().try_recv() {
            if let TrayIconEvent::Click { button: MouseButton::Right, button_state: MouseButtonState::Up, position, .. } = ev {
                if let Some(m) = tmw.upgrade() {
                    Pal::get(&m).set_mode(live3.borrow().settings().theme);
                    let scale = m.window().scale_factor() as f64;
                    let (w, h) = (264.0 * scale, 262.0 * scale);
                    let x = (position.x - w).max(0.0);
                    let y = (position.y - h - 8.0 * scale).max(0.0);
                    m.window().set_position(PhysicalPosition::new(x as i32, y as i32));
                    let _ = m.show();
                    m.window().with_winit_window(|w| {
                        w.set_skip_taskbar(true);
                        w.focus_window();
                    });
                }
                continue;
            }
            if let TrayIconEvent::Click { button: MouseButton::Left, button_state: MouseButtonState::Up, rect, .. } = ev {
                let visible = weak.upgrade().map(|p| p.window().is_visible()).unwrap_or(false);
                if visible {
                    if let Some(p) = weak.upgrade() {
                        let _ = p.hide();
                    }
                } else if hidden_at.get().elapsed() > Duration::from_millis(300) {
                    if let Some(p) = weak.upgrade() {
                        p.set_screen(0);
                    }
                    open(Some(rect));
                }
            }
        }
        if let Some(i) = TRAY_PICK.take() {
            if let Some(p) = weak.upgrade() {
                match i {
                    0 => {
                        p.set_screen(0);
                        open2(None);
                    }
                    1 => {
                        p.set_screen(0);
                        p.set_tab(2);
                        render(&p, &live2.borrow());
                        open2(None);
                    }
                    2 => {
                        fill_settings(&p, &live2.borrow());
                        p.set_screen(1);
                        open2(None);
                    }
                    3 => {
                        fill_pair(&p, &mut live2.borrow_mut());
                        p.set_screen(2);
                        open2(None);
                    }
                    4 => {
                        MANUAL_CHECK.set(true);
                        TRAY_CHECK.set(true);
                        updater::spawn_check(upd2.clone());
                    }
                    5 => {
                        if let Some(w) = aw.upgrade() {
                            let _ = w.show();
                        }
                    }
                    _ => {
                        let _ = slint::quit_event_loop();
                    }
                }
            }
        }
    });

    slint::run_event_loop_until_quit().unwrap();
}
