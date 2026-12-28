//! Les trois sources du chiffre exact de Claude : barre d'état de Claude Code, historique de l'appli
//! de bureau, réponse de l'adresse d'usage OAuth. Seule la lecture et l'analyse sont ici (pas
//! d'accès réseau). Portage de `ClaudeStatusLine.cs`, `ClaudeDesktopUsage.cs`, `ClaudeOAuthUsage.cs`.

use serde_json::Value;

use super::model::Ts;
use super::quota::{floor_hour, QuotaReading, QuotaSnapshot};
use super::snapshots::parse_ts;

fn percent_in_range(v: &Value) -> Option<f64> {
    v.as_f64().filter(|d| (0.0..=1000.0).contains(d))
}

/// Date de remise à zéro de la barre d'état : secondes Unix (ou millisecondes) ou date ISO.
fn status_time(v: &Value) -> Option<Ts> {
    if let Some(s) = v.as_f64() {
        let secs = if s > 1e11 { s / 1000.0 } else { s };
        return Some(secs as Ts);
    }
    v.as_str().and_then(parse_ts)
}

/// Relevé tiré du JSON de la barre d'état ; None s'il n'y a pas de limites (clé API, etc.).
pub fn parse_statusline(json: &str, now: Ts) -> Option<QuotaSnapshot> {
    let root: Value = serde_json::from_str(json).ok()?;
    let rl = root.get("rate_limits").filter(|r| r.is_object())?;
    let mut windows = Vec::new();
    for key in ["five_hour", "seven_day"] {
        let Some(w) = rl.get(key).filter(|w| w.is_object()) else { continue };
        let Some(pct) = w.get("used_percentage").and_then(Value::as_f64) else { continue };
        windows.push(QuotaReading { kind: key.into(), percent: pct, resets_at: w.get("resets_at").and_then(status_time) });
    }
    snapshot("statusline", now, windows)
}

fn snapshot(source: &str, at: Ts, windows: Vec<QuotaReading>) -> Option<QuotaSnapshot> {
    if windows.is_empty() {
        return None;
    }
    Some(QuotaSnapshot { provider: "claude".into(), taken_at: at, plan: None, source: Some(source.into()), windows })
}

pub const DESKTOP_SOURCE: &str = "desktop";

struct Sample {
    at: Ts,
    five: Option<f64>,
    week: Option<f64>,
}

/// Dernier relevé de `plan-usage-history.json` (appli de bureau). L'heure de remise à zéro de la
/// session de 5 h est déduite ; celle de la semaine vient d'un relevé précédent de la barre d'état.
pub fn parse_desktop(json: &str, prior: &[QuotaSnapshot], now: Ts) -> Option<QuotaSnapshot> {
    let root: Value = serde_json::from_str(json).ok()?;
    let arr = root.get("samples")?.as_array()?;
    let mut s: Vec<Sample> = arr
        .iter()
        .filter_map(|e| {
            let ms = e.get("t")?.as_f64()?;
            let u = e.get("u").filter(|u| u.is_object())?;
            Some(Sample {
                at: (ms / 1000.0).floor() as Ts,
                five: u.get("fh").and_then(percent_in_range),
                week: u.get("sd").and_then(percent_in_range),
            })
        })
        .collect();
    s.sort_by_key(|x| x.at);
    if s.is_empty() || s[s.len() - 1].at > now + 300 {
        return None;
    }
    let last = &s[s.len() - 1];
    let mut windows = Vec::new();

    // Session de 5 h : elle démarre à l'heure pile qui précède le premier message ; le premier relevé
    // non nul de la série qui monte est le plus proche de ce premier message.
    if let Some(fh) = last.five {
        let mut i = s.len() - 1;
        while i > 0 && s[i - 1].five.is_some_and(|p| Some(p) <= s[i].five) {
            i -= 1;
        }
        let mut j = i;
        while j < s.len() && s[j].five.unwrap_or(0.0) <= 0.0 {
            j += 1;
        }
        if fh > 0.0 && j < s.len() {
            let reset = floor_hour(s[j].at - 7 * 60) + 5 * 3600;
            if reset > now {
                windows.push(QuotaReading { kind: "five_hour".into(), percent: fh, resets_at: Some(reset) });
            }
        }
    }

    // Semaine : la remise à zéro d'un relevé précédent (barre d'état) fait foi, avancée de 7 jours en 7 jours.
    if let Some(sd) = last.week {
        let anchor = prior
            .iter()
            .filter(|x| x.provider == "claude" && x.source.as_deref() != Some(DESKTOP_SOURCE))
            .flat_map(|x| x.windows.iter())
            .filter(|w| w.kind == "seven_day")
            .filter_map(|w| w.resets_at)
            .max();
        let reset = anchor.map(|mut r| {
            while r <= last.at {
                r += 7 * 86400;
            }
            r
        });
        windows.push(QuotaReading { kind: "seven_day".into(), percent: sd, resets_at: reset });
    }
    snapshot(DESKTOP_SOURCE, last.at, windows)
}

