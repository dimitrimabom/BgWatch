#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use std::cell::Cell;
use std::rc::Rc;
use std::time::{Duration, Instant};

use slint::winit_030::{winit, EventResult, WinitWindowAccessor};
use slint::Model;
use slint::{ComponentHandle, ModelRc, PhysicalPosition, VecModel};
use bgwatch_rs::live::Live;
use std::cell::RefCell;
use bgwatch_rs::brain::settings_ui;
use bgwatch_rs::updater;
use tray_icon::menu::{Menu, MenuEvent, MenuItem, PredefinedMenuItem};
use tray_icon::{Icon, MouseButton, MouseButtonState, Rect, TrayIconBuilder, TrayIconEvent};
use winit::platform::windows::WindowExtWindows;

slint::include_modules!();

/// « 1 min 34 s », « 41 s », « 2 h 05 min » : depuis quand une tâche tourne.
fn since(secs: i64) -> String {
    let s = secs.max(0);
    if s >= 3600 {
        format!("{} h {:02} min", s / 3600, s % 3600 / 60)
    } else if s >= 60 {
        format!("{} min {:02} s", s / 60, s % 60)
    } else {
        format!("{s} s")
    }
}

fn job_items(jobs: &[bgwatch_rs::live::JobRow], now: i64) -> Vec<JobItem> {
    jobs.iter()
        .map(|j| {
            let pct = if j.progress >= 0.0 { format!("{:.0} %", j.progress * 100.0) } else { j.time.clone() };
            let mut sub: Vec<String> = Vec::new();
            if j.agent {
                sub.push("Lancé par un agent".into());
            }
            if let Some(p) = &j.project {
                sub.push(p.clone());
            }
            let mut detail = format!("Depuis {}", since(now - j.started));
            if !j.detail.is_empty() {
                detail.push_str(" · ");
                detail.push_str(&j.detail.replace(", ", " · "));
            }
            JobItem { title: j.title.as_str().into(), pct: pct.into(), sub: sub.join(" · ").into(), detail: detail.into(), progress: j.progress }
        })
        .collect()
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
        let item = QuotaItem { name: label.into(), pct: q.pct.as_str().into(), value: q.value, detail: q.detail.as_str().into() };
        match groups.last_mut() {
            Some((g, v)) if g == who => v.push(item),
            _ => groups.push((who.to_string(), vec![item])),
        }
    }
    groups.into_iter().map(|(name, rows)| QuotaGroup { name: name.into(), rows: ModelRc::new(VecModel::from(rows)) }).collect()
}

fn subline(tab: i32, failed_recently: bool) -> &'static str {
    match tab {
        1 => "Ce qu'il te reste",
        2 => "Ce qui a tourné",
        _ if failed_recently => "Une tâche a échoué",
        _ => "Tout se passe bien",
    }
}

fn title_for(tab: i32, headline: &str) -> String {
    match tab {
        1 => "Quotas".into(),
        2 => "Historique".into(),
        _ => headline.to_string(),
    }
}

