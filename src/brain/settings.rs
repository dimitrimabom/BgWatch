//! Réglages de BgWatch (`~/.bgwatch/settings.json`). Même fichier que la version C# : noms en
//! PascalCase, énumérations en nombres. Un champ inconnu (d'une version plus récente) est conservé
//! à la réécriture. Portage de `Settings.cs`.

use std::collections::BTreeMap;
use std::path::{Path, PathBuf};

use serde::{Deserialize, Serialize};
use serde_json::Value;

use super::notify::{NotifyMode, NotifyRule, RuleKind};

pub const CURRENT_SETTINGS_VERSION: i32 = 2;
pub const DEFAULT_PHONE_PORT: i32 = 47821;
const SUMMARY_HOURS: [i32; 5] = [0, 17, 18, 19, 20];

/// 0 = Auto, 1 = Dark, 2 = Light (comme l'énumération C#).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Theme {
    Auto,
    Dark,
    Light,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase")]
pub struct RuleDto {
    pub kind: String,
    #[serde(rename = "Match")]
    pub matching: String,
    /// 0 = toujours, 1 = jamais, 2 = seulement si long.
    pub mode: i32,
    #[serde(default = "five")]
    pub minutes: i32,
}

fn five() -> i32 {
    5
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "PascalCase", default)]
pub struct Settings {
    pub include_non_interactive: bool,
    pub show_claude: bool,
    pub missed_log: bool,
    pub welcome_shown: bool,
    pub panel_pinned: bool,
    pub pinned_on_top: bool,
    pub theme: i32,
    pub finished_linger_seconds: i32,
    pub history_days: i32,
    pub hotkey: bool,
    pub hook_offered: bool,
    pub auto_update: bool,
    pub last_update_check: Option<String>,
    pub updated_from: Option<String>,
    pub compat_warned_for: Option<String>,
    pub notify: bool,
    pub notify_min_seconds: i32,
    pub notify_claude: bool,
    pub show_quota: bool,
    pub claude_o_auth_usage: bool,
    pub claude_desktop_usage: bool,
    pub antigravity_local_usage: bool,
    pub quota_alerts: bool,
    pub quota_advice: bool,
    pub notify_claude_waiting: bool,
    pub agents_enabled: bool,
    pub notify_failures_always: bool,
    pub group_by_project: bool,
    pub card_details: bool,
    pub stuck_minutes: i32,
    pub quota_plan: String,
    pub quota_plans: BTreeMap<String, String>,
    pub notify_rules: Vec<RuleDto>,
    pub daily_summary_hour: i32,
    pub daily_summary_shown: Option<String>,
    pub phone_enabled: bool,
    pub phone_key: Option<String>,
    pub phone_id: Option<String>,
    pub phone_port: i32,
    pub phone_only_away: bool,
    pub phone_mirror: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub ntfy_only_away: Option<bool>,
    pub status_line_offered: bool,
    pub settings_version: i32,
    /// Champs que cette version ne connaît pas : réécrits tels quels.
    #[serde(flatten)]
    pub extra: BTreeMap<String, Value>,
}

impl Default for Settings {
    fn default() -> Self {
        Self {
            include_non_interactive: false,
            show_claude: true,
            missed_log: true,
            welcome_shown: false,
            panel_pinned: false,
            pinned_on_top: true,
            theme: 0,
            finished_linger_seconds: 6,
            history_days: 7,
            hotkey: true,
            hook_offered: false,
            auto_update: false,
            last_update_check: None,
            updated_from: None,
            compat_warned_for: None,
            notify: true,
            notify_min_seconds: 30,
            notify_claude: false,
            show_quota: true,
            claude_o_auth_usage: true,
            claude_desktop_usage: true,
            antigravity_local_usage: true,
            quota_alerts: true,
            quota_advice: true,
            notify_claude_waiting: true,
            agents_enabled: true,
            notify_failures_always: true,
            group_by_project: true,
            card_details: false,
            stuck_minutes: 10,
            quota_plan: "Pro".into(),
            quota_plans: BTreeMap::new(),
            notify_rules: Vec::new(),
            daily_summary_hour: 0,
            daily_summary_shown: None,
            phone_enabled: false,
            phone_key: None,
            phone_id: None,
            phone_port: DEFAULT_PHONE_PORT,
            phone_only_away: true,
            phone_mirror: true,
            ntfy_only_away: None,
            status_line_offered: false,
            settings_version: 0,
            extra: BTreeMap::new(),
        }
    }
}

