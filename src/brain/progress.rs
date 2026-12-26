//! Repère une progression dans le texte d'une console : « 45% », « 12.3/80 MB »,
//! « [3/10] », barres PowerShell… Portage de `ProgressParser.cs` (partie générale).

use fancy_regex::Regex;
use std::sync::LazyLock;

/// Ce qu'on voit à l'écran d'une console.
pub struct ConsoleTail {
    pub lines: Vec<String>,
    pub cursor_index: usize,
    pub top_lines: Vec<String>,
}

impl ConsoleTail {
    pub fn new(lines: &[&str], cursor_index: usize, top_lines: &[&str]) -> Self {
        Self {
            lines: lines.iter().map(|s| s.to_string()).collect(),
            cursor_index,
            top_lines: top_lines.iter().map(|s| s.to_string()).collect(),
        }
    }
}

#[derive(Debug, Clone, PartialEq)]
pub struct ProgressInfo {
    pub percent: Option<f64>,
    pub speed: Option<String>,
    pub eta: Option<String>,
    pub line: Option<String>,
    /// Fiable tout de suite (barre, mots de progression, vitesse, ETA) ou à confirmer.
    pub strong: bool,
    pub estimated: bool,
}

impl ProgressInfo {
    fn new(percent: Option<f64>, speed: Option<String>, eta: Option<String>, line: Option<String>, strong: bool) -> Self {
        Self { percent, speed, eta, line, strong, estimated: false }
    }
}

macro_rules! rx {
    ($name:ident, $pat:expr) => {
        static $name: LazyLock<Regex> = LazyLock::new(|| Regex::new($pat).unwrap());
    };
}

rx!(PERCENT, r"(?<![\w.,])(\d{1,3}(?:[.,]\d+)?)\s?%");
rx!(SIZE, r"(?<a>\d+(?:[.,]\d+)?)\s*(?<ua>[kKMGT]i?B|B|bytes)?\s*/\s*(?<b>\d+(?:[.,]\d+)?)\s*(?<ub>[kKMGT]i?B|B|bytes)\b");
rx!(COUNT, r"[\[(]\s*(\d+)\s*/\s*(\d+)\s*[\])]|\b(\d+)\s+(?:of|sur)\s+(\d+)\b");
rx!(PS_BAR, r"\[(o+)(\s*)\]");
rx!(SPEED, r"\d+(?:[.,]\d+)?\s?(?:[kKMGT]i?B/s|[kKMGT]?bps|[kKMGT]i?o/s)");
rx!(ETA, r"(?i)\b(?:eta|remaining|reste|left)\b[:\s]*(\d+(?::\d{2}){1,2}|\d+\s?[smh]\b(?:\s?\d+\s?[sm]\b)?)");
rx!(BAR_GLYPHS, r"[━─╺╸█▉▊▋▌▍▎▏▓▒░■□#=·•●○\-]{4,}");
rx!(BAR, r"[━╺╸█▉▊▋▌▍▎▏▓▒░■]{2,}|\[[#=>\-.\s]{3,}\]|\|[#█=\s]{3,}\||<=+[-=>]*");
rx!(PROGRESS_WORDS, r"(?i)download|upload|receiving|resolving|compressing|counting|writing|extract|unpack|progress|t[ée]l[ée]charg|install|copying|copie|building|compil|executing|configuring|initializing|pulling|pushing|fetching|transferr|processing|traitement|encoding|indexing|syncing|\beta\b");
rx!(NOT_PROGRESS, r"(?i)coverage|couverture|\bdisk|disque|\bcpu\b|\bmem(ory)?\b|m[ée]moire|\bram\b|batter|\bused\b|utilis|\bfree\b|libre|\bload\b|accuracy|pr[ée]cision|pass(ed)?\s*rate|\btaux\b|similar|confidence|probab|opacity|volume|zoom|humidit|discount|remise|\btva\b|\bvat\b");
rx!(PROMPT, r"^(?:PS [^>]*>|[A-Za-z]:\\[^>]*>|[$#❯»λ➜](?=\s|$)|\S+@\S+[^\n]*?[$#](?=\s|$))\s?(?<cmd>.*)$");
rx!(BLANK_BRACKETS, r"[\[|]\s*[\]|]");
rx!(MANY_SPACES, r"\s{2,}");