thread_local! {
    static JOBS: Rc<VecModel<JobItem>> = Rc::new(VecModel::default());
    /// Dernier titre de l'onglet « Tâches », la dernière série de quotas et le dernier nombre de tâches terminées.
    static LAST: RefCell<(String, bool, String, usize)> = RefCell::new((String::from("Rien en cours"), false, String::new(), usize::MAX));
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

/// Titre et sous-titre selon l'onglet, sans rien relire sur le PC.
fn show_tab(panel: &Panel, live: &Live) {
    let (headline, failed) = LAST.with(|l| {
        let l = l.borrow();
        (l.0.clone(), l.1)
    });
    panel.set_headline(title_for(panel.get_tab(), &headline).into());
    panel.set_subline(subline(panel.get_tab(), failed).into());
    if panel.get_tab() == 2 {
        panel.set_history(ModelRc::new(VecModel::from(history_rows(live, &live.finished_snapshot()))));
    }
}

/// Un passage du cerveau : tâches et quotas réels du PC, affichés dans le panneau et l'infobulle.
fn refresh(panel: &Panel, live: &mut Live, start: &Instant) -> (String, Vec<bgwatch_rs::live::Notice>) {
    let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs() as i64).unwrap_or(0);
    let t0 = Instant::now();
    let view = live.tick(now, start.elapsed().as_secs_f64());
    if std::env::var_os("BGW_TIMING").is_some() {
        eprintln!("tick {} ms", t0.elapsed().as_millis());
    }
    JOBS.with(|m| {
        if panel.get_jobs().row_count() == 0 && m.row_count() == 0 {
            panel.set_jobs(ModelRc::from(m.clone()));
        }
        sync(m, job_items(&view.jobs, now));
    });
    let qkey: String = view.quotas.iter().map(|q| format!("{}|{}|{}|{};", q.name, q.pct, q.value, q.detail)).collect();
    let failed = view.finished.iter().take(3).any(|d| d.failed);
    let n_finished = view.finished.len();
    let (quotas_changed, finished_changed) = LAST.with(|l| {
        let mut l = l.borrow_mut();
        let r = (l.2 != qkey, l.3 != n_finished);
        *l = (view.headline.clone(), failed, qkey, n_finished);
        r
    });
    if quotas_changed {
        panel.set_quota_groups(ModelRc::new(VecModel::from(quota_groups(&view.quotas))));
    }
    show_tab_light(panel, &view.headline, failed);
    if panel.get_tab() == 2 && finished_changed {
        panel.set_history(ModelRc::new(VecModel::from(history_rows(live, &live.finished_snapshot()))));
    }
    (view.headline, view.notices)
}

fn show_tab_light(panel: &Panel, headline: &str, failed: bool) {
    let h = title_for(panel.get_tab(), headline);
    if panel.get_headline() != h.as_str() {
        panel.set_headline(h.into());
    }
    let sub = subline(panel.get_tab(), failed);
    if panel.get_subline() != sub {
        panel.set_subline(sub.into());
    }
}

