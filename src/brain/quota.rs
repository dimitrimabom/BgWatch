//! Estimation du quota sans accès direct au chiffre : la consommation lue dans les journaux est
//! convertie en pourcentage grâce aux relevés réels (rapport « % du quota / dollars équivalent API »).
//! Logique pure, sans fichiers ni horloge. Portage de `QuotaEstimator.cs`.

use super::model::Ts;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum QuotaKind {
    FiveHour,
    SevenDay,
}

/// Un message d'agent lu dans les journaux, avec son coût équivalent API.
#[derive(Debug, Clone)]
pub struct UsageEntry {
    pub id: String,
    pub utc: Ts,
    pub session_id: String,
    pub project: Option<String>,
    pub model: String,
    pub cost: f64,
    pub context_tokens: i64,
}

/// Un chiffre réel relevé dans l'appli (clé « five_hour » ou « seven_day »).
#[derive(Debug, Clone, PartialEq)]
pub struct QuotaReading {
    pub kind: String,
    pub percent: f64,
    pub resets_at: Option<Ts>,
}

/// Instantané du quota à un moment donné.
#[derive(Debug, Clone, PartialEq)]
pub struct QuotaSnapshot {
    pub provider: String,
    pub taken_at: Ts,
    pub plan: Option<String>,
    pub source: Option<String>,
    pub windows: Vec<QuotaReading>,
}

#[derive(Debug, Clone)]
pub struct QuotaWindow {
    pub kind: QuotaKind,
    pub percent: Option<f64>,
    pub estimated: bool,
    pub resets_at: Option<Ts>,
    pub measured_at: Option<Ts>,
    pub local_cost: f64,
    pub limit_at: Option<Ts>,
}

impl QuotaWindow {
    pub fn new(kind: QuotaKind, percent: Option<f64>, resets_at: Option<Ts>) -> Self {
        Self { kind, percent, estimated: false, resets_at, measured_at: None, local_cost: 0.0, limit_at: None }
    }
}

/// Conversation dont chaque message relit un très gros contexte.
#[derive(Debug, Clone, PartialEq)]
pub struct HeavySession {
    pub session_id: String,
    pub project: Option<String>,
    pub context_tokens: i64,
    pub last: Ts,
}

#[derive(Debug, Clone)]
pub struct QuotaReport {
    pub five_hour: QuotaWindow,
    pub seven_day: QuotaWindow,
    pub heavy: Option<HeavySession>,
    pub plan: Option<String>,
    pub has_logs: bool,
    /// Faux : conversion tirée des valeurs par défaut, pas encore de relevé réel.
    pub calibrated: bool,
    pub provider: String,
    pub provider_id: String,
    /// Faux pour un abonnement sans fenêtre de 5 h (Antigravity gratuit : semaine seulement).
    pub has_five_hour: bool,
    /// La seule fenêtre est le mois (Cursor, Copilot) et non la semaine.
    pub monthly: bool,
    /// « planned » (pas encore pris en charge) ou « missing » (pas installé) ; None = carte normale.
    pub unavailable: Option<String>,
}

pub const HEAVY_CONTEXT_TOKENS: i64 = 150_000;
const HEAVY_RECENT_SECS: i64 = 30 * 60;

/// En dessous (dollars consommés sur ce PC dans la fenêtre), un relevé ne sert pas au calibrage :
/// son % vient surtout d'ailleurs (claude.ai, téléphone), et le rapport % / dollar serait faussé.
pub fn min_calibration_cost(k: QuotaKind) -> f64 {
    if k == QuotaKind::FiveHour { 1.0 } else { 2.0 }
}

/// Le % hebdomadaire monte lentement : un relevé de 1 % suffit déjà à donner un ordre de grandeur.
fn min_calibration_percent(k: QuotaKind) -> f64 {
    if k == QuotaKind::FiveHour { 3.0 } else { 1.0 }
}

pub fn length(k: QuotaKind) -> i64 {
    if k == QuotaKind::FiveHour { 5 * 3600 } else { 7 * 86400 }
}

pub fn key(k: QuotaKind) -> &'static str {
    if k == QuotaKind::FiveHour { "five_hour" } else { "seven_day" }
}

