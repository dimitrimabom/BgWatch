//! Mises à jour depuis les Releases GitHub : lit la dernière Release publique, télécharge l'installateur,
//! vérifie son empreinte SHA-256 publiée à côté, puis le lance en mode silencieux. Seul le numéro de version
//! est demandé à GitHub : aucune donnée n'est envoyée. Portage de `Updater.cs`.
//!
//! Le réseau passe par `curl.exe`, fourni avec Windows 10 et 11 (reprise de téléchargement, proxy, redirections).

use std::io::Read;
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use serde_json::Value;
use sha2::{Digest, Sha256};

pub const REPO: &str = "dimitrimabom/BgWatch";
pub const APK_NAME: &str = "BgWatch-Android.apk";
const MAX_ATTEMPTS: u32 = 4;
/// Numéro de l'essai de téléchargement en cours (1 au premier passage) : l'écran dit « nouvel essai (2/4) ».
pub static ATTEMPT: std::sync::atomic::AtomicU32 = std::sync::atomic::AtomicU32::new(1);
pub fn max_attempts() -> u32 {
    MAX_ATTEMPTS
}

#[derive(Debug, Clone, PartialEq)]
pub struct Release {
    pub version: (u32, u32, u32),
    pub tag: String,
    pub setup_url: String,
    pub sha_url: String,
    pub page_url: String,
    pub notes: String,
    pub apk_url: Option<String>,
    pub apk_sha_url: Option<String>,
}

impl Release {
    pub fn version_text(&self) -> String {
        format!("{}.{}.{}", self.version.0, self.version.1, self.version.2)
    }
}

pub fn parse_version(s: &str) -> Option<(u32, u32, u32)> {
    let mut it = s.trim().trim_start_matches(['v', 'V']).split('.');
    let major = it.next()?.parse().ok()?;
    let minor = it.next()?.parse().ok()?;
    let patch = it.next().map(|p| p.parse().ok()).unwrap_or(Some(0))?;
    Some((major, minor, patch))
}

pub fn current_version() -> (u32, u32, u32) {
    parse_version(env!("CARGO_PKG_VERSION")).unwrap_or((0, 0, 0))
}

pub fn is_newer(r: &Release) -> bool {
    r.version > current_version()
}

/// « BgWatch-Setup-2.1.0.exe » (64 bits) ou « BgWatch-x86-Setup-2.1.0.exe » (32 bits).
pub fn setup_name(version: &str, is_64bit_windows: bool) -> String {
    format!("{}{version}.exe", if is_64bit_windows { "BgWatch-Setup-" } else { "BgWatch-x86-Setup-" })
}

fn is_64bit_windows() -> bool {
    cfg!(target_pointer_width = "64") || std::env::var_os("PROCESSOR_ARCHITEW6432").is_some()
}

/// Lit la réponse de `releases/latest` ; None pour un brouillon, une préversion, ou une Release sans installateur et empreinte.
pub fn parse_release(json: &str, is_64bit: bool) -> Option<Release> {
    let v: Value = serde_json::from_str(json).ok()?;
    if v["draft"].as_bool() == Some(true) || v["prerelease"].as_bool() == Some(true) {
        return None;
    }
    let tag = v["tag_name"].as_str()?.to_string();
    let version = parse_version(&tag)?;
    let wanted = setup_name(&format!("{}.{}.{}", version.0, version.1, version.2), is_64bit).to_lowercase();
    let (mut setup, mut sha, mut apk, mut apk_sha) = (None, None, None, None);
    for a in v["assets"].as_array()? {
        let name = a["name"].as_str().unwrap_or("").to_lowercase();
        let url = a["browser_download_url"].as_str().unwrap_or("").to_string();
        if name == wanted {
            setup = Some(url);
        } else if name == format!("{wanted}.sha256") {
            sha = Some(url);
        } else if name == APK_NAME.to_lowercase() {
            apk = Some(url);
        } else if name == format!("{}.sha256", APK_NAME.to_lowercase()) {
            apk_sha = Some(url);
        }
    }
    // Sans empreinte, on n'installe rien.
    let (setup_url, sha_url) = (setup?, sha?);
    let both = apk.is_some() && apk_sha.is_some();
    Some(Release {
        version,
        tag,
        setup_url,
        sha_url,
        page_url: v["html_url"].as_str().unwrap_or("https://github.com/dimitrimabom/BgWatch/releases").to_string(),
        notes: v["body"].as_str().unwrap_or("").to_string(),
        apk_url: if both { apk } else { None },
        apk_sha_url: if both { apk_sha } else { None },
    })
}

/// Premier mot du fichier d'empreinte (« hash  nom »), en minuscules.
pub fn parse_sha_file(text: &str) -> Option<String> {
    let h = text.split_whitespace().next()?.to_lowercase();
    (h.len() == 64 && h.chars().all(|c| c.is_ascii_hexdigit())).then_some(h)
}