fn setting_rows(live: &Live, page: usize) -> Vec<SettingRow> {
    settings_ui::rows(page, live.settings()).into_iter().map(|r| SettingRow { id: r.id.into(), title: r.title.into(), desc: r.desc.into(), on: r.on }).collect()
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

fn fmt_when(t: i64) -> String {
    use chrono::TimeZone;
    chrono::Local.timestamp_opt(t, 0).single().map(|d| d.format("%d/%m %H:%M").to_string()).unwrap_or_default()
}

/// Lignes de l'historique : tâches de cette session puis celles du fichier.
fn history_rows(live: &Live, finished: &[bgwatch_rs::live::FinishedRow]) -> Vec<HistoryItem> {
    let mut rows: Vec<HistoryItem> = Vec::new();
    let mut seen: std::collections::HashSet<String> = std::collections::HashSet::new();
    for f in finished {
        seen.insert(format!("{}|{}", f.title, f.ended_at));
        rows.push(HistoryItem { title: f.title.as_str().into(), text: f.text.as_str().into(), when: fmt_when(f.ended_at).into(), failed: f.failed });
    }
    for j in live.history_entries() {
        let title = j["Title"].as_str().unwrap_or("").to_string();
        let ended = j["EndedAt"].as_str().and_then(bgwatch_rs::brain::snapshots::parse_ts).unwrap_or(0);
        if !seen.insert(format!("{title}|{ended}")) {
            continue;
        }
        let failed = j["State"].as_i64() == Some(2);
        let text = match j["ExitCode"].as_u64() {
            Some(0) => "réussi".to_string(),
            Some(c) => format!("code {c}"),
            None => String::new(),
        };
        rows.push(HistoryItem { title: title.into(), text: text.into(), when: fmt_when(ended).into(), failed });
    }
    rows.truncate(100);
    rows
}

/// Données d'exemple (captures publiques : aucune commande réelle du PC).
fn fill_sample(panel: &Panel) {
    let job = |t: &str, p: &str, sub: &str, d: &str, v: f32| JobItem { title: t.into(), pct: p.into(), sub: sub.into(), detail: d.into(), progress: v };
    panel.set_jobs(ModelRc::new(VecModel::from(vec![
        job("Téléchargement du dépôt linux", "46 %", "Lancé par Claude", "Depuis 1 min 34 s · 12,4 Mo/s · reste 0:58", 0.46),
        job("Installation de torch", "72 %", "", "Depuis 41 s · 25,1 Mo/s · reste 0:16", 0.72),
        job("Compilation de l'APK Android", "≈ 64 %", "", "Depuis 2 min 08 s · reste ≈ 1 min 12 s", 0.64),
        job("Serveur de développement", "12:34", "", "Depuis 12 min 34 s · actif sur http://localhost:5173", -1.0),
    ])));
    let q = |n: &str, p: &str, v: f32, d: &str| QuotaItem { name: n.into(), pct: p.into(), value: v, detail: d.into() };
    let g = |n: &str, rows: Vec<QuotaItem>| QuotaGroup { name: n.into(), rows: ModelRc::new(VecModel::from(rows)) };
    panel.set_quota_groups(ModelRc::new(VecModel::from(vec![
        g("Claude", vec![q("Session de 5 h", "≈ 23 %", 0.23, "Se renouvelle dans 1 h 59"), q("Semaine", "≈ 9 %", 0.09, "Se renouvelle dans 4 j")]),
        g("Antigravity", vec![q("Semaine", "≈ 31 %", 0.31, "Se renouvelle dans 3 j")]),
    ])));
    let h = |t: &str, x: &str, w: &str, f: bool| HistoryItem { title: t.into(), text: x.into(), when: w.into(), failed: f };
    panel.set_history(ModelRc::new(VecModel::from(vec![
        h("npm run test", "échec, code 1, durée 0:48", "12:02", true),
        h("git pull", "réussi, durée 0:06", "11:40", false),
    ])));
    panel.set_headline(title_for(panel.get_tab(), "4 tâches en cours").into());
    panel.set_subline(subline(panel.get_tab(), false).into());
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
            r.notes.chars().take(600).collect(),
            "Le téléchargement est vérifié (SHA-256) avant l'installation.".into(),
            -1.0,
            true,
        ),
        State::Downloading { read, total } => (
            "Téléchargement de la mise à jour".into(),
            "Téléchargement".into(),
            String::new(),
            if *total > 0 { format!("{} sur {}", mb(*read), mb(*total)) } else { mb(*read) },
            if *total > 0 { (*read as f32 / *total as f32).clamp(0.0, 1.0) } else { -1.0 },
            false,
        ),
        State::Verifying => ("Installation en cours".into(), "Installation".into(), String::new(), "BgWatch va se relancer".into(), -1.0, false),
        State::Ready => ("Installation en cours".into(), "Installation".into(), String::new(), "BgWatch va se relancer".into(), 1.0, false),
        State::Error(e) => (String::new(), "La mise à jour a échoué".into(), String::new(), e.chars().take(200).collect(), -1.0, false),
    };
    panel.set_update_note(note.into());
    win.set_subtitle(if matches!(st, State::Available(_)) { format!("Vous avez la version {}.", env!("CARGO_PKG_VERSION")) } else { String::new() }.into());
    win.set_heading(heading.into());
    win.set_notes(notes.into());
    win.set_status(status.into());
    win.set_progress(progress);
    win.set_can_install(can);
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

