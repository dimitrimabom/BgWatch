namespace BgWatch;

internal sealed partial class TrayApp
{
    // ── Mises à jour : état affiché en haut du panneau ──────────────────────────────────────────────
    System.Windows.Forms.Timer? _statusClear;
    ToolStripMenuItem? _menuUpdate;

    /// <summary>Entrée « mise à jour » du menu de l'icône : la version en attente, sinon la recherche.</summary>
    void UpdateMenuItem()
    {
        if (_menuUpdate == null) return;
        _menuUpdate.Text = _available is { } r && Updater.IsNewer(r)
            ? L.T($"Installer la version {r.Version.ToString(3)}", $"Install version {r.Version.ToString(3)}")
            : L.T("Rechercher les mises à jour", "Check for updates");
    }

    void SetUpdateStatus(UpdateStatus? st, int clearAfterMs = 0)
    {
        _statusClear?.Stop();
        _popup.List.UpdateState = st;
        _updateDialog?.SetProgress(st);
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
        if (manual) OpenSettings(); // tout se suit dans les réglages, bloc « Mises à jour » en bas à gauche
        if (_updating) return;
        if (manual && _available is { } waiting && Updater.IsNewer(waiting)) { _ = InstallUpdate(waiting); return; }   // depuis les réglages : on installe tout de suite, sans fenêtre
        if (manual && _popup.List.UpdateState is { Kind: UpdateKind.Busy }) return; // recherche déjà en cours
        if (!AppInfo.RepoConfigured)
        {
            if (manual) SetUpdateStatus(new(L.T("Aucun dépôt de mise à jour n'est configuré.", "No update repository is configured."), null, UpdateKind.Error), 8000);
            return;
        }
        try
        {
            if (manual) SetUpdateStatus(new(L.T("Recherche de mises à jour…", "Checking for updates…"), null, UpdateKind.Busy));
            var started = DateTime.UtcNow;
            var r = await Updater.GetLatestAsync();
            // Une recherche instantanée passerait inaperçue : on laisse « Recherche… » visible un instant.
            if (manual && (DateTime.UtcNow - started).TotalMilliseconds < 900) await Task.Delay(900 - (int)(DateTime.UtcNow - started).TotalMilliseconds);
            _settings.LastUpdateCheck = DateTime.UtcNow;
            _settings.Save();
            if (r != null) _ = RefreshPhoneApk(r); // l'appli du téléphone se garde sur ce PC, même si BgWatch est déjà à jour
            if (r == null || !Updater.IsNewer(r))
            {
                if (manual) SetUpdateStatus(new(L.T($"BgWatch est à jour (version {AppInfo.VersionText})", $"BgWatch is up to date (version {AppInfo.VersionText})"),
                    100, UpdateKind.Done), 15000);
                return;
            }
            _available = r;
            _popup.List.UpdateAvailable = r.Version.ToString(3);
            _popup.List.Invalidate();
            UpdateMenuItem();
            if (_settings.AutoUpdate && !manual) { await InstallUpdate(r); return; }
            if (manual) SetUpdateStatus(null);   // le bloc des réglages passe à « Installer la X » : pas de fenêtre en plus
            else
            {
                // Recherche automatique : la fenêtre s'ouvre toute seule si vous êtes devant le PC, sinon une bulle prévient.
                Balloon(L.T($"Mise à jour {r.Version.ToString(3)} disponible", $"Update {r.Version.ToString(3)} available"),
                    L.T("Cliquez ici pour voir les nouveautés.", "Click here to see what's new."), ToolTipIcon.Info, () => ShowUpdateDialog(r));
                ShowUpdateDialog(r);
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            if (manual) SetUpdateStatus(new(L.T("Impossible de vérifier les mises à jour", "Could not check for updates"), null, UpdateKind.Error, ex.Message), 20000);
        }
    }

    UpdateDialog? _updateDialog;

    /// <summary>Fenêtre « mise à jour disponible » : nouveautés, puis « maintenant » ou « plus tard ».</summary>
    void ShowUpdateDialog(Updater.Release r)
    {
        if (_updateDialog is { IsDisposed: false }) { _updateDialog.Activate(); return; }
        var dlg = _updateDialog = new UpdateDialog(r.Version, r.Published, AppInfo.VersionText, UpdateDialog.CleanNotes(r.Notes), _settings.AutoUpdate);
        // « Mettre à jour maintenant » : la mise à jour se suit dans cette fenêtre, sans ouvrir les réglages.
        dlg.InstallRequested += () =>
        {
            if (dlg.AutoInstall != _settings.AutoUpdate) { _settings.AutoUpdate = dlg.AutoInstall; _settings.Save(); }
            _ = InstallUpdate(r);
        };
        dlg.FormClosed += (_, _) =>
        {
            if (dlg.AutoInstall != _settings.AutoUpdate) { _settings.AutoUpdate = dlg.AutoInstall; _settings.Save(); SettingsForm.Open?.Invalidate(); }
            _updateDialog = null;
            dlg.Dispose();
        };
        dlg.Show();
        dlg.Activate();
    }

    async Task InstallUpdate(Updater.Release r)
    {
        if (_updating) return;
        _updating = true;
        string v = r.Version.ToString(3);
        try
        {
            if (!_popup.Visible && SettingsForm.Open == null && _updateDialog == null)
                Balloon(L.T($"Mise à jour vers {v}…", $"Updating to {v}…"),
                    L.T("Cliquez pour suivre l'installation.", "Click to follow the installation."), ToolTipIcon.Info, () => OpenSettings());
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
            await Task.Delay(800); // le temps de lire le message
            // La fenêtre reste ouverte avec sa barre jusqu'au bout : l'installateur ferme BgWatch (donc elle disparaît avec lui),
            // remplace les fichiers puis relance la nouvelle version, qui n'ouvre le panneau qu'une fois démarrée.
            Updater.RunInstaller(path);
            await Task.Delay(TimeSpan.FromMinutes(2)); // toujours là deux minutes après : l'installation n'a pas abouti
            _updating = false;
            SetUpdateStatus(new(L.T("L'installation n'a pas abouti", "The installation did not complete"), null, UpdateKind.Error,
                L.T("BgWatch est resté ouvert. Réessayez depuis les réglages.", "BgWatch stayed open. Try again from the settings.")), 30000);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            _updating = false;
            SetUpdateStatus(new(L.T("La mise à jour a échoué", "The update failed"), null, UpdateKind.Error, ex.Message), 30000);
            if (!_popup.Visible && SettingsForm.Open == null && _updateDialog == null)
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
                    "Avant chaque commande, Claude enverra à BgWatch la commande et sa description (« Compiler l'installateur » au lieu de « Commande PowerShell de Claude »), et BgWatch vous prévient quand Claude attend votre autorisation. " +
                    "Le hook tourne en arrière-plan : il ne ralentit ni ne bloque Claude. Les informations restent sur ce PC et sont effacées dès leur lecture.\n\n" +
                    "BgWatch se branche aussi sur la barre d'état de Claude Code (si vous n'en avez pas déjà une) pour lire votre quota exact quand vous utilisez Claude en terminal.\n\n" +
                    "Une copie de vos réglages actuels est gardée à côté (settings.json.bgwatch-backup). Les sessions Claude déjà ouvertes devront peut-être être relancées.\n\nContinuer ?",
                    "BgWatch will add a hook to your Claude Code settings:\n\n" + ClaudeHooks.SettingsPath + "\n\n" +
                    "Before each command, Claude will send BgWatch the command and its description (\"Build the installer\" instead of \"Claude PowerShell command\"), and BgWatch tells you when Claude is waiting for your permission. " +
                    "The hook runs in the background: it never slows down or blocks Claude. The data stays on this PC and is deleted as soon as it is read.\n\n" +
                    "BgWatch also plugs into Claude Code's status line (unless you already have one) to read your exact quota when you use Claude in a terminal.\n\n" +
                    "A copy of your current settings is kept next to it (settings.json.bgwatch-backup). Claude sessions already open may need a restart.\n\nContinue?");
                if (MessageBox.Show(msg, "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
                ClaudeHooks.Install();
                ClaudeStatusLine.Install();
                _settings.StatusLineOffered = true;
                _settings.Save();
                RefreshQuotaSoon();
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
        bool example;
        using (var f = new WelcomeForm()) { f.ShowDialog(); example = f.ShowExample; }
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
        if (example) RunAgentDemo();
    }

    void OnPrefsChanged(object? s, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        _light = Theme.LightTaskbar();
        UpdateIcon();
        if (Theme.Apply(_settings.Theme)) RefreshTheme(); // Windows est passé du sombre au clair (mode Auto)
    }

    void RefreshTheme()
    {
        _popup.List.ThemeChoice = _settings.Theme;
        _popup.ApplyTheme();
        SettingsForm.Open?.ApplyTheme();
    }
}
