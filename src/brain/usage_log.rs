//! Lit la consommation de Claude Code dans ses journaux (`~/.claude/projects/**/*.jsonl`), sans jamais
//! lire le texte des conversations : seulement l'horodatage, le modèle, le dossier et les compteurs
//! de tokens de chaque réponse. Chaque fichier est repris là où il s'était arrêté, seules les lignes
//! complètes sont lues. Portage de `ClaudeUsageLog.cs`.

use std::collections::HashMap;
use std::fs::File;
use std::io::{Read, Seek, SeekFrom};
use std::path::{Path, PathBuf};

use serde_json::Value;

use super::model::Ts;
use super::pricing;
use super::quota::UsageEntry;
use super::snapshots::parse_ts;

const DEFAULT_KEEP_SECS: i64 = 8 * 86400;

pub struct ClaudeUsageLog {
    root: PathBuf,
    keep_secs: i64,
    offsets: HashMap<PathBuf, u64>,
    entries: HashMap<String, UsageEntry>,
}

impl ClaudeUsageLog {
    pub fn new(root: PathBuf) -> Self {
        Self { root, keep_secs: DEFAULT_KEEP_SECS, offsets: HashMap::new(), entries: HashMap::new() }
    }

    /// Le dossier habituel de Claude Code : `~/.claude/projects`.
    pub fn default_root() -> Option<PathBuf> {
        let home = std::env::var_os("USERPROFILE").or_else(|| std::env::var_os("HOME"))?;
        Some(PathBuf::from(home).join(".claude").join("projects"))
    }

    pub fn exists(&self) -> bool {
        self.root.is_dir()
    }

    /// Lit ce qui a été ajouté depuis le dernier appel et renvoie les réponses des derniers jours, triées.
    pub fn refresh(&mut self, utc_now: Ts) -> Vec<UsageEntry> {
        if !self.exists() {
            return Vec::new();
        }
        let since = utc_now - self.keep_secs;
        let mut files = Vec::new();
        collect_jsonl(&self.root, &mut files);
        for f in files {
            let recent = std::fs::metadata(&f)
                .and_then(|m| m.modified())
                .ok()
                .and_then(|t| t.duration_since(std::time::UNIX_EPOCH).ok())
                .map(|d| d.as_secs() as i64 >= since)
                .unwrap_or(true);
            if recent {
                let _ = self.read_new(&f); // fichier en cours d'écriture : on réessaiera
            }
        }
        self.entries.retain(|_, e| e.utc >= since);
        let mut list: Vec<UsageEntry> = self.entries.values().cloned().collect();
        list.sort_by_key(|e| e.utc);
        list
    }

    fn read_new(&mut self, path: &Path) -> std::io::Result<()> {
        let mut offset = self.offsets.get(path).copied().unwrap_or(0);
        let mut file = File::open(path)?;
        let len = file.metadata()?.len();
        if len < offset {
            offset = 0; // fichier réécrit
        }
        if len == offset {
            return Ok(());
        }
        file.seek(SeekFrom::Start(offset))?;
        let mut buf = Vec::new();
        file.read_to_end(&mut buf)?;

        // Lignes complètes seulement : une ligne en cours d'écriture sera relue au prochain passage.
        let Some(last_nl) = buf.iter().rposition(|&b| b == b'\n') else {
            self.offsets.insert(path.to_path_buf(), offset);
            return Ok(());
        };
        for line in buf[..last_nl].split(|&b| b == b'\n') {
            // Une même réponse peut être écrite sur plusieurs lignes : la dernière gagne.
            if let Some(e) = parse_line(line) {
                self.entries.insert(e.id.clone(), e);
            }
        }
        self.offsets.insert(path.to_path_buf(), offset + last_nl as u64 + 1);
        Ok(())
    }
}

fn collect_jsonl(dir: &Path, out: &mut Vec<PathBuf>) {
    let Ok(rd) = std::fs::read_dir(dir) else { return };
    for e in rd.flatten() {
        let p = e.path();
        if p.is_dir() {
            collect_jsonl(&p, out);
        } else if p.extension().is_some_and(|x| x.eq_ignore_ascii_case("jsonl")) {
            out.push(p);
        }
    }
}

fn contains(hay: &[u8], needle: &[u8]) -> bool {
    hay.windows(needle.len()).any(|w| w == needle)
}

/// Filtre rapide avant d'analyser le JSON : la plupart des lignes ne sont pas des réponses.
fn parse_line(line: &[u8]) -> Option<UsageEntry> {
    if !contains(line, b"\"usage\"") || !contains(line, b"\"assistant\"") {
        return None;
    }
    try_parse(line)
}

fn s<'a>(v: &'a Value, name: &str) -> Option<&'a str> {
    v.get(name)?.as_str()
}

fn n(v: &Value, name: &str) -> i64 {
    v.get(name).and_then(Value::as_i64).unwrap_or(0)
}

