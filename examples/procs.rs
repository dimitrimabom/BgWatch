//! Montre ce que le cerveau Rust voit sur ce PC : les shells hôtes et ce qu'ils exécutent
//! (noms et numéros seulement, jamais les lignes de commande). Ne touche à rien.
use bgwatch_rs::brain::scan::{self, HostKind, Rates, Tree};
use bgwatch_rs::winproc::{self, WinLookup};

fn main() {
    let entries = winproc::snapshot();
    let tree = Tree::new(entries.clone());
    let mut lookup = WinLookup::new();
    let me = std::process::id();
    let hosts = scan::find_hosts(&tree, &mut lookup, me, true, true);
    println!("{} processus, {} hôte(s)", entries.len(), hosts.len());
    let cpus = std::thread::available_parallelism().map(|n| n.get()).unwrap_or(1);
    let t0 = std::time::Instant::now();
    let mut all: Vec<(String, Vec<(u32, Rates)>)> = Vec::new();
    for h in &hosts {
        let kind = match h.kind { HostKind::Interactive => "interactif", HostKind::NonInteractive => "non interactif", HostKind::Claude => "lanceur Claude" };
        let jobs = scan::host_jobs(h, &tree, &mut lookup);
        println!("- {} (pid {}) : {kind}, {} tâche(s), {} enveloppe(s)", h.entry.name, h.entry.pid, jobs.jobs.len(), jobs.launcher_children);
        for (e, info) in &jobs.jobs {
            let members = scan::job_tree(e, info, &tree, &mut lookup);
            println!("    · {} (pid {}), {} processus", e.name, e.pid, members.len());
            all.push((e.name.clone(), members.iter().map(|m| (m.pid, Rates::default())).collect()));
        }
    }
    // Deux mesures à une seconde d'écart sur la première tâche trouvée.
    if let Some((name, members)) = all.first_mut() {
        for _ in 0..2 {
            for (pid, r) in members.iter_mut() {
                if let Some(h) = lookup.handle(*pid) {
                    let s = h.sample();
                    r.update(s.cpu_100ns, s.io_bytes, t0.elapsed().as_secs_f64(), cpus);
                }
            }
            std::thread::sleep(std::time::Duration::from_secs(1));
        }
        let cpu: f64 = members.iter().map(|(_, r)| r.cpu_percent).sum();
        println!("tâche « {name} » : CPU {cpu:.1} %");
    }
}