/// Points de % par dollar équivalent API quand aucun relevé réel ne permet encore de calibrer.
/// Mesuré sur un abonnement Pro (décembre 2026) ; Max 5x et 20x ont des limites 5 et 20 fois plus hautes.
pub fn default_ratio(kind: QuotaKind, plan: Option<&str>) -> Option<f64> {
    let pro = if kind == QuotaKind::FiveHour { 4.6 } else { 0.77 };
    match plan {
        None => None,
        Some("Max 5x") => Some(pro / 5.0),
        Some("Max 20x") => Some(pro / 20.0),
        Some(_) => Some(pro),
    }
}

/// Estimation pour Claude, avec le rapport par défaut de son abonnement.
pub fn compute(entries: &[UsageEntry], snapshots: &[QuotaSnapshot], now: Ts, plan: Option<&str>) -> QuotaReport {
    compute_for("claude", entries, snapshots, now, true, plan, &default_ratio)
}

/// `provider` : seuls les relevés de ce fournisseur comptent. `defaults` : rapport % / dollar sans relevé.
pub fn compute_for(
    provider: &str,
    entries: &[UsageEntry],
    snapshots: &[QuotaSnapshot],
    now: Ts,
    has_logs: bool,
    plan: Option<&str>,
    defaults: &dyn Fn(QuotaKind, Option<&str>) -> Option<f64>,
) -> QuotaReport {
    let mut mine: Vec<QuotaSnapshot> = snapshots.iter().filter(|s| s.provider == provider).cloned().collect();
    mine.sort_by_key(|s| s.taken_at);
    let plan: Option<String> = mine.iter().rev().find_map(|s| s.plan.clone()).or_else(|| plan.map(String::from));
    let calibrated = ratio(QuotaKind::FiveHour, entries, &mine).is_some() || ratio(QuotaKind::SevenDay, entries, &mine).is_some();
    QuotaReport {
        five_hour: window(QuotaKind::FiveHour, entries, &mine, now, defaults(QuotaKind::FiveHour, plan.as_deref())),
        seven_day: window(QuotaKind::SevenDay, entries, &mine, now, defaults(QuotaKind::SevenDay, plan.as_deref())),
        heavy: heavy(entries, now),
        plan,
        has_logs,
        calibrated,
        provider: if provider == "claude" { "Claude".into() } else { provider.to_string() },
        provider_id: provider.to_string(),
        has_five_hour: true,
        monthly: false,
        unavailable: None,
    }
}

fn cost_between(entries: &[UsageEntry], from: Ts, to: Ts, from_exclusive: bool) -> f64 {
    entries
        .iter()
        .filter(|e| (if from_exclusive { e.utc > from } else { e.utc >= from }) && e.utc <= to)
        .map(|e| e.cost)
        .sum()
}

/// Rapport « points de % par dollar » des derniers relevés utilisables, pondéré par leur consommation
/// (Σ % / Σ $) : un relevé où ce PC a beaucoup consommé pèse plus qu'un relevé presque vide.
pub fn ratio(kind: QuotaKind, entries: &[UsageEntry], snapshots: &[QuotaSnapshot]) -> Option<f64> {
    let mut used: Vec<(f64, f64)> = Vec::new();
    for s in snapshots {
        let Some(w) = s.windows.iter().find(|x| x.kind == key(kind)) else { continue };
        let Some(reset) = w.resets_at else { continue };
        if w.percent < min_calibration_percent(kind) {
            continue;
        }
        let start = reset - length(kind);
        let cost = cost_between(entries, start, s.taken_at, false);
        if cost < min_calibration_cost(kind) {
            continue;
        }
        used.push((w.percent, cost));
    }
    if used.is_empty() {
        return None;
    }
    let last = &used[used.len().saturating_sub(5)..];
    Some(last.iter().map(|u| u.0).sum::<f64>() / last.iter().map(|u| u.1).sum::<f64>())
}

/// La fenêtre de 5 h démarre à l'heure pile qui précède le premier message.
pub fn floor_hour(t: Ts) -> Ts {
    t - t.rem_euclid(3600)
}

