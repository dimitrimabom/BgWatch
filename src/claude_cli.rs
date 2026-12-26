//! Les deux commandes que Claude Code et l'installateur appellent sur `BgWatch.exe` :
//! `--statusline` (barre d'état de Claude Code : relevé exact du quota) et `--remove-claude-hook`
//! (désinstallation : retire de `~/.claude/settings.json` ce que BgWatch y avait mis).
//! Sans elles, une version déjà configurée ouvrirait l'appli à chaque rafraîchissement de Claude Code.

use std::io::{Read, Write};
use std::path::PathBuf;

use serde_json::Value;

use crate::brain::quota::{QuotaReading, QuotaSnapshot};
use crate::brain::settings::Settings;
use crate::brain::snapshots;

pub const STATUSLINE: &str = "--statusline";
pub const REMOVE_HOOK: &str = "--remove-claude-hook";
const MARKER: &str = ".bgwatch\\hooks";

fn claude_dir() -> Option<PathBuf> {
    match std::env::var("CLAUDE_CONFIG_DIR") {
        Ok(d) if !d.is_empty() => Some(PathBuf::from(d)),
        _ => std::env::var("USERPROFILE").ok().map(|p| PathBuf::from(p).join(".claude")),
    }
}

fn time(v: &Value) -> Option<i64> {
    match v {
        Value::Number(n) => n.as_f64().map(|s| if s > 1e11 { (s / 1000.0) as i64 } else { s as i64 }),
        Value::String(s) => chrono::DateTime::parse_from_rfc3339(s).ok().map(|d| d.timestamp()),
        _ => None,
    }
}

/// Relevé tiré du JSON de la barre d'état ; None s'il n'y a pas de limites (clé API, première réponse pas encore reçue…).
pub fn parse_statusline(json: &str, now: i64) -> Option<QuotaSnapshot> {
    let v: Value = serde_json::from_str(json).ok()?;
    let rl = v.get("rate_limits")?.as_object()?;
    let mut windows = Vec::new();
    for kind in ["five_hour", "seven_day"] {
        let Some(w) = rl.get(kind).and_then(|w| w.as_object()) else { continue };
        let Some(percent) = w.get("used_percentage").and_then(|p| p.as_f64()) else { continue };
        windows.push(QuotaReading { kind: kind.into(), percent, resets_at: w.get("resets_at").and_then(time) });
    }
    (!windows.is_empty()).then(|| QuotaSnapshot { provider: "claude".into(), taken_at: now, plan: None, source: Some("statusline".into()), windows })
}

fn line(s: &QuotaSnapshot) -> String {
    s.windows.iter().map(|w| format!("{}{:.0} %", if w.kind == "five_hour" { "5 h " } else { "semaine " }, w.percent)).collect::<Vec<_>>().join(" · ")
}

/// Appelé par Claude Code : lit le JSON sur l'entrée standard, dépose le relevé, écrit la ligne d'état.
pub fn run_statusline() {
    let mut text = String::new();
    let _ = std::io::stdin().read_to_string(&mut text);
    let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs() as i64).unwrap_or(0);
    let mut out = String::new();
    if let Some(snap) = parse_statusline(&text, now) {
        if let Some(dir) = Settings::default_dir() {
            let _ = snapshots::drop_inbox(&dir, &snap);
        }
        out = line(&snap);
    }
    let _ = std::io::stdout().write_all(out.as_bytes());
}

fn is_ours(entry: &Value) -> bool {
    entry["hooks"].as_array().is_some_and(|hs| hs.iter().any(|h| h["command"].as_str().is_some_and(|c| c.contains(MARKER))))
}

/// Retire nos hooks et notre barre d'état d'un réglage de Claude Code ; None si rien à changer.
pub fn strip_ours(mut root: Value) -> Option<Value> {
    let mut changed = false;
    if let Some(hooks) = root.get_mut("hooks").and_then(|h| h.as_object_mut()) {
        for name in ["PreToolUse", "Notification"] {
            if let Some(arr) = hooks.get_mut(name).and_then(|a| a.as_array_mut()) {
                let before = arr.len();
                arr.retain(|e| !is_ours(e));
                changed |= arr.len() != before;
                if arr.is_empty() {
                    hooks.remove(name);
                }
            }
        }
        if hooks.is_empty() {
            root.as_object_mut()?.remove("hooks");
        }
    }
    let ours_status = root["statusLine"]["command"].as_str().is_some_and(|c| c.contains(STATUSLINE) && c.to_lowercase().contains("bgwatch"));
    if ours_status {
        root.as_object_mut()?.remove("statusLine");
        changed = true;
    }
    changed.then_some(root)
}

/// Désinstallation : sauvegarde `settings.json` puis le réécrit sans BgWatch. Un fichier illisible n'est jamais touché.
pub fn remove_claude_hook() {
    let Some(path) = claude_dir().map(|d| d.join("settings.json")) else { return };
    let Ok(text) = std::fs::read_to_string(&path) else { return };
    let Ok(root) = serde_json::from_str::<Value>(&text) else { return };
    if let Some(new) = strip_ours(root) {
        let _ = std::fs::copy(&path, path.with_extension("json.bgwatch-backup"));
        let tmp = path.with_extension("json.bgwatch-tmp");
        if std::fs::write(&tmp, serde_json::to_string_pretty(&new).unwrap_or_default()).is_ok() {
            let _ = std::fs::rename(tmp, &path);
        }
    }
}

/// Traite les arguments « sans fenêtre » ; vrai si l'un d'eux a été pris en charge.
pub fn handle(args: &[String]) -> bool {
    if args.iter().any(|a| a == STATUSLINE) {
        run_statusline();
        true
    } else if args.iter().any(|a| a == REMOVE_HOOK) {
        remove_claude_hook();
        true
    } else {
        false
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn statusline_json_becomes_a_snapshot() {
        let j = r#"{"rate_limits":{"five_hour":{"used_percentage":23.5,"resets_at":1790000000},"seven_day":{"used_percentage":61,"resets_at":"2026-12-30T10:00:00Z"}}}"#;
        let s = parse_statusline(j, 100).unwrap();
        assert_eq!(s.windows.len(), 2);
        assert_eq!(s.windows[0].resets_at, Some(1790000000));
        assert_eq!(s.windows[1].resets_at, Some(1798624800));
        assert_eq!(line(&s), "5 h 24 % · semaine 61 %");
        assert!(parse_statusline(r#"{"model":"x"}"#, 1).is_none());
        assert!(parse_statusline("pas du json", 1).is_none());
    }

    #[test]
    fn only_our_hooks_and_statusline_are_removed() {
        let ours = json!({"matcher":"Bash","hooks":[{"type":"command","command":"x $d = Join-Path $env:USERPROFILE '.bgwatch\\hooks'"}]});
        let theirs = json!({"matcher":"Bash","hooks":[{"type":"command","command":"autre.exe"}]});
        let root = json!({"hooks":{"PreToolUse":[ours.clone(), theirs.clone()],"Notification":[ours]},
                          "statusLine":{"type":"command","command":"\"C:/x/BgWatch.exe\" --statusline"},"model":"opus"});
        let new = strip_ours(root).unwrap();
        assert_eq!(new["hooks"]["PreToolUse"], json!([theirs]));
        assert!(new["hooks"].get("Notification").is_none());
        assert!(new.get("statusLine").is_none());
        assert_eq!(new["model"], "opus");
        assert!(strip_ours(json!({"model":"opus"})).is_none());
    }
}
