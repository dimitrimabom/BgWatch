//! Ce qu'une tâche a consommé depuis son départ : pic de mémoire, CPU moyen, volume lu et écrit.
//! Tout vient de mesures déjà faites chaque seconde. Portage de `ResourceTrack.cs`.

/// Un trou de plus de 5 s (veille du PC) ne compte pas comme du temps d'activité.
const MAX_GAP_SECONDS: f64 = 5.0;

#[derive(Debug, Default, Clone)]
pub struct ResourceTrack {
    cpu_sum: f64,
    samples: u32,
    pub peak_memory: u64,
    pub io_total_bytes: f64,
}

impl ResourceTrack {
    pub fn add(&mut self, cpu_percent: f64, memory_bytes: u64, io_bytes_per_sec: f64, seconds: f64) {
        self.samples += 1;
        self.cpu_sum += cpu_percent.clamp(0.0, 100.0);
        self.peak_memory = self.peak_memory.max(memory_bytes);
        if io_bytes_per_sec > 0.0 && seconds > 0.0 {
            self.io_total_bytes += io_bytes_per_sec * seconds.min(MAX_GAP_SECONDS);
        }
    }

    pub fn average_cpu(&self) -> f64 {
        if self.samples == 0 { 0.0 } else { self.cpu_sum / self.samples as f64 }
    }

    pub fn samples(&self) -> u32 {
        self.samples
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn peak_average_and_volume_are_kept() {
        let mut r = ResourceTrack::default();
        r.add(10.0, 100, 1000.0, 1.0);
        r.add(30.0, 500, 1000.0, 1.0);
        r.add(150.0, 200, 0.0, 1.0);
        assert_eq!(r.peak_memory, 500);
        assert!((r.average_cpu() - (10.0 + 30.0 + 100.0) / 3.0).abs() < 1e-9);
        assert_eq!(r.io_total_bytes, 2000.0);
    }

    #[test]
    fn a_long_gap_counts_for_five_seconds_only() {
        let mut r = ResourceTrack::default();
        r.add(0.0, 0, 100.0, 600.0);
        assert_eq!(r.io_total_bytes, 500.0);
    }
}
