using System.Text.RegularExpressions;

namespace BgWatch;

/// <summary>
/// Fenêtre « Mise à jour disponible » : la version, ce qu'elle change (les notes de la Release), et le choix
/// entre installer maintenant ou plus tard. Le texte vient de la Release GitHub, jamais d'ailleurs.
/// </summary>
internal sealed class UpdateDialog : Form
{
    bool _auto;
    readonly TextBox _box;
    readonly string _title, _sub;
    Rectangle _toggle, _later, _now;
    int _hover = -1;
    UpdateStatus? _status;
    bool _busy;

    /// <summary>L'utilisateur a demandé « Mettre à jour maintenant » : l'installation se suit dans cette fenêtre.</summary>
    public event Action? InstallRequested;

    /// <summary>État de l'installation (téléchargement, vérification, erreur), affiché à la place des boutons.</summary>
    public void SetProgress(UpdateStatus? st)
    {
        _status = st;
        _busy = st?.Kind == UpdateKind.Busy;
        _wave.Enabled = _busy && st?.Percent == null;
        Invalidate();
    }

    /// <summary>Fait glisser la barre quand on ne connaît pas l'avancement (installation) : la fenêtre reste vivante jusqu'au redémarrage.</summary>
    readonly System.Windows.Forms.Timer _wave = new() { Interval = 40 };

    void StartInstall()
    {
        if (_busy) return;
        _busy = true;
        _status = new(L.T("Préparation…", "Getting ready…"), null, UpdateKind.Busy);
        _wave.Enabled = true;
        Invalidate();
        InstallRequested?.Invoke();
    }

