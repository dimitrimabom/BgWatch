namespace BgWatch;

internal sealed partial class TrayApp : ApplicationContext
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
    /// <summary>Annonces des agents reçues par le serveur MCP de BgWatch.</summary>
    internal readonly AgentInbox _agents = new();

    public TrayApp(EventWaitHandle showSignal, bool showOnStart = false, bool autostart = false)
    {
        _popup = new PopupForm();
        _ = _popup.Handle; // crée la fenêtre pour pouvoir y poster depuis le thread du scanner

        var menu = BuildMenu(ShowPopup, () => OpenSettings(), () => CheckForUpdates(manual: true), ExitThread, out _menuUpdate);

        // Hook installé par une version précédente : on le met à jour (accents, n'écrit que si BgWatch tourne).
        if (ClaudeHooks.UpgradeIfOutdated()) Log.Info("hook Claude mis à jour");
        ClaudeStatusLine.UpgradeIfMoved();
        UpdateMenuItem();

        _icon = new NotifyIcon { ContextMenuStrip = menu, Text = "BgWatch", Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) TogglePopup(); };
        _icon.BalloonTipClicked += (_, _) => { var a = _balloonAction ?? ShowPopup; _balloonAction = null; a(); };
        _icon.BalloonTipClosed += (_, _) => _balloonAction = null;
        _popup.List.ReportClicked += () => Updater.OpenUrl(ClaudeCompat.IssueUrl(_compat, _claudeVersion));
        _popup.List.WatchToggled += j => { if (!_watched.Add(j.Key)) _watched.Remove(j.Key); PushToList(); };
        _popup.List.ChainRequested += ChainRequested;
        _popup.List.QuotaRefreshRequested += QuotaRefreshRequested;
        _popup.List.NotifyRuleChosen +=(kind, key, mode) => SetNotifyRule(kind, key, mode);
        _popup.List.NotifyRules = _settings.NotifyRules;
        _popup.List.ClearTodayRequested += () => { _today.Clear(); HistoryStore.Clear(); PushToList(); };
        _popup.List.LayoutChanged += () => _popup.Relayout();
        _popup.List.UpdateDismissed += () => SetUpdateStatus(null);
        _popup.List.PinToggled += () => SetPinned(!_settings.PanelPinned);
        _popup.List.SettingsClicked += () => OpenSettings();
        _popup.List.PhoneClicked += ShowPairing;
        _popup.List.ThemeClicked += () =>
        {
            // Comme Windows → Clair → Sombre → Comme Windows
            _settings.Theme = _settings.Theme switch { ThemeMode.Auto => ThemeMode.Light, ThemeMode.Light => ThemeMode.Dark, _ => ThemeMode.Auto };
            _settings.Save();
            Theme.Apply(_settings.Theme);
            RefreshTheme();
        };
        _popup.List.UpdateClicked += () => CheckForUpdates(manual: true); // ouvre les réglages et installe
        _popup.PinnedOnTop = _settings.PinnedOnTop;
        Theme.Apply(_settings.Theme);
        _popup.List.ThemeChoice = _settings.Theme;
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

        // Mises à jour : 1re vérification 30 s après le démarrage, puis toutes les 4 heures.
        _updateTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = 3_600_000;
            if (_settings.LastUpdateCheck is not DateTime last || DateTime.UtcNow - last > TimeSpan.FromHours(4))
                CheckForUpdates(manual: false);
        };
        _updateTimer.Start();

        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "BgWatch scanner" };
        _worker.Start();
        StartQuota();
        StartPhoneLink();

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
            // Mise à jour terminée : la nouvelle version s'ouvre sur le panneau.
            var shown = new System.Windows.Forms.Timer { Interval = 2500 };
            shown.Tick += (_, _) => { shown.Dispose(); ShowPopup(); };
            shown.Start();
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

    protected override void ExitThreadCore()
    {
        _stop = true;
        StopPhoneLink();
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

    /// <summary>Menu de l'icône, court : ouvrir, réglages, mise à jour, aide (sous-menu), quitter. Le reste est dans les réglages.</summary>
    internal static ContextMenuStrip BuildMenu(Action open, Action settings, Action update, Action quit, out ToolStripMenuItem updateItem)
    {
        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowCheckMargin = false, ShowImageMargin = false };
        menu.Items.Add(L.T("Ouvrir le panneau", "Open the panel"), null, (_, _) => open()).Font = new Font(menu.Font, FontStyle.Bold);
        menu.Items.Add(L.T("Réglages…", "Settings…"), null, (_, _) => settings());
        menu.Items.Add(new ToolStripSeparator());
        updateItem = new ToolStripMenuItem(L.T("Rechercher les mises à jour", "Check for updates"), null, (_, _) => update());
        menu.Items.Add(updateItem);
        var help = new ToolStripMenuItem(L.T("Aide", "Help"));
        help.DropDownItems.Add(L.T("Nouveautés", "What's new"), null, (_, _) => Updater.OpenUrl(AppInfo.ReleasesUrl));
        help.DropDownItems.Add(L.T("Signaler un problème…", "Report a problem…"), null, (_, _) => Updater.OpenUrl(AppInfo.NewIssueUrl()));
        help.DropDownItems.Add(L.T("BgWatch sur GitHub", "BgWatch on GitHub"), null, (_, _) => Updater.OpenUrl(AppInfo.RepoUrl));
        help.DropDownItems.Add(new ToolStripSeparator());
        help.DropDownItems.Add($"BgWatch {AppInfo.VersionText} · " + L.T($"développé par {AppInfo.Company}", $"made by {AppInfo.Company}"), null, (_, _) => Updater.OpenUrl(AppInfo.CompanyUrl));
        if (help.DropDown is ToolStripDropDownMenu hd) { hd.Renderer = menu.Renderer; hd.ShowImageMargin = false; }
        foreach (ToolStripItem i in help.DropDownItems) Airy(i);
        menu.Items.Add(help);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Quitter BgWatch", "Quit BgWatch"), null, (_, _) => quit());
        foreach (ToolStripItem i in menu.Items) Airy(i);
        DarkMenuRenderer.Style(menu);
        return menu;

        // Plus d'espace : marge à gauche et lignes un peu plus hautes, plus lisible que le menu Windows serré.
        static void Airy(ToolStripItem i)
        {
            i.ForeColor = Theme.Text;
            if (i is ToolStripMenuItem) i.Padding = new Padding(10, 5, 14, 5);
        }
    }
}