impl Settings {
    pub fn theme_mode(&self) -> Theme {
        match self.theme {
            1 => Theme::Dark,
            2 => Theme::Light,
            _ => Theme::Auto,
        }
    }

    /// Abonnement d'un agent ; pour Claude, `quota_plan` (réglage unique des versions 2.5 à 2.7.1) sert de défaut.
    pub fn plan_for(&self, provider: &str, fallback: Option<&str>) -> String {
        if let Some(p) = self.quota_plans.get(provider) {
            return p.clone();
        }
        if provider == "claude" {
            return self.quota_plan.clone();
        }
        fallback.unwrap_or(&self.quota_plan).to_string()
    }

    pub fn set_plan(&mut self, provider: &str, plan: &str) {
        self.quota_plans.insert(provider.into(), plan.into());
    }

    /// Les règles de notification, au format du cerveau.
    pub fn rules(&self) -> Vec<NotifyRule> {
        self.notify_rules
            .iter()
            .filter_map(|r| {
                let kind = match r.kind.as_str() {
                    "command" => RuleKind::Command,
                    "project" => RuleKind::Project,
                    _ => return None,
                };
                let mode = match r.mode {
                    1 => NotifyMode::Never,
                    2 => NotifyMode::Long,
                    _ => NotifyMode::Always,
                };
                Some(NotifyRule::new(kind, &r.matching, mode, r.minutes.max(0) as u32))
            })
            .collect()
    }

    pub fn set_rules(&mut self, rules: &[NotifyRule]) {
        self.notify_rules = rules
            .iter()
            .map(|r| RuleDto {
                kind: if r.kind == RuleKind::Command { "command" } else { "project" }.into(),
                matching: r.matching.clone(),
                mode: match r.mode {
                    NotifyMode::Always => 0,
                    NotifyMode::Never => 1,
                    NotifyMode::Long => 2,
                },
                minutes: r.minutes as i32,
            })
            .collect();
    }

    /// Dossier des réglages : `~/.bgwatch`.
    pub fn default_dir() -> Option<PathBuf> {
        let home = std::env::var_os("USERPROFILE").or_else(|| std::env::var_os("HOME"))?;
        Some(PathBuf::from(home).join(".bgwatch"))
    }

    /// Lit les réglages ; un fichier absent ou illisible donne les réglages par défaut. Les valeurs
    /// absentes ou hors limites (fichier modifié à la main) sont ramenées à un état sûr.
    pub fn load(dir: &Path) -> Self {
        let file = dir.join("settings.json");
        let mut s = match std::fs::read_to_string(&file) {
            Ok(text) => serde_json::from_str::<Settings>(text.trim_start_matches('\u{feff}')).unwrap_or_else(|_| Self::fresh()),
            Err(_) => Self::fresh(),
        };
        s.notify_rules.retain(|r| !r.matching.is_empty() && (r.kind == "command" || r.kind == "project"));
        let mut dirty = false;
        if let Some(old) = s.ntfy_only_away.take() {
            s.phone_only_away = old;
            dirty = true;
        }
        if !SUMMARY_HOURS.contains(&s.daily_summary_hour) {
            s.daily_summary_hour = 0;
        }
        if s.settings_version < 2 {
            // 1.0.1 (issue #1) : l'ancien seuil de 10 s enregistré par la 1.0.0 passe à 30 s.
            s.notify_min_seconds = s.notify_min_seconds.max(30);
            s.settings_version = CURRENT_SETTINGS_VERSION;
            dirty = true;
        }
        if dirty {
            s.save(dir);
        }
        s
    }

    fn fresh() -> Self {
        Self { settings_version: CURRENT_SETTINGS_VERSION, ..Self::default() }
    }

