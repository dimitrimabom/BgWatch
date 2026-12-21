namespace BgWatch;

internal sealed partial class TrayApp
{
    // ── Réglages ─────────────────────────────────────────────────────────────────────────────────────
    const int QuotaSection = 1;
    const int NotificationsIndex = 2;

    /// <summary>Rubrique « Notifications » : réglage général, puis les règles par commande et par projet.</summary>
    SettingsForm.Section NotificationsSection()
    {
        void Save() => _settings.Save();
        bool Notifying() => _settings.Notify;
        string[] secs = [L.T("10 s", "10 s"), L.T("30 s", "30 s"), L.T("1 min", "1 min"), L.T("5 min", "5 min")];
        int[] secVals = [10, 30, 60, 300];
        int[] stuckVals = [0, 5, 10, 30];
        return new(L.T("Notifications", "Notifications"), "\uEA8F",
        [
            new SettingsForm.Toggle(L.T("Me notifier quand une tâche se termine", "Notify me when a task finishes"),
                L.T("Au plus une notification toutes les 30 s", "At most one notification every 30 s"),
                () => _settings.Notify, v => { _settings.Notify = v; Save(); }),
            new SettingsForm.Choice(L.T("Seulement les tâches de plus de", "Only tasks longer than"), null, secs,
                () => Math.Max(0, Array.IndexOf(secVals, _settings.NotifyMinSeconds)),
                i => { _settings.NotifyMinSeconds = secVals[i]; Save(); }) { Enabled = Notifying },
            new SettingsForm.Toggle(L.T("Toujours signaler les échecs", "Always report failures"),
                L.T("Même ceux qui échouent en quelques secondes", "Even those that fail within seconds"),
                () => _settings.NotifyFailuresAlways, v => { _settings.NotifyFailuresAlways = v; Save(); }) { Enabled = Notifying },
            new SettingsForm.Toggle(L.T("Quand une tâche semble bloquée", "When a task seems stuck"),
                L.T("Plus d'activité depuis le délai ci-dessous", "No activity for the delay below"),
                () => _settings.NotifyStuck, v => { _settings.NotifyStuck = v; Save(); }) { Enabled = Notifying },
            new SettingsForm.Choice(L.T("Tâche « bloquée » après", "Flag a task as stuck after"),
                L.T("Sans CPU, disque ni nouvelle ligne (jamais pour un serveur)", "No CPU, disk or new line (never for a server)"),
                [L.T("Jamais", "Never"), "5 min", "10 min", "30 min"],
                () => Math.Max(0, Array.IndexOf(stuckVals, _settings.StuckMinutes)),
                i => { _settings.StuckMinutes = stuckVals[i]; Save(); PushToList(); }),
            new SettingsForm.Toggle(L.T("Quand Claude attend votre réponse", "When Claude is waiting for you"),
                L.T("Autorisation ou question en attente (hook de Claude Code)", "Pending permission or question (Claude Code hook)"),
                () => _settings.NotifyClaudeWaiting, v => { _settings.NotifyClaudeWaiting = v; Save(); }),
            new SettingsForm.Toggle(L.T("Aussi pour les commandes de Claude", "Also for Claude's commands"),
                L.T("Claude affiche déjà lui-même le résultat", "Claude already shows the result itself"),
                () => _settings.NotifyClaude, v => { _settings.NotifyClaude = v; Save(); }) { Enabled = Notifying },
            new SettingsForm.Choice(L.T("Bilan de la journée", "Daily summary"),
                L.T("Tâches, échecs, la plus longue", "Tasks, failures, the longest one"),
                [L.T("Jamais", "Never"), "17 h", "18 h", "19 h", "20 h"],
                () => Math.Max(0, Array.IndexOf(DaySummary.Hours, _settings.DailySummaryHour)),
                i =>
                {
                    _settings.DailySummaryHour = DaySummary.Hours[i];
                    // Heure déjà passée : le premier bilan viendra demain, pas tout de suite.
                    if (i > 0 && DateTime.Now.Hour >= DaySummary.Hours[i]) _settings.DailySummaryShown = DateTime.Now.ToString("yyyy-MM-dd");
                    Save();
                }),
            new SettingsForm.Button(L.T("Bilan d'aujourd'hui", "Today's summary"), null,
                L.T("Voir", "Show"), () => ShowDaySummary(DateTime.Now, manual: true)),
            .. PhoneRows(),
            .. NotifyRuleRows(),
        ]);
    }