fn window(kind: QuotaKind, entries: &[UsageEntry], snaps: &[QuotaSnapshot], now: Ts, fallback: Option<f64>) -> QuotaWindow {
    let mut ratio = ratio(kind, entries, snaps).or(fallback);
    let latest = snaps.iter().rev().find(|s| s.windows.iter().any(|w| w.kind == key(kind)));
    let reading = latest.and_then(|s| s.windows.iter().find(|w| w.kind == key(kind)));
    let len = length(kind);

    if let (Some(l), Some(rd)) = (latest, reading) {
        // Dernier relevé encore valable : on part de son chiffre et on ajoute ce qui a été consommé depuis.
        if let Some(r0) = rd.resets_at {
            if now < r0 {
                let since = cost_between(entries, l.taken_at, now, true);
                let added = since > 0.0 && ratio.is_some();
                let pct = rd.percent + if added { ratio.unwrap() * since } else { 0.0 };
                let start = r0 - len;
                return QuotaWindow {
                    kind,
                    percent: Some(pct),
                    estimated: added,
                    resets_at: Some(r0),
                    measured_at: Some(l.taken_at),
                    local_cost: cost_between(entries, start, now, false),
                    limit_at: limit_at(pct, start, now, r0),
                };
            }
        }
        // Relevé de l'appli de bureau sans heure de remise à zéro : chiffre exact, affiché tel quel (6 h au plus).
        if l.source.as_deref() == Some("desktop") && rd.resets_at.is_none() && now - l.taken_at < 6 * 3600 {
            return QuotaWindow {
                kind,
                percent: Some(rd.percent),
                estimated: false,
                resets_at: None,
                measured_at: Some(l.taken_at),
                local_cost: cost_between(entries, now - len, now, false),
                limit_at: None,
            };
        }
    }

    // Sinon, la fenêtre en cours est déduite des journaux.
    let anchor = reading.and_then(|r| r.resets_at);
    let (w_start, w_end): (Ts, Option<Ts>) = if kind == QuotaKind::SevenDay {
        match anchor {
            Some(a) => {
                let mut r = a;
                while r <= now {
                    r += len;
                }
                (r - len, Some(r))
            }
            None => (now - len, None),
        }
    } else {
        // La fenêtre de 5 h démarre au premier message qui suit la fin de la précédente.
        let mut t = anchor.unwrap_or(now - len);
        let mut found = (now, None);
        while let Some(first) = entries.iter().find(|e| e.utc >= t && e.utc <= now) {
            let start = floor_hour(first.utc);
            let end = start + len;
            if end > now {
                found = (start, Some(end));
                break;
            }
            t = end;
        }
        found
    };
    let cost = cost_between(entries, w_start, now, false);
    // Semaine sans date de remise à zéro connue : la fenêtre est fixe, pas glissante ; 7 jours glissants
    // mêleraient la semaine précédente. On montre alors la consommation, pas un pourcentage.
    if kind == QuotaKind::SevenDay && anchor.is_none() {
        ratio = None;
    }
    let p = match ratio {
        Some(k) => Some(k * cost),
        None if cost == 0.0 && anchor.is_some() => Some(0.0),
        None => None,
    };
    QuotaWindow {
        kind,
        percent: p,
        estimated: true,
        resets_at: w_end,
        measured_at: None,
        local_cost: cost,
        limit_at: match (p, w_end) {
            (Some(pp), Some(we)) => limit_at(pp, w_start, now, we),
            _ => None,
        },
    }
}

/// Au rythme moyen depuis le début de la fenêtre, quand la limite serait-elle atteinte (avant la remise à zéro) ?
pub fn limit_at(percent: f64, start: Ts, now: Ts, reset: Ts) -> Option<Ts> {
    if percent >= 100.0 {
        return Some(now);
    }
    let elapsed = (now - start) as f64;
    // Trop tôt pour parler de rythme : au moins 15 % de la fenêtre écoulée et un quart du quota consommé.
    if elapsed < 0.15 * (reset - start) as f64 || percent < 25.0 {
        return None;
    }
    let rate = percent / elapsed;
    let at = now + ((100.0 - percent) / rate).round() as i64;
    if at < reset { Some(at) } else { None }
}

fn heavy(entries: &[UsageEntry], now: Ts) -> Option<HeavySession> {
    // Dernier message de chaque conversation récente, dans l'ordre de première apparition.
    let mut latest: Vec<&UsageEntry> = Vec::new();
    for e in entries.iter().filter(|e| now - e.utc <= HEAVY_RECENT_SECS && !e.session_id.is_empty()) {
        match latest.iter_mut().find(|x| x.session_id == e.session_id) {
            Some(slot) => {
                if e.utc >= slot.utc {
                    *slot = e;
                }
            }
            None => latest.push(e),
        }
    }
    let mut best: Option<&UsageEntry> = None;
    for e in latest.into_iter().filter(|e| e.context_tokens >= HEAVY_CONTEXT_TOKENS) {
        if best.is_none_or(|b| e.context_tokens > b.context_tokens) {
            best = Some(e);
        }
    }
    best.map(|e| HeavySession { session_id: e.session_id.clone(), project: e.project.clone(), context_tokens: e.context_tokens, last: e.utc })
}