pub fn sha256_of(path: &Path) -> std::io::Result<String> {
    let mut f = std::fs::File::open(path)?;
    let mut h = Sha256::new();
    let mut buf = vec![0u8; 1 << 16];
    loop {
        let n = f.read(&mut buf)?;
        if n == 0 {
            break;
        }
        h.update(&buf[..n]);
    }
    Ok(h.finalize().iter().map(|b| format!("{b:02x}")).collect())
}

fn curl() -> Command {
    let root = std::env::var("SystemRoot").unwrap_or_else(|_| r"C:\Windows".into());
    let mut c = Command::new(PathBuf::from(root).join("System32").join("curl.exe"));
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        c.creation_flags(0x0800_0000); // sans fenêtre
    }
    c.arg("--silent").arg("--show-error").arg("--location").arg("--user-agent").arg(format!("BgWatch/{}", env!("CARGO_PKG_VERSION")));
    c
}

pub fn get_text(url: &str) -> Result<String, String> {
    let out = curl().args(["--max-time", "30", "--fail", "--header", "Accept: application/vnd.github+json", url]).output().map_err(|e| e.to_string())?;
    if !out.status.success() {
        return Err(String::from_utf8_lossy(&out.stderr).trim().to_string());
    }
    Ok(String::from_utf8_lossy(&out.stdout).into_owned())
}

/// La dernière Release publique ; Ok(None) s'il n'y en a pas d'utilisable.
pub fn latest() -> Result<Option<Release>, String> {
    Ok(parse_release(&get_text(&format!("https://api.github.com/repos/{REPO}/releases/latest"))?, is_64bit_windows()))
}

/// Télécharge avec reprise : jusqu'à 4 essais ; une connexion sans octet pendant 30 s est abandonnée.
/// `progress` reçoit les octets reçus et la taille attendue (0 si inconnue).
pub fn download(url: &str, path: &Path, progress: &(dyn Fn(u64, u64) + Sync)) -> Result<(), String> {
    let _ = std::fs::remove_file(path);
    let total = head_length(url).unwrap_or(0);
    let mut last_err = String::new();
    ATTEMPT.store(1, std::sync::atomic::Ordering::Relaxed);
    for attempt in 1..=MAX_ATTEMPTS {
        ATTEMPT.store(attempt, std::sync::atomic::Ordering::Relaxed);
        if attempt > 1 {
            std::thread::sleep(Duration::from_secs(2 * attempt as u64));
        }
        let mut child = curl()
            .args(["--fail", "--speed-time", "30", "--speed-limit", "1", "--continue-at", "-", "--output"])
            .arg(path)
            .arg(url)
            .stdout(Stdio::null())
            .stderr(Stdio::piped())
            .spawn()
            .map_err(|e| e.to_string())?;
        loop {
            match child.try_wait() {
                Ok(Some(st)) => {
                    let mut err = String::new();
                    if let Some(mut e) = child.stderr.take() {
                        let _ = e.read_to_string(&mut err);
                    }
                    let have = std::fs::metadata(path).map(|m| m.len()).unwrap_or(0);
                    if st.success() && (total == 0 || have >= total) {
                        progress(have, total);
                        return Ok(());
                    }
                    last_err = if err.trim().is_empty() { "téléchargement incomplet".into() } else { err.trim().to_string() };
                    break;
                }
                Ok(None) => {
                    progress(std::fs::metadata(path).map(|m| m.len()).unwrap_or(0), total);
                    std::thread::sleep(Duration::from_millis(250));
                }
                Err(e) => return Err(e.to_string()),
            }
        }
    }
    Err(format!("Le téléchargement a échoué : {last_err}"))
}

fn head_length(url: &str) -> Option<u64> {
    let out = curl().args(["--head", "--max-time", "20", url]).output().ok()?;
    // La dernière réponse (après les redirections) donne la vraie taille.
    String::from_utf8_lossy(&out.stdout).lines().filter_map(|l| l.to_lowercase().strip_prefix("content-length:").and_then(|v| v.trim().parse().ok())).last()
}

/// Vérifie l'empreinte publiée à côté ; supprime le fichier si elle diffère.
pub fn verify(path: &Path, sha_url: &str) -> Result<(), String> {
    let expected = parse_sha_file(&get_text(sha_url)?).ok_or("fichier d'empreinte illisible")?;
    let actual = sha256_of(path).map_err(|e| e.to_string())?;
    if actual != expected {
        let _ = std::fs::remove_file(path);
        return Err("L'empreinte SHA-256 du fichier téléchargé ne correspond pas.".into());
    }
    Ok(())
}

pub fn download_and_verify(r: &Release, progress: &(dyn Fn(u64, u64) + Sync)) -> Result<PathBuf, String> {
    let dir = std::env::temp_dir().join("BgWatch-update");
    std::fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
    let path = dir.join(format!("BgWatch-Setup-{}.exe", r.version_text()));
    download(&r.setup_url, &path, progress)?;
    verify(&path, &r.sha_url)?;
    Ok(path)
}

/// L'installateur ferme BgWatch, remplace l'exe et le relance.
pub fn run_installer(path: &Path) -> std::io::Result<()> {
    Command::new(path).args(["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"]).spawn().map(|_| ())
}

