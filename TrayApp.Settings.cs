namespace BgWatch;

internal sealed partial class TrayApp
{
    // ── Réglages ─────────────────────────────────────────────────────────────────────────────────────
    // Pages : 0 Réglages (courte), 1 Quotas, 2 Alertes en détail, 3 Téléphone, 4 Agents IA.
    const int QuotaSection = 1;
    const int NotificationsIndex = 2;
    const int PhoneIndex = 3;
    const int AgentsIndex = 4;
    bool _advancedOpen;
    static string GroupApp => L.T("Application", "Application");
    static string GroupWatch => L.T("Surveillance", "Monitoring");
    static string GroupAlerts => L.T("Alertes", "Alerts");
    static string GroupAgents => L.T("Agents IA", "AI agents");

    /// <summary>Rubrique « Notifications » : quand BgWatch prévient, puis le résumé, le téléphone et les règles par commande.</summary>
    SettingsForm.Section NotificationsSection()
    {
        void Save() => _settings.Save();
        bool Notifying() => _settings.Notify;
        string[] secs = [L.T("10 s", "10 s"), L.T("30 s", "30 s"), L.T("1 min", "1 min"), L.T("5 min", "5 min")];
        int[] secVals = [10, 30, 60, 300];
                return new(L.T("Sur ce PC", "On this PC"), "\uEA8F",
        [
            new SettingsForm.Info(L.T("En résumé", "In short"),
                () => L.T("BgWatch ne vous prévient que de trois choses : un échec, un agent qui attend votre réponse, une tâche longue qui se termine. Le reste reste dans le panneau.",
                    "BgWatch only alerts you about three things: a failure, an agent waiting for your answer, a long task that finished. Everything else stays in the panel."), () => null),
            new SettingsForm.Heading(L.T("Ce qui vous prévient", "What alerts you")),
            new SettingsForm.Toggle(L.T("Une tâche longue se termine", "A long task finishes"),
                L.T("Une notification Windows, au plus une toutes les 30 s (les fins rapprochées sont groupées)", "A Windows notification, at most one every 30 s (close finishes are grouped)"),
                () => _settings.Notify, v => { _settings.Notify = v; Save(); }),
            new SettingsForm.Choice(L.T("Longue = plus de", "Long = more than"),
                L.T("Les tâches plus courtes ne vous dérangent pas", "Shorter tasks do not bother you"), secs,
                () => Math.Max(0, Array.IndexOf(secVals, _settings.NotifyMinSeconds)),
                i => { _settings.NotifyMinSeconds = secVals[i]; Save(); }) { Enabled = Notifying },
            new SettingsForm.Toggle(L.T("Une tâche échoue, même courte", "A task fails, even a short one"),
                L.T("C'est justement quand ça casse vite qu'on le rate", "Fast failures are the ones you miss"),
                () => _settings.NotifyFailuresAlways, v => { _settings.NotifyFailuresAlways = v; Save(); }) { Enabled = Notifying },
            new SettingsForm.Toggle(L.T("Un agent attend ma réponse", "An agent is waiting for me"),
                L.T("Autorisation ou question en attente (nécessite l'intégration de l'agent, voir « Agents »)", "Pending permission or question (needs the agent integration, see “Agents”)"),
                () => _settings.NotifyClaudeWaiting, v => { _settings.NotifyClaudeWaiting = v; Save(); }),
            new SettingsForm.Toggle(L.T("Aussi chaque commande lancée par un agent", "Also every command an agent runs"),
                L.T("Désactivé par défaut : l'agent affiche déjà lui-même le résultat. Ne concerne pas les tâches qu'il annonce à BgWatch.", "Off by default: the agent already shows the result. Does not cover tasks it announces to BgWatch."),
                () => _settings.NotifyClaude, v => { _settings.NotifyClaude = v; Save(); }) { Enabled = Notifying },
            new SettingsForm.Heading(L.T("Résumé de la journée (sur ce PC seulement)", "Daily summary (on this PC only)")),
            new SettingsForm.Choice(L.T("Recevoir un résumé chaque jour à", "Get a summary every day at"),
                L.T("Nombre de tâches, échecs, la plus longue", "Number of tasks, failures, the longest one"),
                [L.T("Jamais", "Never"), "17 h", "18 h", "19 h", "20 h"],
                () => Math.Max(0, Array.IndexOf(DaySummary.Hours, _settings.DailySummaryHour)),
                i =>
                {
                    _settings.DailySummaryHour = DaySummary.Hours[i];
                    // Heure déjà passée : le premier bilan viendra demain, pas tout de suite.
                    if (i > 0 && DateTime.Now.Hour >= DaySummary.Hours[i]) _settings.DailySummaryShown = DateTime.Now.ToString("yyyy-MM-dd");
                    Save();
                }),
            new SettingsForm.Button(L.T("Voir le résumé d'aujourd'hui", "See today's summary"), null,
                L.T("Voir", "Show"), () => ShowDaySummary(DateTime.Now, manual: true)),
            .. NotifyRuleRows(),
        ], GroupAlerts, L.T("Quand et comment BgWatch vous prévient sur ce PC.", "When and how BgWatch alerts you on this PC."));
    }

