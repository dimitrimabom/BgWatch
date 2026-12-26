//! Arbre des processus : repère les shells « hôtes » (ceux où quelqu'un, ou Claude, tape des commandes)
//! et ce qu'ils exécutent. Logique pure : les informations d'un processus viennent d'un `ProcLookup`
//! (l'API Windows sur le PC, un faux dans les tests). Portage des étapes 1 et 2 de `Scanner.Tick`.

use std::collections::HashMap;

use super::shells;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ProcEntry {
    pub pid: u32,
    pub ppid: u32,
    pub name: String,
}

/// Ce qu'on lit d'un processus ouvert.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ProcInfo {
    /// Heure de démarrage (FILETIME : 100 ns depuis 1601), sert aussi à distinguer deux processus de même numéro.
    pub creation: i64,
    pub cmdline: String,
}

pub trait ProcLookup {
    /// None si le processus ne peut pas être ouvert (droits, déjà terminé).
    fn info(&mut self, e: &ProcEntry) -> Option<ProcInfo>;
}

/// Ligne de commande, ou le nom du programme quand elle est illisible.
fn cmd<'a>(e: &'a ProcEntry, i: &'a ProcInfo) -> &'a str {
    if i.cmdline.trim().is_empty() { &e.name } else { &i.cmdline }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum HostKind {
    Interactive,
    NonInteractive,
    Claude,
}

#[derive(Debug, Clone)]
pub struct Host {
    pub entry: ProcEntry,
    pub info: ProcInfo,
    pub kind: HostKind,
}

pub struct Tree {
    pub entries: Vec<ProcEntry>,
    by_pid: HashMap<u32, usize>,
    kids: HashMap<u32, Vec<usize>>,
}

impl Tree {
    pub fn new(entries: Vec<ProcEntry>) -> Self {
        let mut by_pid = HashMap::new();
        let mut kids: HashMap<u32, Vec<usize>> = HashMap::new();
        for (i, e) in entries.iter().enumerate() {
            by_pid.insert(e.pid, i);
            kids.entry(e.ppid).or_default().push(i);
        }
        Self { entries, by_pid, kids }
    }

    pub fn get(&self, pid: u32) -> Option<&ProcEntry> {
        self.by_pid.get(&pid).map(|&i| &self.entries[i])
    }

    pub fn children(&self, pid: u32) -> Vec<&ProcEntry> {
        self.kids.get(&pid).map(|v| v.iter().map(|&i| &self.entries[i]).collect()).unwrap_or_default()
    }

    fn parent_of(&self, e: &ProcEntry) -> Option<&ProcEntry> {
        if e.ppid == 0 || e.ppid == e.pid { None } else { self.get(e.ppid) }
    }

    /// Le processus est BgWatch lui-même ou un de ses descendants.
    pub fn under_self(&self, e: &ProcEntry, self_pid: u32) -> bool {
        let mut cur = e;
        for _ in 0..32 {
            if cur.pid == self_pid || cur.ppid == self_pid {
                return true;
            }
            match self.parent_of(cur) {
                Some(p) => cur = p,
                None => return false,
            }
        }
        false
    }

    /// Un ancêtre est claude.exe.
    pub fn under_claude(&self, e: &ProcEntry) -> bool {
        let mut cur = e;
        for _ in 0..32 {
            match self.parent_of(cur) {
                Some(p) => {
                    if p.name.eq_ignore_ascii_case("claude.exe") {
                        return true;
                    }
                    cur = p;
                }
                None => return false,
            }
        }
        false
    }
}

/// Étape 1 : les shells hôtes.
pub fn find_hosts(tree: &Tree, lookup: &mut dyn ProcLookup, self_pid: u32, include_non_interactive: bool, show_claude: bool) -> Vec<Host> {
    let mut hosts = Vec::new();
    for e in &tree.entries {
        if !shells::is_shell(&e.name) || e.pid == self_pid || tree.under_self(e, self_pid) {
            continue;
        }
        let Some(info) = lookup.info(e) else { continue };
        let line = cmd(e, &info).to_string();
        // Shell lanceur de Claude Code : son enfant est la commande demandée par Claude.
        if shells::is_claude_launcher(Some(&line)) {
            if show_claude {
                hosts.push(Host { entry: e.clone(), info, kind: HostKind::Claude });
            }
            continue;
        }
        if shells::is_interactive(&e.name, Some(&line)) {
            hosts.push(Host { entry: e.clone(), info, kind: HostKind::Interactive });
        } else if include_non_interactive && !tree.under_claude(e) {
            let parent = tree.get(e.ppid);
            if shells::is_browser_helper(Some(&line), parent.map(|p| p.name.as_str())) {
                continue; // passerelle d'extension
            }
            if !parent.is_some_and(|p| shells::is_shell(&p.name)) {
                hosts.push(Host { entry: e.clone(), info, kind: HostKind::NonInteractive });
            }
        }
    }
    hosts
}

pub struct Jobs {
    pub jobs: Vec<(ProcEntry, ProcInfo)>,
    /// Lanceurs Claude imbriqués (cmd → powershell) : l'enveloppe, pas une tâche.
    pub launcher_children: usize,
}

/// Étape 2 : ce qu'un hôte exécute (ses enfants directs qui ne sont ni du bruit ni des shells interactifs).
pub fn host_jobs(host: &Host, tree: &Tree, lookup: &mut dyn ProcLookup) -> Jobs {
    let mut out = Jobs { jobs: Vec::new(), launcher_children: 0 };
    for c in tree.children(host.entry.pid) {
        if shells::is_ignored_child(&c.name) {
            continue;
        }
        let Some(ci) = lookup.info(c) else { continue };
        if ci.creation < host.info.creation {
            continue; // pid réutilisé : ce n'est pas un vrai enfant
        }
        let line = cmd(c, &ci).to_string();
        if shells::is_browser_helper(Some(&line), None) {
            continue;
        }
        if shells::is_shell(&c.name) && shells::is_claude_launcher(Some(&line)) {
            out.launcher_children += 1;
            continue;
        }
        if shells::is_shell(&c.name) && shells::is_interactive(&c.name, Some(&line)) {
            continue;
        }
        out.jobs.push((c.clone(), ci));
    }
    out
}

/// Une tâche et tous ses sous-processus (profondeur 12 au plus), à additionner pour CPU, mémoire et E/S.
pub fn job_tree(root: &ProcEntry, root_info: &ProcInfo, tree: &Tree, lookup: &mut dyn ProcLookup) -> Vec<ProcEntry> {
    let mut out = Vec::new();
    let mut stack = vec![(root.clone(), root_info.creation, 0usize)];
    while let Some((e, creation, depth)) = stack.pop() {
        if depth < 12 {
            for k in tree.children(e.pid) {
                if shells::is_ignored_child(&k.name) {
                    continue;
                }
                if let Some(ki) = lookup.info(k) {
                    if ki.creation >= creation {
                        stack.push((k.clone(), ki.creation, depth + 1));
                    }
                }
            }
        }
        out.push(e);
    }
    out
}

/// Clé stable d'une tâche : numéro + heure de départ.
/// Un processus peut être rattaché à une commande annoncée par Claude s'il est orphelin ou si son parent
/// est un shell (que BgWatch n'a pas reconnu comme lanceur de Claude). Sous un autre programme
/// (npm → node), c'est une suite de la tâche du parent : on n'y touche pas.
pub fn can_adopt(parent_exists: bool, parent_is_shell: bool) -> bool {
    !parent_exists || parent_is_shell
}

/// Un ancêtre de ce processus est déjà une tâche affichée.
pub fn under_tracked_job(pid: u32, parent_of: &dyn Fn(u32) -> Option<u32>, is_tracked: &dyn Fn(u32) -> bool) -> bool {
    let mut cur = parent_of(pid);
    for _ in 0..16 {
        match cur {
            Some(c) if c != 0 => {
                if is_tracked(c) {
                    return true;
                }
                cur = parent_of(c);
            }
            _ => return false,
        }
    }
    false
}

pub fn job_key(pid: u32, creation: i64) -> String {
    format!("{pid}:{creation}")
}

/// CPU (% de toute la machine) et débit disque d'un processus, calculés entre deux mesures.
#[derive(Debug, Default, Clone)]
pub struct Rates {
    last: Option<(u64, u64, f64)>,
    pub cpu_percent: f64,
    pub io_per_sec: f64,
}

impl Rates {
    /// `cpu_100ns` : temps processeur cumulé ; `io_bytes` : octets cumulés ; `t` : secondes (horloge quelconque, croissante).
    pub fn update(&mut self, cpu_100ns: u64, io_bytes: u64, t: f64, cpu_count: usize) {
        if let Some((c0, io0, t0)) = self.last {
            let dt = t - t0;
            if dt > 0.05 {
                self.cpu_percent = (cpu_100ns.saturating_sub(c0) as f64 / 1e7 / dt / cpu_count.max(1) as f64 * 100.0).max(0.0);
                self.io_per_sec = io_bytes.saturating_sub(io0) as f64 / dt;
            } else {
                return; // mesure trop rapprochée : on garde la précédente comme référence
            }
        }
        self.last = Some((cpu_100ns, io_bytes, t));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    struct Fake(HashMap<u32, ProcInfo>);
    impl ProcLookup for Fake {
        fn info(&mut self, e: &ProcEntry) -> Option<ProcInfo> {
            self.0.get(&e.pid).cloned()
        }
    }

    fn p(pid: u32, ppid: u32, name: &str) -> ProcEntry {
        ProcEntry { pid, ppid, name: name.into() }
    }

    fn fake(list: &[(u32, i64, &str)]) -> Fake {
        Fake(list.iter().map(|&(pid, creation, cmd)| (pid, ProcInfo { creation, cmdline: cmd.into() })).collect())
    }

    #[test]
    fn an_interactive_shell_with_a_running_program_has_one_job() {
        let tree = Tree::new(vec![
            p(1, 0, "explorer.exe"),
            p(10, 1, "pwsh.exe"),
            p(11, 10, "conhost.exe"),
            p(12, 10, "python.exe"),
            p(13, 12, "python.exe"),
        ]);
        let mut l = fake(&[(10, 100, r#""C:\Program Files\PowerShell\7\pwsh.exe" -NoLogo"#), (11, 101, "conhost.exe"), (12, 200, "python train.py"), (13, 210, "python worker.py")]);
        let hosts = find_hosts(&tree, &mut l, 999, false, true);
        assert_eq!(hosts.len(), 1);
        assert_eq!(hosts[0].kind, HostKind::Interactive);
        let jobs = host_jobs(&hosts[0], &tree, &mut l);
        assert_eq!(jobs.jobs.len(), 1);
        assert_eq!(jobs.jobs[0].0.pid, 12);
        // la tâche compte ses sous-processus
        assert_eq!(job_tree(&jobs.jobs[0].0, &jobs.jobs[0].1, &tree, &mut l).len(), 2);
    }

    #[test]
    fn a_reused_pid_older_than_the_shell_is_not_a_child() {
        let tree = Tree::new(vec![p(10, 1, "pwsh.exe"), p(12, 10, "node.exe")]);
        let mut l = fake(&[(10, 500, "pwsh.exe"), (12, 100, "node x.js")]);
        let h = find_hosts(&tree, &mut l, 999, false, true);
        assert!(host_jobs(&h[0], &tree, &mut l).jobs.is_empty());
    }

    #[test]
    fn claude_launchers_are_hosts_only_when_claude_is_shown() {
        let tree = Tree::new(vec![p(5, 1, "claude.exe"), p(10, 5, "powershell.exe"), p(12, 10, "npm.exe")]);
        let mut l = fake(&[(5, 1, "claude"), (10, 10, "powershell -Command __claudeCodeScript"), (12, 20, "npm run build")]);
        let shown = find_hosts(&tree, &mut l, 999, true, true);
        assert_eq!(shown.len(), 1);
        assert_eq!(shown[0].kind, HostKind::Claude);
        assert!(find_hosts(&tree, &mut l, 999, true, false).is_empty());
    }

    #[test]
    fn non_interactive_shells_need_the_option_and_must_not_sit_under_claude_or_a_shell() {
        let tree = Tree::new(vec![
            p(1, 0, "explorer.exe"),
            p(20, 1, "cmd.exe"), // « cmd /c » lancé par un programme
            p(21, 20, "cmd.exe"), // sous un shell : suite de la même commande
        ]);
        let mut l = fake(&[(20, 1, "cmd /c build.bat"), (21, 2, "cmd /c step.bat")]);
        assert!(find_hosts(&tree, &mut l, 999, false, true).is_empty());
        let hosts = find_hosts(&tree, &mut l, 999, true, true);
        assert_eq!(hosts.len(), 1);
        assert_eq!(hosts[0].entry.pid, 20);
        assert_eq!(hosts[0].kind, HostKind::NonInteractive);
    }

    #[test]
    fn browser_extension_gateways_and_bgwatch_itself_are_left_out() {
        let tree = Tree::new(vec![p(1, 0, "chrome.exe"), p(30, 1, "cmd.exe"), p(40, 0, "bgwatch.exe"), p(41, 40, "pwsh.exe")]);
        let mut l = fake(&[(30, 1, "cmd /c host.bat"), (41, 2, "pwsh.exe")]);
        assert!(find_hosts(&tree, &mut l, 40, true, true).is_empty());
    }

    #[test]
    fn nested_claude_launchers_are_counted_not_listed() {
        let tree = Tree::new(vec![p(10, 5, "cmd.exe"), p(11, 10, "powershell.exe")]);
        let mut l = fake(&[(10, 1, "cmd.exe /c __claudeCodeScript"), (11, 5, "powershell -c __claudeCodeScript x")]);
        let h = find_hosts(&Tree::new(vec![p(10, 5, "cmd.exe")]), &mut l, 999, true, true);
        let j = host_jobs(&h[0], &tree, &mut l);
        assert!(j.jobs.is_empty());
        assert_eq!(j.launcher_children, 1);
    }

    #[test]
    fn ancestors_are_found_with_a_bounded_walk() {
        let tree = Tree::new(vec![p(1, 1, "loop.exe"), p(2, 1, "claude.exe"), p(3, 2, "bash.exe"), p(4, 3, "node.exe")]);
        assert!(tree.under_claude(tree.get(4).unwrap()));
        assert!(!tree.under_claude(tree.get(2).unwrap()));
        assert!(!tree.under_claude(tree.get(1).unwrap())); // son propre parent : pas de boucle infinie
    }

    #[test]
    fn rates_are_computed_between_two_measures() {
        let mut r = Rates::default();
        r.update(0, 0, 10.0, 4);
        assert_eq!(r.cpu_percent, 0.0);
        // 2 s de temps processeur en 4 s sur 4 cœurs = 12,5 % de la machine ; 4 Mo en 4 s = 1 Mo/s
        r.update(20_000_000, 4_000_000, 14.0, 4);
        assert!((r.cpu_percent - 12.5).abs() < 1e-9);
        assert_eq!(r.io_per_sec, 1_000_000.0);
        // deux mesures à 10 ms : ignorée, la référence reste celle d'avant
        r.update(20_000_100, 4_000_010, 14.01, 4);
        assert!((r.cpu_percent - 12.5).abs() < 1e-9);
        // compteurs qui reculent (processus relancé) : jamais négatif
        r.update(0, 0, 18.0, 4);
        assert_eq!(r.cpu_percent, 0.0);
        assert_eq!(r.io_per_sec, 0.0);
    }

    #[test]
    fn orphans_and_children_of_shells_can_be_adopted() {
        assert!(can_adopt(false, false));
        assert!(can_adopt(true, true));
        assert!(!can_adopt(true, false));
    }

    #[test]
    fn a_tracked_ancestor_is_found_and_loops_stop() {
        let parents: std::collections::HashMap<u32, u32> = [(4, 3), (3, 2), (2, 1)].into();
        let parent_of = |p: u32| parents.get(&p).copied();
        assert!(under_tracked_job(4, &parent_of, &|p| p == 2));
        assert!(!under_tracked_job(4, &parent_of, &|p| p == 9));
        assert!(!under_tracked_job(1, &parent_of, &|_| true));
        let looping = |p: u32| Some(if p == 1 { 2 } else { 1 });
        assert!(!under_tracked_job(1, &looping, &|_| false));
    }
}
