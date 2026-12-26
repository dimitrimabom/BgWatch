//! Détection d'une tâche « peut-être bloquée » : plus de CPU, plus de disque, plus de nouvelle ligne.
//! Portage de `Stuck.cs`.

use super::model::Ts;

/// Seuils sous lesquels une commande est considérée comme à l'arrêt.
pub const QUIET_CPU_PERCENT: f64 = 0.5;
pub const QUIET_IO_BYTES_PER_SEC: f64 = 1024.0;
/// Au-delà (secondes), le programme a probablement dormi (veille du PC) : on repart de zéro.
pub const MAX_GAP_SECS: i64 = 15;

pub fn is_quiet(cpu_percent: f64, io_bytes_per_sec: f64) -> bool {
    cpu_percent < QUIET_CPU_PERCENT && io_bytes_per_sec < QUIET_IO_BYTES_PER_SEC
}

/// Nouvelle valeur de « à l'arrêt depuis » : conservée tant que rien ne bouge, effacée dès qu'il y a de l'activité.
pub fn track(since: Option<Ts>, quiet: bool, output_changed: bool, now: Ts, last_tick: Option<Ts>) -> Option<Ts> {
    if !quiet || output_changed {
        return None;
    }
    if last_tick.is_some_and(|t| now - t > MAX_GAP_SECS) {
        return Some(now);
    }
    Some(since.unwrap_or(now))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn quiet_needs_no_cpu_and_no_disk() {
        assert!(is_quiet(0.0, 0.0));
        assert!(!is_quiet(3.0, 0.0));
        assert!(!is_quiet(0.0, 5000.0));
    }

    #[test]
    fn idle_since_is_kept_while_nothing_moves() {
        assert_eq!(track(None, true, false, 100, Some(95)), Some(100));
        assert_eq!(track(Some(100), true, false, 105, Some(100)), Some(100));
    }

    #[test]
    fn activity_or_new_output_clears_it() {
        assert_eq!(track(Some(100), false, false, 105, Some(100)), None);
        assert_eq!(track(Some(100), true, true, 105, Some(100)), None);
    }

    #[test]
    fn a_long_gap_means_the_pc_slept_so_we_start_over() {
        assert_eq!(track(Some(100), true, false, 500, Some(100)), Some(500));
    }
}
