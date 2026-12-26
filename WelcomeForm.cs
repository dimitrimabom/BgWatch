using System.Drawing.Drawing2D;

namespace BgWatch;

/// <summary>Écran affiché une seule fois, au premier lancement : une phrase, trois lignes, deux boutons.</summary>
internal sealed class WelcomeForm : Form
{
    /// <summary>Valeurs gardées par défaut : elles se changent ensuite dans les réglages.</summary>
    public static (bool TrackClaude, bool StartWithWindows) LastChoices { get; } = (true, true);

    /// <summary>« Voir un exemple » : le panneau s'ouvre avec une fausse tâche.</summary>
    public bool ShowExample { get; private set; }

    const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.TextBoxControl;
    const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis;
    const TextFormatFlags Mid = TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;

    readonly Font _fTitle = new("Segoe UI Semibold", 11f);
    readonly Font _fHead = new("Segoe UI Semibold", 19f);
    readonly Font _fSection = new("Segoe UI Semibold", 11f);
    readonly Font _fText = new("Segoe UI", 10f);
    readonly Font _fSmall = new("Segoe UI", 9.5f);
    readonly Font _fButton = new("Segoe UI Semibold", 11f);

    readonly string _title = L.T("Bienvenue dans BgWatch", "Welcome to BgWatch");
    readonly string _head = L.T("BgWatch te dit ce qui tourne sur ton PC, et te prévient quand c'est fini.",
        "BgWatch tells you what is running on your PC, and lets you know when it's done.");
    readonly (string Title, string Text)[] _rows =
    [
        (L.T("Il surveille", "It watches"), L.T("Les commandes longues, les installations, les serveurs et le travail de tes agents IA.",
            "Long commands, installs, servers and the work of your AI agents.")),
        (L.T("Il te montre", "It shows you"), L.T("Chaque tâche en cours, depuis combien de temps elle tourne, et où elle en est.",
            "Every running task, how long it has been running, and how far along it is.")),
        (L.T("Il te prévient", "It tells you"), L.T("Une notification quand une tâche se termine ou échoue. Tu peux fermer le terminal et passer à autre chose.",
            "A notification when a task finishes or fails. You can close the terminal and move on.")),
    ];
    readonly string _note = L.T("Le téléphone, le thème et les réglages sont en haut du panneau.",
        "The phone, the theme and the settings are at the top of the panel.");
    readonly string _start = L.T("Commencer", "Get started");
    readonly string _example = L.T("Voir un exemple", "See an example");

    Rectangle _rLogo, _rTitle, _rHead, _rNote, _rStart, _rExample;
    readonly Rectangle[] _rIcon = new Rectangle[3], _rRowTitle = new Rectangle[3], _rRowText = new Rectangle[3], _rCard = new Rectangle[3];
    int _hover; // 0 rien, 1 Commencer, 2 Voir un exemple

    public WelcomeForm()
    {
        Text = "BgWatch";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        TopMost = true;
        BackColor = Theme.Bg;
        KeyPreview = true;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        Icon = AppIcon.Get();
        ComputeLayout();
    }