fn is_match(rx: &Regex, s: &str) -> bool {
    rx.is_match(s).unwrap_or(false)
}

pub fn is_prompt(line: &str) -> bool {
    is_match(&PROMPT, line.trim_start())
}

/// La dernière commande tapée au-dessus du curseur (texte après l'invite).
pub fn last_typed_command(t: &ConsoleTail) -> Option<String> {
    if t.lines.is_empty() {
        return None;
    }
    let start = t.cursor_index.min(t.lines.len() - 1);
    for i in (0..=start).rev() {
        if let Ok(Some(c)) = PROMPT.captures(t.lines[i].trim_start()) {
            let cmd = c.name("cmd").map(|m| m.as_str().trim()).unwrap_or("");
            return if cmd.is_empty() { None } else { Some(cmd.to_string()) };
        }
    }
    None
}

fn blank(s: &str) -> bool {
    s.trim().is_empty()
}

pub fn parse(t: &ConsoleTail) -> ProgressInfo {
    let n = t.lines.len() as isize;
    let last = (n - 1).min(t.cursor_index as isize + 2);
    let mut candidates: Vec<&str> = Vec::new();
    let mut i = last;
    while i >= 0 && candidates.len() < 5 {
        let l = &t.lines[i as usize];
        if !blank(l) && !is_prompt(l) {
            candidates.push(l);
        }
        i -= 1;
    }
    // Barre Write-Progress (PowerShell) : dessinée en haut de la fenêtre.
    let all: Vec<&str> = candidates
        .iter()
        .copied()
        .chain(t.top_lines.iter().map(|s| s.as_str()).filter(|l| !blank(l)))
        .collect();

    let mut speed: Option<String> = None;
    let mut eta: Option<String> = None;
    for l in &all {
        if speed.is_none() {
            speed = last_match(&SPEED, l);
        }
        if eta.is_none() {
            eta = ETA.captures(l).ok().flatten().and_then(|c| c.get(1)).map(|m| m.as_str().to_string());
        }
    }

    for line in &all {
        let bar = is_match(&BAR, line);
        // « Coverage: 87% », « Disk: 45% used », « Memory 3/16 GB »… : des valeurs, pas un avancement.
        let not_progress = is_match(&NOT_PROGRESS, line) && !bar;
        let words = is_match(&PROGRESS_WORDS, line);

        if !not_progress {
            // Pourcentage ou « 12/80 MB » : fiable s'il y a une barre, des mots de progression,
            // une vitesse ou un ETA. Sinon (« 45% » tout seul), on attend de le voir bouger.
            let size = find_size(line);
            if let Some(v) = find_percent(line).or(size) {
                let strong = bar || words || size.is_some() || speed.is_some() || eta.is_some();
                return ProgressInfo::new(Some(v.clamp(0.0, 100.0)), speed, eta, Some(clean(line)), strong);
            }
            // « [3/10] », « 3 of 10 » : souvent un avancement, mais pas toujours (dates, versions…).
            if let Some(c) = find_count(line) {
                return ProgressInfo::new(Some(c.clamp(0.0, 100.0)), speed, eta, Some(clean(line)), bar || words);
            }
        }
        if let Some(pb) = find_ps_bar(line) {
            // Write-Progress : afficher « Activité · statut » plutôt que la barre « [oooo   ] ».
            let label: Vec<String> = t
                .top_lines
                .iter()
                .map(|l| l.trim().to_string())
                .filter(|l| !l.is_empty() && !is_match(&PS_BAR, l))
                .collect();
            let label = label.join("  ·  ");
            let line = if label.is_empty() { None } else { Some(clean(&label)) };
            return ProgressInfo::new(Some(pb.clamp(0.0, 100.0)), speed, eta, line, true);
        }
    }
    ProgressInfo::new(None, speed, eta, candidates.first().map(|l| clean(l)), true)
}

fn find_percent(l: &str) -> Option<f64> {
    let mut found = None;
    for c in PERCENT.captures_iter(l).flatten() {
        if let Some(v) = c.get(1).and_then(|m| num(m.as_str())) {
            if v <= 100.0 {
                found = Some(v);
            }
        }
    }
    found
}