#[cfg(test)]
mod tests {
    use super::*;

    /// 2026-12-19 08:00:00 UTC
    const T0: Ts = 1_797_667_200;
    const H: i64 = 3600;
    const D: i64 = 86400;

    fn e(t: Ts, cost: f64) -> UsageEntry {
        entry(t, cost, "s1", 10_000)
    }

    fn entry(t: Ts, cost: f64, session: &str, ctx: i64) -> UsageEntry {
        UsageEntry {
            id: format!("{t}-{cost}"),
            utc: t,
            session_id: session.into(),
            project: Some(r"C:\Dev\proj".into()),
            model: "claude-opus-5-5".into(),
            cost,
            context_tokens: ctx,
        }
    }

    fn snap(at: Ts, five: f64, five_reset: Ts, week: f64, week_reset: Ts) -> QuotaSnapshot {
        QuotaSnapshot {
            provider: "claude".into(),
            taken_at: at,
            plan: Some("Pro".into()),
            source: Some("manual".into()),
            windows: vec![
                QuotaReading { kind: "five_hour".into(), percent: five, resets_at: Some(five_reset) },
                QuotaReading { kind: "seven_day".into(), percent: week, resets_at: Some(week_reset) },
            ],
        }
    }

    fn near(a: f64, b: f64) {
        assert!((a - b).abs() < 1e-6, "{a} différent de {b}");
    }

    #[test]
    fn without_reading_shows_only_local_cost() {
        let r = compute(&[e(T0 - 1800, 1.5)], &[], T0, None);
        assert_eq!(r.five_hour.percent, None);
        near(r.five_hour.local_cost, 1.5);
        assert_eq!(r.five_hour.resets_at, Some(T0 - H + 5 * H)); // début arrondi à l'heure pile
    }

    #[test]
    fn fresh_reading_is_shown_as_measured() {
        let s = snap(T0, 12.0, T0 + 2 * H, 2.0, T0 + 6 * D);
        let r = compute(&[e(T0 - 2 * H, 1.0)], &[s], T0 + 60, None);
        assert_eq!(r.five_hour.percent, Some(12.0));
        assert!(!r.five_hour.estimated);
        assert_eq!(r.five_hour.measured_at, Some(T0));
        assert_eq!(r.plan.as_deref(), Some("Pro"));
    }

    #[test]
    fn adds_usage_since_reading_with_calibrated_ratio() {
        // 10 $ dans la fenêtre au moment du relevé à 20 % → 2 points par dollar.
        let entries = vec![e(T0 - 2 * H, 10.0), e(T0 + 1800, 5.0)];
        let s = snap(T0, 20.0, T0 + 3 * H, 4.0, T0 + 5 * D);
        let r = compute(&entries, &[s], T0 + H, None);
        assert!(r.five_hour.estimated);
        near(r.five_hour.percent.unwrap(), 30.0);
        near(r.five_hour.local_cost, 15.0);
    }

    #[test]
    fn small_readings_are_not_used_for_calibration() {
        let s = snap(T0, 2.0, T0 + 3 * H, 0.5, T0 + 5 * D);
        assert_eq!(ratio(QuotaKind::FiveHour, &[e(T0 - H, 10.0)], &[s]), None);
        let s2 = snap(T0, 50.0, T0 + 3 * H, 10.0, T0 + 5 * D);
        assert_eq!(ratio(QuotaKind::FiveHour, &[e(T0 - H, 0.01)], &[s2]), None);
    }

    /// Cas réel du 19/12/2026 : relevé à 12 % alors que ce PC n'avait consommé que 0,51 $.
    /// L'ancien calcul affichait ≈ 100 % pour 4,44 $ d'Opus, quand Claude disait 14 %.
    #[test]
    fn reading_mostly_made_elsewhere_does_not_inflate_the_estimate() {
        let day = T0 - 8 * H;
        let h = |x: f64| day + (x * 3600.0) as i64;
        let mut entries = vec![e(h(5.5), 0.51)];
        let morning = snap(h(7.72), 12.0, h(10.0), 2.0, day + 7 * D + 5 * H);
        entries.push(e(h(10.15), 2.0));
        entries.push(e(h(10.45), 2.44));
        let now = h(10.5);

        let r = compute(&entries, &[morning.clone()], now, Some("Pro"));
        assert!(!r.calibrated); // 0,51 $ : trop peu pour calibrer
        near(r.five_hour.percent.unwrap(), 4.44 * default_ratio(QuotaKind::FiveHour, Some("Pro")).unwrap()); // ≈ 20 %, pas 104 %
        assert_eq!(r.five_hour.resets_at, Some(day + 15 * H));
        assert_eq!(r.five_hour.measured_at, None); // le relevé du matin est d'une fenêtre terminée

        // L'utilisateur recopie les vrais chiffres (14 %) : le calcul se recale aussitôt dessus.
        let real = snap(now, 14.0, day + 15 * H, 9.0, day + 7 * D + 5 * H);
        entries.push(e(now + 1200, 1.0));
        let after = compute(&entries, &[morning.clone(), real.clone()], now + 1800, Some("Pro"));
        assert!(after.calibrated);
        near(ratio(QuotaKind::FiveHour, &entries, &[morning, real]).unwrap(), 14.0 / 4.44);
        near(after.five_hour.percent.unwrap(), 14.0 + 14.0 / 4.44);
    }