    void OpenSettings(int? section = null)
    {
        if (SettingsForm.Open is { } open)
        {
            if (section is int s) open.ShowSection(s); else open.Activate();
            return;
        }
        void Save() => _settings.Save();
        int[] lingerVals = [6, 30, 120];
        int[] dayVals = [1, 7, 30];

        var sections = new SettingsForm.Section[]
        {
            new(L.T("Suivi", "Tracking"), "\uE9D9",
            [
                new SettingsForm.Toggle(L.T("Commandes lancées par Claude", "Commands run by Claude"),
                    L.T("Afficher ce que Claude Code exécute en arrière-plan", "Show what Claude Code runs in the background"),
                    () => _settings.ShowClaude, v => { _settings.ShowClaude = v; Save(); }),
                new SettingsForm.Toggle(L.T("Titres précis pour Claude (hook)", "Precise titles for Claude (hook)"),
                    L.T("Description et projet de chaque commande de Claude", "Description and project of each Claude command"),
                    ClaudeHooks.IsInstalled, _ => ToggleClaudeHook()),
                new SettingsForm.Toggle(L.T("Autres commandes non interactives", "Other non-interactive commands"),
                    L.T("Scripts lancés sans fenêtre de console", "Scripts started without a console window"),
                    () => _settings.IncludeNonInteractive, v => { _settings.IncludeNonInteractive = v; Save(); }),
                new SettingsForm.Button(L.T("Durées enregistrées", "Recorded durations"),
                    L.T("Servent à estimer l'avancement (« ≈ 60 % »)", "Used to estimate progress (\"≈ 60%\")"),
                    L.T("Oublier", "Forget"), () =>
                    {
                        if (MessageBox.Show(L.T("Effacer les durées enregistrées ? Les estimations repartiront de zéro.",
                                "Clear recorded durations? Estimates will start from scratch."),
                                "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                            _scanner.ClearHistory();
                    }),
            ]),
            QuotaSettingsSection(),
            NotificationsSection(),
            new(L.T("Panneau", "Panel"), "\uE8A1",
            [
                new SettingsForm.Choice(L.T("Thème", "Theme"), null,
                    [L.T("Comme Windows", "Like Windows"), L.T("Sombre", "Dark"), L.T("Clair", "Light")],
                    () => (int)_settings.Theme,
                    i => { _settings.Theme = (ThemeMode)i; Save(); Theme.Apply(_settings.Theme); RefreshTheme(); }),
                new SettingsForm.Toggle(L.T("Panneau épinglé au-dessus des autres fenêtres", "Pinned panel stays above other windows"),
                    L.T("Sinon, il reste ouvert mais peut passer derrière", "Otherwise it stays open but can go behind"),
                    () => _settings.PinnedOnTop, v => { _settings.PinnedOnTop = _popup.PinnedOnTop = v; Save(); }),
                new SettingsForm.Toggle(L.T("Raccourci clavier Ctrl+Alt+B", "Keyboard shortcut Ctrl+Alt+B"),
                    _settings.Hotkey && !_popup.HotkeyRegistered
                        ? L.T("Déjà utilisé par une autre application", "Already used by another application")
                        : L.T("Ouvre ou ferme le panneau depuis n'importe où", "Opens or closes the panel from anywhere"),
                    () => _settings.Hotkey, v =>
                    {
                        _settings.Hotkey = v; Save();
                        if (!_popup.SetHotkey(v))
                            MessageBox.Show(L.T("Ctrl+Alt+B est déjà utilisé par une autre application.", "Ctrl+Alt+B is already used by another application."), "BgWatch");
                    }),
                new SettingsForm.Toggle(L.T("Regrouper par projet", "Group by project"),
                    L.T("Un intitulé par projet quand plusieurs tournent en même temps", "One heading per project when several run at once"),
                    () => _settings.GroupByProject, v => { _settings.GroupByProject = v; Save(); PushToList(); }),
                new SettingsForm.Toggle(L.T("Détail technique sur chaque tâche", "Technical detail on each task"),
                    L.T("CPU, mémoire et programme sous la tâche. Toujours visibles en la survolant", "CPU, memory and program under the task. Always shown when you hover it"),
                    () => _settings.CardDetails, v => { _settings.CardDetails = v; Save(); PushToList(); }),
                new SettingsForm.Choice(L.T("Tâches terminées affichées pendant", "Show finished tasks for"), null,
                    ["6 s", "30 s", "2 min"],
                    () => Math.Max(0, Array.IndexOf(lingerVals, _settings.FinishedLingerSeconds)),
                    i => { _settings.FinishedLingerSeconds = lingerVals[i]; Save(); }),
                new SettingsForm.Choice(L.T("Historique conservé", "Keep history for"), null,
                    [L.T("Aujourd'hui", "Today"), L.T("7 jours", "7 days"), L.T("30 jours", "30 days")],
                    () => Math.Max(0, Array.IndexOf(dayVals, _settings.HistoryDays)),
                    i => { _settings.HistoryDays = dayVals[i]; Save(); var k = HistoryStore.Trim(_today, dayVals[i]); _today.Clear(); _today.AddRange(k); HistoryStore.Save(_today); PushToList(); }),
            ]),
            new(L.T("Système", "System"), "\uE770",
            [
                new SettingsForm.Toggle(L.T("Lancer au démarrage de Windows", "Start with Windows"), null,
                    Startup.IsEnabled, v =>
                    {
                        try { Startup.Set(v); }
                        catch (Exception ex) { Log.Error(ex); MessageBox.Show(L.T("Impossible de modifier le démarrage automatique : ", "Could not change the startup setting: ") + ex.Message, "BgWatch"); }
                    }),
                new SettingsForm.Toggle(L.T("Mettre à jour automatiquement", "Update automatically"),
                    L.T("Sinon, un bouton ⬇ apparaît dans le panneau", "Otherwise a ⬇ button appears in the panel"),
                    () => _settings.AutoUpdate, v => { _settings.AutoUpdate = v; Save(); }),
            ]),
            new(L.T("Aide", "Help"), "\uE897",
            [
                new SettingsForm.Button(L.T("Signaler un problème", "Report a problem"),
                    L.T("Ouvre une issue GitHub, version déjà remplie", "Opens a GitHub issue, version prefilled"),
                    L.T("Signaler", "Report"), () => Updater.OpenUrl(AppInfo.NewIssueUrl())),
                new SettingsForm.Button(L.T("BgWatch sur GitHub", "BgWatch on GitHub"),
                    L.T("Code source et documentation", "Source code and documentation"),
                    L.T("Ouvrir", "Open"), () => Updater.OpenUrl(AppInfo.RepoUrl)),
                new SettingsForm.Button(L.T("Nouveautés", "What's new"),
                    L.T("Ce que change chaque version", "What each version changes"),
                    L.T("Voir", "View"), () => Updater.OpenUrl(AppInfo.ReleasesUrl)),
            ]),
        };
        var f = new SettingsForm(sections, section ?? 0)
        {
            UpdateState = () => _popup.List.UpdateState,
            UpdateAvailable = () => _popup.List.UpdateAvailable,
            UpdateClick = () => CheckForUpdates(manual: true),
        };
        f.Show();
        f.Activate();
    }
}