#[derive(Debug, Clone, PartialEq, Default)]
pub enum State {
    #[default]
    Idle,
    Checking,
    UpToDate,
    Available(Release),
    Downloading { read: u64, total: u64 },
    Verifying,
    Ready,
    Error(String),
}

pub type Shared = Arc<Mutex<State>>;

fn set(s: &Shared, st: State) {
    if let Ok(mut g) = s.lock() {
        *g = st;
    }
}

/// Cherche une version plus récente, sans bloquer l'interface.
pub fn spawn_check(s: Shared) {
    if matches!(s.lock().map(|g| g.clone()), Ok(State::Checking | State::Downloading { .. } | State::Verifying)) {
        return;
    }
    set(&s, State::Checking);
    std::thread::spawn(move || match latest() {
        Ok(Some(r)) if is_newer(&r) => set(&s, State::Available(r)),
        Ok(_) => set(&s, State::UpToDate),
        Err(e) => set(&s, State::Error(e)),
    });
}

/// Télécharge, vérifie, puis lance l'installateur (qui ferme et relance BgWatch).
pub fn spawn_install(s: Shared, r: Release) {
    set(&s, State::Downloading { read: 0, total: 0 });
    std::thread::spawn(move || {
        let sh = s.clone();
        let last = Mutex::new(Instant::now() - Duration::from_secs(1));
        let report = move |read: u64, total: u64| {
            if let Ok(mut l) = last.lock() {
                if l.elapsed() >= Duration::from_millis(300) {
                    *l = Instant::now();
                    set(&sh, State::Downloading { read, total });
                }
            }
        };
        match download_and_verify(&r, &report) {
            Ok(path) => {
                set(&s, State::Verifying);
                match run_installer(&path) {
                    Ok(()) => set(&s, State::Ready),
                    Err(e) => set(&s, State::Error(e.to_string())),
                }
            }
            Err(e) => set(&s, State::Error(e)),
        }
    });
}

#[cfg(test)]
mod tests {
    use super::*;

    fn release_json(draft: bool, pre: bool, with_sha: bool) -> String {
        let mut assets = vec![
            serde_json::json!({"name": "BgWatch-Setup-2.30.0.exe", "browser_download_url": "https://x/s64.exe"}),
            serde_json::json!({"name": "BgWatch-x86-Setup-2.30.0.exe", "browser_download_url": "https://x/s32.exe"}),
            serde_json::json!({"name": "BgWatch-x86-Setup-2.30.0.exe.sha256", "browser_download_url": "https://x/s32.sha"}),
            serde_json::json!({"name": "BgWatch-Android.apk", "browser_download_url": "https://x/a.apk"}),
        ];
        if with_sha {
            assets.push(serde_json::json!({"name": "BgWatch-Setup-2.30.0.exe.sha256", "browser_download_url": "https://x/s64.sha"}));
        }
        serde_json::json!({"tag_name": "v2.30.0", "draft": draft, "prerelease": pre, "html_url": "https://x/r", "body": "Notes", "assets": assets}).to_string()
    }

    #[test]
    fn the_right_installer_is_picked_for_the_windows_bitness() {
        let r64 = parse_release(&release_json(false, false, true), true).unwrap();
        assert_eq!((r64.setup_url.as_str(), r64.sha_url.as_str()), ("https://x/s64.exe", "https://x/s64.sha"));
        let r32 = parse_release(&release_json(false, false, true), false).unwrap();
        assert_eq!(r32.setup_url, "https://x/s32.exe");
        assert_eq!(r64.version, (2, 30, 0));
        // L'APK sans son empreinte n'est pas proposée.
        assert!(r64.apk_url.is_none());
    }

    #[test]
    fn drafts_prereleases_and_unverifiable_releases_are_ignored() {
        assert!(parse_release(&release_json(true, false, true), true).is_none());
        assert!(parse_release(&release_json(false, true, true), true).is_none());
        assert!(parse_release(&release_json(false, false, false), true).is_none());
    }

    #[test]
    fn versions_compare_numerically() {
        assert_eq!(parse_version("v2.9.0"), Some((2, 9, 0)));
        assert!(parse_version("v2.10.0") > parse_version("v2.9.9"));
        assert_eq!(parse_version("pas une version"), None);
        assert_eq!(setup_name("3.0.0", false), "BgWatch-x86-Setup-3.0.0.exe");
    }

    #[test]
    fn checksum_files_are_read_and_files_hashed() {
        let h = "a".repeat(64);
        assert_eq!(parse_sha_file(&format!("{h}  BgWatch.exe\n")), Some(h.clone()));
        assert_eq!(parse_sha_file("trop court"), None);
        let p = std::env::temp_dir().join(format!("bgw-sha-{}", std::process::id()));
        std::fs::write(&p, b"abc").unwrap();
        assert_eq!(sha256_of(&p).unwrap(), "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
        let _ = std::fs::remove_file(p);
    }
}