fn find_size(l: &str) -> Option<f64> {
    let all: Vec<_> = SIZE.captures_iter(l).flatten().collect();
    for c in all.iter().rev() {
        let (Some(a), Some(b)) = (c.name("a").and_then(|m| num(m.as_str())), c.name("b").and_then(|m| num(m.as_str()))) else {
            continue;
        };
        if b <= 0.0 {
            continue;
        }
        let ub = c.name("ub").map(|m| m.as_str()).unwrap_or("");
        let ua = c.name("ua").map(|m| m.as_str()).unwrap_or(ub);
        let pct = a * mult(ua) / (b * mult(ub)) * 100.0;
        if (0.0..=100.0).contains(&pct) {
            return Some(pct);
        }
    }
    None
}

fn find_count(l: &str) -> Option<f64> {
    let all: Vec<_> = COUNT.captures_iter(l).flatten().collect();
    for c in all.iter().rev() {
        let ga = c.get(1).or_else(|| c.get(3));
        let gb = c.get(2).or_else(|| c.get(4));
        if let (Some(a), Some(b)) = (ga.and_then(|m| m.as_str().parse::<f64>().ok()), gb.and_then(|m| m.as_str().parse::<f64>().ok())) {
            if b > 0.0 && a <= b {
                return Some(a / b * 100.0);
            }
        }
    }
    None
}

fn find_ps_bar(l: &str) -> Option<f64> {
    let c = PS_BAR.captures(l).ok().flatten()?;
    let filled = c.get(1)?.as_str().chars().count() as f64;
    let total = filled + c.get(2)?.as_str().chars().count() as f64;
    if total > 0.0 { Some(filled / total * 100.0) } else { None }
}

fn mult(unit: &str) -> f64 {
    match unit.chars().next().map(|c| c.to_ascii_uppercase()) {
        Some('K') => 1024.0,
        Some('M') => 1024.0 * 1024.0,
        Some('G') => 1024.0 * 1024.0 * 1024.0,
        Some('T') => 1024.0 * 1024.0 * 1024.0 * 1024.0,
        _ => 1.0,
    }
}

fn num(s: &str) -> Option<f64> {
    s.replace(',', ".").parse().ok()
}

fn last_match(rx: &Regex, s: &str) -> Option<String> {
    rx.find_iter(s).flatten().last().map(|m| m.as_str().to_string())
}

fn clean(line: &str) -> String {
    let s = BAR_GLYPHS.replace_all(line, " ");
    let s = BLANK_BRACKETS.replace_all(&s, " ");
    let s = MANY_SPACES.replace_all(&s, "  ");
    let s = s.trim();
    if s.chars().count() > 160 {
        let cut: String = s.chars().take(159).collect();
        format!("{cut}…")
    } else {
        s.to_string()
    }
}

// ── Règles propres à un outil (git, docker, flutter) ─────────────────────────────────────────────

/// `tool` : outil reconnu (« git », « docker », « flutter ») ; None ou autre : lecture générique.
pub fn parse_for(t: &ConsoleTail, tool: Option<&str>) -> ProgressInfo {
    let take = t.lines.len().min(t.cursor_index + 3);
    let lines: Vec<&str> = t.top_lines.iter().map(|s| s.as_str()).chain(t.lines.iter().take(take).map(|s| s.as_str())).filter(|l| !blank(l)).collect();
    let basic = parse(t);
    let special = match tool {
        Some("git") => parse_git(&lines),
        Some("docker") | Some("podman") => parse_docker(&lines),
        Some("flutter") => parse_flutter(&lines),
        _ => None,
    };
    match special {
        None => basic,
        Some(mut sp) => {
            sp.speed = sp.speed.or(basic.speed);
            sp.eta = sp.eta.or(basic.eta);
            sp
        }
    }
}

/// « 2,5 % » : une décimale sous 10 si elle existe, sinon un entier (virgule française).
pub fn format_percent(p: f64) -> String {
    if p < 10.0 && p.fract() != 0.0 {
        let r = (p * 10.0).round() / 10.0;
        if r.fract() == 0.0 { format!("{r:.0} %") } else { format!("{r:.1} %").replace('.', ",") }
    } else {
        format!("{:.0} %", p.round())
    }
}