/// Extrait une réponse d'une ligne de journal ; None si la ligne n'en est pas une.
pub fn try_parse(line: &[u8]) -> Option<UsageEntry> {
    let root: Value = serde_json::from_slice(line).ok()?;
    if s(&root, "type")? != "assistant" {
        return None;
    }
    let msg = root.get("message").filter(|m| m.is_object())?;
    let u = msg.get("usage").filter(|u| u.is_object())?;
    let model = s(msg, "model").unwrap_or("");
    if model.is_empty() || model.starts_with('<') {
        return None; // <synthetic> : message local, rien de consommé
    }
    let ts = parse_ts(s(&root, "timestamp")?)?;
    let id = s(msg, "id").or_else(|| s(&root, "requestId")).or_else(|| s(&root, "uuid")).unwrap_or("");
    if id.is_empty() {
        return None;
    }

    let (input, output, read) = (n(u, "input_tokens"), n(u, "output_tokens"), n(u, "cache_read_input_tokens"));
    let created = n(u, "cache_creation_input_tokens");
    let (mut w5, mut w1) = (created, 0);
    if let Some(cc) = u.get("cache_creation").filter(|c| c.is_object()) {
        w5 = n(cc, "ephemeral_5m_input_tokens");
        w1 = n(cc, "ephemeral_1h_input_tokens");
        if w5 + w1 == 0 {
            w5 = created;
        }
    }
    let fast = s(u, "speed") == Some("fast");
    Some(UsageEntry {
        id: id.to_string(),
        utc: ts,
        session_id: s(&root, "sessionId").unwrap_or("").to_string(),
        project: s(&root, "cwd").map(String::from),
        model: model.to_string(),
        cost: pricing::cost(Some(model), input, w5, w1, read, output, fast),
        context_tokens: input + w5 + w1 + read,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;

    const T0: Ts = 1_797_667_200; // 2026-12-19 08:00:00 UTC

    fn near(a: f64, b: f64) {
        assert!((a - b).abs() < 1e-9, "{a} différent de {b}");
    }

    fn temp_dir(name: &str) -> PathBuf {
        let nanos = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap().as_nanos();
        let d = std::env::temp_dir().join(format!("bgwatch-rs-{name}-{}-{nanos}", std::process::id()));
        std::fs::create_dir_all(&d).unwrap();
        d
    }

    #[test]
    fn parses_assistant_line_with_cache_split() {
        let line = r#"{"type":"assistant","timestamp":"2026-12-19T08:00:00.000Z","sessionId":"abc","cwd":"C:\\Dev\\x","requestId":"r1","message":{"id":"m1","model":"claude-opus-5-5","usage":{"input_tokens":1000,"cache_creation_input_tokens":2000,"cache_read_input_tokens":100000,"output_tokens":500,"cache_creation":{"ephemeral_5m_input_tokens":0,"ephemeral_1h_input_tokens":2000},"speed":"standard"}}}"#;
        let e = try_parse(line.as_bytes()).expect("une réponse était attendue");
        assert_eq!(e.id, "m1");
        assert_eq!(e.session_id, "abc");
        assert_eq!(e.context_tokens, 103_000);
        assert_eq!(e.utc, T0);
        assert_eq!(e.project.as_deref(), Some(r"C:\Dev\x"));
        near(e.cost, (1000.0 * 4.0 + 2000.0 * 8.0 + 100_000.0 * 0.20 + 500.0 * 20.0) / 1e6);
    }

    #[test]
    fn ignores_non_responses() {
        for line in [
            r#"{"type":"user","message":{"content":"usage"}}"#,
            r#"{"type":"assistant","timestamp":"2026-12-19T08:00:00Z","message":{"id":"m","model":"<synthetic>","usage":{"input_tokens":0}}}"#,
            r#"not json "usage" "assistant""#,
        ] {
            assert!(parse_line(line.as_bytes()).is_none(), "{line}");
        }
    }

    #[test]
    fn reads_files_incrementally_and_dedupes() {
        let dir = temp_dir("usage");
        std::fs::create_dir_all(dir.join("proj")).unwrap();
        let now = chrono::Utc::now().timestamp();
        let l = |id: &str, sec: i64| {
            let ts = chrono::DateTime::<chrono::Utc>::from_timestamp(now - sec, 0).unwrap().to_rfc3339();
            format!(
                "{{\"type\":\"assistant\",\"timestamp\":\"{ts}\",\"sessionId\":\"s\",\"message\":{{\"id\":\"{id}\",\"model\":\"claude-sonnet-5-5\",\"usage\":{{\"input_tokens\":1000000,\"output_tokens\":0}}}}}}\n"
            )
        };
        let f = dir.join("proj").join("a.jsonl");
        std::fs::write(&f, format!("{}{}{{\"type\":\"user\"}}\n", l("m1", 60), l("m1", 60))).unwrap();
        let mut log = ClaudeUsageLog::new(dir.clone());
        let r1 = log.refresh(now);
        assert_eq!(r1.len(), 1);
        near(r1[0].cost, 2.0);

        let m3 = l("m3", 10);
        let mut fh = std::fs::OpenOptions::new().append(true).open(&f).unwrap();
        write!(fh, "{}{}", l("m2", 30), &m3[..40]).unwrap(); // dernière ligne incomplète
        assert_eq!(log.refresh(now).len(), 2);
        write!(fh, "{}", &m3[40..]).unwrap();
        assert_eq!(log.refresh(now).len(), 3);
        drop(fh);
        std::fs::remove_dir_all(dir).ok();
    }

    #[test]
    fn a_missing_folder_gives_nothing() {
        let mut log = ClaudeUsageLog::new(PathBuf::from(r"C:\dossier\qui\n-existe\pas"));
        assert!(!log.exists());
        assert!(log.refresh(T0).is_empty());
    }
}