    int S(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    int Measure(string text, Font f, int width) =>
        TextRenderer.MeasureText(text, f, new Size(width, int.MaxValue), Wrap).Height;

    void ComputeLayout()
    {
        int w = S(520), pad = S(36), cw = w - 2 * pad, y = S(32);
        _rLogo = new Rectangle(pad, y, S(36), S(36));
        _rTitle = new Rectangle(pad + S(48), y, cw - S(48), S(36)); y += S(56);
        _rHead = new Rectangle(pad, y, cw, Measure(_head, _fHead, cw)); y = _rHead.Bottom + S(24);

        for (int i = 0; i < 3; i++)
        {
            int tx = pad + S(16) + S(40) + S(14), tw = cw - (tx - pad) - S(16);
            int th = Measure(_rows[i].Text, _fText, tw);
            int h = Math.Max(S(40), S(24) + th) + S(24);
            _rCard[i] = new Rectangle(pad, y, cw, h);
            _rIcon[i] = new Rectangle(pad + S(16), y + S(16), S(40), S(40));
            _rRowTitle[i] = new Rectangle(tx, y + S(12), tw, S(24));
            _rRowText[i] = new Rectangle(tx, y + S(38), tw, th);
            y += h + S(10);
        }
        y += S(8);
        _rNote = new Rectangle(pad, y, cw, Measure(_note, _fSmall, cw)); y = _rNote.Bottom + S(24);

        int bh = S(44), bw = (cw - S(12)) / 2;
        _rStart = new Rectangle(pad, y, bw, bh);
        _rExample = new Rectangle(pad + bw + S(12), y, bw, bh); y += bh + S(32);
        ClientSize = new Size(w, y);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = Theme.IsLight ? 0 : 1;
        Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)); // barre de titre sombre
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ComputeLayout();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Bg);

        using (var logo = AppIcon.RenderMark(_rLogo.Width)) g.DrawImage(logo, _rLogo);
        TextRenderer.DrawText(g, _title, _fTitle, _rTitle, Theme.Sub, One);
        TextRenderer.DrawText(g, _head, _fHead, _rHead, Theme.Text, Wrap);

        for (int i = 0; i < 3; i++)
        {
            using (var p = Theme.RoundRect(_rCard[i], S(12)))
            {
                using var b = new SolidBrush(Theme.Card); g.FillPath(b, p);
                using var pen = new Pen(Theme.Border, 1); g.DrawPath(pen, p);
            }
            using (var p = Theme.RoundRect(_rIcon[i], S(10))) using (var b = new SolidBrush(Color.FromArgb(40, Theme.Accent))) g.FillPath(b, p);
            DrawRowIcon(g, i, _rIcon[i]);
            TextRenderer.DrawText(g, _rows[i].Title, _fSection, _rRowTitle[i], Theme.Text, One);
            TextRenderer.DrawText(g, _rows[i].Text, _fText, _rRowText[i], Theme.Sub, Wrap);
        }
        TextRenderer.DrawText(g, _note, _fSmall, _rNote, Theme.Dim, Wrap);

        using (var bp = Theme.RoundRect(_rStart, S(10)))
        using (var bb = new SolidBrush(_hover == 1 ? ControlPaint.Light(Theme.Accent, 0.25f) : Theme.Accent))
            g.FillPath(bb, bp);
        TextRenderer.DrawText(g, _start, _fButton, _rStart, Theme.OnAccent, Mid);

        using (var ep = Theme.RoundRect(_rExample, S(10)))
        {
            if (_hover == 2) { using var eb = new SolidBrush(Theme.CardHover); g.FillPath(eb, ep); }
            using var pen = new Pen(Theme.Border, S(1)); g.DrawPath(pen, ep);
        }
        TextRenderer.DrawText(g, _example, _fButton, _rExample, Theme.Text, Mid);
    }

    /// <summary>Oeil (surveille), liste (montre), cloche (prévient).</summary>
    void DrawRowIcon(Graphics g, int i, Rectangle r)
    {
        float k = DeviceDpi / 96f, cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
        using var pen = new Pen(Theme.Accent, 1.8f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(Theme.Accent);
        switch (i)
        {
            case 0:
                {
                    using var eye = new GraphicsPath();
                    eye.AddBezier(cx - 10 * k, cy, cx - 5 * k, cy - 8 * k, cx + 5 * k, cy - 8 * k, cx + 10 * k, cy);
                    eye.AddBezier(cx + 10 * k, cy, cx + 5 * k, cy + 8 * k, cx - 5 * k, cy + 8 * k, cx - 10 * k, cy);
                    g.DrawPath(pen, eye);
                    g.FillEllipse(fill, cx - 3 * k, cy - 3 * k, 6 * k, 6 * k);
                    break;
                }
            case 1:
                for (int n = 0; n < 3; n++)
                {
                    float y = cy + (n - 1) * 6.5f * k;
                    g.FillEllipse(fill, cx - 9 * k, y - 1.6f * k, 3.2f * k, 3.2f * k);
                    g.DrawLine(pen, cx - 3 * k, y, cx + 9 * k, y);
                }
                break;
            default:
                {
                    using var bell = new GraphicsPath();
                    bell.AddArc(cx - 6.5f * k, cy - 9 * k, 13 * k, 13 * k, 180, 180);
                    bell.AddLine(cx + 6.5f * k, cy - 2.5f * k, cx + 8.5f * k, cy + 4.5f * k);
                    bell.AddLine(cx + 8.5f * k, cy + 4.5f * k, cx - 8.5f * k, cy + 4.5f * k);
                    bell.AddLine(cx - 8.5f * k, cy + 4.5f * k, cx - 6.5f * k, cy - 2.5f * k);
                    g.DrawPath(pen, bell);
                    g.DrawArc(pen, cx - 2.5f * k, cy + 4.5f * k, 5 * k, 5 * k, 0, 180);
                    break;
                }
        }
    }

    int HitTest(Point p) => _rStart.Contains(p) ? 1 : _rExample.Contains(p) ? 2 : 0;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = HitTest(e.Location);
        Cursor = h != 0 ? Cursors.Hand : Cursors.Default;
        if (h != _hover) { _hover = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != 0) { _hover = 0; Invalidate(); }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        int h = HitTest(e.Location);
        if (h == 0) return;
        ShowExample = h == 2;
        DialogResult = DialogResult.OK;
        Close();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Enter or Keys.Escape) { DialogResult = DialogResult.OK; Close(); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _fTitle.Dispose(); _fHead.Dispose(); _fSection.Dispose(); _fText.Dispose(); _fSmall.Dispose(); _fButton.Dispose(); }
        base.Dispose(disposing);
    }
}