// git : 4 à 6 étapes qui vont chacune de 0 à 100 % → un seul pourcentage global qui ne recule pas.
const GIT_PHASES: [(&str, f64, f64, &str); 8] = [
    ("Enumerating", 0.0, 2.0, "Énumération des objets"),
    ("Counting", 2.0, 5.0, "Comptage des objets"),
    ("Compressing", 5.0, 10.0, "Compression des objets"),
    ("Receiving", 10.0, 85.0, "Réception des objets"),
    ("Writing", 10.0, 85.0, "Envoi des objets"),
    ("Resolving", 85.0, 95.0, "Résolution des différences"),
    ("Updating files", 95.0, 100.0, "Écriture des fichiers"),
    ("Filtering content", 95.0, 100.0, "Téléchargement des fichiers LFS"),
];

rx!(GIT, r"(?i)^(?:remote:\s*)?(Enumerating|Counting|Compressing|Receiving|Writing|Resolving|Updating files|Filtering content)[^:]*:\s+(\d{1,3})%");
rx!(DOCKER_LAYER, r"^([0-9a-f]{12}):\s+(.+)$");
rx!(DOCKER_SIZE, r"(\d+(?:\.\d+)?)\s*([kKMGT]?B)\s*/\s*(\d+(?:\.\d+)?)\s*([kKMGT]?B)");
rx!(FLUTTER_BUILT, r"(?i)Built\s+(\S+)\s*\(([\d.,]+\s*[KMG]?B)\)");
rx!(FLUTTER_GRADLE, r"(?i)Running Gradle task '([^']+)'");

pub fn parse_git(lines: &[&str]) -> Option<ProgressInfo> {
    for l in lines.iter().rev() {
        let Ok(Some(m)) = GIT.captures(l.trim()) else { continue };
        let name = m.get(1)?.as_str();
        let ph = GIT_PHASES.iter().find(|p| name.len() >= p.0.len() && name[..p.0.len()].eq_ignore_ascii_case(p.0))?;
        let pct = m.get(2)?.as_str().parse::<f64>().ok()?.clamp(0.0, 100.0);
        let overall = ph.1 + (ph.2 - ph.1) * pct / 100.0;
        return Some(ProgressInfo::new(Some(overall), last_match(&SPEED, l), None, Some(format!("{} · {}", ph.3, format_percent(pct))), true));
    }
    None
}

// docker pull : plusieurs couches à la fois → la moyenne de toutes, pas la dernière ligne.
pub fn parse_docker(lines: &[&str]) -> Option<ProgressInfo> {
    let mut layers: Vec<(String, f64)> = Vec::new();
    for raw in lines {
        let Ok(Some(m)) = DOCKER_LAYER.captures(raw.trim()) else { continue };
        let id = m.get(1)?.as_str().to_string();
        let st = m.get(2)?.as_str();
        let frac = || -> f64 {
            let Ok(Some(s)) = DOCKER_SIZE.captures(st) else { return 0.0 };
            let (a, ua, b, ub) = (num(&s[1]), &s[2], num(&s[3]), &s[4]);
            match (a, b) {
                (Some(a), Some(b)) if b > 0.0 => (a * mult(ua) / (b * mult(ub))).clamp(0.0, 1.0),
                _ => 0.0,
            }
        };
        let v = if ["Pull complete", "Already exists", "Layer already exists", "Pushed", "Mounted from"].iter().any(|p| st.starts_with(p)) {
            1.0
        } else if st.starts_with("Extracting") {
            0.7 + 0.3 * frac()
        } else if st.starts_with("Download complete") || st.starts_with("Verifying") {
            0.7
        } else if st.starts_with("Downloading") || st.starts_with("Pushing") {
            0.7 * frac()
        } else {
            0.0 // Waiting, Pulling fs layer, Preparing
        };
        match layers.iter_mut().find(|(k, _)| *k == id) {
            Some(e) => e.1 = v,
            None => layers.push((id, v)),
        }
    }
    if layers.is_empty() {
        return None;
    }
    let done = layers.iter().filter(|(_, v)| *v >= 1.0).count();
    let avg = layers.iter().map(|(_, v)| v).sum::<f64>() / layers.len() as f64;
    Some(ProgressInfo::new(Some(avg * 100.0), None, None, Some(format!("{done} / {} couches terminées", layers.len())), true))
}