    /// <summary>Le réglage « installer sans me demander » tel que coché dans la fenêtre.</summary>
    public bool AutoInstall => _auto;

    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);

    int S(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    public UpdateDialog(Version version, DateTime? published, string current, string notes, bool autoInstall)
    {
        _wave.Tick += (_, _) => Invalidate();
        Text = L.T("Mise à jour de BgWatch", "BgWatch update");
        Icon = AppIcon.Get();
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        DoubleBuffered = true;
        ClientSize = new Size(S(560), S(440));
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        _auto = autoInstall;

        _title = L.T($"BgWatch {version.ToString(3)} est disponible", $"BgWatch {version.ToString(3)} is available");
        _sub = (published is DateTime d ? L.T($"Publiée le {d.ToLocalTime():yyyy-MM-dd}. ", $"Released {d.ToLocalTime():yyyy-MM-dd}. ") : "")
            + L.T($"Vous avez la version {current}.", $"You have version {current}.");
        _box = new TextBox
        {
            Left = S(28 + 16), Top = S(96 + 40), Width = S(504 - 32), Height = S(210 - 52), Multiline = true, ReadOnly = true,
            ScrollBars = notes.Count(c => c == '\n') > 7 || notes.Length > 600 ? ScrollBars.Vertical : ScrollBars.None, BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text,
            TabStop = false, Font = new Font("Segoe UI", 10f),
            Text = notes.Length > 0 ? notes : L.T("Aucune note pour cette version.", "No notes for this version."),
        };
        Controls.Add(_box);
        _box.HandleCreated += (_, _) => { if (!Theme.IsLight) SetWindowTheme(_box.Handle, "DarkMode_Explorer", null); };
        _box.Select(0, 0);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = Theme.IsLight ? 0 : 1;
        Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // Fenêtre non bloquante : on ferme nous-mêmes, en gardant la réponse pour l'appelant.
        if (e.KeyCode == Keys.Enter) StartInstall();
        else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.No; Close(); }
    }

    int HitTest(Point p) => _busy ? -1 : _now.Contains(p) ? 0 : _later.Contains(p) ? 1 : _toggle.Contains(p) ? 2 : -1;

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
            case 0: StartInstall(); break;
            case 1: DialogResult = DialogResult.No; Close(); break;
            case 2: _auto = !_auto; Invalidate(); break;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var fTitle = new Font("Segoe UI Semibold", 15.5f);
        using var fSub = new Font("Segoe UI", 9.75f);
        using var fHead = new Font("Segoe UI Semibold", 9.5f);
        using var fBold = new Font("Segoe UI Semibold", 9.75f);
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        int pad = S(28), w = ClientSize.Width - pad * 2;
        TextRenderer.DrawText(g, _title, fTitle, new Rectangle(pad, S(22), w, S(32)), Theme.Text, One);
        TextRenderer.DrawText(g, _sub, fSub, new Rectangle(pad, S(56), w, S(22)), Theme.Sub, One);

        var card = new Rectangle(pad, S(96), w, S(210));
        using (var p = Theme.RoundRect(new RectangleF(card.X + 0.5f, card.Y + 0.5f, card.Width - 1, card.Height - 1), S(8)))
        using (var b = new SolidBrush(Theme.Card))
        using (var pen = new Pen(Theme.Border, 1)) { g.FillPath(b, p); g.DrawPath(pen, p); }
        TextRenderer.DrawText(g, L.T("Nouveautés", "What's new"), fHead, new Rectangle(card.X + S(16), card.Y + S(10), w - S(32), S(24)), Theme.Sub, One);

        int by = ClientSize.Height - S(24) - S(36);
        if (_busy || _status is { Kind: UpdateKind.Error })
        {
            // Installation en cours (ou échec) : l'état prend la place de l'interrupteur et des boutons.
            _toggle = _later = _now = Rectangle.Empty;
            var st = _status!;
            string head = st.Text + (st.Percent is double pc ? $"  {pc:0} %" : "");
            TextRenderer.DrawText(g, head, fBold, new Rectangle(pad, S(322), w, S(24)), st.Kind == UpdateKind.Error ? Theme.Err : Theme.Text, One);
            if (st.Detail != null) TextRenderer.DrawText(g, st.Detail, fSub, new Rectangle(pad, S(346), w, S(22)), Theme.Sub, One);
            var track = new Rectangle(pad, by + S(15), w, S(6));
            using (var tp = Theme.RoundRect(track, S(3))) using (var tb = new SolidBrush(Theme.Track)) g.FillPath(tb, tp);
            int fillW = st.Percent is double pp ? (int)(track.Width * Math.Clamp(pp, 0, 100) / 100)
                : track.Width / 4;
            int fx = st.Percent is null ? track.X + (int)((track.Width - fillW) * (0.5 + 0.5 * Math.Sin(Environment.TickCount / 300.0))) : track.X;
            if (st.Kind == UpdateKind.Busy && fillW > S(4))
            {
                using var bp = Theme.RoundRect(new Rectangle(fx, track.Y, fillW, track.Height), S(3));
                using var bb = new SolidBrush(Theme.Accent);
                g.FillPath(bb, bp);
            }
            if (st.Kind != UpdateKind.Error) return;
        }

        // Interrupteur « installer sans me demander ».
        _toggle = new Rectangle(pad, S(324), w, S(28));
        var sw = new Rectangle(pad, S(326), S(40), S(24));
        using (var p = Theme.RoundRect(sw, S(12)))
        using (var b = new SolidBrush(_auto ? Theme.Accent : Theme.Track)) g.FillPath(b, p);
        int k = S(16);
        using (var kb = new SolidBrush(_auto ? Theme.OnAccent : Theme.Sub)) g.FillEllipse(kb, _auto ? sw.Right - S(4) - k : sw.X + S(4), sw.Y + (sw.Height - k) / 2, k, k);
        TextRenderer.DrawText(g, L.T("Installer les prochaines mises à jour sans me demander", "Install future updates without asking"), fSub,
            new Rectangle(pad + S(52), S(324), w - S(52), S(28)), Theme.Sub, One);

        string now = L.T("Mettre à jour maintenant", "Update now"), later = L.T("Plus tard", "Later");
        int nw = TextRenderer.MeasureText(g, now, fBold).Width + S(40), lw = TextRenderer.MeasureText(g, later, fBold).Width + S(32);
        _now = new Rectangle(ClientSize.Width - pad - nw, by, nw, S(36));
        _later = new Rectangle(_now.X - S(8) - lw, by, lw, S(36));
        Btn(_later, later, false, _hover == 1);
        Btn(_now, now, true, _hover == 0);

        void Btn(Rectangle r, string text, bool accent, bool hover)
        {
            using var path = Theme.RoundRect(r, S(8));
            using var fill = new SolidBrush(accent ? (hover ? ControlPaint.Light(Theme.Accent, 0.15f) : Theme.Accent) : hover ? Theme.Mix(Theme.Text, Theme.CardHover, 0.06) : Theme.CardHover);
            g.FillPath(fill, path);
            if (!accent) { using var pen = new Pen(Theme.Border); g.DrawPath(pen, path); }
            TextRenderer.DrawText(g, text, fBold, r, accent ? Theme.OnAccent : Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>
    /// Les notes d'une Release GitHub en texte simple : sans marques Markdown, avec des puces lisibles, bornées en longueur.
    /// </summary>
    internal static string CleanNotes(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        var t = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        t = Regex.Replace(t, @"^\s{0,3}#{1,6}\s*", "", RegexOptions.Multiline);          // titres
        t = Regex.Replace(t, @"^\s*[-*+]\s+", "· ", RegexOptions.Multiline);               // puces
        t = Regex.Replace(t, @"\[([^\]]+)\]\([^)]*\)", "$1");                              // [texte](lien) → texte
        t = t.Replace("**", "").Replace("__", "").Replace("`", "");
        t = Regex.Replace(t, @"\n{3,}", "\n\n").Trim();
        if (t.Length > 4000) t = t[..4000].TrimEnd() + "…";
        return t.Replace("\n", "\r\n");
    }
}
