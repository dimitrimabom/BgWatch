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
        return new(L.T("Alertes", "Alerts"), "\uEA8F",
        [
            new SettingsForm.Heading(L.T("Quand une tâche se termine", "When a task finishes")),
            new SettingsForm.Toggle(L.T("Me prévenir à la fin d'une tâche", "Alert me when a task ends"), null,
                () => _settings.Notify, v => { _settings.Notify = v; Save(); }),
            new SettingsForm.Choice(L.T("Ignorer celles de moins de", "Ignore those under"), null, secs,
                () => Math.Max(0, Array.IndexOf(secVals, _settings.NotifyMinSeconds)),
                i => { _settings.NotifyMinSeconds = secVals[i]; Save(); }) { Enabled = Notifying },
            new SettingsForm.Toggle(L.T("Me prévenir d'un échec, même court", "Alert me on a failure, even a short one"), null,
                () => _settings.NotifyFailuresAlways, v => { _settings.NotifyFailuresAlways = v; Save(); }) { Enabled = Notifying },
            new SettingsForm.Heading(L.T("Agents IA", "AI agents")),
            new SettingsForm.Toggle(L.T("Un agent attend ma réponse", "An agent is waiting for me"), null,
                () => _settings.NotifyClaudeWaiting, v => { _settings.NotifyClaudeWaiting = v; Save(); }),
            new SettingsForm.Toggle(L.T("Chaque commande lancée par un agent", "Every command an agent runs"), null,
                () => _settings.NotifyClaude, v => { _settings.NotifyClaude = v; Save(); }) { Enabled = Notifying },
            new SettingsForm.Heading(L.T("Résumé du soir", "Evening summary")),
            new SettingsForm.Choice(L.T("Recevoir un résumé à", "Get a summary at"), null,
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
        ], GroupAlerts, L.T("Quand BgWatch te prévient sur ce PC.", "When BgWatch alerts you on this PC."));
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
