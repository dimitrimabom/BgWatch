namespace BgWatch;

internal sealed class TrayApp : ApplicationContext
{
    readonly NotifyIcon _icon;
    readonly PopupForm _popup;
    readonly Scanner _scanner = new();
    readonly Settings _settings = Settings.Load();
    readonly Thread _worker;
    readonly System.Windows.Forms.Timer _anim;
    volatile bool _stop;
    int _phase;
    IntPtr _hicon;
    Icon? _iconObj;
    bool _light = Theme.LightTaskbar();


    readonly System.Windows.Forms.Timer _updateTimer;
    Action? _balloonAction;
    Updater.Release? _available;
    bool _updating;
    ClaudeCompatState _compat = ClaudeCompatState.Ok;
    string? _claudeVersion;
    List<JobSnapshot> _running = new();
    readonly List<JobSnapshot> _finished = new();

    public TrayApp(EventWaitHandle showSignal, bool showOnStart = false, bool autostart = false)
    {
        _popup = new PopupForm();
        _ = _popup.Handle; // crée la fenêtre pour pouvoir y poster depuis le thread du scanner

        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowCheckMargin = true, ShowImageMargin = false };
        menu.Items.Add(L.T("Ouvrir", "Open"), null, (_, _) => ShowPopup()).Font = new Font(menu.Font, FontStyle.Bold);
        menu.Items.Add(new ToolStripSeparator());

        // Hook installé par une version précédente : on le met à jour (accents, n'écrit que si BgWatch tourne).
        if (ClaudeHooks.UpgradeIfOutdated()) Log.Info("hook Claude mis à jour");
        // Le menu ne garde que l'essentiel : tout le reste est dans la fenêtre de réglages.
        menu.Items.Add(L.T("Réglages…", "Settings…"), null, (_, _) => OpenSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Rechercher les mises à jour", "Check for updates"), null, (_, _) => CheckForUpdates(manual: true));
        menu.Items.Add(L.T("Signaler un problème…", "Report a problem…"), null, (_, _) => Updater.OpenUrl(AppInfo.NewIssueUrl()));
        menu.Items.Add(L.T("BgWatch sur GitHub", "BgWatch on GitHub"), null, (_, _) => Updater.OpenUrl(AppInfo.RepoUrl));
        menu.Items.Add($"BgWatch {AppInfo.VersionText} · {AppInfo.Company}", null, (_, _) => Updater.OpenUrl(AppInfo.CompanyUrl));

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Quitter", "Quit"), null, (_, _) => ExitThread());
        foreach (ToolStripItem i in menu.Items) i.ForeColor = Theme.Text;
        KeepOpenOnToggle(menu);

        _icon = new NotifyIcon { ContextMenuStrip = menu, Text = "BgWatch", Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) TogglePopup(); };
        _icon.BalloonTipClicked += (_, _) => { var a = _balloonAction ?? ShowPopup; _balloonAction = null; a(); };
        _icon.BalloonTipClosed += (_, _) => _balloonAction = null;
        _popup.List.ReportClicked += () => Updater.OpenUrl(ClaudeCompat.IssueUrl(_compat, _claudeVersion));
        _popup.List.WatchToggled += j => { if (!_watched.Add(j.Key)) _watched.Remove(j.Key); PushToList(); };
        _popup.List.ClearTodayRequested += () => { _today.Clear(); HistoryStore.Clear(); PushToList(); };
        _popup.List.LayoutChanged += () => _popup.Relayout();
        _popup.List.UpdateDismissed += () => SetUpdateStatus(null);
        _popup.List.PinToggled += () => SetPinned(!_settings.PanelPinned);
        _popup.List.SettingsClicked += () => OpenSettings();
        _popup.PinnedOnTop = _settings.PinnedOnTop;
        Theme.Apply(_settings.Theme);
        _popup.ApplyTheme();
        _today.AddRange(HistoryStore.Load(_settings.HistoryDays));
        _popup.HotkeyPressed += TogglePopup;
        if (_settings.Hotkey && !_popup.SetHotkey(true)) Log.Info("raccourci Ctrl+Alt+B déjà utilisé par une autre application");
        _popup.Pinned = _popup.List.Pinned = _settings.PanelPinned;
        if (_settings.PanelPinned && _settings.WelcomeShown)
        {
            // Épinglé à la fermeture : on le rouvre au démarrage.
            var tp = new System.Windows.Forms.Timer { Interval = 1500 };
            tp.Tick += (_, _) => { tp.Dispose(); ShowPopup(); };
            tp.Start();
        }
        UpdateIcon();

        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnPrefsChanged;

