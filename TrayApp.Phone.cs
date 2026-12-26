namespace BgWatch;

internal sealed partial class TrayApp
{
    // ── Téléphone : appli Android sur le même Wi-Fi (2.10) ────────────────────────────────

    PhoneLink? _phoneLink;

    byte[]? PhoneKey()
    {
        try { return _settings.PhoneKey is string k ? Convert.FromBase64String(k) is { Length: 32 } b ? b : null : null; }
        catch (FormatException) { return null; }
    }

    /// <summary>Démarre le serveur local si l'appli Android est activée (clé et identifiant créés au besoin).</summary>
    void StartPhoneLink()
    {
        StopPhoneLink();
        if (!_settings.PhoneEnabled) return;
        if (PhoneKey() == null || string.IsNullOrEmpty(_settings.PhoneId))
        {
            _settings.PhoneKey = Convert.ToBase64String(PhoneCrypto.NewKey());
            _settings.PhoneId = PhonePairing.NewId();
            _settings.Save();
        }
        _phoneLink = new PhoneLink(PhoneKey()!, _settings.PhonePort, _settings.PhoneId!);
        _phoneLink.Changed += () => { if (_popup.IsHandleCreated) _popup.BeginInvoke(OnPhonesChanged); };
        _phoneLink.ApkMissing += () => { if (_popup.IsHandleCreated) _popup.BeginInvoke(FetchPhoneApk); };
        _phoneLink.Start();
        PushPhoneState(force: true);
    }

    DateTime _phoneApkTry = DateTime.MinValue;

    /// <summary>Un téléphone s'est connecté et aucune APK n'est gardée : on va la chercher (au plus une fois toutes les 30 min).</summary>
    async void FetchPhoneApk()
    {
        if (DateTime.UtcNow - _phoneApkTry < TimeSpan.FromMinutes(30) || !AppInfo.RepoConfigured) return;
        _phoneApkTry = DateTime.UtcNow;
        try { if (await Updater.GetLatestAsync() is { } r) await RefreshPhoneApk(r); }
        catch (Exception ex) { Log.Error(ex); }
    }

