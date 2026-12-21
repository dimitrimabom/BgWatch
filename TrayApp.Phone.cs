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
                }, "");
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
/// Fenêtre d'association, un seul QR code à la fois : d'abord celui qui télécharge l'appli (appareil photo du téléphone),
/// puis celui à scanner dans l'appli (adresse du PC et clé : il ne doit être montré qu'à soi). Affiche le téléphone
/// dès qu'il se connecte.
/// </summary>
internal sealed class PairForm : Form
{
    public static PairForm? Open { get; private set; }

    readonly bool[,] _apk, _pair;
    readonly Func<IReadOnlyList<string>> _connected;
    readonly Func<string?> _error;
    Rectangle _next, _back, _tab1, _tab2;
    int _hover = -1;

    /// <summary>0 : installer l'appli ; 1 : associer.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Step { get; set; }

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
        ClientSize = new Size(S(460), S(548));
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

    int HitTest(Point p) =>
        _next.Contains(p) ? 0 : _back.Contains(p) ? 1 : _tab1.Contains(p) ? 2 : _tab2.Contains(p) ? 3 : -1;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = HitTest(e.Location);
        Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
        if (h != _hover) { _hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != -1) { _hover = -1; Invalidate(); }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        switch (HitTest(e.Location))
        {
            case 0 when Step == 0: case 3: Step = 1; break;
            case 0: Close(); return;
            case 1: case 2: Step = 0; break;
            default: return;
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var fTitle = new Font("Segoe UI Semibold", 13f);
        using var fText = new Font("Segoe UI", 9.5f);
        using var fBold = new Font("Segoe UI Semibold", 9.5f);
        const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        const TextFormatFlags Center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        int pad = S(28), w = ClientSize.Width - pad * 2;
        var phones = _connected();

        TextRenderer.DrawText(g, L.T("Recevoir les notifications sur Android", "Get notifications on Android"), fTitle,
            new Rectangle(pad, S(20), w, S(30)), Theme.Text, TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, L.T("Le téléphone doit être sur le même Wi-Fi que ce PC.", "The phone must be on the same Wi-Fi as this PC."),
            fText, new Rectangle(pad, S(50), w, S(22)), Theme.Sub, TextFormatFlags.NoPrefix);

        // Étapes : « 1 Installer l'appli › 2 Associer », l'étape en cours en couleur d'accent ; cliquables.
        int ty = S(88);
        _tab1 = StepTab(pad, "1", L.T("Installer l'appli", "Install the app"), Step == 0);
        int sep = _tab1.Right + S(6);
        TextRenderer.DrawText(g, "›", fText, new Rectangle(sep, ty, S(16), S(28)), Theme.Dim, Center);
        _tab2 = StepTab(sep + S(22), "2", L.T("Associer", "Pair"), Step == 1);

        Rectangle StepTab(int x, string n, string label, bool on)
        {
            int lw = TextRenderer.MeasureText(g, label, fBold, Size.Empty, TextFormatFlags.NoPrefix).Width;
            var r = new Rectangle(x, ty, S(28) + lw + S(6), S(28));
            var circle = new Rectangle(x, ty + S(3), S(22), S(22));
            using (var b = new SolidBrush(on ? Theme.Accent : Theme.Track)) g.FillEllipse(b, circle);
            TextRenderer.DrawText(g, n, fBold, circle, on ? Theme.OnAccent : Theme.Sub, Center);
            TextRenderer.DrawText(g, label, fBold, new Rectangle(x + S(28), ty, lw + S(6), S(28)), on ? Theme.Text : Theme.Dim,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            return r;
        }

        // Le QR code de l'étape, sur une carte blanche (lisible aussi en thème sombre).
        var qr = Step == 0 ? _apk : _pair;
        int size = S(250);
        var card = new Rectangle((ClientSize.Width - size) / 2, S(134), size, size);
        using (var path = Theme.RoundRect(card, S(10)))
        using (var white = new SolidBrush(Color.White))
        {
            g.FillPath(white, path);
            if (Theme.IsLight) { using var pen = new Pen(Theme.Border); g.DrawPath(pen, path); }
        }
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
        int n = qr.GetLength(0);
        float cell = (float)(size - S(16)) / n;
        using (var black = new SolidBrush(Color.Black))
            for (int yy = 0; yy < n; yy++)
                for (int xx = 0; xx < n; xx++)
                    if (qr[yy, xx]) g.FillRectangle(black, card.X + S(8) + xx * cell, card.Y + S(8) + yy * cell, cell + 0.5f, cell + 0.5f);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        string body = Step == 0
            ? L.T("Scannez ce code avec l'appareil photo du téléphone, téléchargez l'APK et ouvrez-la (autorisez l'installation si Android le demande).",
                  "Scan this code with the phone's camera, download the APK and open it (allow the install if Android asks).")
            : L.T("Dans l'appli BgWatch, touchez « Scanner » et visez ce code. Il contient la clé de chiffrement : ne le montrez à personne d'autre.",
                  "In the BgWatch app, tap \"Scan\" and aim at this code. It holds the encryption key: don't show it to anyone else.");
        TextRenderer.DrawText(g, body, fText, new Rectangle(pad, card.Bottom + S(16), w, S(60)), Theme.Sub, Wrap);

        // État, en bas à gauche ; bouton d'étape en bas à droite.
        int by = ClientSize.Height - S(58);
        string status; Color color;
        if (_error() is string err) { status = err; color = Theme.Err; }
        else if (phones.Count > 0) { status = "✓ " + L.T("Connecté : ", "Connected: ") + string.Join(", ", phones); color = Theme.Ok; }
        else { status = Step == 0 ? "" : L.T("En attente du téléphone…", "Waiting for the phone…"); color = Theme.Sub; }

        string next = Step == 0 ? L.T("J'ai l'appli  →", "I have the app  →") : L.T("Terminé", "Done");
        bool primary = Step == 0 || phones.Count > 0;
        int nw = TextRenderer.MeasureText(g, next, fBold).Width + S(36);
        _next = new Rectangle(ClientSize.Width - pad - nw, by, nw, S(34));
        Button(_next, next, primary, _hover == 0);
        if (Step == 1)
        {
            string back = L.T("←  Retour", "←  Back");
            int bw = TextRenderer.MeasureText(g, back, fBold).Width + S(32);
            _back = new Rectangle(_next.X - S(8) - bw, by, bw, S(34));
            Button(_back, back, false, _hover == 1);
        }
        else _back = Rectangle.Empty;
        int left = Step == 1 ? _back.X : _next.X;
        TextRenderer.DrawText(g, status, fBold, new Rectangle(pad, by, left - pad - S(8), S(34)), color,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        void Button(Rectangle r, string text, bool accent, bool hover)
        {
            using var path = Theme.RoundRect(r, S(6));
            using var fill = new SolidBrush(accent ? (hover ? ControlPaint.Light(Theme.Accent, 0.15f) : Theme.Accent) : hover ? Theme.CardHover : Theme.Card);
            g.FillPath(fill, path);
            if (!accent) { using var pen = new Pen(Theme.Border); g.DrawPath(pen, path); }
            TextRenderer.DrawText(g, text, fBold, r, accent ? Theme.OnAccent : Theme.Text, Center);
        }
    }
}
