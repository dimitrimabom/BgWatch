//! Durée des dernières exécutions réussies de chaque commande, pour estimer l'avancement de celles
//! qui n'affichent rien. Clé courte et sans données sensibles (« flutter build apk », jamais d'URL,
//! de chemin ni d'argument « clé=valeur »). Portage de `DurationHistory.cs`.
//! Fichier : `durations.json`, un objet { clé: [secondes, ...] } (même format que la version C#).

use std::collections::HashMap;
use std::path::{Path, PathBuf};

const KEEP: usize = 10;
const GENERIC: &[&str] = &["python", "python3", "py", "node", "cmd", "powershell", "pwsh", "bash", "sh", "ruby", "perl", "php", "java"];

/// Découpage simplifié façon Windows (guillemets, \").
pub fn split(cmdline: &str) -> Vec<String> {
    let chars: Vec<char> = cmdline.chars().collect();
    let mut res = Vec::new();
    let mut cur = String::new();
    let (mut in_q, mut any) = (false, false);
    let mut i = 0;
    while i < chars.len() {
        let c = chars[i];
        if c == '\\' && i + 1 < chars.len() && chars[i + 1] == '"' {
            cur.push('"');
            i += 1;
            any = true;
        } else if c == '"' {
            in_q = !in_q;
            any = true;
        } else if c.is_whitespace() && !in_q {
            if any {
                res.push(std::mem::take(&mut cur));
                any = false;
            }
        } else {
            cur.push(c);
            any = true;
        }
        i += 1;
    }
    if any {
        res.push(cur);
    }
    res
}

fn file_stem(path: &str) -> String {
    let name = path.rsplit(['\\', '/']).next().unwrap_or("");
    match name.rfind('.') {
        Some(i) => name[..i].to_string(),
        None => name.to_string(),
    }
}

fn is_plain_word(t: &str) -> bool {
    let n = t.chars().count();
    (1..=24).contains(&n)
        && t.chars().next().is_some_and(|c| c.is_alphabetic())
        && t.chars().all(|c| c.is_alphanumeric() || matches!(c, ':' | '_' | '-' | '.'))
        && !t.contains("://")
}

/// « flutter build apk --debug C:\x » → « flutter build apk » ; None si la commande est trop vague.
pub fn key_for(title: Option<&str>) -> Option<String> {
    let title = title?;
    if title.trim().is_empty() {
        return None;
    }
    let tokens = split(title);
    let first = file_stem(tokens.first()?).to_lowercase();
    if first.is_empty() || first.chars().count() > 30 {
        return None;
    }
    let mut parts = vec![first.clone()];
    for t in tokens.iter().skip(1) {
        if parts.len() >= 3 {
            break;
        }
        if t.starts_with('-') || t.starts_with('/') {
            break; // options : la suite est souvent leur valeur (-c Release)
        }
        if (1..=6).contains(&t.chars().count()) && t.chars().all(|c| c.is_ascii_digit()) {
            parts.push(t.clone()); // « sleep 120 » ≠ « sleep 30 »
            continue;
        }
        if !is_plain_word(t) {
            break; // chemin, URL, valeur : on s'arrête
        }
        parts.push(t.to_lowercase());
    }
    if parts.len() == 1 && GENERIC.contains(&first.as_str()) {
        return None;
    }
    Some(parts.join(" "))
}

pub struct DurationHistory {
    path: PathBuf,
    seconds: HashMap<String, Vec<f64>>,
}

impl DurationHistory {
    /// Charge `durations.json` du dossier donné ; fichier absent ou abîmé : historique vide.
    pub fn load(dir: &Path) -> Self {
        let path = dir.join("durations.json");
        let seconds = std::fs::read_to_string(&path)
            .ok()
            .and_then(|t| serde_json::from_str(&t).ok())
            .unwrap_or_default();
        Self { path, seconds }
    }