/// Relevé tiré de la réponse de l'adresse d'usage OAuth ; None si ni 5 h ni semaine.
pub fn parse_oauth(json: &str, now: Ts) -> Option<QuotaSnapshot> {
    let root: Value = serde_json::from_str(json).ok()?;
    let mut windows = Vec::new();
    for key in ["five_hour", "seven_day"] {
        let Some(w) = root.get(key).filter(|w| w.is_object()) else { continue };
        let Some(pct) = w.get("utilization").and_then(percent_in_range) else { continue };
        let reset = w.get("resets_at").and_then(Value::as_str).and_then(parse_ts);
        windows.push(QuotaReading { kind: key.into(), percent: pct, resets_at: reset });
    }
    snapshot("oauth", now, windows)
}

/// Jeton d'accès de Claude Code ; None s'il n'y en a pas ou s'il a expiré (marge d'une minute).
pub fn read_token(credentials_json: &str, now: Ts) -> Option<String> {
    let root: Value = serde_json::from_str(credentials_json).ok()?;
    let o = root.get("claudeAiOauth").filter(|o| o.is_object())?;
    let token = o.get("accessToken")?.as_str()?;
    if let Some(ms) = o.get("expiresAt").and_then(Value::as_f64) {
        if (ms / 1000.0) as Ts <= now + 60 {
            return None;
        }
    }
    (!token.is_empty()).then(|| token.to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    const NOW: Ts = 1_798_286_400; // 2026-12-26 12:00:00 UTC
    const H: Ts = 3600;

    fn desktop_json(samples: &[(Ts, i64, i64)]) -> String {
        let items: Vec<String> = samples
            .iter()
            .map(|(t, fh, sd)| format!(r#"{{"t":{},"org":"o","u":{{"fh":{fh},"sd":{sd}}}}}"#, t * 1000))
            .collect();
        format!(r#"{{"version":2,"samples":[{}]}}"#, items.join(","))
    }

    #[test]
    fn statusline_reads_epoch_and_iso_resets() {
        let j = r#"{"rate_limits":{"five_hour":{"used_percentage":23.5,"resets_at":1797674400},"seven_day":{"used_percentage":4,"resets_at":"2026-12-26T05:00:00Z"}}}"#;
        let s = parse_statusline(j, NOW).unwrap();
        assert_eq!(s.source.as_deref(), Some("statusline"));
        assert_eq!(s.windows[0].percent, 23.5);
        assert_eq!(s.windows[0].resets_at, Some(1_797_674_400));
        assert_eq!(s.windows[1].resets_at, Some(1_798_261_200));
        assert!(parse_statusline(r#"{"model":"x"}"#, NOW).is_none());
        assert!(parse_statusline("pas du json", NOW).is_none());
    }

    #[test]
    fn desktop_latest_sample_gives_exact_percents_and_a_five_hour_reset() {
        // La session a monté de 3 à 40 % depuis 10:10 ; la fenêtre a démarré à 10:00, remise à zéro à 15:00.
        let j = desktop_json(&[(NOW - 3 * H, 0, 20), (NOW - 110 * 60, 3, 20), (NOW - 15 * 60, 40, 22)]);
        let s = parse_desktop(&j, &[], NOW).unwrap();
        assert_eq!(s.source.as_deref(), Some("desktop"));
        assert_eq!(s.taken_at, NOW - 15 * 60);
        let five = s.windows.iter().find(|w| w.kind == "five_hour").unwrap();
        assert_eq!(five.percent, 40.0);
        assert_eq!(five.resets_at, Some(NOW + 3 * H));
        let week = s.windows.iter().find(|w| w.kind == "seven_day").unwrap();
        assert_eq!(week.percent, 22.0);
        assert_eq!(week.resets_at, None);
    }

    #[test]
    fn desktop_week_reset_comes_from_an_earlier_statusline_reading() {
        let anchor = NOW - 10 * 86400 + 7 * 60; // 2026-12-16 11:07 UTC
        let prior = [QuotaSnapshot {
            provider: "claude".into(),
            taken_at: NOW - 9 * 86400,
            plan: None,
            source: Some("statusline".into()),
            windows: vec![QuotaReading { kind: "seven_day".into(), percent: 10.0, resets_at: Some(anchor) }],
        }];
        let s = parse_desktop(&desktop_json(&[(NOW - 15 * 60, 0, 30)]), &prior, NOW).unwrap();
        let reset = s.windows.iter().find(|w| w.kind == "seven_day").unwrap().resets_at;
        assert_eq!(reset, Some(anchor + 14 * 86400)); // 2026-12-30 11:07 UTC
    }

    #[test]
    fn desktop_finished_five_hour_window_is_left_out() {
        let s = parse_desktop(&desktop_json(&[(NOW - 8 * H, 50, 30)]), &[], NOW).unwrap();
        assert!(s.windows.iter().all(|w| w.kind != "five_hour"));
    }

    #[test]
    fn desktop_unexpected_content_gives_nothing() {
        assert!(parse_desktop("{}", &[], NOW).is_none());
        assert!(parse_desktop(r#"{"samples":[{"x":1}]}"#, &[], NOW).is_none());
    }

    #[test]
    fn oauth_reads_both_windows() {
        let j = r#"{"five_hour":{"utilization":42.5,"resets_at":"2026-12-26T15:00:00+00:00"},"seven_day":{"utilization":9,"resets_at":"2026-12-30T11:07:00Z"}}"#;
        let s = parse_oauth(j, NOW).unwrap();
        assert_eq!(s.provider, "claude");
        assert_eq!(s.source.as_deref(), Some("oauth"));
        assert_eq!(s.windows.len(), 2);
        assert_eq!(s.windows[0].percent, 42.5);
        assert_eq!(s.windows[0].resets_at, Some(NOW + 3 * H));
        assert_eq!(s.windows[1].percent, 9.0);
        assert!(parse_oauth(r#"{"five_hour":null,"seven_day":null}"#, NOW).is_none());
    }

    #[test]
    fn token_is_read_only_when_valid() {
        let ok = format!(r#"{{"claudeAiOauth":{{"accessToken":"abc","expiresAt":{}}}}}"#, (NOW + 2 * H) * 1000);
        let old = format!(r#"{{"claudeAiOauth":{{"accessToken":"abc","expiresAt":{}}}}}"#, (NOW - 2 * H) * 1000);
        assert_eq!(read_token(&ok, NOW).as_deref(), Some("abc"));
        assert_eq!(read_token(&old, NOW), None);
        assert_eq!(read_token("{}", NOW), None);
    }
}