// Flutter : pas de pourcentage, mais une étape lisible, puis le fichier produit.
pub fn parse_flutter(lines: &[&str]) -> Option<ProgressInfo> {
    for l in lines.iter().rev() {
        if let Ok(Some(b)) = FLUTTER_BUILT.captures(l) {
            let file = super::shells::file_name(&b[1]);
            return Some(ProgressInfo::new(Some(100.0), None, None, Some(format!("{file} · {}", &b[2])), true));
        }
        if let Ok(Some(g)) = FLUTTER_GRADLE.captures(l) {
            return Some(ProgressInfo::new(None, None, None, Some(format!("Gradle : {}", &g[1])), true));
        }
        let lo = l.to_lowercase();
        let step = if lo.contains("resolving dependencies") {
            Some("Résolution des dépendances")
        } else if lo.contains("downloading packages") {
            Some("Téléchargement des paquets")
        } else if lo.contains("tree-shaken") {
            Some("Optimisation des polices")
        } else if lo.contains("compiling lib") {
            Some("Compilation du code Dart")
        } else if lo.contains("building ") && lo.contains("release") {
            Some("Compilation")
        } else if lo.contains("launching lib") {
            Some("Lancement de l'appli")
        } else {
            None
        };
        if let Some(st) = step {
            return Some(ProgressInfo::new(None, None, None, Some(st.into()), true));
        }
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Simule l'écran d'une console : les lignes données, curseur sur la dernière.
    fn p(lines: &[&str]) -> ProgressInfo {
        parse(&ConsoleTail::new(lines, lines.len() - 1, &[]))
    }

    fn between(v: Option<f64>, lo: f64, hi: f64) {
        let v = v.expect("un pourcentage était attendu");
        assert!((lo..=hi).contains(&v), "{v} pas entre {lo} et {hi}");
    }

    // ── Vrais avancements, reconnus tout de suite ──

    #[test]
    fn pip_download_bar() {
        let r = p(&["Collecting torch", "   ━━━━━━━━━━━━╺━━━━━━━━━━━━━━━━━━━━ 1.2/3.4 GB 25.1 MB/s eta 0:01:28"]);
        between(r.percent, 35.0, 36.0);
        assert!(r.strong);
        assert_eq!(r.speed.as_deref(), Some("25.1 MB/s"));
        assert_eq!(r.eta.as_deref(), Some("0:01:28"));
    }

    #[test]
    fn git_clone_receiving_objects() {
        let r = p(&["Cloning into 'repo'...", "Receiving objects:  45% (1234/2742), 12.30 MiB | 4.10 MiB/s"]);
        assert_eq!(r.percent, Some(45.0));
        assert!(r.strong);
    }

    #[test]
    fn docker_pull_layer() {
        let r = p(&["a1b2c3: Downloading [==========>                    ]  12.3MB/40MB"]);
        between(r.percent, 30.0, 31.0);
        assert!(r.strong);
    }

    #[test]
    fn gradle_executing_bar() {
        let r = p(&["<=========----> 68% EXECUTING [1m 12s]", "> :app:compileDebugKotlin"]);
        assert_eq!(r.percent, Some(68.0));
        assert!(r.strong);
    }

    #[test]
    fn curl_style_size_fraction() {
        let r = p(&["[####      ]  40.0%  32.0/80 MB  2.4 MB/s  eta 0:20"]);
        assert_eq!(r.percent, Some(40.0));
        assert!(r.strong);
    }

    #[test]
    fn powershell_write_progress_bar() {
        let t = ConsoleTail::new(&["", ""], 1, &[" Téléchargement", "    fichier.zip", "    [oooooooooo          ]"]);
        let r = parse(&t);
        assert_eq!(r.percent, Some(50.0));
        assert!(r.line.unwrap().contains("fichier.zip"));
    }

    // ── Des pourcentages qui ne sont pas un avancement ──

    #[test]
    fn measurements_are_not_progress() {
        for line in [
            "Coverage: 87% of statements",
            "All files |   92.5 |    80 | couverture",
            "Disk usage: 45% used",
            "CPU 12% · RAM 3.2/16 GB",
            "Memory: 3.2/16 GB",
            "Model accuracy: 98.1%",
        ] {
            assert_eq!(p(&["Done.", line]).percent, None, "{line}");
        }
    }

    #[test]
    fn lone_percentage_is_weak() {
        let r = p(&["Result: 45%"]);
        assert_eq!(r.percent, Some(45.0));
        assert!(!r.strong);
    }

    #[test]
    fn prompt_lines_are_ignored() {
        let r = p(&["100% done", "PS C:\\Users\\me>"]);
        assert_eq!(r.percent, Some(100.0));
    }

    #[test]
    fn no_progress_gives_last_line() {
        let r = p(&["Starting dev server", "  Local: http://localhost:5173/"]);
        assert_eq!(r.percent, None);
        assert!(r.line.unwrap().contains("localhost"));
    }

    // ── Invites et commandes tapées ──

    #[test]
    fn prompt_detection() {
        for (line, expected) in [
            ("PS C:\\Users\\me>", true),
            ("PS C:\\Users\\me> git status", true),
            ("C:\\Windows>dir", true),
            ("$ npm install", true),
            ("❯ cargo build", true),
            ("Receiving objects: 45%", false),
            ("[####      ] 40%", false),
        ] {
            assert_eq!(is_prompt(line), expected, "{line}");
        }
    }

    #[test]
    fn last_typed_command_found() {
        let t = ConsoleTail::new(&["PS C:\\> Invoke-WebRequest https://x/y.zip -OutFile y.zip", "Writing web request"], 1, &[]);
        assert_eq!(last_typed_command(&t).as_deref(), Some("Invoke-WebRequest https://x/y.zip -OutFile y.zip"));
    }
    #[test]
    fn git_phases_give_one_percentage_that_never_goes_back() {
        let counting = parse_git(&["Cloning into 'x'...", "remote: Counting objects: 100% (500/500), done."]).unwrap();
        let receiving = parse_git(&["remote: Counting objects: 100% (500/500), done.", "Receiving objects:  10% (50/500), 1.2 MiB | 3 MiB/s"]).unwrap();
        let resolving = parse_git(&["Receiving objects: 100% (500/500), done.", "Resolving deltas:   0% (0/300)"]).unwrap();
        assert!(counting.percent < receiving.percent);
        assert!(receiving.percent < resolving.percent); // 100 % d'une étape puis 0 % de la suivante : on avance quand même
        assert_eq!(resolving.percent, Some(85.0));
        assert!(receiving.line.as_deref().unwrap().starts_with("Réception des objets"));
        assert_eq!(receiving.speed.as_deref(), Some("3 MiB/s"));
    }

    #[test]
    fn docker_pull_averages_all_layers_not_the_last_line() {
        let p = parse_docker(&[
            "16: Pulling from library/postgres",
            "aaaaaaaaaaaa: Pull complete",
            "bbbbbbbbbbbb: Already exists",
            "cccccccccccc: Downloading [====================>   ]  90MB/100MB",
            "dddddddddddd: Waiting",
        ])
        .unwrap();
        // Dernière couche à 0 %, une à 90 % (téléchargement = 70 % du travail d'une couche), deux finies.
        let v = p.percent.unwrap();
        assert!((65.0..=67.0).contains(&v), "{v}");
        assert_eq!(p.line.as_deref(), Some("2 / 4 couches terminées"));
    }

    #[test]
    fn flutter_shows_the_step_then_the_built_file() {
        assert_eq!(parse_flutter(&["Running Gradle task 'assembleRelease'...   "]).unwrap().line.as_deref(), Some("Gradle : assembleRelease"));
        let done = parse_flutter(&["Running Gradle task 'assembleRelease'... 85,2s", "√ Built build\\app\\outputs\\flutter-apk\\app-release.apk (21.3MB)"]).unwrap();
        assert_eq!(done.line.as_deref(), Some("app-release.apk · 21.3MB"));
        assert_eq!(done.percent, Some(100.0));
    }

    #[test]
    fn tool_rules_only_apply_to_their_tool() {
        let t = ConsoleTail::new(&["Receiving objects:  10% (50/500)"], 0, &[]);
        assert_eq!(parse_for(&t, None).percent, Some(10.0)); // lecture générique
        assert_eq!(parse_for(&t, Some("git")).percent, Some(17.5)); // règle git : 10 % + 10 % de 75
    }

    #[test]
    fn percent_is_written_the_french_way() {
        assert_eq!(format_percent(10.0), "10 %");
        assert_eq!(format_percent(2.5), "2,5 %");
        assert_eq!(format_percent(0.0), "0 %");
        assert_eq!(format_percent(99.6), "100 %");
    }
}
