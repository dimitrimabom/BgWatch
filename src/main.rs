#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

use std::cell::Cell;
use std::rc::Rc;
use std::time::{Duration, Instant};

use slint::winit_030::{winit, EventResult, WinitWindowAccessor};
use slint::{ComponentHandle, ModelRc, PhysicalPosition, VecModel};
use bgwatch_rs::live::Live;
use std::cell::RefCell;
use bgwatch_rs::brain::settings_ui;
use bgwatch_rs::updater;
use tray_icon::menu::{Menu, MenuEvent, MenuItem, PredefinedMenuItem};
use tray_icon::{Icon, MouseButton, MouseButtonState, Rect, TrayIconBuilder, TrayIconEvent};
use winit::platform::windows::WindowExtWindows;

slint::include_modules!();

/// Un passage du cerveau : tâches et quotas réels du PC, affichés dans le panneau et l'infobulle.
fn refresh(panel: &Panel, live: &mut Live, start: &Instant) -> (String, Vec<bgwatch_rs::live::Notice>) {
    let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs() as i64).unwrap_or(0);
    let view = live.tick(now, start.elapsed().as_secs_f64());
    let jobs: Vec<JobItem> = view
        .jobs
        .iter()
        .map(|j| JobItem { title: j.title.as_str().into(), time: j.time.as_str().into(), detail: j.detail.as_str().into(), progress: j.progress })
        .collect();
    let quotas: Vec<QuotaItem> = view
        .quotas
        .iter()
        .map(|q| QuotaItem { name: q.name.as_str().into(), pct: q.pct.as_str().into(), value: q.value, detail: q.detail.as_str().into() })
        .collect();
    panel.set_jobs(ModelRc::new(VecModel::from(jobs)));
    panel.set_quotas(ModelRc::new(VecModel::from(quotas)));
    let done: Vec<DoneItem> = view.finished.iter().take(3).map(|d| DoneItem { title: d.title.as_str().into(), text: d.text.as_str().into(), failed: d.failed }).collect();
    panel.set_done(ModelRc::new(VecModel::from(done)));
    panel.set_headline(view.headline.as_str().into());
    (view.headline, view.notices)
}

fn setting_rows(live: &Live, page: usize) -> Vec<SettingRow> {
    settings_ui::rows(page, live.settings()).into_iter().map(|r| SettingRow { id: r.id.into(), title: r.title.into(), desc: r.desc.into(), on: r.on }).collect()
}


/// Remplit la fenêtre d'association : QR code du lien, téléphones connectés.
fn fill_pair(w: &PairWindow, live: &mut Live) {
    match live.pair_link() {
        Some(link) => {
            if let Some((px, side)) = bgwatch_rs::phone::qr_rgba(&link, 6) {
                let buf = slint::SharedPixelBuffer::<slint::Rgba8Pixel>::clone_from_slice(&px, side as u32, side as u32);
                w.set_qr(slint::Image::from_rgba8(buf));
            }
            w.set_hint("Rien ne passe par Internet : le code et les échanges restent sur votre réseau.".into());
        }
        None => w.set_hint("Impossible de créer le code d'association.".into()),
    }
    let (names, err) = live.phones();
    w.set_status(match (err, names.is_empty()) {
        (Some(e), _) => e,
        (None, true) => "Aucun téléphone connecté pour l'instant".to_string(),
        (None, false) => format!("Connecté : {}", names.join(", ")),
    }.into());
}

fn fill_settings(w: &SettingsWindow, live: &Live, page: usize) {
    w.set_page(page as i32);
    w.set_page_title(settings_ui::PAGES[page].into());
    w.set_page_help(settings_ui::page_help(page).into());
    w.set_rows(ModelRc::new(VecModel::from(setting_rows(live, page))));
    w.set_version(format!("Version {}", env!("CARGO_PKG_VERSION")).into());
}

fn fmt_when(t: i64) -> String {
    use chrono::TimeZone;
    chrono::Local.timestamp_opt(t, 0).single().map(|d| d.format("%d/%m %H:%M").to_string()).unwrap_or_default()
}

/// Lignes de l'historique : tâches de cette session puis celles du fichier, filtrées par la recherche.
fn history_rows(live: &Live, query: &str, finished: &[bgwatch_rs::live::FinishedRow]) -> Vec<HistoryRow> {
    let q = query.trim().to_lowercase();
    let mut rows: Vec<HistoryRow> = Vec::new();
    let mut seen: std::collections::HashSet<String> = std::collections::HashSet::new();
    for f in finished {
        seen.insert(format!("{}|{}", f.title, f.ended_at));
        rows.push(HistoryRow { title: f.title.as_str().into(), text: f.text.as_str().into(), when: fmt_when(f.ended_at).into(), failed: f.failed });
    }
    for j in live.history_entries() {
        let title = j["Title"].as_str().unwrap_or("").to_string();
        let ended = j["EndedAt"].as_str().and_then(bgwatch_rs::brain::snapshots::parse_ts).unwrap_or(0);
        if !seen.insert(format!("{title}|{ended}")) {
            continue;
        }
        let failed = j["State"].as_i64() == Some(2);
        let code = j["ExitCode"].as_u64();
        let text = match code {
            Some(0) => "réussi".to_string(),
            Some(c) => format!("code {c}"),
            None => String::new(),
        };
        rows.push(HistoryRow { title: title.into(), text: text.into(), when: fmt_when(ended).into(), failed });
    }
    rows.retain(|r| q.is_empty() || r.title.to_lowercase().contains(&q));
    rows
}