    #[test]
    fn ratio_weights_readings_by_their_consumption() {
        // 10 % pour 2 $ puis 40 % pour 20 $ : (10 + 40) / (2 + 20), pas la médiane des deux rapports.
        let entries = vec![e(T0 - H, 2.0), e(T0 + 5 * H, 20.0)];
        let a = snap(T0, 10.0, T0 + 4 * H, 1.0, T0 + 5 * D);
        let b = snap(T0 + 6 * H, 40.0, T0 + 9 * H, 5.0, T0 + 5 * D);
        near(ratio(QuotaKind::FiveHour, &entries, &[a, b]).unwrap(), 50.0 / 22.0);
    }

    #[test]
    fn after_reset_new_five_hour_window_starts_at_next_message() {
        let entries = vec![e(T0 - 2 * H, 10.0), e(T0 + 2 * H, 3.0), e(T0 + 6 * H, 1.0)];
        let s = snap(T0, 20.0, T0 + 3 * H, 4.0, T0 + 5 * D);
        let r = compute(&entries, &[s], T0 + 7 * H, None);
        assert_eq!(r.five_hour.resets_at, Some(T0 + 11 * H));
        near(r.five_hour.local_cost, 1.0);
        near(r.five_hour.percent.unwrap(), 2.0);
    }

    #[test]
    fn weekly_reset_rolls_forward_by_seven_days() {
        let reset = T0 + D;
        let s = snap(T0, 20.0, T0 + 3 * H, 10.0, reset);
        let r = compute(&[], &[s], T0 + 2 * D, None);
        assert_eq!(r.seven_day.resets_at, Some(reset + 7 * D));
        assert_eq!(r.seven_day.percent, Some(0.0));
    }

    #[test]
    fn projects_limit_before_reset() {
        // 50 % en 1 h, remise à zéro dans 4 h → limite dans 1 h.
        let at = limit_at(50.0, T0, T0 + H, T0 + 5 * H).unwrap();
        assert!((at - (T0 + 2 * H)).abs() <= 1);
        assert_eq!(limit_at(10.0, T0, T0 + H, T0 + 5 * H), None);
        assert_eq!(limit_at(50.0, T0, T0 + 1200, T0 + 5 * H), None);
        assert_eq!(limit_at(7.0, T0, T0 + 5 * H, T0 + 7 * D), None);
    }

    #[test]
    fn flags_heavy_recent_conversation() {
        let entries = vec![
            entry(T0 - 300, 1.0, "big", 180_000),
            entry(T0 - 240, 1.0, "small", 20_000),
            entry(T0 - 2 * H, 1.0, "old", 500_000),
        ];
        let r = compute(&entries, &[], T0, None);
        assert_eq!(r.heavy.map(|h| h.session_id).as_deref(), Some("big"));
    }

    #[test]
    fn plan_gives_rough_estimate_before_any_reading() {
        let entries = vec![e(T0 - 1800, 2.0)];
        let pro = compute(&entries, &[], T0, Some("Pro"));
        assert!(!pro.calibrated);
        near(pro.five_hour.percent.unwrap(), 2.0 * default_ratio(QuotaKind::FiveHour, Some("Pro")).unwrap());
        let max = compute(&entries, &[], T0, Some("Max 20x"));
        near(max.five_hour.percent.unwrap(), pro.five_hour.percent.unwrap() / 20.0);
        assert_eq!(compute(&entries, &[], T0, None).five_hour.percent, None);
        assert_eq!(pro.seven_day.percent, None); // semaine : remise à zéro inconnue
    }
}
