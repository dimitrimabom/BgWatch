using System.Drawing.Drawing2D;

namespace BgWatch;

/// <summary>Écran affiché une seule fois, au premier lancement : où est l'icône, ce que lit BgWatch, deux choix.</summary>
internal sealed class WelcomeForm : Form
{
    public bool TrackClaude { get; private set; } = true;
    public bool StartWithWindows { get; private set; } = true;

    /// <summary>Choix au moment de la fermeture (bouton, Entrée ou croix).</summary>
    public static (bool TrackClaude, bool StartWithWindows) LastChoices { get; private set; } = (true, true);

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        LastChoices = (TrackClaude, StartWithWindows);
        base.OnFormClosed(e);
    }

    const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.TextBoxControl;
    const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis;

    readonly Font _fTitle = new("Segoe UI Semibold", 16f);
    readonly Font _fSection = new("Segoe UI Semibold", 10.5f);
    readonly Font _fText = new("Segoe UI", 9.75f);
    readonly Font _fSmall = new("Segoe UI", 8.5f);
    readonly Font _fButton = new("Segoe UI Semibold", 10f);

    readonly string _title = L.T("Bienvenue dans BgWatch", "Welcome to BgWatch");
    readonly string _intro = L.T(
        "BgWatch vous montre ce qui tourne dans vos terminaux et dans Claude : la commande, depuis combien de temps, et l'avancement quand c'est possible.",
        "BgWatch shows you what is running in your terminals and in Claude: the command, how long it has been running, and its progress when available.");
    readonly string _whereTitle = L.T("Où le trouver", "Where to find it");
    readonly string _where = L.T(
        "BgWatch n'a pas de fenêtre : il vit près de l'horloge. Si vous ne voyez pas son icône, cliquez sur la flèche ^, puis faites-la glisser sur la barre des tâches pour la garder visible.",
        "BgWatch has no window: it lives next to the clock. If you can't see its icon, click the ^ arrow, then drag the icon onto the taskbar to keep it visible.");
    readonly string _readsTitle = L.T("Ce que BgWatch lit", "What BgWatch reads");
    readonly string _reads = L.T(
        "Pour trouver les pourcentages, BgWatch lit le texte affiché dans vos consoles (PowerShell, cmd, bash) et la sortie des commandes lancées par Claude. Tout reste sur ce PC : rien n'est envoyé sur Internet. La durée et l'historique des commandes restent enregistrés sur ce PC ; les mots de passe et jetons reconnus sont masqués.",
        "To find progress percentages, BgWatch reads the text shown in your consoles (PowerShell, cmd, bash) and the output of commands run by Claude. Everything stays on this PC: nothing is sent over the internet. Command durations and history are saved on this PC; recognised passwords and tokens are masked.");
    readonly string _agentsTitle = L.T("Brancher votre agent IA (Claude Code, Codex, Gemini…)", "Connect your AI agent (Claude Code, Codex, Gemini…)");
    readonly string _agents = L.T(
        "1. Cliquez sur « Copier le prompt ».\n2. Collez-le dans une nouvelle conversation de votre agent : il installe tout seul le serveur MCP BgWatch et la consigne qui lui dit d'annoncer ses longs travaux.\n3. Quittez puis rouvrez l'agent (ou ouvrez une nouvelle conversation) pour qu'il prenne ça en compte.\nLe prompt est en français parce que Windows est en français. Vous pourrez le recopier plus tard : Réglages → Agents.",
        "1. Click “Copy the prompt”.\n2. Paste it into a new conversation with your agent: it sets up the BgWatch MCP server and the instruction that tells it to announce its long jobs, all by itself.\n3. Quit and reopen the agent (or start a new conversation) so it takes effect.\nThe prompt is in English because Windows is in English. You can copy it again later: Settings → Agents.");
    readonly string _copyBtn = L.T("Copier le prompt", "Copy the prompt");
    readonly string _copiedBtn = L.T("Copié ✓", "Copied ✓");
    bool _copied;
    readonly string _choicesTitle = L.T("Vos choix", "Your choices");
    readonly string _optClaude = L.T("Suivre les commandes lancées par Claude", "Track commands run by Claude");
    readonly string _optStartup = L.T("Lancer BgWatch au démarrage de Windows", "Start BgWatch with Windows");
    readonly string _later = L.T("Modifiable à tout moment : clic droit sur l'icône.", "You can change this anytime: right-click the icon.");
    readonly string _button = L.T("Commencer", "Get started");

    Rectangle _rTitle, _rIntro, _rWhereTitle, _rIllus, _rWhere, _rReadsTitle, _rReads, _rAgentsTitle, _rAgents, _rCopy, _rChoicesTitle, _rOptClaude, _rOptStartup, _rLater, _rButton;
    int _hover; // 0 rien, 1 Claude, 2 démarrage, 3 bouton, 4 copier le prompt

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
        int w = S(540), pad = S(32), cw = w - 2 * pad, y = S(28);
        _rTitle = new Rectangle(pad + S(44), y, cw - S(44), S(36)); y += S(48);
        _rIntro = new Rectangle(pad, y, cw, Measure(_intro, _fText, cw)); y = _rIntro.Bottom + S(22);

        _rWhereTitle = new Rectangle(pad, y, cw, S(22)); y += S(28);
        _rIllus = new Rectangle(pad, y, cw, S(64)); y = _rIllus.Bottom + S(10);
        _rWhere = new Rectangle(pad, y, cw, Measure(_where, _fText, cw)); y = _rWhere.Bottom + S(20);

        _rReadsTitle = new Rectangle(pad, y, cw, S(22)); y += S(28);
        _rReads = new Rectangle(pad, y, cw, Measure(_reads, _fText, cw)); y = _rReads.Bottom + S(20);

        _rAgentsTitle = new Rectangle(pad, y, cw, S(22)); y += S(28);
        _rAgents = new Rectangle(pad, y, cw, Measure(_agents, _fText, cw)); y = _rAgents.Bottom + S(10);
        _rCopy = new Rectangle(pad, y, S(190), S(36)); y += S(36) + S(20);

        _rChoicesTitle = new Rectangle(pad, y, cw, S(22)); y += S(28);
        _rOptClaude = new Rectangle(pad, y, cw, S(40)); y += S(46);
        _rOptStartup = new Rectangle(pad, y, cw, S(40)); y += S(46);
        _rLater = new Rectangle(pad, y, cw, S(20)); y += S(34);

        _rButton = new Rectangle(w - pad - S(150), y, S(150), S(38)); y += S(38) + S(26);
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

        // Logo + titre
        using (var logo = AppIcon.RenderMark(S(32)))
            g.DrawImage(logo, _rTitle.X - S(44), _rTitle.Y + (_rTitle.Height - S(32)) / 2);
        TextRenderer.DrawText(g, _title, _fTitle, _rTitle, Theme.Text, One);
        TextRenderer.DrawText(g, _intro, _fText, _rIntro, Theme.Sub, Wrap);

        TextRenderer.DrawText(g, _whereTitle, _fSection, _rWhereTitle, Theme.Text, One);
        DrawTrayIllustration(g, _rIllus);
        TextRenderer.DrawText(g, _where, _fText, _rWhere, Theme.Sub, Wrap);

        TextRenderer.DrawText(g, _readsTitle, _fSection, _rReadsTitle, Theme.Text, One);
        TextRenderer.DrawText(g, _reads, _fText, _rReads, Theme.Sub, Wrap);

        TextRenderer.DrawText(g, _agentsTitle, _fSection, _rAgentsTitle, Theme.Text, One);
        TextRenderer.DrawText(g, _agents, _fText, _rAgents, Theme.Sub, Wrap);
        using (var cp = Theme.RoundRect(_rCopy, S(6)))
        using (var cb = new SolidBrush(_hover == 4 ? Theme.CardHover : Theme.Card)) g.FillPath(cb, cp);
        using (var cp = Theme.RoundRect(_rCopy, S(6)))
        using (var pen = new Pen(Theme.Accent, S(1))) g.DrawPath(pen, cp);
        TextRenderer.DrawText(g, _copied ? _copiedBtn : _copyBtn, _fButton, _rCopy, Theme.Text,
            TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

        TextRenderer.DrawText(g, _choicesTitle, _fSection, _rChoicesTitle, Theme.Text, One);
        DrawOption(g, _rOptClaude, _optClaude, TrackClaude, _hover == 1);
        DrawOption(g, _rOptStartup, _optStartup, StartWithWindows, _hover == 2);
        TextRenderer.DrawText(g, _later, _fSmall, _rLater, Theme.Dim, One);

        using (var bp = Theme.RoundRect(_rButton, S(6)))
        using (var bb = new SolidBrush(_hover == 3 ? ControlPaint.Light(Theme.Accent, 0.25f) : Theme.Accent))
            g.FillPath(bb, bp);
        TextRenderer.DrawText(g, _button, _fButton, _rButton, Theme.OnAccent,
            TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    /// <summary>Petite barre des tâches dessinée : flèche ^, icône BgWatch entourée, horloge.</summary>
    void DrawTrayIllustration(Graphics g, Rectangle r)
    {
        using (var p = Theme.RoundRect(r, S(8)))
        using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, p);

        // Barre des tâches, alignée à droite
        int barH = S(40);
        var bar = new Rectangle(r.Right - S(250), r.Y + (r.Height - barH) / 2, S(234), barH);
        using (var p = Theme.RoundRect(bar, S(6)))
        using (var b = new SolidBrush(Theme.Row)) g.FillPath(b, p);

        int cy = bar.Y + bar.Height / 2;
        // Flèche ^
        using (var pen = new Pen(Theme.Sub, S(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            int ax = bar.X + S(22);
            g.DrawLines(pen, new[] { new Point(ax - S(5), cy + S(3)), new Point(ax, cy - S(3)), new Point(ax + S(5), cy + S(3)) });
        }
        // Icône BgWatch + cercle de mise en évidence
        int ix = bar.X + S(58), isz = S(22);
        using (var ring = new Pen(Theme.Warn, S(2))) g.DrawEllipse(ring, ix - S(7), cy - isz / 2 - S(7), isz + S(14), isz + S(14));
        using (var bmp = IconRenderer.Render(1, 65, 0, false))
            g.DrawImage(bmp, new Rectangle(ix, cy - isz / 2, isz, isz));
        // Autres icônes factices
        using (var dim = new SolidBrush(Theme.Track))
        {
            g.FillEllipse(dim, bar.X + S(100), cy - S(6), S(12), S(12));
            g.FillRectangle(dim, bar.X + S(124), cy - S(6), S(14), S(12));
        }
        // Horloge
        TextRenderer.DrawText(g, "10:42", _fSmall, new Rectangle(bar.Right - S(70), bar.Y, S(60), bar.Height), Theme.Text,
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);

        // Légende à gauche
        var cap = new Rectangle(r.X + S(16), r.Y, bar.X - r.X - S(28), r.Height);
        TextRenderer.DrawText(g, L.T("Votre icône BgWatch →", "Your BgWatch icon →"), _fText, cap, Theme.Warn,
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    void DrawOption(Graphics g, Rectangle r, string text, bool on, bool hover)
    {
        using (var p = Theme.RoundRect(r, S(8)))
        using (var b = new SolidBrush(hover ? Theme.CardHover : Theme.Card)) g.FillPath(b, p);

        int tw = S(42), th = S(22);
        var track = new Rectangle(r.Right - S(14) - tw, r.Y + (r.Height - th) / 2, tw, th);
        TextRenderer.DrawText(g, text, _fText, new Rectangle(r.X + S(14), r.Y, track.X - r.X - S(24), r.Height), Theme.Text, One);

        using (var tp = Theme.RoundRect(track, th / 2f))
        {
            if (on) { using var tb = new SolidBrush(Theme.Accent); g.FillPath(tb, tp); }
            else { using var pen = new Pen(Theme.Sub, S(1)); g.DrawPath(pen, tp); }
        }
        int k = th - S(8);
        int kx = on ? track.Right - S(4) - k : track.X + S(4);
        using var kb = new SolidBrush(on ? Theme.OnAccent : Theme.Sub);
        g.FillEllipse(kb, kx, track.Y + S(4), k, k);
    }

    int HitTest(Point p) =>
        _rOptClaude.Contains(p) ? 1 : _rOptStartup.Contains(p) ? 2 : _rButton.Contains(p) ? 3 : _rCopy.Contains(p) ? 4 : 0;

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
        switch (HitTest(e.Location))
        {
            case 1: TrackClaude = !TrackClaude; Invalidate(); break;
            case 2: StartWithWindows = !StartWithWindows; Invalidate(); break;
            case 3: DialogResult = DialogResult.OK; Close(); break;
            case 4:
                try { Clipboard.SetText(TrayApp.InstallPrompt()); _copied = true; } catch (Exception ex) { Log.Error(ex); }
                Invalidate();
                break;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Enter or Keys.Escape) { DialogResult = DialogResult.OK; Close(); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _fTitle.Dispose(); _fSection.Dispose(); _fText.Dispose(); _fSmall.Dispose(); _fButton.Dispose(); }
        base.Dispose(disposing);
    }
}