    /// <summary>Garde l'APK de cette Release sur le PC et prévient les téléphones connectés qui ont une version plus ancienne.</summary>
    async Task RefreshPhoneApk(Updater.Release r)
    {
        if (!_settings.PhoneEnabled) return;
        try
        {
            await PhoneApk.RefreshAsync(r);
            _phoneLink?.OfferUpdateToAll();
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    string? _phoneStateKey;
    DateTime _phoneStateAt = DateTime.MinValue;
    static readonly TimeSpan PhoneStateGap = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Envoie au téléphone ce qui tourne (2.21), seulement quand le contenu change et au plus toutes les 2 s. Réglage coupé :
    /// un message vide efface l'écran du téléphone, une seule fois.
    /// </summary>
    void PushPhoneState(bool force = false)
    {
        if (_phoneLink == null) return;
        if (!_settings.PhoneMirror)
        {
            if (_phoneStateKey != null) { _phoneStateKey = null; _phoneLink.SetState(PhoneState.Build([], [], [], 0, DateTime.Now).Json); }
            return;
        }
        if (!force && DateTime.Now - _phoneStateAt < PhoneStateGap) return;
        var p = PhoneState.Build(_running, _waiting.Values.ToList(), _settings.ShowQuota ? _quotas.Values.Where(q => q.Unavailable == null).ToList() : [], _settings.StuckMinutes, DateTime.Now);
        if (p.Key == _phoneStateKey) { if (force) _phoneLink.SetState(p.Json); return; }
        _phoneStateKey = p.Key;
        _phoneStateAt = DateTime.Now;
        _phoneLink.SetState(p.Json);
    }

    void StopPhoneLink()
    {
        _phoneStateKey = null;
        _phoneLink?.Dispose();
        _phoneLink = null;
    }

    void OnPhonesChanged()
    {
        SettingsForm.Open?.Invalidate();
        if (_popup.List.Page is PhonePage) _popup.List.Invalidate();
    }

    string PairLink() => PhonePairing.Link(_settings.PhoneId!, Environment.MachineName, _settings.PhonePort,
        PhonePairing.LocalAddresses().Select(a => a.Address.ToString()), PhoneKey()!);

    string PhoneStatus()
    {
        if (_phoneLink?.Error is string e) return e;
        var names = _phoneLink?.Connected ?? [];
        return names.Count == 0 ? L.T("Aucun pour l'instant : ouvrez l'appli sur le téléphone", "None yet: open the app on your phone")
            : string.Join(", ", names);
    }

    void RefreshPhoneRows() => SettingsForm.Open?.ReplaceSection(PhoneIndex, PhoneSection());

    /// <summary>Lignes « Sur le téléphone » de la rubrique Notifications.</summary>
    IEnumerable<SettingsForm.Row> PhoneRows()
    {
        yield return new SettingsForm.Heading(L.T("Connexion", "Connection"));
        yield return new SettingsForm.Toggle(L.T("Appli BgWatch pour Android", "BgWatch app for Android"),
            L.T("Sur le même Wi-Fi que ce PC, sans passer par Internet", "On the same Wi-Fi as this PC, never through the Internet"),
            () => _settings.PhoneEnabled, v =>
            {
                _settings.PhoneEnabled = v;
                _settings.Save();
                StartPhoneLink();
                RefreshPhoneRows();
                if (v) ShowPairing();
            });
        if (_settings.PhoneEnabled)
        {
            yield return new SettingsForm.Info(L.T("Téléphones connectés", "Connected phones"), PhoneStatus, () => null);
            yield return new SettingsForm.Info(L.T("Appli du téléphone", "Phone app"), PhoneApkStatus, () => null);
            yield return new SettingsForm.Button(L.T("Mettre à jour l'appli du téléphone", "Update the phone app"),
                L.T("Propose tout de suite la version gardée sur ce PC aux téléphones connectés", "Offers the version kept on this PC to the connected phones right now"),
                L.T("Proposer", "Offer"), () => _phoneLink?.OfferUpdateToAll());
            yield return new SettingsForm.Button(L.T("Associer un téléphone", "Pair a phone"),
                L.T("Installer l'appli, puis scanner le QR code", "Install the app, then scan the QR code"),
                L.T("Afficher", "Show"), ShowPairing);
            yield return new SettingsForm.Button(L.T("Dissocier tous les téléphones", "Unpair all phones"),
                L.T("Nouvelle clé : il faudra scanner à nouveau", "New key: you will need to scan again"), L.T("Dissocier", "Unpair"), () =>
                {
                    if (MessageBox.Show(L.T("Dissocier tous les téléphones ? Il faudra scanner à nouveau le QR code.",
                            "Unpair all phones? You will need to scan the QR code again."),
                            "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    _settings.PhoneKey = null;
                    _settings.Save();
                    StartPhoneLink();
                    RefreshPhoneRows();
                }, "");
        }

        if (_settings.PhoneEnabled)
        {
            yield return new SettingsForm.Button(L.T("Envoyer un essai", "Send a test"),
                L.T("Part tout de suite, même si vous êtes au PC", "Sent right away, even if you are at the PC"),
                L.T("Essayer", "Try"), SendPhoneTest);
            yield return new SettingsForm.Toggle(L.T("Montrer ce qui tourne sur le téléphone", "Show what is running on the phone"),
                L.T("Tâches en cours, réponses attendues et quotas, mis à jour en direct dans l'appli", "Running tasks, pending replies and quotas, live in the app"),
                () => _settings.PhoneMirror, v => { _settings.PhoneMirror = v; _settings.Save(); PushPhoneState(force: true); });
            yield return new SettingsForm.Toggle(L.T("Notifications seulement quand je ne suis pas au PC", "Notifications only when I'm away from the PC"),
                L.T("Aucune action au clavier ou à la souris depuis 2 min", "No keyboard or mouse input for 2 min"),
                () => _settings.PhoneOnlyAway, v => { _settings.PhoneOnlyAway = v; _settings.Save(); });
        }
    }

    string PhoneApkStatus()
    {
        var k = PhoneApk.Current();
        return k == null
            ? L.T("Pas encore téléchargée : elle arrive avec la prochaine recherche de mises à jour", "Not downloaded yet: it comes with the next update check")
            : L.T($"Version {k.Version.ToString(3)} gardée sur ce PC, proposée au téléphone si elle est plus récente",
                  $"Version {k.Version.ToString(3)} kept on this PC, offered to the phone when it is newer");
    }

    void SendPhoneTest()
    {
        string title = "BgWatch", text = L.T("Les notifications arrivent bien sur ce téléphone.", "Notifications reach this phone.");
        var sent = new List<string>();
        var failed = new List<string>();
        if (_phoneLink != null)
        {
            if (_phoneLink.Send(title, text, false) > 0) sent.Add(L.T("l'appli", "the app"));
            else failed.Add(L.T("aucun téléphone connecté", "no phone connected"));
        }
        Balloon("BgWatch",
            (sent.Count > 0 ? L.T("Essai envoyé à ", "Test sent to ") + string.Join(L.T(" et ", " and "), sent) + ". " : "")
            + (failed.Count > 0 ? L.T("Pas envoyé : ", "Not sent: ") + string.Join(", ", failed) + "." : ""),
            failed.Count > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    /// <summary>La page « Téléphone » s'ouvre dans le panneau (le panneau s'ouvre s'il est fermé).</summary>
    void ShowPairing()
    {
        if (_phoneLink == null || PhoneKey() == null) return;
        _popup.List.ShowPage(new PhonePage(PairLink(), () => _phoneLink?.Connected ?? [], () => _phoneLink?.Error));
        if (_popup.Visible) _popup.Relayout(); else _popup.ShowNearTray();
    }
}
