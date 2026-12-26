//! Pondération d'une réponse Claude, en dollars équivalent API (prix publics, décembre 2026).
//! Le quota d'un abonnement n'est pas facturé ainsi : c'est une échelle commune pour comparer Opus,
//! Sonnet et Haiku entre eux. Portage de `QuotaPricing.cs`.

/// Prix par million de tokens : entrée, écriture cache 5 min, écriture cache 1 h, lecture cache, sortie.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Rates {
    pub input: f64,
    pub write_5m: f64,
    pub write_1h: f64,
    pub read: f64,
    pub output: f64,
}

const fn r(input: f64, write_5m: f64, write_1h: f64, read: f64, output: f64) -> Rates {
    Rates { input, write_5m, write_1h, read, output }
}

const OPUS_55: Rates = r(4.0, 5.0, 8.0, 0.20, 20.0);
const OPUS_5: Rates = r(5.0, 6.25, 10.0, 0.50, 25.0);
const SONNET_55: Rates = r(2.0, 2.5, 4.0, 0.10, 10.0);
const SONNET_46: Rates = r(3.0, 3.75, 6.0, 0.30, 15.0);
const HAIKU_55: Rates = r(0.10, 0.125, 0.20, 0.01, 0.50);
const HAIKU_55_LONG: Rates = r(0.50, 0.625, 1.0, 0.05, 2.50);
const HAIKU_45: Rates = r(1.0, 1.25, 2.0, 0.10, 5.0);
const FABLE_52: Rates = r(8.0, 10.0, 16.0, 0.20, 40.0);
const FABLE_5: Rates = r(10.0, 12.5, 20.0, 1.0, 50.0);

/// Tarif du modèle ; un modèle inconnu prend celui de sa famille (Sonnet par défaut).
pub fn rates_for(model: Option<&str>, prompt_tokens: i64) -> Rates {
    let m = model.unwrap_or("").to_lowercase();
    if m.contains("haiku") {
        if m.contains("4-5") {
            return HAIKU_45;
        }
        return if prompt_tokens > 100_000 { HAIKU_55_LONG } else { HAIKU_55 };
    }
    if m.contains("fable") || m.contains("mythos") {
        return if m.contains("5-2") { FABLE_52 } else { FABLE_5 };
    }
    if m.contains("opus") {
        return if m.contains("5-5") { OPUS_55 } else { OPUS_5 }; // Opus 4.5 à 5 : même tarif
    }
    if m.contains("sonnet") && (m.contains("4-6") || m.contains("4-5") || m.contains("sonnet-4")) {
        return SONNET_46;
    }
    SONNET_55
}

/// Coût d'une réponse, en dollars équivalent API.
pub fn cost(model: Option<&str>, input: i64, write_5m: i64, write_1h: i64, read: i64, output: i64, fast: bool) -> f64 {
    let r = rates_for(model, input + write_5m + write_1h + read);
    let c = (input as f64 * r.input
        + write_5m as f64 * r.write_5m
        + write_1h as f64 * r.write_1h
        + read as f64 * r.read
        + output as f64 * r.output)
        / 1_000_000.0;
    if fast { c * 2.0 } else { c } // mode rapide : prix doublés (Opus 5.5)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn near(a: f64, b: f64) {
        assert!((a - b).abs() < 1e-6, "{a} différent de {b}");
    }

    #[test]
    fn pricing_matches_published_rates() {
        let m = 1_000_000;
        // 1 M tokens en entrée + 1 M en sortie sur Opus 5.5 : 4 $ + 20 $.
        near(cost(Some("claude-opus-5-5"), m, 0, 0, 0, m, false), 24.0);
        near(cost(Some("claude-opus-5-5"), m, 0, 0, 0, m, true), 48.0);
        near(cost(Some("claude-sonnet-5-5"), 0, 0, 0, m, 0, false), 0.10);
        near(cost(Some("claude-opus-4-7"), 0, 0, 0, 0, m, false), 25.0);
        // Haiku 5.5 : tarif long contexte au-delà de 100 k tokens.
        near(cost(Some("claude-haiku-5-5"), 100_000, 0, 0, 0, 0, false), 0.01);
        near(cost(Some("claude-haiku-5-5"), 200_000, 0, 0, 0, 0, false), 0.10);
    }

    #[test]
    fn unknown_models_take_their_family_or_sonnet() {
        assert_eq!(rates_for(Some("claude-sonnet-4-6"), 0), SONNET_46);
        assert_eq!(rates_for(Some("claude-fable-5-2"), 0), FABLE_52);
        assert_eq!(rates_for(Some("modele-inconnu"), 0), SONNET_55);
        assert_eq!(rates_for(None, 0), SONNET_55);
    }
}
