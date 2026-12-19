using QRCoder;

namespace BgWatch;

internal sealed partial class TrayApp
{
    // ── Téléphone : appli Android sur le même Wi-Fi (2.10), et ntfy (2.9) ────────────────────────────────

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
        _phoneLink.Start();
    }

    void StopPhoneLink()
    {
        _phoneLink?.Dispose();
        _phoneLink = null;
    }

    void OnPhonesChanged()
    {
        SettingsForm.Open?.Invalidate();
        PairForm.Open?.Invalidate();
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

    void RefreshPhoneRows() => SettingsForm.Open?.ReplaceSection(NotificationsIndex, NotificationsSection());

    /// <summary>Lignes « Sur le téléphone » de la rubrique Notifications.</summary>
    IEnumerable<SettingsForm.Row> PhoneRows()
    {
        yield return new SettingsForm.Heading(L.T("Sur le téléphone", "On your phone"));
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
                });
        }

        yield return new SettingsForm.Toggle(L.T("Ou via ntfy (aussi hors Wi-Fi)", "Or through ntfy (also away from Wi-Fi)"),
            L.T("Appli ntfy, passe par le serveur ntfy.sh", "ntfy app, goes through the ntfy.sh server"),
            () => _settings.NtfyEnabled && _settings.NtfyTopic != null, v =>
            {
                if (v && !ConfirmNtfy()) return;
                _settings.NtfyEnabled = v;
                if (v && !Ntfy.ValidTopic(_settings.NtfyTopic)) _settings.NtfyTopic = Ntfy.NewTopic();
                _settings.Save();
                RefreshPhoneRows();
            });
        if (_settings.NtfyEnabled && _settings.NtfyTopic != null)
        {
            string topic = _settings.NtfyTopic;
            yield return new SettingsForm.Button(topic,
                L.T("Dans l'appli ntfy : + puis tapez ce nom de sujet", "In the ntfy app: + then type this topic name"),
                L.T("Copier", "Copy"), () => Clipboard.SetText(topic));
            yield return new SettingsForm.Button(L.T("Nouveau sujet ntfy", "New ntfy topic"),
                L.T("Si quelqu'un d'autre connaît le vôtre", "If someone else knows yours"), L.T("Changer", "Change"), () =>
                {
                    if (MessageBox.Show(L.T("Changer de sujet ? Il faudra vous abonner au nouveau dans l'appli ntfy.",
                            "Change topic? You will need to subscribe to the new one in the ntfy app."),
                            "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    _settings.NtfyTopic = Ntfy.NewTopic();
                    _settings.Save();
                    RefreshPhoneRows();
                });
        }

        if (_settings.PhoneEnabled || _settings.NtfyEnabled)
        {
            yield return new SettingsForm.Button(L.T("Envoyer un essai", "Send a test"),
                L.T("Part tout de suite, même si vous êtes au PC", "Sent right away, even if you are at the PC"),
                L.T("Essayer", "Try"), SendPhoneTest);
            yield return new SettingsForm.Toggle(L.T("Seulement quand je ne suis pas au PC", "Only when I'm away from the PC"),
                L.T("Aucune action au clavier ou à la souris depuis 2 min", "No keyboard or mouse input for 2 min"),
                () => _settings.NtfyOnlyAway, v => { _settings.NtfyOnlyAway = v; _settings.Save(); });
        }
    }

    async void SendPhoneTest()
    {
        string title = "BgWatch", text = L.T("Les notifications arrivent bien sur ce téléphone.", "Notifications reach this phone.");
        var sent = new List<string>();
        var failed = new List<string>();
        if (_phoneLink != null)
        {
            if (_phoneLink.Send(title, text, false) > 0) sent.Add(L.T("l'appli", "the app"));
            else failed.Add(L.T("aucun téléphone connecté", "no phone connected"));
        }
        if (_settings.NtfyEnabled && _settings.NtfyTopic is string topic)
        {
            if (await Ntfy.SendAsync(_settings.NtfyServer, topic, title, text, false)) sent.Add("ntfy");
            else failed.Add(L.T("ntfy injoignable", "ntfy unreachable"));
        }
        Balloon("BgWatch",
            (sent.Count > 0 ? L.T("Essai envoyé à ", "Test sent to ") + string.Join(L.T(" et ", " and "), sent) + ". " : "")
            + (failed.Count > 0 ? L.T("Pas envoyé : ", "Not sent: ") + string.Join(", ", failed) + "." : ""),
            failed.Count > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    /// <summary>Avant le premier envoi par ntfy : ce qui part, et où.</summary>
    static bool ConfirmNtfy() => MessageBox.Show(L.T(
            "BgWatch enverra au service ntfy (ntfy.sh) le titre, le résultat et la durée des tâches dont il vous prévient. "
            + "Jamais la ligne de commande, le dossier ni la sortie.\n\n"
            + "Installez l'appli ntfy sur votre téléphone, touchez + et tapez le nom de sujet que BgWatch va créer. "
            + "Qui connaît ce sujet peut lire ces notifications : gardez-le pour vous.\n\n"
            + "Sur le même Wi-Fi, l'appli BgWatch pour Android fait la même chose sans passer par Internet.\n\nActiver ntfy ?",
            "BgWatch will send the ntfy service (ntfy.sh) the title, result and duration of the tasks it notifies you about. "
            + "Never the command line, the folder or the output.\n\n"
            + "Install the ntfy app on your phone, tap + and type the topic name BgWatch will create. "
            + "Anyone who knows this topic can read these notifications: keep it to yourself.\n\n"
            + "On the same Wi-Fi, the BgWatch app for Android does the same without going through the Internet.\n\nTurn ntfy on?"),
        "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes;

    void ShowPairing()
    {
        if (_phoneLink == null || PhoneKey() == null) return;
        if (PairForm.Open is { } open) { open.Activate(); return; }
        new PairForm(PhonePairing.ApkUrl, PairLink(), () => _phoneLink?.Connected ?? [], () => _phoneLink?.Error).Show();
    }
}

/// <summary>
/// Fenêtre d'association : à gauche le QR code de téléchargement de l'APK, à droite celui à scanner dans l'appli
/// (adresse du PC et clé : il ne doit être montré qu'à soi). Affiche le téléphone dès qu'il se connecte.
/// </summary>
internal sealed class PairForm : Form
{
    public static PairForm? Open { get; private set; }

    readonly bool[,] _apk, _pair;
    readonly Func<IReadOnlyList<string>> _connected;
    readonly Func<string?> _error;

    public PairForm(string apkUrl, string pairLink, Func<IReadOnlyList<string>> connected, Func<string?> error)
    {
        _apk = Matrix(apkUrl);
        _pair = Matrix(pairLink);
        _connected = connected;
        _error = error;
        Text = L.T("Associer un téléphone", "Pair a phone");
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        ClientSize = new Size(S(640), S(500));
        BackColor = Theme.Bg;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Open = this;
        FormClosed += (_, _) => { if (Open == this) Open = null; };
    }

    int S(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    static bool[,] Matrix(string text)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var m = data.ModuleMatrix;
        var r = new bool[m.Count, m.Count];
        for (int y = 0; y < m.Count; y++)
            for (int x = 0; x < m.Count; x++) r[y, x] = m[y][x];
        return r;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = Theme.IsLight ? 0 : 1;
        Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
        using var fTitle = new Font("Segoe UI Semibold", 13f);
        using var fText = new Font("Segoe UI", 9.5f);
        using var fBig = new Font("Segoe UI Semibold", 10.5f);
        const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        int pad = S(28), col = (ClientSize.Width - pad * 3) / 2;

        TextRenderer.DrawText(g, L.T("Recevoir les notifications sur Android", "Get notifications on Android"), fTitle,
            new Rectangle(pad, S(20), ClientSize.Width - pad * 2, S(32)), Theme.Text, TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, L.T("Le téléphone doit être sur le même Wi-Fi que ce PC.", "The phone must be on the same Wi-Fi as this PC."),
            fText, new Rectangle(pad, S(52), ClientSize.Width - pad * 2, S(22)), Theme.Sub, TextFormatFlags.NoPrefix);

        Column(g, pad, L.T("1. Installer l'appli", "1. Install the app"),
            L.T("Scannez avec l'appareil photo du téléphone, téléchargez l'APK et ouvrez-la (autorisez l'installation si Android le demande).",
                "Scan with the phone's camera, download the APK and open it (allow the install if Android asks)."), _apk);
        Column(g, pad * 2 + col, L.T("2. Associer", "2. Pair"),
            L.T("Dans l'appli BgWatch, touchez « Scanner le QR code » et visez celui-ci. Ne le montrez à personne d'autre.",
                "In the BgWatch app, tap \"Scan the QR code\" and aim at this one. Don't show it to anyone else."), _pair);

        void Column(Graphics g, int x, string head, string body, bool[,] qr)
        {
            TextRenderer.DrawText(g, head, fBig, new Rectangle(x, S(92), col, S(24)), Theme.Text, TextFormatFlags.NoPrefix);
            int size = Math.Min(col, S(230));
            var box = new Rectangle(x + (col - size) / 2, S(124), size, size);
            using (var white = new SolidBrush(Color.White)) g.FillRectangle(white, box);
            int n = qr.GetLength(0);
            float cell = (float)size / n;
            using var black = new SolidBrush(Color.Black);
            for (int yy = 0; yy < n; yy++)
                for (int xx = 0; xx < n; xx++)
                    if (qr[yy, xx]) g.FillRectangle(black, box.X + xx * cell, box.Y + yy * cell, cell + 0.5f, cell + 0.5f);
            TextRenderer.DrawText(g, body, fText, new Rectangle(x, box.Bottom + S(12), col, S(70)), Theme.Sub, Wrap);
        }

        var phones = _connected();
        string status; Color color;
        if (_error() is string err) { status = err; color = Theme.Err; }
        else if (phones.Count > 0) { status = "✓ " + L.T("Connecté : ", "Connected: ") + string.Join(", ", phones); color = Theme.Ok; }
        else { status = L.T("En attente du téléphone…", "Waiting for the phone…"); color = Theme.Sub; }
        TextRenderer.DrawText(g, status, fBig, new Rectangle(pad, ClientSize.Height - S(46), ClientSize.Width - pad * 2, S(26)), color, TextFormatFlags.NoPrefix);
    }
}
