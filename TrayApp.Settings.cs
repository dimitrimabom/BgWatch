namespace BgWatch;

internal sealed partial class TrayApp
{
    // ── Réglages ─────────────────────────────────────────────────────────────────────────────────────
    // Ordre des rubriques dans la fenêtre : Général, Panneau, Tâches, Quotas, Notifications, Agents.
    const int QuotaSection = 3;
    const int NotificationsIndex = 4;
    const int AgentsIndex = 5;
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
        int[] stuckVals = [0, 5, 10, 30];
        return new(L.T("Notifications", "Notifications"), "\uEA8F",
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
            new SettingsForm.Heading(L.T("Tâches bloquées (dans le panneau, sans notification)", "Stuck tasks (in the panel, no notification)")),
            new SettingsForm.Choice(L.T("Marquer « peut-être bloquée » après", "Mark “maybe stuck” after"),
                L.T("Sans CPU, disque ni nouvelle ligne de sortie (jamais pour un serveur de développement)", "No CPU, disk or new output line (never for a dev server)"),
                [L.T("Jamais", "Never"), "5 min", "10 min", "30 min"],
                () => Math.Max(0, Array.IndexOf(stuckVals, _settings.StuckMinutes)),
                i => { _settings.StuckMinutes = stuckVals[i]; Save(); PushToList(); }),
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
            .. PhoneRows(),
            .. NotifyRuleRows(),
        ], GroupAlerts, L.T("Quand et comment BgWatch vous prévient, sur ce PC et sur votre téléphone.", "When and how BgWatch alerts you, on this PC and on your phone."));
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
            // ── Application ────────────────────────────────────────────────────────────────────────
            new(L.T("Général", "General"), "\uE713",
            [
                new SettingsForm.Heading(L.T("Démarrage et mises à jour", "Startup and updates")),
                new SettingsForm.Toggle(L.T("Lancer BgWatch au démarrage de Windows", "Start BgWatch with Windows"),
                    L.T("L'icône apparaît dans la barre des tâches dès l'ouverture de votre session", "The icon appears in the taskbar as soon as you sign in"),
                    Startup.IsEnabled, v =>
                    {
                        try { Startup.Set(v); }
                        catch (Exception ex) { Log.Error(ex); MessageBox.Show(L.T("Impossible de modifier le démarrage automatique : ", "Could not change the startup setting: ") + ex.Message, "BgWatch"); }
                    }),
                new SettingsForm.Toggle(L.T("Installer les mises à jour sans me demander", "Install updates without asking"),
                    L.T("Désactivé : une fenêtre vous montre les nouveautés et vous choisissez quand installer", "Off: a window shows what's new and you choose when to install"),
                    () => _settings.AutoUpdate, v => { _settings.AutoUpdate = v; Save(); }),
                new SettingsForm.Heading(L.T("Apparence", "Appearance")),
                new SettingsForm.Choice(L.T("Thème", "Theme"), L.T("« Comme Windows » suit le mode clair ou sombre de votre système", "“Like Windows” follows your system's light or dark mode"),
                    [L.T("Comme Windows", "Like Windows"), L.T("Sombre", "Dark"), L.T("Clair", "Light")],
                    () => (int)_settings.Theme,
                    i => { _settings.Theme = (ThemeMode)i; Save(); Theme.Apply(_settings.Theme); RefreshTheme(); }),
                new SettingsForm.Heading(L.T("Aide", "Help")),
                new SettingsForm.Button(L.T("Signaler un problème", "Report a problem"),
                    L.T("Ouvre une issue GitHub, avec la version déjà remplie", "Opens a GitHub issue with the version prefilled"),
                    L.T("Signaler", "Report"), () => Updater.OpenUrl(AppInfo.NewIssueUrl())),
                new SettingsForm.Button(L.T("Nouveautés", "What's new"),
                    L.T("Ce que change chaque version", "What each version changes"),
                    L.T("Voir", "View"), () => Updater.OpenUrl(AppInfo.ReleasesUrl)),
                new SettingsForm.Button(L.T("BgWatch sur GitHub", "BgWatch on GitHub"),
                    L.T("Code source et documentation", "Source code and documentation"),
                    L.T("Ouvrir", "Open"), () => Updater.OpenUrl(AppInfo.RepoUrl)),
            ], GroupApp, L.T("Démarrage, apparence, mises à jour et aide.", "Startup, appearance, updates and help.")),

            new(L.T("Panneau", "Panel"), "\uE8A1",
            [
                new SettingsForm.Heading(L.T("Fenêtre", "Window")),
                new SettingsForm.Toggle(L.T("Garder le panneau au-dessus des autres fenêtres", "Keep the panel above other windows"),
                    L.T("Quand il est épinglé. Sinon il reste ouvert mais peut passer derrière", "When pinned. Otherwise it stays open but can go behind"),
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
                new SettingsForm.Heading(L.T("Tâches en cours", "Running tasks")),
                new SettingsForm.Toggle(L.T("Regrouper par projet", "Group by project"),
                    L.T("Un intitulé par projet quand plusieurs projets tournent en même temps", "One heading per project when several projects run at once"),
                    () => _settings.GroupByProject, v => { _settings.GroupByProject = v; Save(); PushToList(); }),
                new SettingsForm.Toggle(L.T("Afficher le détail technique sous chaque tâche", "Show technical detail under each task"),
                    L.T("CPU, mémoire et programme. Dans tous les cas, ils s'affichent en survolant la tâche", "CPU, memory and program. Either way, they show when you hover the task"),
                    () => _settings.CardDetails, v => { _settings.CardDetails = v; Save(); PushToList(); }),
                new SettingsForm.Choice(L.T("Garder une tâche terminée à l'écran pendant", "Keep a finished task on screen for"),
                    L.T("Avant qu'elle ne passe dans l'historique", "Before it moves to the history"),
                    ["6 s", "30 s", "2 min"],
                    () => Math.Max(0, Array.IndexOf(lingerVals, _settings.FinishedLingerSeconds)),
                    i => { _settings.FinishedLingerSeconds = lingerVals[i]; Save(); }),
                new SettingsForm.Heading(L.T("Historique", "History")),
                new SettingsForm.Choice(L.T("Conserver l'historique pendant", "Keep the history for"),
                    L.T("Les tâches plus anciennes sont effacées de ce PC", "Older tasks are deleted from this PC"),
                    [L.T("Aujourd'hui", "Today"), L.T("7 jours", "7 days"), L.T("30 jours", "30 days")],
                    () => Math.Max(0, Array.IndexOf(dayVals, _settings.HistoryDays)),
                    i => { _settings.HistoryDays = dayVals[i]; Save(); var k = HistoryStore.Trim(_today, dayVals[i]); _today.Clear(); _today.AddRange(k); HistoryStore.Save(_today); PushToList(); }),
            ], GroupApp, L.T("Ce que montre la fenêtre qui s'ouvre depuis l'icône.", "What the window that opens from the icon shows.")),

            // ── Surveillance ───────────────────────────────────────────────────────────────────────
            new(L.T("Tâches", "Tasks"), "\uE9D9",
            [
                new SettingsForm.Heading(L.T("Agents IA", "AI agents")),
                new SettingsForm.Toggle(L.T("Suivre les commandes lancées par les agents", "Track commands run by agents"),
                    L.T("Ce que Claude Code et les agents compatibles exécutent en arrière-plan", "What Claude Code and compatible agents run in the background"),
                    () => _settings.ShowClaude, v => { _settings.ShowClaude = v; Save(); }),
                new SettingsForm.Toggle(L.T("Titres précis pour Claude Code", "Precise titles for Claude Code"),
                    L.T("Ajoute un petit « hook » : chaque commande garde sa description et son projet", "Adds a small “hook”: each command keeps its description and project"),
                    ClaudeHooks.IsInstalled, _ => ToggleClaudeHook()),
                new SettingsForm.Toggle(L.T("Journal des commandes manquées", "Log of missed commands"),
                    L.T("Si une commande d'un agent tourne sans apparaître, BgWatch le note sur ce PC (nom du programme et du projet seulement, jamais la commande). Rien n'est envoyé.",
                        "If an agent's command runs but doesn't show up, BgWatch notes it on this PC (program and project name only, never the command). Nothing is sent."),
                    () => _settings.MissedLog, v => { _settings.MissedLog = v; Save(); }),
                new SettingsForm.Button(L.T("Ouvrir le journal", "Open the log"), L.T("Le fichier claude-missed.log, à joindre à un signalement", "The claude-missed.log file, to attach to a report"),
                    L.T("Ouvrir", "Open"), () =>
                    {
                        try
                        {
                            if (File.Exists(MissedCommandLog.FilePath)) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{MissedCommandLog.FilePath}\"");
                            else System.Diagnostics.Process.Start("explorer.exe", $"\"{Settings.Dir}\"");
                        }
                        catch (Exception ex) { Log.Error(ex); }
                    }),
                new SettingsForm.Heading(L.T("Autres programmes", "Other programs")),
                new SettingsForm.Toggle(L.T("Suivre aussi les scripts sans fenêtre", "Also track scripts with no window"),
                    L.T("Commandes lancées en tâche de fond, sans console visible", "Commands started in the background with no visible console"),
                    () => _settings.IncludeNonInteractive, v => { _settings.IncludeNonInteractive = v; Save(); }),
                new SettingsForm.Heading(L.T("Estimations", "Estimates")),
                new SettingsForm.Button(L.T("Effacer les durées mémorisées", "Clear remembered durations"),
                    L.T("BgWatch s'en sert pour estimer l'avancement (« ≈ 60 % ») des commandes qui n'en affichent pas", "BgWatch uses them to estimate progress (“≈ 60%”) for commands that show none"),
                    L.T("Effacer", "Clear"), () =>
                    {
                        if (MessageBox.Show(L.T("Effacer les durées enregistrées ? Les estimations repartiront de zéro.",
                                "Clear recorded durations? Estimates will start from scratch."),
                                "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                            _scanner.ClearHistory();
                    }, ""),
            ], GroupWatch, L.T("Ce que BgWatch surveille sur ce PC. Rien ne quitte votre ordinateur.", "What BgWatch watches on this PC. Nothing leaves your computer.")),

            QuotaSettingsSection(),
            NotificationsSection(),
            AgentsSection(),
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