    pub fn record(&mut self, key: &str, duration_secs: f64) {
        if duration_secs < 5.0 {
            return;
        }
        let list = self.seconds.entry(key.to_string()).or_default();
        list.push((duration_secs * 10.0).round() / 10.0);
        if list.len() > KEEP {
            list.drain(0..list.len() - KEEP);
        }
        if self.seconds.len() > 500 {
            // borne : on oublie les commandes les moins utilisées
            let mut by_use: Vec<(usize, String)> = self.seconds.iter().map(|(k, v)| (v.len(), k.clone())).collect();
            by_use.sort();
            for (_, k) in by_use.into_iter().take(100) {
                self.seconds.remove(&k);
            }
        }
        self.save();
    }

    /// Durée habituelle en secondes (médiane), dès 2 exécutions réussies.
    pub fn typical(&self, key: &str) -> Option<f64> {
        let list = self.seconds.get(key).filter(|l| l.len() >= 2)?;
        let mut s = list.clone();
        s.sort_by(|a, b| a.total_cmp(b));
        let n = s.len();
        Some(if n % 2 == 1 { s[n / 2] } else { (s[n / 2 - 1] + s[n / 2]) / 2.0 })
    }

    pub fn clear(&mut self) {
        self.seconds.clear();
        let _ = std::fs::remove_file(&self.path);
    }

    fn save(&self) {
        if let Some(dir) = self.path.parent() {
            let _ = std::fs::create_dir_all(dir);
        }
        if let Ok(text) = serde_json::to_string(&self.seconds) {
            let _ = std::fs::write(&self.path, text);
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
    fn keys_keep_only_command_words() {
        for (title, expected) in [
            ("flutter build apk --debug --target-platform android-arm64", "flutter build apk"),
            ("npm install", "npm install"),
            ("npm run build", "npm run build"),
            ("git clone https://github.com/a/b", "git clone"),
            ("pip install requests", "pip install requests"),
            ("dotnet publish -c Release -o C:\\out", "dotnet publish"),
            ("C:\\tools\\gradlew.bat assembleDebug", "gradlew assembledebug"),
        ] {
            assert_eq!(key_for(Some(title)).as_deref(), Some(expected), "{title}");
        }
    }

    #[test]
    fn vague_commands_have_no_key() {
        for title in [Some("python -c \"import time\""), Some("node"), Some(""), None] {
            assert_eq!(key_for(title), None, "{title:?}");
        }
    }

    #[test]
    fn keys_never_contain_secrets_or_paths() {
        assert_eq!(key_for(Some("curl -H token=abc123 https://api.example.com/x")).as_deref(), Some("curl"));
    }

    #[test]
    fn sleep_durations_do_not_share_a_key() {
        assert_ne!(key_for(Some("sleep 120")), key_for(Some("sleep 30")));
    }

    #[test]
    fn typical_is_the_median_from_two_runs() {
        let dir = temp_dir("dur");
        let mut h = DurationHistory::load(&dir);
        assert_eq!(h.typical("npm install"), None);
        h.record("npm install", 60.0);
        assert_eq!(h.typical("npm install"), None);
        h.record("npm install", 100.0);
        h.record("npm install", 80.0);
        assert_eq!(h.typical("npm install"), Some(80.0));
        h.record("quick", 2.0); // moins de 5 s : ignoré
        assert_eq!(h.typical("quick"), None);
        std::fs::remove_dir_all(dir).ok();
    }

    #[test]
    fn only_the_last_ten_runs_are_kept_and_they_survive_a_reload() {
        let dir = temp_dir("dur2");
        let mut h = DurationHistory::load(&dir);
        for i in 0..15 {
            h.record("build", 10.0 + i as f64);
        }
        let again = DurationHistory::load(&dir);
        // Dernières valeurs : 15 à 24 → médiane 19,5.
        assert_eq!(again.typical("build"), Some(19.5));
        let mut again = again;
        again.clear();
        assert_eq!(DurationHistory::load(&dir).typical("build"), None);
        std::fs::remove_dir_all(dir).ok();
    }

    #[test]
    fn the_file_format_matches_the_csharp_version() {
        let dir = temp_dir("dur3");
        std::fs::write(dir.join("durations.json"), r#"{"flutter build apk":[100.5,120.0,110.0]}"#).unwrap();
        assert_eq!(DurationHistory::load(&dir).typical("flutter build apk"), Some(110.0));
        std::fs::remove_dir_all(dir).ok();
    }
}