        _anim = new System.Windows.Forms.Timer { Interval = 90 };
        _anim.Tick += OnAnim;
        _anim.Start();

        // Mises à jour : 1re vérification 30 s après le démarrage, puis une fois par jour.
        _updateTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = 3_600_000;
            if (_settings.LastUpdateCheck is not DateTime last || DateTime.UtcNow - last > TimeSpan.FromHours(20))
                CheckForUpdates(manual: false);
        };
        _updateTimer.Start();

        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "BgWatch scanner" };
        _worker.Start();

        if (showOnStart)
        {
            var t = new System.Windows.Forms.Timer { Interval = 2500 };
            t.Tick += (_, _) => { t.Dispose(); ShowPopup(); };
            t.Start();
        }

        // Relancer l'exe alors qu'il tourne déjà → ouvre le panneau.
        var listener = new Thread(() =>
        {
            while (!_stop)
            {
                if (showSignal.WaitOne(500) && !_stop && _popup.IsHandleCreated)
                    _popup.BeginInvoke(ShowPopup);
            }
        }) { IsBackground = true, Name = "BgWatch show signal" };
        listener.Start();

        if (!_settings.WelcomeShown)
        {
            // Premier lancement : écran d'accueil, puis le panneau s'ouvre près de l'horloge pour montrer où il vit.
            var t = new System.Windows.Forms.Timer { Interval = 300 };
            t.Tick += (_, _) => { t.Dispose(); ShowWelcome(); };
            t.Start();
        }
        else if (_settings.UpdatedFrom != null)
        {
            if (_settings.UpdatedFrom != AppInfo.VersionText)
                Balloon(L.T($"BgWatch a été mis à jour en {AppInfo.VersionText}", $"BgWatch was updated to {AppInfo.VersionText}"),
                    L.T($"Version précédente : {_settings.UpdatedFrom}", $"Previous version: {_settings.UpdatedFrom}"), ToolTipIcon.Info);
            _settings.UpdatedFrom = null;
            _settings.Save();
        }
        else if (!autostart)
            _icon.ShowBalloonTip(5000, L.T("BgWatch est actif", "BgWatch is running"),
                L.T("Cliquez sur l'icône près de l'horloge (ou dans la flèche ^) pour voir ce qui tourne en arrière-plan.",
                    "Click the icon next to the clock (or under the ^ arrow) to see what is running in the background."),
                ToolTipIcon.Info);

        if (_settings.WelcomeShown && ShouldOfferHook())
        {
            // Utilisateurs existants : une seule proposition, discrète, après les autres messages.
            var th = new System.Windows.Forms.Timer { Interval = 10000 };
            th.Tick += (_, _) =>
            {
                th.Dispose();
                MarkHookOffered();
                Balloon(L.T("Nouveau : titres précis pour Claude", "New: precise titles for Claude"),
                    L.T("Voyez « Compiler l'installateur » au lieu de « Commande PowerShell de Claude ». Cliquez pour en savoir plus.",
                        "See \"Build the installer\" instead of \"Claude PowerShell command\". Click to learn more."),
                    ToolTipIcon.Info, () => ToggleClaudeHook());
            };
            th.Start();
        }
    }


    bool ShouldOfferHook() => _settings.ShowClaude && !_settings.HookOffered && ClaudeHooks.ClaudePresent && !ClaudeHooks.IsInstalled();

    void MarkHookOffered()
    {
        _settings.HookOffered = true;
        _settings.Save();
    }

    // ── Historique du jour et « préviens-moi » ─────────────────────────────────────────────────────────
    readonly List<JobSnapshot> _today = new();
    readonly HashSet<string> _watched = new();
    DateTime _todayDate = DateTime.Today;

    void PushToList()
    {
        _popup.List.Running = _running;
        _popup.List.Finished = _finished.ToList();
        _popup.List.Today = _today.ToList();
        _popup.List.Watched = new HashSet<string>(_watched);
        if (_popup.Visible) _popup.Relayout();
    }

    void NotifyWatched(JobSnapshot f)
    {
        string title = (Fmt.IsInterrupted(f) ? L.T("Interrompu : ", "Interrupted: ")
                       : f.State == JobState.Failed ? L.T("Échec : ", "Failed: ")
                       : L.T("Terminé : ", "Finished: ")) + f.DisplayTitle;
        Balloon(title, $"{Fmt.Exit(f)} · {L.T("durée", "duration")} {Fmt.Duration(f.Duration)}",
            Fmt.IsRealFailure(f) ? ToolTipIcon.Warning : ToolTipIcon.Info, ShowPopup);
    }

    // ── Notifications de fin de tâche (issue #1 : trop de notifications d'erreur) ──────────────────────
    static readonly TimeSpan NotifyGap = TimeSpan.FromSeconds(30);
    readonly List<JobSnapshot> _pendingNotify = new();
    DateTime _lastNotify = DateTime.MinValue;

    /// <summary>Arrêt voulu par l'utilisateur (Ctrl+C, fenêtre fermée, kill) : pas une erreur à signaler.</summary>
    static bool IsInterrupted(JobSnapshot f) => Fmt.IsInterrupted(f);

    bool ShouldNotify(JobSnapshot f) =>
        _settings.Notify
        && f.Duration.TotalSeconds >= _settings.NotifyMinSeconds
        && (!f.FromClaude || _settings.NotifyClaude)   // Claude affiche déjà lui-même le résultat de ses commandes
        && !f.IsBuiltin                                // résultat inconnu
        && f.State != JobState.Unknown
        && !IsInterrupted(f);

    /// <summary>Au plus une notification toutes les 30 s ; plusieurs fins rapprochées sont résumées en une seule.</summary>
    void FlushNotifications()
    {
        if (_pendingNotify.Count == 0 || DateTime.Now - _lastNotify < NotifyGap) return;
        _lastNotify = DateTime.Now;
        var list = _pendingNotify.ToList();
        _pendingNotify.Clear();

        if (list.Count == 1)
        {
            var f = list[0];
            string title = (f.State == JobState.Failed ? L.T("Échec : ", "Failed: ") : L.T("Terminé : ", "Finished: ")) + f.DisplayTitle;
            Balloon(title, $"{Fmt.Exit(f)} · {L.T("durée", "duration")} {Fmt.Duration(f.Duration)}",
                f.State == JobState.Failed ? ToolTipIcon.Warning : ToolTipIcon.Info);
            return;
        }

        int failed = list.Count(f => f.State == JobState.Failed);
        string summary = L.T($"{list.Count} tâches terminées", $"{list.Count} tasks finished")
            + (failed > 0 ? L.T($", dont {failed} en échec", $", {failed} failed") : "");
        string names = string.Join(", ", list.Take(3).Select(f => f.DisplayTitle.Length > 30 ? f.DisplayTitle[..29] + "…" : f.DisplayTitle))
            + (list.Count > 3 ? "…" : "");
        Balloon(summary, names, failed > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    void SetPinned(bool pinned)
    {
        _settings.PanelPinned = pinned;
        _settings.Save();
        _popup.Pinned = _popup.List.Pinned = pinned;
        _popup.List.Invalidate();
    }

    /// <summary>
    /// Cocher / décocher une option ne ferme pas le menu : on peut en régler plusieurs d'affilée.
    /// Un clic ailleurs, Échap ou une commande (Ouvrir, Quitter…) le ferment normalement.
    /// </summary>
    internal static void KeepOpenOnToggle(ToolStrip menu)
    {
        bool keep = false;
        menu.ItemClicked += (_, e) => keep = e.ClickedItem is ToolStripMenuItem { CheckOnClick: true };
        if (menu is ToolStripDropDown dd)
            dd.Closing += (_, e) =>
            {
                if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && keep) e.Cancel = true;
                keep = false;
            };
    }

    void Balloon(string title, string text, ToolTipIcon icon, Action? onClick = null)
    {
        _balloonAction = onClick;
        _icon.ShowBalloonTip(6000, title.Length > 63 ? title[..62] + "…" : title, text, icon);
    }

    // ── Mises à jour : état affiché en haut du panneau ──────────────────────────────────────────────
    System.Windows.Forms.Timer? _statusClear;

    void SetUpdateStatus(UpdateStatus? st, int clearAfterMs = 0)
    {
        _statusClear?.Stop();
        _popup.List.UpdateState = st;
        SettingsForm.Open?.Invalidate();
        if (_popup.Visible) _popup.Relayout();
        if (st != null && clearAfterMs > 0)
        {
            _statusClear ??= new System.Windows.Forms.Timer();
            _statusClear.Interval = clearAfterMs;
            _statusClear.Tick += ClearStatusOnce;
            _statusClear.Start();
        }
    }

    void ClearStatusOnce(object? s, EventArgs e)
    {
        _statusClear!.Stop();
        _statusClear.Tick -= ClearStatusOnce;
        if (!_updating) SetUpdateStatus(null);
    }

    /// <summary>Vérifie la dernière Release GitHub ; installe ou propose selon le réglage.</summary>
    async void CheckForUpdates(bool manual)
    {
        if (manual) OpenSettings(SystemSection); // tout se suit dans les réglages
        if (_updating) return;
        if (manual && _popup.List.UpdateState is { Kind: UpdateKind.Busy }) return; // recherche déjà en cours
        if (!AppInfo.RepoConfigured)
        {
            if (manual) SetUpdateStatus(new(L.T("Aucun dépôt de mise à jour n'est configuré.", "No update repository is configured."), null, UpdateKind.Error), 8000);
            return;
        }
        try
        {
            if (manual) SetUpdateStatus(new(L.T("Recherche de mises à jour…", "Checking for updates…"), null, UpdateKind.Busy));
            var r = await Updater.GetLatestAsync();
            _settings.LastUpdateCheck = DateTime.UtcNow;
            _settings.Save();
            if (r == null || !Updater.IsNewer(r))
            {
                if (manual) SetUpdateStatus(new(L.T($"BgWatch est à jour (version {AppInfo.VersionText})", $"BgWatch is up to date (version {AppInfo.VersionText})"),
                    100, UpdateKind.Done), 6000);
                return;
            }
            _available = r;
            if (_settings.AutoUpdate || manual) await InstallUpdate(r);
            else Balloon(L.T($"Mise à jour {r.Version.ToString(3)} disponible", $"Update {r.Version.ToString(3)} available"),
                    L.T("Cliquez ici pour l'installer.", "Click here to install it."), ToolTipIcon.Info, () => { OpenSettings(SystemSection); _ = InstallUpdate(r); });
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            if (manual) SetUpdateStatus(new(L.T("Impossible de vérifier les mises à jour", "Could not check for updates"), null, UpdateKind.Error, ex.Message), 20000);
        }
    }

    async Task InstallUpdate(Updater.Release r)
    {
        if (_updating) return;
        _updating = true;
        string v = r.Version.ToString(3);
        try
        {
            if (!_popup.Visible && SettingsForm.Open == null)
                Balloon(L.T($"Mise à jour vers {v}…", $"Updating to {v}…"),
                    L.T("Cliquez pour suivre l'installation.", "Click to follow the installation."), ToolTipIcon.Info, () => OpenSettings(SystemSection));
            SetUpdateStatus(new(L.T($"Téléchargement de la version {v}…", $"Downloading version {v}…"), 0, UpdateKind.Busy));

            var progress = new Progress<(long Read, long? Total)>(p =>
            {
                double? pct = p.Total is long t && t > 0 ? p.Read * 100.0 / t : null;
                string size = p.Total is long tt ? $"{Fmt.Bytes(p.Read)} / {Fmt.Bytes(tt)}" : Fmt.Bytes(p.Read);
                SetUpdateStatus(new(L.T($"Téléchargement de la version {v}", $"Downloading version {v}"), pct, UpdateKind.Busy, size));
            });
            var path = await Updater.DownloadAndVerifyAsync(r, progress,
                () => _popup.BeginInvoke(() => SetUpdateStatus(new(L.T("Vérification de l'empreinte SHA-256…", "Verifying SHA-256 checksum…"), null, UpdateKind.Busy))),
                (n, max) => _popup.BeginInvoke(() => SetUpdateStatus(new(
                    L.T($"Connexion interrompue, nouvel essai ({n}/{max})…", $"Connection interrupted, retrying ({n}/{max})…"), null, UpdateKind.Busy,
                    L.T("Le téléchargement reprendra là où il s'est arrêté.", "The download will resume where it stopped.")))));

            _settings.UpdatedFrom = AppInfo.VersionText;
            _settings.Save();
            SetUpdateStatus(new(L.T($"Installation de la version {v}…", $"Installing version {v}…"), null, UpdateKind.Busy,
                L.T("BgWatch va se fermer puis redémarrer tout seul.", "BgWatch will close and restart by itself.")));
            await Task.Delay(1800); // le temps de lire le message
            Updater.RunInstaller(path); // l'installateur ferme BgWatch puis relance la nouvelle version
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            _updating = false;
            SetUpdateStatus(new(L.T("La mise à jour a échoué", "The update failed"), null, UpdateKind.Error, ex.Message), 30000);
            if (!_popup.Visible && SettingsForm.Open == null)
                Balloon(L.T("Mise à jour impossible", "Update failed"), ex.Message, ToolTipIcon.Warning, () => Updater.OpenUrl(r.PageUrl));
        }
    }

    void OnCompatChanged()
    {
        _popup.List.Warning = _compat == ClaudeCompatState.Ok ? null : ClaudeCompat.Describe(_compat, _claudeVersion)
            + "\n" + L.T("BgWatch a besoin d'une mise à jour. Si aucune n'est disponible, signalez-le au développeur.",
                          "BgWatch needs an update. If none is available, let the developer know.");
        if (_popup.Visible) _popup.Relayout();
        if (_compat == ClaudeCompatState.Ok) return;

        // Une nouvelle version corrige peut-être déjà le problème.
        CheckForUpdates(manual: false);
        string key = $"{_claudeVersion}:{_compat}";
        if (_settings.CompatWarnedFor == key) return;
        _settings.CompatWarnedFor = key;
        _settings.Save();
        Balloon(L.T("Le suivi de Claude ne fonctionne plus", "Claude tracking stopped working"),
            ClaudeCompat.Describe(_compat, _claudeVersion), ToolTipIcon.Warning, ShowPopup);
    }

    void ToggleClaudeHook()
    {
        try
        {
            if (ClaudeHooks.IsInstalled())
            {
                if (MessageBox.Show(L.T("Retirer le hook BgWatch des réglages de Claude Code ?", "Remove the BgWatch hook from Claude Code settings?"),
                        "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                ClaudeHooks.Uninstall();
            }
            else
            {
                string msg = L.T(
                    "BgWatch va ajouter un hook à vos réglages Claude Code :\n\n" + ClaudeHooks.SettingsPath + "\n\n" +
                    "Avant chaque commande, Claude enverra à BgWatch la commande et sa description (« Compiler l'installateur » au lieu de « Commande PowerShell de Claude »). " +
                    "Le hook tourne en arrière-plan : il ne ralentit ni ne bloque Claude. Les informations restent sur ce PC et sont effacées dès leur lecture.\n\n" +
                    "Une copie de vos réglages actuels est gardée à côté (settings.json.bgwatch-backup). Les sessions Claude déjà ouvertes devront peut-être être relancées.\n\nContinuer ?",
                    "BgWatch will add a hook to your Claude Code settings:\n\n" + ClaudeHooks.SettingsPath + "\n\n" +
                    "Before each command, Claude will send BgWatch the command and its description (\"Build the installer\" instead of \"Claude PowerShell command\"). " +
                    "The hook runs in the background: it never slows down or blocks Claude. The data stays on this PC and is deleted as soon as it is read.\n\n" +
                    "A copy of your current settings is kept next to it (settings.json.bgwatch-backup). Claude sessions already open may need a restart.\n\nContinue?");
                if (MessageBox.Show(msg, "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
                ClaudeHooks.Install();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            MessageBox.Show(L.T("Impossible de modifier les réglages de Claude : ", "Could not change Claude settings: ") + ex.Message, "BgWatch");
        }
    }

    void ShowWelcome()
    {
        using (var f = new WelcomeForm()) f.ShowDialog();
        // Les choix de l'écran (même fermé par la croix : on garde les valeurs affichées).
        var last = WelcomeForm.LastChoices;
        _settings.ShowClaude = last.TrackClaude;
        _settings.WelcomeShown = true;
        _settings.Save();
        if (last.StartWithWindows && !Startup.IsEnabled())
            try { Startup.Set(true); } catch (Exception ex) { Log.Error(ex); }
        // Nouvel utilisateur de Claude Code : on lui propose tout de suite le hook (explication + Oui/Non).
        if (ShouldOfferHook())
        {
            MarkHookOffered();
            ToggleClaudeHook();
        }
        ShowPopup();
    }

    void OnPrefsChanged(object? s, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        _light = Theme.LightTaskbar();
        UpdateIcon();
        if (Theme.Apply(_settings.Theme)) RefreshTheme(); // Windows est passé du sombre au clair (mode Auto)
    }

    void RefreshTheme()
    {
        _popup.ApplyTheme();
        SettingsForm.Open?.ApplyTheme();
    }

    // ── Réglages ─────────────────────────────────────────────────────────────────────────────────────
    const int SystemSection = 3;

    void OpenSettings(int? section = null)
    {
        if (SettingsForm.Open is { } open)
        {
            if (section is int s) open.ShowSection(s); else open.Activate();
            return;
        }
        void Save() => _settings.Save();
        string[] secs = [L.T("10 s", "10 s"), L.T("30 s", "30 s"), L.T("1 min", "1 min"), L.T("5 min", "5 min")];
        int[] secVals = [10, 30, 60, 300];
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
            new(L.T("Notifications", "Notifications"), "\uEA8F",
            [
                new SettingsForm.Toggle(L.T("Me notifier quand une tâche se termine", "Notify me when a task finishes"),
                    L.T("Au plus une notification toutes les 30 s", "At most one notification every 30 s"),
                    () => _settings.Notify, v => { _settings.Notify = v; Save(); }),
                new SettingsForm.Choice(L.T("Seulement les tâches de plus de", "Only tasks longer than"), null, secs,
                    () => Math.Max(0, Array.IndexOf(secVals, _settings.NotifyMinSeconds)),
                    i => { _settings.NotifyMinSeconds = secVals[i]; Save(); }),
                new SettingsForm.Toggle(L.T("Aussi pour les commandes de Claude", "Also for Claude's commands"),
                    L.T("Claude affiche déjà lui-même le résultat", "Claude already shows the result itself"),
                    () => _settings.NotifyClaude, v => { _settings.NotifyClaude = v; Save(); }),
            ]),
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
                    L.T("Depuis les Releases GitHub, empreinte vérifiée", "From GitHub Releases, checksum verified"),
                    () => _settings.AutoUpdate, v => { _settings.AutoUpdate = v; Save(); }),
                new SettingsForm.UpdateRow(L.T("Mises à jour", "Updates"), $"BgWatch {AppInfo.VersionText}",
                    () => _popup.List.UpdateState, L.T("Rechercher", "Check now"), () => CheckForUpdates(manual: true)),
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
        var f = new SettingsForm(sections, section ?? 0);
        f.Show();
        f.Activate();
    }

    void WorkerLoop()
    {
        while (!_stop)
        {
            try
            {
                var r = _scanner.Tick(_settings.IncludeNonInteractive, _settings.ShowClaude);
                if (!_stop && _popup.IsHandleCreated) _popup.BeginInvoke(() => Apply(r));
            }
            catch (Exception ex) { Log.Error(ex); }
            Thread.Sleep(1000);
        }
    }

    void Apply(TickResult r)
    {
        _running = r.Running;
        _claudeVersion = r.ClaudeCodeVersion ?? _claudeVersion;
        if (r.ClaudeCompat != _compat) { _compat = r.ClaudeCompat; OnCompatChanged(); }
        foreach (var f in r.Finished)
        {
            _finished.Insert(0, f);
            _today.Insert(0, f);
            if (_watched.Remove(f.Key)) NotifyWatched(f);   // demandé explicitement : tout de suite, sans filtre
            else if (ShouldNotify(f)) _pendingNotify.Add(f);
        }
        FlushNotifications();
        // Une commande terminée reste affichée quelques secondes (le temps de voir son résultat), puis disparaît.
        _finished.RemoveAll(f => f.EndedAt is DateTime t && (DateTime.Now - t).TotalSeconds > _settings.FinishedLingerSeconds);
        if (_finished.Count > 5) _finished.RemoveRange(5, _finished.Count - 5);

        if (_todayDate != DateTime.Today || r.Finished.Count > 0)
        {
            _todayDate = DateTime.Today;
            var kept = HistoryStore.Trim(_today, _settings.HistoryDays);
            _today.Clear();
            _today.AddRange(kept);
            if (r.Finished.Count > 0) HistoryStore.Save(_today);
        }
        _watched.IntersectWith(_running.Select(j => j.Key));
        PushToList();
        if (_popup.Visible) _popup.Relayout();
        UpdateIcon();
    }

    void OnAnim(object? s, EventArgs e)
    {
        _phase++;
        _popup.List.Phase = _phase;
        SettingsForm.Open?.Animate(_phase, _popup.List.UpdateState);
        if (_phase % 11 == 0) FlushNotifications(); // ~1 s : notifications mises en attente par l'anti-rafale
        bool indeterminate = _running.Any(j => j.Progress?.Percent == null)
                             || _popup.List.UpdateState is { Kind: UpdateKind.Busy, Percent: null };
        if (_popup.Visible && indeterminate) _popup.List.Invalidate();
        if (_running.Count > 0 && OverallPercent() == null && _phase % 3 == 0) UpdateIcon();
    }

    double? OverallPercent()
    {
        if (_running.Count == 0 || _running.Any(j => j.Progress?.Percent == null)) return null;
        return _running.Average(j => j.Progress!.Percent!.Value);
    }

    void UpdateIcon()
    {
        using var bmp = IconRenderer.Render(_running.Count, OverallPercent(), _phase / 3, _light);
        IntPtr h = bmp.GetHicon();
        var icon = Icon.FromHandle(h);
        _icon.Icon = icon;
        _iconObj?.Dispose();
        if (_hicon != IntPtr.Zero) Native.DestroyIcon(_hicon);
        _iconObj = icon;
        _hicon = h;

        string tip = _running.Count == 0
            ? L.T("BgWatch — rien en cours", "BgWatch — nothing running")
            : "BgWatch\n" + string.Join("\n", _running.Select(j =>
                j.Progress?.Percent is double p ? $"{j.Title} — {Fmt.Percent(p)}" : $"{j.Title} — {Fmt.Clock(j.Duration)}"));
        _icon.Text = tip.Length > 127 ? tip[..126] + "…" : tip;
    }

    void TogglePopup()
    {
        if (_popup.Visible) { _popup.Hide(); return; }
        // Le clic sur l'icône a déjà fermé le panneau (perte de focus) : ne pas le rouvrir aussitôt.
        if ((DateTime.Now - _popup.LastHidden).TotalMilliseconds < 250) return;
        ShowPopup();
    }

    void ShowPopup()
    {
        PushToList();
        _popup.ShowNearTray();
    }

    protected override void ExitThreadCore()
    {
        _stop = true;
        _anim.Stop();
        _updateTimer.Stop();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnPrefsChanged;
        _icon.Visible = false;
        _icon.Dispose();
        _iconObj?.Dispose();
        if (_hicon != IntPtr.Zero) Native.DestroyIcon(_hicon);
        _popup.SetHotkey(false);
        SettingsForm.Open?.Close();
        _popup.Dispose();
        base.ExitThreadCore();
    }
}