    /// <summary>Page « Téléphone » : l'appli Android, l'association et ce qui lui est envoyé.</summary>
    SettingsForm.Section PhoneSection() => new(L.T("Téléphone", "Phone"), "\uE8EA",
        [.. PhoneRows()], GroupAlerts,
        L.T("Les notifications et ce qui tourne sur le PC, sur le même Wi-Fi, jamais par Internet.", "Notifications and what runs on the PC, on the same Wi-Fi, never over the Internet."));

    void OpenSettings(int? section = null)
    {
        if (SettingsForm.Open is { } open)
        {
            if (section is int s) open.ShowSection(s);
            if (!_popup.Visible) _popup.ShowNearTray();
            return;
        }
        void Save() => _settings.Save();
        int[] lingerVals = [6, 30, 120];
        int[] dayVals = [1, 7, 30];
        int[] stuckVals = [0, 5, 10, 30];
        bool Adv() => _advancedOpen;
        SettingsForm.Row V(SettingsForm.Row r) => r with { Visible = Adv };
        SettingsForm.Row Go(string title, int page) =>
            V(new SettingsForm.Button(title, null, L.T("Ouvrir", "Open"), () => SettingsForm.Open?.ShowSection(page), ""));

        var main = new SettingsForm.Section(L.T("Réglages", "Settings"), "\uE713",
        [
            // ── Alertes ────────────────────────────────────────────────────────────────────────────
            new SettingsForm.Heading(GroupAlerts),
            new SettingsForm.Toggle(L.T("Une tâche se termine", "A task finishes"), null,
                () => _settings.Notify, v => { _settings.Notify = v; Save(); }),
            new SettingsForm.Toggle(L.T("Une tâche échoue", "A task fails"), null,
                () => _settings.NotifyFailuresAlways, v => { _settings.NotifyFailuresAlways = v; Save(); }),
            new SettingsForm.Toggle(L.T("Un agent attend ma réponse", "An agent is waiting for me"), null,
                () => _settings.NotifyClaudeWaiting, v => { _settings.NotifyClaudeWaiting = v; Save(); }),
            // ── Application ────────────────────────────────────────────────────────────────────────
            new SettingsForm.Heading(GroupApp),
            new SettingsForm.VersionRow(L.T("Version", "Version")),
            new SettingsForm.Toggle(L.T("Lancer avec Windows", "Start with Windows"), null,
                Startup.IsEnabled, v =>
                {
                    try { Startup.Set(v); }
                    catch (Exception ex) { Log.Error(ex); MessageBox.Show(L.T("Impossible de modifier le démarrage automatique : ", "Could not change the startup setting: ") + ex.Message, "BgWatch"); }
                }),
            new SettingsForm.Toggle(L.T("Installer les mises à jour seul", "Install updates by itself"), null,
                () => _settings.AutoUpdate, v => { _settings.AutoUpdate = v; Save(); }),
            // ── Avancé (replié) ────────────────────────────────────────────────────────────────────
            new SettingsForm.Fold(L.T("Avancé", "Advanced"), Adv, () => _advancedOpen = !_advancedOpen),
            V(new SettingsForm.Toggle(L.T("Grouper par projet", "Group by project"), null,
                () => _settings.GroupByProject, v => { _settings.GroupByProject = v; Save(); PushToList(); })),
            V(new SettingsForm.Toggle(L.T("Détail technique sous chaque tâche", "Technical detail under each task"), null,
                () => _settings.CardDetails, v => { _settings.CardDetails = v; Save(); PushToList(); })),
            V(new SettingsForm.Toggle(L.T("Suivre les scripts sans fenêtre", "Track windowless scripts"), null,
                () => _settings.IncludeNonInteractive, v => { _settings.IncludeNonInteractive = v; Save(); })),
            V(new SettingsForm.Cycle(L.T("Tâche « bloquée » après", "Task “stuck” after"), null,
                [L.T("Jamais", "Never"), "5 min", "10 min", "30 min"],
                () => Math.Max(0, Array.IndexOf(stuckVals, _settings.StuckMinutes)),
                i => { _settings.StuckMinutes = stuckVals[i]; Save(); PushToList(); })),
            V(new SettingsForm.Cycle(L.T("Garder l'historique", "Keep history"), null,
                [L.T("Aujourd'hui", "Today"), L.T("7 jours", "7 days"), L.T("30 jours", "30 days")],
                () => Math.Max(0, Array.IndexOf(dayVals, _settings.HistoryDays)),
                i => { _settings.HistoryDays = dayVals[i]; Save(); var k = HistoryStore.Trim(_today, dayVals[i]); _today.Clear(); _today.AddRange(k); HistoryStore.Save(_today); PushToList(); })),
            V(new SettingsForm.Cycle(L.T("Tâche finie visible", "Finished task visible"), null,
                ["6 s", "30 s", "2 min"],
                () => Math.Max(0, Array.IndexOf(lingerVals, _settings.FinishedLingerSeconds)),
                i => { _settings.FinishedLingerSeconds = lingerVals[i]; Save(); })),
            V(new SettingsForm.Cycle(L.T("Résumé chaque jour à", "Daily summary at"), null,
                [L.T("Jamais", "Never"), "17 h", "18 h", "19 h", "20 h"],
                () => Math.Max(0, Array.IndexOf(DaySummary.Hours, _settings.DailySummaryHour)),
                i =>
                {
                    _settings.DailySummaryHour = DaySummary.Hours[i];
                    // Heure déjà passée : le premier bilan viendra demain, pas tout de suite.
                    if (i > 0 && DateTime.Now.Hour >= DaySummary.Hours[i]) _settings.DailySummaryShown = DateTime.Now.ToString("yyyy-MM-dd");
                    Save();
                })),
            V(new SettingsForm.Toggle(L.T("Raccourci Ctrl+Alt+B", "Shortcut Ctrl+Alt+B"), null,
                () => _settings.Hotkey, v =>
                {
                    _settings.Hotkey = v; Save();
                    if (!_popup.SetHotkey(v))
                        MessageBox.Show(L.T("Ctrl+Alt+B est déjà utilisé par une autre application.", "Ctrl+Alt+B is already used by another application."), "BgWatch");
                })),
            V(new SettingsForm.Toggle(L.T("Panneau épinglé toujours devant", "Pinned panel always on top"), null,
                () => _settings.PinnedOnTop, v => { _settings.PinnedOnTop = _popup.PinnedOnTop = v; Save(); })),
            V(new SettingsForm.Button(L.T("Effacer les durées mémorisées", "Clear remembered durations"), null,
                L.T("Effacer", "Clear"), () =>
                {
                    if (MessageBox.Show(L.T("Effacer les durées enregistrées ? Les estimations repartiront de zéro.",
                            "Clear recorded durations? Estimates will start from scratch."),
                            "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        _scanner.ClearHistory();
                }, "")),
            Go(L.T("Quotas", "Quotas"), QuotaSection) with { Visible = () => _advancedOpen && QuotaAgents().Count > 0 },   // la page n'existe que si des quotas sont suivis
            Go(L.T("Alertes en détail", "Alerts in detail"), NotificationsIndex),
            Go(L.T("Téléphone", "Phone"), PhoneIndex),
            Go(L.T("Agents IA", "AI agents"), AgentsIndex),
            // ── Pied ───────────────────────────────────────────────────────────────────────────────
            new SettingsForm.Links([
                (L.T("Signaler un problème", "Report a problem"), () => Updater.OpenUrl(AppInfo.NewIssueUrl())),
                (L.T("Nouveautés", "What's new"), () => Updater.OpenUrl(AppInfo.ReleasesUrl)),
                ("GitHub", () => Updater.OpenUrl(AppInfo.RepoUrl)),
            ]),
        ]);

        var sections = new SettingsForm.Section[]
        {
            main,
            QuotaSettingsSection(),
            NotificationsSection(),
            PhoneSection(),
            AgentsSection(),
        };
        var f = new SettingsForm(sections, section ?? 0)
        {
            UpdateState = () => _popup.List.UpdateState,
            UpdateAvailable = () => _popup.List.UpdateAvailable,
            UpdateClick = () => CheckForUpdates(manual: true),
        };
        _popup.ShowSettings(f);
        if (!_popup.Visible) _popup.ShowNearTray();
    }
}
