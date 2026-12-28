// Comparaison avec le C# : mêmes journaux, même heure fixe, chiffres seulement (aucun texte lu).
use bgwatch_rs::brain::{quota, usage_log::ClaudeUsageLog};

fn main() {
    let now: i64 = 1798309484;
    let mut log = ClaudeUsageLog::new(ClaudeUsageLog::default_root().expect("dossier personnel introuvable"));
    let mut entries = log.refresh(now);
    entries.retain(|e| e.utc < now);
    let dump: String = entries.iter().map(|e| format!("{}|{}|{:.6}|{}\n", e.id, e.utc, e.cost, e.context_tokens)).collect();
    std::fs::write(r"C:\Users\rina\AppData\Local\Temp\claude\s\816881739223\scratchpad\rs-entries.txt", dump).unwrap();
    let total: f64 = entries.iter().map(|e| e.cost).sum();
    let ctx: i64 = entries.iter().map(|e| e.context_tokens).sum();
    let r = quota::compute(&entries, &[], now, Some("Pro"));
    println!("count={}", entries.len());
    println!("total_cost={total:.6}");
    println!("context_sum={ctx}");
    println!("five_cost={:.6}", r.five_hour.local_cost);
    println!("five_pct={:?}", r.five_hour.percent.map(|p| (p * 1e6).round() / 1e6));
    println!("five_reset={:?}", r.five_hour.resets_at);
    println!("seven_cost={:.6}", r.seven_day.local_cost);
    println!("heavy={:?}", r.heavy.map(|h| h.context_tokens));
}