fn main() {
    if bgwatch_rs::claude_cli::handle(&std::env::args().collect::<Vec<_>>()) {
        return;
    }
    if std::env::args().any(|a| a == bgwatch_rs::mcp::ARG) {
        bgwatch_rs::mcp::run_stdio();
        return;
    }
    let args: Vec<String> = std::env::args().collect();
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
    let mode = if args.iter().any(|a| a == "--light") {
        2
    } else if args.iter().any(|a| a == "--dark") {
        1
    } else {
        live.borrow().settings().theme
    };
    apply_mode(mode, &panel, &toast, &update_win, &about_win);
    let sample = args.iter().any(|a| a == "--sample");
    if !sample {
        refresh(&panel, &mut live.borrow_mut(), &start);
    }
    panel.set_pinned(live.borrow().settings().panel_pinned);
    update_win.set_auto(live.borrow().settings().auto_update);
    about_win.set_version(format!("Version {}", env!("CARGO_PKG_VERSION")).into());
    fill_settings(&panel, &live.borrow());

    let upd: updater::Shared = Default::default();
    {
        let (upd, weak) = (upd.clone(), update_win.as_weak());
        update_win.on_install(move || {
            if let (Some(_), Ok(st)) = (weak.upgrade(), upd.lock().map(|g| g.clone())) {
                if let updater::State::Available(r) = st {
                    updater::spawn_install(upd.clone(), r);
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
            if let Some(p) = weak.upgrade() {
                p.set_history(ModelRc::new(VecModel::from(Vec::<HistoryItem>::new())));
            }
        });
        let (live2, weak) = (live.clone(), panel.as_weak());
        panel.on_tab_changed(move |_| {
            if let Some(p) = weak.upgrade() {
                show_tab(&p, &live2.borrow());
            }
        });
        let (live2, weak, tw, uw, aw) = (live.clone(), panel.as_weak(), toast.as_weak(), update_win.as_weak(), about_win.as_weak());
        panel.on_toggle_theme(move || {
            let m = live2.borrow_mut().cycle_theme();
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
        panel.on_check_updates(move || {
            updater::spawn_check(upd2.clone());
            if let Some(w) = weak.upgrade() {
                let _ = w.show();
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
            fill_sample(&panel);
        }
        match kind.as_str() {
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
        let (pw, tw, uw) = (panel.as_weak(), toast.as_weak(), update_win.as_weak());
        let t = slint::Timer::default();
        t.start(slint::TimerMode::SingleShot, Duration::from_millis(delay), move || {
            match kind.as_str() {
                "toast" => tw.upgrade().map(|w| snapshot_to(w.window(), &out)),
                "update" => uw.upgrade().map(|w| snapshot_to(w.window(), &out)),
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

    let img = image::load_from_memory(include_bytes!("../assets/bgwatch.png")).unwrap().into_rgba8();
    let (w, h) = img.dimensions();
    let icon = Icon::from_rgba(img.into_raw(), w, h).unwrap();

    // Menu du clic droit.
    let menu = Menu::new();
    let m_open = MenuItem::new("Ouvrir BgWatch", true, None);
    let m_hist = MenuItem::new("Historique", true, None);
    let m_set = MenuItem::new("Réglages", true, None);
    let m_pair = MenuItem::new("Associer un téléphone", true, None);
    let m_upd = MenuItem::new("Rechercher les mises à jour", true, None);
    let m_about = MenuItem::new("À propos", true, None);
    let m_quit = MenuItem::new("Quitter", true, None);
    let _ = menu.append_items(&[&m_open, &m_hist, &m_set, &m_pair, &m_upd, &m_about, &PredefinedMenuItem::separator(), &m_quit]);
    let tray = TrayIconBuilder::new()
        .with_tooltip("BgWatch")
        .with_icon(icon)
        .with_menu(Box::new(menu))
        .with_menu_on_left_click(false)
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
    let (open2, id_open, id_hist, id_set, id_pair, id_upd, id_about, id_quit) = (open.clone(), m_open.id().clone(), m_hist.id().clone(), m_set.id().clone(), m_pair.id().clone(), m_upd.id().clone(), m_about.id().clone(), m_quit.id().clone());
    let aw = about_win.as_weak();
    let uw = update_win.as_weak();
    let upd2 = upd.clone();
    timer.start(slint::TimerMode::Repeated, Duration::from_millis(60), move || {
        while let Ok(ev) = TrayIconEvent::receiver().try_recv() {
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
        while let Ok(ev) = MenuEvent::receiver().try_recv() {
            let Some(p) = weak.upgrade() else { continue };
            if ev.id == id_open {
                p.set_screen(0);
                open2(None);
            } else if ev.id == id_hist {
                p.set_screen(0);
                p.set_tab(2);
                show_tab(&p, &live2.borrow());
                open2(None);
            } else if ev.id == id_set {
                fill_settings(&p, &live2.borrow());
                p.set_screen(1);
                open2(None);
            } else if ev.id == id_pair {
                fill_pair(&p, &mut live2.borrow_mut());
                p.set_screen(2);
                open2(None);
            } else if ev.id == id_upd {
                updater::spawn_check(upd2.clone());
                if let Some(w) = uw.upgrade() {
                    let _ = w.show();
                }
            } else if ev.id == id_about {
                if let Some(w) = aw.upgrade() {
                    let _ = w.show();
                }
            } else if ev.id == id_quit {
                let _ = slint::quit_event_loop();
            }
        }
    });

    slint::run_event_loop_until_quit().unwrap();
}
