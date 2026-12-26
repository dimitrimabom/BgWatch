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
        new PairForm(PairLink(), () => _phoneLink?.Connected ?? [], () => _phoneLink?.Error).Show();
    }
}

/// <summary>
/// Fenêtre d'association : un seul QR code. Le lien https mène à la page de jumelage ; l'appareil photo du téléphone ouvre
/// l'appli si elle est installée (elle s'associe toute seule), sinon la page propose de la télécharger. Le code contient
/// l'adresse du PC et la clé : il ne doit être montré qu'à soi. Affiche le téléphone dès qu'il se connecte.
/// </summary>
internal sealed class PairForm : Form
{
    public static PairForm? Open { get; private set; }

    readonly bool[,] _qr;
    readonly Func<IReadOnlyList<string>> _connected;
    readonly Func<string?> _error;
    readonly string _pairLink;
    bool _copied;
    Rectangle _done, _copy;
    int _hover = -1;

    public PairForm(string pairLink, Func<IReadOnlyList<string>> connected, Func<string?> error)
    {
        _qr = Matrix(pairLink);
        _pairLink = pairLink;
        _connected = connected;
        _error = error;
        Text = L.T("Téléphone", "Phone");
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        ClientSize = new Size(S(440), S(612));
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

    int HitTest(Point p) => _done.Contains(p) ? 0 : _copy.Contains(p) ? 1 : -1;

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
            case 0: Close(); return;
            case 1:
                // Pour un téléphone dont le lecteur de QR code ne marche pas : le lien se colle dans l'appli (« Coller »).
                try { Clipboard.SetText(_pairLink); _copied = true; } catch (System.Runtime.InteropServices.ExternalException) { }
                break;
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
        using var fBold = new Font("Segoe UI Semibold", 10.5f);
        using var fCtl = new Font("Segoe UI", 9.75f);
        const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Top | TextFormatFlags.HorizontalCenter;
        const TextFormatFlags Center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        int pad = S(24), w = ClientSize.Width - pad * 2;
        var phones = _connected();

        TextRenderer.DrawText(g, L.T("Téléphone", "Phone"), fTitle,
            new Rectangle(pad, S(20), w, S(32)), Theme.Text, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, L.T("Voir BgWatch sur ton téléphone", "See BgWatch on your phone"),
            fSmall, new Rectangle(pad, S(54), w, S(20)), Theme.Sub, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        // Carte : le QR code sur fond blanc (lisible aussi en thème sombre), puis la consigne, centrées.
        var card = new Rectangle(pad, S(88), w, S(344));
        using (var path = Theme.RoundRect(card, S(14)))
        {
            using var fill = new SolidBrush(Theme.Card);
            g.FillPath(fill, path);
            using var pen = new Pen(Theme.Border);
            g.DrawPath(pen, path);
        }
        int size = S(216);
        var qrBox = new Rectangle(card.X + (card.Width - size) / 2, card.Y + S(22), size, size);
        using (var path = Theme.RoundRect(qrBox, S(10)))
        using (var white = new SolidBrush(Color.White))
            g.FillPath(white, path);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
        int n = _qr.GetLength(0);
        float cell = (float)(size - S(16)) / n;
        using (var black = new SolidBrush(Color.Black))
            for (int yy = 0; yy < n; yy++)
                for (int xx = 0; xx < n; xx++)
                    if (_qr[yy, xx]) g.FillRectangle(black, qrBox.X + S(8) + xx * cell, qrBox.Y + S(8) + yy * cell, cell + 0.5f, cell + 0.5f);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        int ty = qrBox.Bottom + S(18), tw = card.Width - S(40), tx = card.X + S(20);
        string head = L.T("Scanne avec l'appareil photo de ton téléphone", "Scan with your phone's camera");
        int hh = TextRenderer.MeasureText(g, head, fBold, new Size(tw, int.MaxValue), Wrap).Height;
        TextRenderer.DrawText(g, head, fBold, new Rectangle(tx, ty, tw, hh), Theme.Text, Wrap);
        string body = L.T("Si tu as déjà l'application, elle s'ouvre et se jumelle toute seule. Sinon, le même code te mène au téléchargement.",
                          "If you already have the app, it opens and pairs by itself. Otherwise the same code takes you to the download.");
        int bh = TextRenderer.MeasureText(g, body, fText, new Size(tw, int.MaxValue), Wrap).Height;
        TextRenderer.DrawText(g, body, fText, new Rectangle(tx, ty + hh + S(8), tw, bh), Theme.Sub, Wrap);

        // État : un point et une phrase.
        string status; Color color;
        if (_error() is string err) { status = err; color = Theme.Err; }
        else if (phones.Count > 0) { status = L.T("Connecté : ", "Connected: ") + string.Join(", ", phones); color = Theme.Ok; }
        else { status = L.T("En attente du téléphone", "Waiting for the phone"); color = Theme.Accent; }
        int sy = card.Bottom + S(16);
        using (var b = new SolidBrush(color)) g.FillEllipse(b, pad, sy + S(6), S(8), S(8));
        TextRenderer.DrawText(g, status, fCtl, new Rectangle(pad + S(18), sy, w - S(18), S(20)), phones.Count > 0 || _error() != null ? color : Theme.Sub,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);

        // Pied : ce que ça n'utilise pas, sous un trait.
        int by = ClientSize.Height - pad - S(36);
        int fy = sy + S(36);
        using (var pen = new Pen(Theme.Border, 1)) g.DrawLine(pen, pad, fy, pad + w, fy);
        string foot = L.T("Tout passe par ton Wi-Fi, rien par un serveur. Ce code contient la clé : ne le montre à personne d'autre. Tu peux aussi ouvrir l'application et appuyer sur Jumeler.",
                          "Everything goes through your Wi-Fi, nothing through a server. This code holds the key: don't show it to anyone else. You can also open the app and tap Pair.");
        TextRenderer.DrawText(g, foot, fSmall, new Rectangle(pad, fy + S(12), w, by - fy - S(20)), Theme.Sub,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Top);

        string done = L.T("Terminé", "Done");
        int dw = TextRenderer.MeasureText(g, done, fBold).Width + S(40);
        _done = new Rectangle(ClientSize.Width - pad - dw, by, dw, S(36));
        Button(_done, done, phones.Count > 0, _hover == 0);
        string copy = _copied ? L.T("Lien copié ✓", "Link copied ✓") : L.T("Copier le lien", "Copy link");
        int cw = TextRenderer.MeasureText(g, copy, fBold).Width + S(32);
        _copy = new Rectangle(_done.X - S(8) - cw, by, cw, S(36));
        Button(_copy, copy, false, _hover == 1);

        void Button(Rectangle r, string text, bool accent, bool hover)
        {
            using var path = Theme.RoundRect(r, S(8));
            using var fill = new SolidBrush(accent ? (hover ? ControlPaint.Light(Theme.Accent, 0.15f) : Theme.Accent) : hover ? Theme.Mix(Theme.Text, Theme.CardHover, 0.06) : Theme.CardHover);
            g.FillPath(fill, path);
            if (!accent) { using var pen = new Pen(Theme.Border); g.DrawPath(pen, path); }
            TextRenderer.DrawText(g, text, fBold, r, accent ? Theme.OnAccent : Theme.Text, Center);
        }
    }
}
