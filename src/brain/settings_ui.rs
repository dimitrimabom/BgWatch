//! Les pages de la fenêtre de réglages : quelles options, sous quel titre, avec quel texte d'aide.
//! Pure logique (pas de fenêtre) : la fenêtre ne fait qu'afficher ces lignes et renvoyer les clics.

use super::settings::Settings;

#[derive(Debug, Clone, PartialEq)]
pub struct Row {
    pub id: &'static str,
    pub title: &'static str,
    pub desc: &'static str,
    pub on: bool,
}

pub const PAGES: [&str; 8] = ["Général", "Panneau", "Tâches", "Quotas", "Sur ce PC", "Téléphone", "Agents", "Mises à jour"];

pub fn page_help(page: usize) -> &'static str {
    match page {
        0 => "Le comportement général de BgWatch.",
        1 => "Ce que le panneau montre et comment il se tient.",
        2 => "Quelles commandes BgWatch suit.",
        3 => "Ce qu'il reste sur chaque abonnement, à caler sur le vrai chiffre.",
        4 => "Les alertes affichées sur ce PC quand une tâche se termine.",
        5 => "Copier les alertes sur le téléphone, par Wi-Fi.",
        6 => "Les agents IA qui annoncent leurs tâches à BgWatch.",
        _ => "BgWatch cherche les nouvelles versions sur GitHub.",
    }
}

macro_rules! rows {
    ($s:expr; $( ($id:literal, $title:literal, $desc:literal, $f:ident) ),* $(,)?) => {
        vec![ $( Row { id: $id, title: $title, desc: $desc, on: $s.$f } ),* ]
    };
}

pub fn rows(page: usize, s: &Settings) -> Vec<Row> {
    match page {
        0 => rows!(s;
            ("hotkey", "Raccourci clavier", "Ouvre le panneau depuis n'importe où", hotkey),
            ("missed_log", "Garder la trace des commandes manquées", "Pour comprendre pourquoi une commande n'a pas été vue", missed_log)),
        1 => rows!(s;
            ("panel_pinned", "Panneau épinglé", "Reste ouvert quand on clique ailleurs", panel_pinned),
            ("pinned_on_top", "Toujours au premier plan", "Épinglé, il passe devant les autres fenêtres", pinned_on_top),
            ("group_by_project", "Grouper par projet", "Les tâches d'un même dossier ensemble", group_by_project),
            ("card_details", "Détails sur les cartes", "Processeur, mémoire et commande exacte", card_details)),
        2 => rows!(s;
            ("show_claude", "Suivre les commandes de Claude Code", "Montre ce que Claude lance dans le terminal", show_claude),
            ("include_non_interactive", "Inclure les commandes non interactives", "Celles lancées par des scripts et des outils", include_non_interactive)),
        3 => rows!(s;
            ("show_quota", "Afficher les quotas dans le panneau", "Une ligne par agent, avec les jauges 5 heures et semaine", show_quota),
            ("quota_alerts", "Me prévenir quand une limite approche", "Avant la remise à zéro", quota_alerts),
            ("quota_advice", "Conseils d'économie", "Une phrase quand une conversation devient très lourde", quota_advice),
            ("claude_o_auth_usage", "Claude : chiffre exact par le compte", "Demande la valeur réelle à Anthropic", claude_o_auth_usage),
            ("claude_desktop_usage", "Claude : lire l'appli de bureau", "Utilise les relevés de l'appli Claude", claude_desktop_usage),
            ("antigravity_local_usage", "Antigravity : lecture locale", "Interroge Antigravity sur ce PC", antigravity_local_usage)),
        4 => rows!(s;
            ("notify", "Notifier la fin d'une tâche", "Une alerte quand une tâche longue se termine", notify),
            ("notify_failures_always", "Toujours signaler les échecs", "Même quand la tâche était courte", notify_failures_always),
            ("notify_claude", "Inclure les commandes de Claude", "Claude affiche déjà leur résultat", notify_claude),
            ("notify_claude_waiting", "Quand Claude attend ma réponse", "Autorisation, question, saisie", notify_claude_waiting)),
        5 => rows!(s;
            ("phone_enabled", "Envoyer les alertes au téléphone", "Appli BgWatch pour Android, même Wi-Fi", phone_enabled),
            ("phone_only_away", "Seulement quand je suis absent", "Pas d'alerte sur le téléphone si vous êtes au PC", phone_only_away),
            ("phone_mirror", "Refléter les tâches en cours", "Le téléphone montre aussi ce qui tourne", phone_mirror)),
        6 => rows!(s;
            ("agents_enabled", "Accepter les tâches des agents", "Claude Code et les autres, par le serveur MCP", agents_enabled)),
        _ => rows!(s;
            ("auto_update", "Mettre à jour automatiquement", "Installe les nouvelles versions sans demander", auto_update)),
    }
}

/// Applique un clic ; false si l'identifiant est inconnu.
pub fn set(s: &mut Settings, id: &str, on: bool) -> bool {
    macro_rules! assign {
        ($($name:literal => $f:ident),* $(,)?) => {
            match id { $( $name => s.$f = on, )* _ => return false }
        };
    }
    assign!(
        "hotkey" => hotkey, "missed_log" => missed_log, "panel_pinned" => panel_pinned, "pinned_on_top" => pinned_on_top,
        "group_by_project" => group_by_project, "card_details" => card_details, "show_claude" => show_claude,
        "include_non_interactive" => include_non_interactive, "show_quota" => show_quota, "quota_alerts" => quota_alerts,
        "quota_advice" => quota_advice, "claude_o_auth_usage" => claude_o_auth_usage, "claude_desktop_usage" => claude_desktop_usage,
        "antigravity_local_usage" => antigravity_local_usage, "notify" => notify, "notify_failures_always" => notify_failures_always,
        "notify_claude" => notify_claude, "notify_claude_waiting" => notify_claude_waiting, "phone_enabled" => phone_enabled,
        "phone_only_away" => phone_only_away, "phone_mirror" => phone_mirror, "agents_enabled" => agents_enabled, "auto_update" => auto_update,
    );
    true
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn every_row_can_be_toggled() {
        let mut s = Settings::default();
        for page in 0..PAGES.len() {
            for r in rows(page, &s) {
                let mut t = s.clone();
                assert!(set(&mut t, r.id, !r.on), "{}", r.id);
                let after = rows(page, &t).into_iter().find(|x| x.id == r.id).unwrap();
                assert_eq!(after.on, !r.on, "{}", r.id);
            }
        }
        assert!(!set(&mut s, "inconnu", true));
    }
}