    pub fn save(&self, dir: &Path) {
        if std::fs::create_dir_all(dir).is_err() {
            return;
        }
        if let Ok(text) = serde_json::to_string_pretty(self) {
            let _ = std::fs::write(dir.join("settings.json"), text);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_dir(name: &str) -> PathBuf {
        let nanos = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap().as_nanos();
        let d = std::env::temp_dir().join(format!("bgwatch-rs-{name}-{}-{nanos}", std::process::id()));
        std::fs::create_dir_all(&d).unwrap();
        d
    }

    #[test]
    fn old_plan_setting_is_the_claude_default() {
        let s: Settings = serde_json::from_str(r#"{ "QuotaPlan": "Max 5x" }"#).unwrap();
        assert_eq!(s.plan_for("claude", None), "Max 5x");
    }

    #[test]
    fn plans_are_kept_per_agent() {
        let mut s = Settings::default();
        s.set_plan("claude", "Free");
        s.set_plan("gemini", "Pro");
        let back: Settings = serde_json::from_str(&serde_json::to_string(&s).unwrap()).unwrap();
        assert_eq!(back.plan_for("claude", None), "Free");
        assert_eq!(back.plan_for("gemini", None), "Pro");
        assert_eq!(back.plan_for("autre", None), "Pro"); // quota_plan par défaut
    }

    #[test]
    fn reads_a_file_written_by_the_csharp_version() {
        let cs = r#"{
  "IncludeNonInteractive": false, "ShowClaude": true, "Theme": 1, "HistoryDays": 14,
  "LastUpdateCheck": "2026-12-20T09:30:00.123+01:00", "QuotaPlan": "Pro",
  "QuotaPlans": { "claude": "Max 5x" },
  "NotifyRules": [ { "Kind": "command", "Match": "flutter build apk", "Mode": 2, "Minutes": 3 }, { "Kind": "autre", "Match": "x", "Mode": 0, "Minutes": 5 } ],
  "DailySummaryHour": 9, "PhoneEnabled": true, "PhonePort": 47821, "SettingsVersion": 2,
  "UneFuturOption": { "a": 1 }
}"#;
        let dir = temp_dir("settings");
        std::fs::write(dir.join("settings.json"), cs).unwrap();
        let s = Settings::load(&dir);
        assert_eq!(s.theme_mode(), Theme::Dark);
        assert_eq!(s.history_days, 14);
        assert_eq!(s.plan_for("claude", None), "Max 5x");
        assert_eq!(s.daily_summary_hour, 0); // 9 h n'est pas une heure autorisée
        let rules = s.rules();
        assert_eq!(rules.len(), 1); // la règle de genre inconnu est écartée
        assert_eq!(rules[0], NotifyRule::new(RuleKind::Command, "flutter build apk", NotifyMode::Long, 3));
        // un champ inconnu survit à la réécriture
        s.save(&dir);
        let again = std::fs::read_to_string(dir.join("settings.json")).unwrap();
        assert!(again.contains("UneFuturOption"));
        assert!(again.contains("\"IncludeNonInteractive\""));
        std::fs::remove_dir_all(dir).ok();
    }

    #[test]
    fn missing_file_gives_defaults_and_old_threshold_is_raised() {
        let dir = temp_dir("settings2");
        let s = Settings::load(&dir);
        assert_eq!(s.notify_min_seconds, 30);
        assert_eq!(s.settings_version, CURRENT_SETTINGS_VERSION);
        assert!(s.show_claude && s.hotkey && s.phone_only_away);

        std::fs::write(dir.join("settings.json"), r#"{ "NotifyMinSeconds": 10, "NtfyOnlyAway": false }"#).unwrap();
        let s = Settings::load(&dir);
        assert_eq!(s.notify_min_seconds, 30);
        assert!(!s.phone_only_away);
        assert!(s.ntfy_only_away.is_none());
        std::fs::remove_dir_all(dir).ok();
    }

    #[test]
    fn a_broken_file_gives_defaults() {
        let dir = temp_dir("settings3");
        std::fs::write(dir.join("settings.json"), "{ pas du json").unwrap();
        assert_eq!(Settings::load(&dir).history_days, 7);
        std::fs::remove_dir_all(dir).ok();
    }
}