/// Place le panneau au-dessus de l'icône (barre des tâches en bas), centré sur elle.
fn place(panel: &Panel, icon: Option<Rect>) {
    let scale = panel.window().scale_factor() as f64;
    let (pw, ph) = (420.0 * scale, 640.0 * scale);
    let (x, y) = match icon {
        Some(r) => {
            let cx = r.position.x + r.size.width as f64 / 2.0;
            let cy = r.position.y + r.size.height as f64 / 2.0;
            // Écran qui contient l'icône (position et taille en pixels physiques).
            let (mx, my, mw, mh) = panel
                .window()
                .with_winit_window(|w| {
                    w.available_monitors()
                        .map(|m| (m.position().x as f64, m.position().y as f64, m.size().width as f64, m.size().height as f64))
                        .find(|&(x, y, w, h)| cx >= x && cx < x + w && cy >= y && cy < y + h)
                })
                .flatten()
                .unwrap_or((0.0, 0.0, 1920.0 * scale, 1080.0 * scale));
            let margin = 12.0 * scale;
            // Toujours collé au bord droit de l'écran (marge de 12), comme BgWatch actuel.
            let x = mx + mw - pw - margin;
            let mut y = r.position.y - ph - margin;
            if y < my + margin {
                y = (r.position.y + r.size.height as f64 + margin).min(my + mh - ph - margin);
            }
            (x, y)
        }
        None => (1500.0, 300.0),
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
    Pal::get(&panel).set_dark(live.borrow().settings().theme != 1);
    refresh(&panel, &mut live.borrow_mut(), &start);
    panel.set_pinned(live.borrow().settings().panel_pinned);

    // Fenêtres secondaires, créées une fois et montrées à la demande.
    let settings_win = SettingsWindow::new().unwrap();
    let history_win = HistoryWindow::new().unwrap();
    let toast = ToastWindow::new().unwrap();
    let update_win = UpdateWindow::new().unwrap();
    let pair_win = PairWindow::new().unwrap();
    let about_win = AboutWindow::new().unwrap();
    about_win.set_version(format!("Version {}", env!("CARGO_PKG_VERSION")).into());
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
    }
    {
        let live2 = live.clone();
        let weak = settings_win.as_weak();
        settings_win.on_page_changed(move |i| {
            if let Some(w) = weak.upgrade() {
                fill_settings(&w, &live2.borrow(), i as usize);
            }
        });
        let live = live.clone();
        settings_win.on_toggled(move |id, on| live.borrow_mut().set_setting(id.as_str(), on));
    }
    {
        let live2 = live.clone();
        let weak = history_win.as_weak();
        history_win.on_query_changed(move |q| {
            if let Some(w) = weak.upgrade() {
                let l = live2.borrow();
                w.set_rows(ModelRc::new(VecModel::from(history_rows(&l, q.as_str(), &l.finished_snapshot()))));
            }
        });
        let live = live.clone();
        let weak = history_win.as_weak();
        history_win.on_clear_all(move || {
            live.borrow_mut().clear_history();
            if let Some(w) = weak.upgrade() {
                w.set_rows(ModelRc::new(VecModel::from(Vec::<HistoryRow>::new())));
                w.set_summary("Historique vidé".into());
            }
        });
    }
    {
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

    {
        let (upd, weak) = (upd.clone(), update_win.as_weak());
        settings_win.on_check_updates(move || {
            updater::spawn_check(upd.clone());
            if let Some(w) = weak.upgrade() {
                let _ = w.show();
            }
        });
    }
    {
        let (live, weak) = (live.clone(), pair_win.as_weak());
        pair_win.on_unpair(move || {
            live.borrow_mut().unpair_all();
            if let Some(w) = weak.upgrade() {
                fill_pair(&w, &mut live.borrow_mut());
            }
        });
        let weak = pair_win.as_weak();
        pair_win.on_close_window(move || {
            if let Some(w) = weak.upgrade() {
                let _ = w.hide();
            }
        });
    }
    let open_pair = {
        let (live, weak) = (live.clone(), pair_win.as_weak());
        move || {
            if let Some(w) = weak.upgrade() {
                fill_pair(&w, &mut live.borrow_mut());
                let _ = w.show();
            }
        }
    };
    {
        let op = open_pair.clone();
        settings_win.on_pair(move || op());
    }
    let open_settings = {
        let live = live.clone();
        let weak = settings_win.as_weak();
        move || {
            if let Some(w) = weak.upgrade() {
                fill_settings(&w, &live.borrow(), 0);
                w.set_pages(ModelRc::new(VecModel::from(settings_ui::PAGES.iter().map(|p| slint::SharedString::from(*p)).collect::<Vec<_>>())));
                let _ = w.show();
            }
        }
    };
    let open_history = {
        let live = live.clone();
        let weak = history_win.as_weak();
        move || {
            if let Some(w) = weak.upgrade() {
                let l = live.borrow();
                let rows = history_rows(&l, "", &l.finished_snapshot());
                w.set_summary(format!("{} tâches terminées", rows.len()).into());
                w.set_query("".into());
                w.set_rows(ModelRc::new(VecModel::from(rows)));
                let _ = w.show();
            }
        }
    };
    {
        let (os, oh) = (open_settings.clone(), open_history.clone());
        panel.on_open_settings(move || os());
        panel.on_open_history(move || oh());
        let live = live.clone();
        let weak = panel.as_weak();
        panel.on_toggle_pin(move || {
            if let Some(p) = weak.upgrade() {
                let on = !p.get_pinned();
                p.set_pinned(on);
                live.borrow_mut().set_setting("panel_pinned", on);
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
    if let Some(i) = args.iter().position(|a| a.starts_with("--render")) {
        let kind = args[i].trim_start_matches("--render").trim_start_matches('-').to_string();
        let out = args.get(i + 1).cloned().unwrap_or_else(|| "capture.png".into());
        let delay = std::env::var("BGW_RENDER_MS").ok().and_then(|v| v.parse().ok()).unwrap_or(if kind.is_empty() { 8000 } else { 1500 });
        match kind.as_str() {
            "settings" => open_settings(),
            "history" => open_history(),
            "toast" => {
                toast.set_heading("Terminé : Installation de torch".into());
                toast.set_text("réussi · durée 3:12".into());
                let _ = toast.show();
            }
            "pair" => {
                // Exemple : la capture ne touche ni aux réglages ni à la clé réelle.
                let link = bgwatch_rs::phone::pair_link("a1b2c3d4e5f6", "MON-PC", 47821, &["192.168.1.20".to_string()], &[7u8; 32]);
                if let Some((px, side)) = bgwatch_rs::phone::qr_rgba(&link, 6) {
                    let buf = slint::SharedPixelBuffer::<slint::Rgba8Pixel>::clone_from_slice(&px, side as u32, side as u32);
                    pair_win.set_qr(slint::Image::from_rgba8(buf));
                }
                pair_win.set_status("Connecté : Pixel de Dimitri".into());
                pair_win.set_hint("Rien ne passe par Internet : le code et les échanges restent sur votre réseau.".into());
                let _ = pair_win.show();
            }
            "update" => {
                update_win.set_heading("BgWatch 3.0.0 est disponible".into());
                update_win.set_notes("Réécrit en Rust : plus léger, plus rapide, sans installation de .NET.".into());
                update_win.set_status("Taille : 9 Mo".into());
                let _ = update_win.show();
            }
            _ => {
                let _ = panel.show();
            }
        }
        let (pw, sw, hw, tw, uw, pwin) = (panel.as_weak(), settings_win.as_weak(), history_win.as_weak(), toast.as_weak(), update_win.as_weak(), pair_win.as_weak());
        let t = slint::Timer::default();
        t.start(slint::TimerMode::SingleShot, Duration::from_millis(delay), move || {
            match kind.as_str() {
                "settings" => sw.upgrade().map(|w| snapshot_to(w.window(), &out)),
                "history" => hw.upgrade().map(|w| snapshot_to(w.window(), &out)),
                "toast" => tw.upgrade().map(|w| snapshot_to(w.window(), &out)),
                "update" => uw.upgrade().map(|w| snapshot_to(w.window(), &out)),
                "pair" => pwin.upgrade().map(|w| snapshot_to(w.window(), &out)),
                _ => pw.upgrade().map(|w| snapshot_to(w.window(), &out)),
            };
            let _ = slint::quit_event_loop();
        });
        let live = live.clone();
        let (pw2, startc) = (panel.as_weak(), start);
        let tick = slint::Timer::default();
        tick.start(slint::TimerMode::Repeated, Duration::from_secs(1), move || {
            if let Some(p) = pw2.upgrade() {
                refresh(&p, &mut live.borrow_mut(), &startc);
            }
        });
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

    // Menu du clic droit : 5 entrées.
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

    let open = {
        let weak = panel.as_weak();
        let shown_at = shown_at.clone();
        move |icon: Option<Rect>| {
            if let Some(p) = weak.upgrade() {
                shown_at.set(Instant::now());
                let _ = p.show();
                p.window().with_winit_window(|w| {
                    w.set_skip_taskbar(true);
                    w.focus_window();
                });
                place(&p, icon);
            }
        }
    };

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
    let (os, oh, op) = (open_settings.clone(), open_history.clone(), open_pair.clone());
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
                    open(Some(rect));
                }
            }
        }
        while let Ok(ev) = MenuEvent::receiver().try_recv() {
            if ev.id == id_open {
                open2(None);
            } else if ev.id == id_hist {
                oh();
            } else if ev.id == id_set {
                os();
            } else if ev.id == id_pair {
                op();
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
