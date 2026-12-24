using QRCoder;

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
        var p = PhoneState.Build(_running, _waiting.Values.ToList(), _settings.ShowQuota ? _quotas.Values.ToList() : [], _settings.StuckMinutes, DateTime.Now);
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
    readonly string _pairLink;
    bool _copied;
    Rectangle _next, _back, _tab1, _tab2, _copy, _skip;
    int _hover = -1;

    /// <summary>0 : installer l'appli ; 1 : associer.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Step { get; set; }

    public PairForm(string apkUrl, string pairLink, Func<IReadOnlyList<string>> connected, Func<string?> error)
    {
        _apk = Matrix(apkUrl);
        _pair = Matrix(pairLink);
        _pairLink = pairLink;
        _connected = connected;
        _error = error;
        Text = L.T("Associer un téléphone", "Pair a phone");
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        ClientSize = new Size(S(560), S(424));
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
        _next.Contains(p) ? 0 : _back.Contains(p) ? 1 : _tab1.Contains(p) ? 2 : _tab2.Contains(p) ? 3 : _copy.Contains(p) ? 4 : _skip.Contains(p) ? 5 : -1;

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
            case 0 when Step == 0: case 3: case 5: Step = 1; break;
            case 4:
                // Pour un téléphone dont le lecteur de QR code ne marche pas : le lien se colle dans l'appli (« Coller »).
                try { Clipboard.SetText(_pairLink); _copied = true; } catch (System.Runtime.InteropServices.ExternalException) { }
                break;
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
        using var fTitle = new Font("Segoe UI Semibold", 15.5f);
        using var fText = new Font("Segoe UI", 10f);
        using var fSmall = new Font("Segoe UI", 9f);
        using var fBold = new Font("Segoe UI Semibold", 9.75f);
        using var fCtl = new Font("Segoe UI", 9.75f);
        const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Top;
        const TextFormatFlags Center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        int pad = S(28), w = ClientSize.Width - pad * 2;
        var phones = _connected();

        TextRenderer.DrawText(g, L.T("Recevoir les notifications sur Android", "Get notifications on Android"), fTitle,
            new Rectangle(pad, S(22), w, S(32)), Theme.Text, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, L.T("Le téléphone doit être sur le même Wi-Fi que ce PC.", "The phone must be on the same Wi-Fi as this PC."),
            fSmall, new Rectangle(pad, S(56), w, S(20)), Theme.Sub, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        // Étapes : « ① Installer l'appli ——— ② Associer », l'étape en cours en couleur d'accent ; cliquables.
        int ty = S(92);
        _tab1 = StepTab(pad, "1", L.T("Installer l'appli", "Install the app"), Step == 0);
        string l2 = L.T("Associer", "Pair");
        int w2 = S(28) + TextRenderer.MeasureText(g, l2, fBold, Size.Empty, TextFormatFlags.NoPrefix).Width + S(6);
        _tab2 = StepTab(ClientSize.Width - pad - w2, "2", l2, Step == 1);
        using (var pen = new Pen(Theme.Border, 1))
            g.DrawLine(pen, _tab1.Right + S(16), ty + S(14), _tab2.X - S(16), ty + S(14));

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

        // Le QR code de l'étape, sur une carte blanche à gauche (lisible aussi en thème sombre), le texte à droite.
        var qr = Step == 0 ? _apk : _pair;
        int size = S(188);
        var card = new Rectangle(pad, S(144), size, size);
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
            ? L.T("Scannez ce code avec l'appareil photo du téléphone, téléchargez l'APK et ouvrez-la (autorisez l'installation si Android le demande). L'appli est déjà installée ? Passez à l'étape 2.",
                  "Scan this code with the phone's camera, download the APK and open it (allow the install if Android asks). Already installed? Go to step 2.")
            : L.T("Scannez ce code avec l'appareil photo du téléphone : l'appli s'ouvre et s'associe toute seule. Il contient la clé de chiffrement : ne le montrez à personne d'autre.",
                  "Scan this code with the phone's camera: the app opens and pairs by itself. It holds the encryption key: don't show it to anyone else.");
        string note = Step == 0
            ? L.T("Télécharge BgWatch-Android.apk", "Downloads BgWatch-Android.apk")
            : L.T("Pas de lecteur de QR code ? Copiez le lien, puis touchez « Coller » dans l'appli.", "No QR reader? Copy the link, then tap \"Paste\" in the app.");
        int tx = card.Right + S(24), tw = ClientSize.Width - pad - tx;
        int bh = TextRenderer.MeasureText(g, body, fText, new Size(tw, int.MaxValue), Wrap).Height;
        TextRenderer.DrawText(g, body, fText, new Rectangle(tx, card.Y + S(2), tw, bh), Theme.Text, Wrap);
        TextRenderer.DrawText(g, note, fSmall, new Rectangle(tx, card.Y + S(2) + bh + S(12), tw, S(60)), Theme.Dim, Wrap);

        // État, en bas à gauche ; boutons en bas à droite.
        int by = ClientSize.Height - S(28) - S(36);
        string status; Color color;
        if (_error() is string err) { status = err; color = Theme.Err; }
        else if (phones.Count > 0) { status = "✓ " + L.T("Connecté : ", "Connected: ") + string.Join(", ", phones); color = Theme.Ok; }
        else { status = Step == 0 ? "" : L.T("En attente du téléphone…", "Waiting for the phone…"); color = Theme.Sub; }

        string next = Step == 0 ? L.T("J'ai l'appli", "I have the app") : L.T("Terminé", "Done");
        bool primary = Step == 0 || phones.Count > 0;
        int nw = TextRenderer.MeasureText(g, next, fBold).Width + S(40);
        _next = new Rectangle(ClientSize.Width - pad - nw, by, nw, S(36));
        Button(_next, next, primary, _hover == 0);
        _copy = _skip = _back = Rectangle.Empty;
        int left = _next.X;
        if (Step == 1)
        {
            string copy = _copied ? L.T("Lien copié ✓", "Link copied ✓") : L.T("Copier le lien", "Copy link");
            int cw = TextRenderer.MeasureText(g, copy, fBold).Width + S(32);
            _copy = new Rectangle(_next.X - S(8) - cw, by, cw, S(36));
            Button(_copy, copy, false, _hover == 4);
            string back = L.T("Retour", "Back");
            int bw = TextRenderer.MeasureText(g, back, fBold).Width + S(32);
            _back = new Rectangle(_copy.X - S(8) - bw, by, bw, S(36));
            Button(_back, back, false, _hover == 1);
            left = _back.X;
        }
        else
        {
            string skip = L.T("Déjà installée, passer à l'étape 2", "Already installed, go to step 2");
            int sw = TextRenderer.MeasureText(g, skip, fBold).Width + S(32);
            _skip = new Rectangle(_next.X - S(8) - sw, by, sw, S(36));
            Button(_skip, skip, false, _hover == 5);
            left = _skip.X;
        }
        TextRenderer.DrawText(g, status, fCtl, new Rectangle(pad, by, left - pad - S(8), S(36)), color,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        void Button(Rectangle r, string text, bool accent, bool hover)
        {
            using var path = Theme.RoundRect(r, S(8));
            using var fill = new SolidBrush(accent ? (hover ? ControlPaint.Light(Theme.Accent, 0.15f) : Theme.Accent) : hover ? Theme.Mix(Theme.CardHover, Theme.Text, 0.06) : Theme.CardHover);
            g.FillPath(fill, path);
            if (!accent) { using var pen = new Pen(Theme.Border); g.DrawPath(pen, path); }
            TextRenderer.DrawText(g, text, fBold, r, accent ? Theme.OnAccent : Theme.Text, Center);
        }
    }
}
