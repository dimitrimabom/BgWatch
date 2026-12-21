using System.Drawing.Drawing2D;

namespace BgWatch;

/// <summary>
/// Fenêtre de réglages, dessinée à la main comme le panneau : rubriques à gauche (façon Paramètres de Windows),
/// toutes les options à droite sur une seule page qui défile. La rubrique affichée en haut est mise en avant à
/// gauche ; un clic sur une rubrique y fait défiler. Chaque changement s'applique et s'enregistre aussitôt.
/// </summary>
internal sealed class SettingsForm : Form
{
    public abstract record Row(string Title, string? Desc)
    {
        /// <summary>Faux = option sans effet pour l'instant (dépend d'une autre) : grisée, sans réaction au clic.</summary>
        public Func<bool>? Enabled { get; init; }
        /// <summary>Faux = ligne masquée (ex. aucune règle à montrer) : elle ne prend aucune place.</summary>
        public Func<bool>? Visible { get; init; }
    }
    public sealed record Toggle(string Title, string? Desc, Func<bool> Get, Action<bool> Set) : Row(Title, Desc);
    public sealed record Choice(string Title, string? Desc, string[] Options, Func<int> Get, Action<int> Set) : Row(Title, Desc);
    /// <summary>Bouton d'action. <paramref name="Done"/> : ce qu'il affiche 2 secondes après le clic, pour prouver que ça a marché.</summary>
    public sealed record Button(string Title, string? Desc, string Label, Action Click, string? Done = null) : Row(Title, Desc);

    static string DoneText(Button b) => b.Done is { Length: > 0 } d ? d : L.T("Fait ✓", "Done ✓");

    /// <summary>Titres des boutons qui viennent d'être cliqués, avec l'heure de fin de leur confirmation.</summary>
    readonly Dictionary<string, DateTime> _flashed = new();
    System.Windows.Forms.Timer? _flashTimer;

    bool IsFlashing(Button b) => _flashed.TryGetValue(b.Title, out var until) && until > DateTime.Now;

    void Flash(Button b)
    {
        _flashed[b.Title] = DateTime.Now.AddMilliseconds(2000);
        Invalidate();
        _flashTimer ??= new System.Windows.Forms.Timer { Interval = 2100 };
        _flashTimer.Tick -= EndFlash;
        _flashTimer.Tick += EndFlash;
        _flashTimer.Stop(); _flashTimer.Start();
    }

    /// <summary>Diagnostic (--render-settings --sample-flash) : montre la confirmation de tous les boutons.</summary>
    internal void FlashAll() { foreach (var s in _sections) foreach (var r in s.Rows) if (r is Button b) Flash(b); }

    void EndFlash(object? s, EventArgs e) { _flashTimer?.Stop(); Invalidate(); }

    /// <summary>Ligne « Mises à jour » : la recherche, le téléchargement et le résultat s'affichent ici même.</summary>
    /// <summary>Valeur réglée par − / + (Maj+clic : pas plus grand). Step reçoit -1 ou +1 et l'état de Maj.</summary>
    public sealed record Stepper(string Title, string? Desc, Func<string> Value, Action<int, bool> Step) : Row(Title, Desc);
    /// <summary>Ligne d'information dont le texte change (ex. quota actuel) ; Accent : texte mis en avant à droite.</summary>
    public sealed record Info(string Title, Func<string> Live, Func<string?> Accent) : Row(Title, "");
    /// <summary>Sous-titre dans une rubrique (ex. un agent dans « Quota »), sans carte.</summary>
    public sealed record Heading(string Title) : Row(Title, null);
    /// <summary>Onglets en haut d'une page (ex. Claude | Antigravity) : les lignes dessous choisissent ce qu'elles montrent avec Visible.</summary>
    public sealed record Tabs(string[] Names, Func<int> Get, Action<int> Set) : Row("", null);
    /// <summary>Une page de réglages. Group : intitulé de regroupement dans la colonne de gauche ; Intro : une phrase sous le titre.</summary>
    public sealed record Section(string Name, string Icon, Row[] Rows, string? Group = null, string? Intro = null);

    readonly Section[] _sections;
    int _current;
    /// <summary>Défilement de la page d'options (pixels) et cible vers laquelle il glisse.</summary>
    int _scroll, _target;
    readonly System.Windows.Forms.Timer _glide = new() { Interval = 15 };
    readonly List<(Rectangle Rect, Action Click)> _hits = new();
    int _hoverHit = -1;
    Font? _fTitle, _fRow, _fDesc, _fNav, _fIcon;
    int _fontDpi;

    /// <summary>Dernière fenêtre ouverte (une seule à la fois).</summary>
    public static SettingsForm? Open { get; private set; }

    public SettingsForm(Section[] sections, int startSection = 0)
    {
        _sections = sections;
        _current = Math.Clamp(startSection, 0, sections.Length - 1);
        Text = L.T("Réglages de BgWatch", "BgWatch settings");
        Icon = AppIcon.Get();
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        KeyPreview = true;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        ApplyTheme();
        int screenH = Screen.FromPoint(Cursor.Position).WorkingArea.Height;
        ClientSize = new Size(S(720), Math.Min(S(600), screenH - S(80)));
        _glide.Tick += (_, _) =>
        {
            int d = _target - _scroll;
            _scroll += Math.Abs(d) <= 1 ? d : (int)Math.Round(d * 0.3);
            if (_scroll == _target) _glide.Stop();
            UpdateCurrent();
            Invalidate();
        };
        _scroll = _target = 0;
        Open = this;
    }

    // ── Page unique : position de chaque rubrique ──────────────────────────────────────────────────
    const int TopPad = 16, SectionHead = 50, SectionGap = 28;

    int SectionHeight(Section s) => S(SectionHead) + (s.Intro != null ? S(24) : 0) + s.Rows.Sum(RowHeight);

    /// <summary>Une seule rubrique est affichée à la fois (comme les Paramètres de Windows) : son haut est toujours 0.</summary>
    int SectionTop(int i) => 0;

    /// <summary>
    /// Hauteur de la page. Un vide en bas laisse la dernière rubrique remonter jusqu'en haut : chaque clic à gauche
    /// amène sa rubrique en haut, et l'onglet actif suit toujours ce qui est en haut.
    /// </summary>
    int ContentHeight => SectionHeight(_sections[_current]) + S(TopPad) * 2;

    int MaxScroll => Math.Max(0, ContentHeight - ClientSize.Height);

    /// <summary>Rubrique active : la dernière dont le titre est passé sous le haut de la page (avec un peu d'avance).</summary>
    void UpdateCurrent() { }

    void SelectSection(int i)
    {
        _current = Math.Clamp(i, 0, _sections.Length - 1);
        _scroll = _target = 0;
        _glide.Stop();
        Invalidate();
    }

    void ScrollTo(int y, bool smooth = true)
    {
        _target = Math.Clamp(y, 0, MaxScroll);
        if (!smooth) { _scroll = _target; UpdateCurrent(); Invalidate(); return; }
        _glide.Start();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollTo(_target - e.Delta * S(90) / 120);
    }

    int _phase;

    /// <summary>
    /// Mise à jour, hors des rubriques : un bloc fixe en bas de la colonne de gauche, visible quel que soit le
    /// défilement. État en cours, version en attente, et l'action (rechercher ou installer).
    /// </summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<UpdateStatus?>? UpdateState { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<string?>? UpdateAvailable { get; set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Action? UpdateClick { get; set; }

    public void ShowSection(int section)
    {
        SelectSection(section);
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    /// <summary>Appelé par le minuteur d'animation : fait avancer la barre quand le pourcentage est inconnu.</summary>
    public void Animate(int phase, UpdateStatus? st)
    {
        _phase = phase;
        if (st is { Kind: UpdateKind.Busy, Percent: null }) Invalidate();
    }

    int S(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    public void ApplyTheme()
    {
        BackColor = Theme.Bg;
        if (IsHandleCreated)
        {
            int dark = Theme.IsLight ? 0 : 1;
            Native.DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
        }
        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTheme();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        if (Open == this) Open = null;
        _glide.Dispose();
        _fTitle?.Dispose(); _fRow?.Dispose(); _fDesc?.Dispose(); _fNav?.Dispose(); _fIcon?.Dispose();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) Close();
        int page = ClientSize.Height - S(80);
        if (e.KeyCode == Keys.Down) ScrollTo(_target + S(60));
        if (e.KeyCode == Keys.Up) ScrollTo(_target - S(60));
        if (e.KeyCode == Keys.PageDown) ScrollTo(_target + page);
        if (e.KeyCode == Keys.PageUp) ScrollTo(_target - page);
        if (e.KeyCode == Keys.Home) ScrollTo(0);
        if (e.Control && e.KeyCode == Keys.Tab) SelectSection((_current + (e.Shift ? _sections.Length - 1 : 1)) % _sections.Length);
        if (e.KeyCode == Keys.End) ScrollTo(MaxScroll);
    }

    void EnsureFonts()
    {
        if (_fontDpi == DeviceDpi && _fTitle != null) return;
        _fontDpi = DeviceDpi;
        _fTitle?.Dispose(); _fRow?.Dispose(); _fDesc?.Dispose(); _fNav?.Dispose(); _fIcon?.Dispose();
        _fTitle = new Font("Segoe UI Semibold", 15f);
        _fRow = new Font("Segoe UI", 10f);
        _fDesc = new Font("Segoe UI", 8.5f);
        _fNav = new Font("Segoe UI", 10f);
        _fIcon = new Font("Segoe MDL2 Assets", 11f);
    }

    const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

    protected override void OnPaint(PaintEventArgs e)
    {
        EnsureFonts();
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Bg);
        _hits.Clear();

        // ── Rubriques (à gauche)
        int navW = S(196), y = S(20);
        string? lastGroup = null;
        for (int i = 0; i < _sections.Length; i++)
        {
            if (_sections[i].Group is string grp && grp != lastGroup)
            {
                if (lastGroup != null) y += S(6);
                TextRenderer.DrawText(g, grp.ToUpperInvariant(), _fDesc, new Rectangle(S(22), y, navW - S(30), S(22)), Theme.Dim, One);
                y += S(24);
            }
            lastGroup = _sections[i].Group ?? lastGroup;
            var r = new Rectangle(S(10), y, navW - S(20), S(36));
            int idx = i;
            int hit = AddHit(r, () => SelectSection(idx));
            bool sel = i == _current, hov = hit == _hoverHit;
            if (sel || hov)
            {
                using var p = Theme.RoundRect(r, S(6));
                using var b = new SolidBrush(sel ? Theme.Card : Theme.CardHover);
                g.FillPath(b, p);
            }
            if (sel)
            {
                using var p = Theme.RoundRect(new Rectangle(r.X, r.Y + S(10), S(3), r.Height - S(20)), S(2));
                using var b = new SolidBrush(Theme.Accent);
                g.FillPath(b, p);
            }
            TextRenderer.DrawText(g, _sections[i].Icon, _fIcon, new Rectangle(r.X + S(12), r.Y, S(22), r.Height), Theme.Sub, One);
            TextRenderer.DrawText(g, _sections[i].Name, _fNav, new Rectangle(r.X + S(40), r.Y, r.Width - S(44), r.Height), Theme.Text, One);
            y += S(38);
        }
        if (UpdateClick != null) DrawUpdateBox(g, new Rectangle(S(10), ClientSize.Height - S(64) - S(118), navW - S(20), S(118)));
        TextRenderer.DrawText(g, $"BgWatch {AppInfo.VersionText}", _fDesc, new Rectangle(S(22), ClientSize.Height - S(52), navW - S(30), S(20)), Theme.Dim, One);
        // « Développé par altplus » : « altplus » est un lien vers le site de l'entreprise.
        string by = L.T("Développé par ", "Developed by ");
        int byY = ClientSize.Height - S(32);
        var bySize = TextRenderer.MeasureText(g, by, _fDesc, Size.Empty, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, by, _fDesc, new Rectangle(S(22), byY, bySize.Width + S(2), S(20)), Theme.Dim, One | TextFormatFlags.NoPadding);
        var nameSize = TextRenderer.MeasureText(g, AppInfo.Company, _fDesc, Size.Empty, TextFormatFlags.NoPadding);
        var link = new Rectangle(S(22) + bySize.Width + S(1), byY, nameSize.Width + S(2), S(20));
        int linkHit = AddHit(link, () => Updater.OpenUrl(AppInfo.CompanyUrl));
        TextRenderer.DrawText(g, AppInfo.Company, _fDesc, link, Theme.Accent, One | TextFormatFlags.NoPadding);
        if (linkHit == _hoverHit)
        {
            using var underline = new Pen(Theme.Accent, 1);
            int uy = byY + S(10) + nameSize.Height / 2;
            g.DrawLine(underline, link.X, uy, link.X + nameSize.Width, uy);
        }

        // ── Toutes les options, sur une page qui défile
        var pane = new Rectangle(navW, 0, ClientSize.Width - navW, ClientSize.Height);
        _pane = pane;
        g.SetClip(pane);
        int x = navW + S(8), w = ClientSize.Width - x - S(24);
        for (int si = _current; si == _current; si++)
        {
            var sec = _sections[si];
            y = S(TopPad) - _scroll;
            TextRenderer.DrawText(g, sec.Name, _fTitle, new Rectangle(x, y, w, S(36)), Theme.Text, One);
            if (sec.Intro != null)
                TextRenderer.DrawText(g, sec.Intro, _fDesc, new Rectangle(x + S(2), y + S(36), w, S(22)), Theme.Dim, One);
            y += S(SectionHead) + (sec.Intro != null ? S(24) : 0);
            foreach (var row in sec.Rows)
            {
                if (row.Visible?.Invoke() == false) continue;
                int h = RowHeight(row) - S(6);
                var r = new Rectangle(x, y, w, h);
                if (r.Bottom > 0 && r.Top < ClientSize.Height)
                {
                    if (row is Heading hd)
                        TextRenderer.DrawText(g, hd.Title, _fNav, new Rectangle(x + S(4), r.Y + S(4), w, h - S(4)), Theme.Sub, One);
                    else if (row is Tabs tabs) DrawTabs(g, tabs, r);
                    else
                    {
                        using (var p = Theme.RoundRect(r, S(6)))
                        using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
                        int hitsBefore = _hits.Count;
                        DrawRow(g, row, r);
                        if (row.Enabled?.Invoke() == false)
                        {
                            // Grisée : un voile couleur de carte par-dessus, et ses zones de clic retirées.
                            _hits.RemoveRange(hitsBefore, _hits.Count - hitsBefore);
                            if (_hoverHit >= _hits.Count) _hoverHit = -1;
                            using var p = Theme.RoundRect(r, S(6));
                            using var veil = new SolidBrush(Color.FromArgb(150, Theme.Card));
                            g.FillPath(veil, p);
                        }
                    }
                }
                y += h + S(6);
            }
        }
        g.ResetClip();

        // Indicateur de défilement fin, comme dans le panneau.
        if (MaxScroll > 0)
        {
            int track = ClientSize.Height - S(16);
            int thumb = Math.Max(S(28), track * ClientSize.Height / ContentHeight);
            int ty = S(8) + (int)((long)(track - thumb) * _scroll / MaxScroll);
            using var tp = Theme.RoundRect(new Rectangle(ClientSize.Width - S(8), ty, S(4), thumb), S(2));
            using var tb = new SolidBrush(Theme.Faint(110));
            g.FillPath(tb, tp);
        }
    }

    Rectangle _pane;

    int RowHeight(Row row)
    {
        if (row.Visible?.Invoke() == false) return 0;
        if (row is Heading) return S(34) + S(6);
        if (row is Tabs) return S(30) + S(6);
        return (row.Desc == null ? S(48) : DescLines(row) > 1 ? S(80) : S(62)) + S(6);
    }

    /// <summary>Largeur de la zone de texte d'une ligne (carte moins le contrôle à droite).</summary>
    int TextWidth(Row row)
    {
        int paneW = ClientSize.Width - S(196) - S(8) - S(24);
        return paneW - ControlWidth(row) - S(44) - S(16);
    }

    /// <summary>Une description trop longue passe sur deux lignes au lieu d'être coupée.</summary>
    int DescLines(Row row)
    {
        string? d = row is Info i ? i.Live() : row.Desc;
        if (string.IsNullOrEmpty(d)) return 1;
        int w = TextRenderer.MeasureText(d, _fDesc ?? Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
        return w > TextWidth(row) ? 2 : 1;
    }

    int ControlWidth(Row row, Graphics? g = null) => row switch
    {
        Toggle => S(44),
        Stepper => S(172),
        Info i when i.Accent() is string a => TextRenderer.MeasureText(a, _fRow ?? Font).Width + S(8),
        Choice c => c.Options.Sum(o => TextRenderer.MeasureText(o, _fDesc ?? Font, Size.Empty, TextFormatFlags.NoPadding).Width + S(20)),
        Button b => Math.Max(TextRenderer.MeasureText(b.Label, _fRow ?? Font, Size.Empty, TextFormatFlags.NoPadding).Width,
            TextRenderer.MeasureText(DoneText(b), _fRow ?? Font, Size.Empty, TextFormatFlags.NoPadding).Width) + S(28),
        _ => 0,
    };

    /// <summary>Onglets côte à côte, de même largeur ; celui qui est choisi est plein.</summary>
    void DrawTabs(Graphics g, Tabs t, Rectangle r)
    {
        // De petits liens cliquables, le choisi souligné : pas de gros boutons.
        int x = r.X + S(4), sel = t.Get();
        for (int i = 0; i < t.Names.Length; i++)
        {
            int w = TextRenderer.MeasureText(t.Names[i], _fRow, Size.Empty, TextFormatFlags.NoPadding).Width + S(8);
            var tr = new Rectangle(x, r.Y, w, S(26));
            int idx = i;
            int hit = AddHit(tr, () => { t.Set(idx); Invalidate(); });
            Color c = i == sel ? Theme.Accent : hit == _hoverHit ? Theme.Text : Theme.Sub;
            TextRenderer.DrawText(g, t.Names[i], _fRow, tr, c, One | TextFormatFlags.HorizontalCenter);
            if (i == sel) { using var pen = new Pen(Theme.Accent, S(2)); g.DrawLine(pen, tr.X + S(2), tr.Bottom - S(1), tr.Right - S(2), tr.Bottom - S(1)); }
            x += w + S(14);
        }
    }

    /// <summary>Remplace les lignes d'une rubrique (ex. la liste des règles a changé) sans fermer la fenêtre.</summary>
    public void ReplaceSection(int index, Section section)
    {
        _sections[index] = section;
        _target = _scroll = Math.Clamp(_scroll, 0, MaxScroll);
        Invalidate();
    }

    int AddHit(Rectangle r, Action click)
    {
        // Une option sortie de la page (cachée par le défilement) ne réagit pas au clic.
        if (r.X >= _pane.X && !_pane.IsEmpty) r = Rectangle.Intersect(r, _pane);
        _hits.Add((r, click));
        return _hits.Count - 1;
    }

    void DrawUpdateBox(Graphics g, Rectangle r)
    {
        var st = UpdateState?.Invoke();
        string? waiting = UpdateAvailable?.Invoke();
        bool busy = st?.Kind == UpdateKind.Busy;
        using (var p = Theme.RoundRect(r, S(6)))
        using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
        int x = r.X + S(12), w = r.Width - S(24);

        // Titre sur deux lignes au plus : état, version en attente, ou rien de particulier.
        string title = st?.Text
            ?? (waiting != null ? L.T($"Version {waiting} disponible", $"Version {waiting} available") : L.T("Mises à jour", "Updates"));
        var color = st?.Kind == UpdateKind.Error ? (Theme.IsLight ? Color.FromArgb(0xc4, 0x2b, 0x1c) : Color.FromArgb(0xff, 0x99, 0xa4))
            : st?.Kind == UpdateKind.Done ? Theme.Ok
            : waiting != null && st == null ? Theme.Accent : Theme.Text;
        if (st?.Kind == UpdateKind.Done) title = "✓ " + title;
        TextRenderer.DrawText(g, title, _fDesc, new Rectangle(x, r.Y + S(10), w, S(36)), color,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        string sub = st is { Kind: UpdateKind.Busy, Percent: double pc } ? $"{pc:0} %" + (st.Detail != null ? " · " + st.Detail : "")
            : st?.Detail ?? (st == null && waiting == null ? L.T("Vérifiées chaque jour", "Checked daily") : "");
        TextRenderer.DrawText(g, sub, _fDesc, new Rectangle(x, r.Y + S(48), w, S(20)), Theme.Dim, One);

        var bottom = new Rectangle(x, r.Bottom - S(12) - S(30), w, S(30));
        if (!busy)
        {
            string label = waiting != null ? L.T($"Installer la {waiting}", $"Install {waiting}") : L.T("Rechercher", "Check now");
            int hit = AddHit(bottom, UpdateClick!);
            using var p = Theme.RoundRect(bottom, S(6));
            bool accent = waiting != null;
            using var fill = new SolidBrush(accent ? Theme.Accent : hit == _hoverHit ? Theme.CardHover : Theme.Bg);
            g.FillPath(fill, p);
            if (!accent) { using var pen = new Pen(Theme.Border, S(1)); g.DrawPath(pen, p); }
            TextRenderer.DrawText(g, label, _fDesc, bottom, accent ? Theme.OnAccent : Theme.Text, One | TextFormatFlags.HorizontalCenter);
            return;
        }

        var track = new Rectangle(x, bottom.Y + bottom.Height / 2 - S(3), w, S(5));
        using (var p = Theme.RoundRect(track, S(2)))
        using (var b = new SolidBrush(Theme.CardHover)) g.FillPath(b, p);
        Rectangle bar;
        if (st!.Percent is double pct) bar = new Rectangle(track.X, track.Y, (int)(track.Width * Math.Clamp(pct, 0, 100) / 100), track.Height);
        else
        {
            int seg = track.Width / 4;
            bar = new Rectangle(track.X + (int)((track.Width - seg) * (0.5 + 0.5 * Math.Sin(_phase * 0.12))), track.Y, seg, track.Height);
        }
        if (bar.Width < S(4)) return;
        using var bp = Theme.RoundRect(bar, S(2));
        using var bb = new SolidBrush(Theme.Accent);
        g.FillPath(bb, bp);
    }

    void DrawRow(Graphics g, Row row, Rectangle r)
    {
        if (row is Info info) row = info with { Desc = info.Live() };
        int controlW = ControlWidth(row, g);
        var text = new Rectangle(r.X + S(16), r.Y, r.Width - controlW - S(44), r.Height);
        if (row.Desc != null)
        {
            bool two = DescLines(row) > 1;
            TextRenderer.DrawText(g, row.Title, _fRow, new Rectangle(text.X, r.Y + S(10), text.Width, S(22)), Theme.Text, One);
            if (two)
                TextRenderer.DrawText(g, row.Desc, _fDesc, new Rectangle(text.X, r.Y + S(33), text.Width, S(36)), Theme.Dim,
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.Top);
            else TextRenderer.DrawText(g, row.Desc, _fDesc, new Rectangle(text.X, r.Y + S(32), text.Width, S(20)), Theme.Dim, One);
        }
        else TextRenderer.DrawText(g, row.Title, _fRow, text, Theme.Text, One);

        int cx = r.Right - S(16) - controlW, cy = r.Y + r.Height / 2;
        switch (row)
        {
            case Toggle t:
            {
                bool on = t.Get();
                var sw = new Rectangle(cx, cy - S(10), S(44), S(20));
                int hit = AddHit(Rectangle.Inflate(sw, S(6), S(8)), () => { t.Set(!t.Get()); Invalidate(); });
                using (var p = Theme.RoundRect(sw, S(10)))
                {
                    using var b = new SolidBrush(on ? Theme.Accent : (hit == _hoverHit ? Theme.CardHover : Theme.Card));
                    g.FillPath(b, p);
                    if (!on) { using var pen = new Pen(Theme.Sub, S(1)); g.DrawPath(pen, p); }
                }
                int k = S(12), kx = on ? sw.Right - S(4) - k : sw.X + S(4);
                using (var kb = new SolidBrush(on ? Theme.OnAccent : Theme.Sub)) g.FillEllipse(kb, kx, cy - k / 2, k, k);
                break;
            }
            case Choice c:
            {
                int sel = c.Get(), ox = cx;
                var all = new Rectangle(cx, cy - S(15), controlW, S(30));
                using (var p = Theme.RoundRect(all, S(6)))
                using (var pen = new Pen(Theme.Border, S(1))) g.DrawPath(pen, p);
                for (int i = 0; i < c.Options.Length; i++)
                {
                    int ow = TextRenderer.MeasureText(g, c.Options[i], _fDesc, Size.Empty, TextFormatFlags.NoPadding).Width + S(20);
                    var or = new Rectangle(ox + S(2), cy - S(13), ow - S(4), S(26));
                    int idx = i;
                    int hit = AddHit(or, () => { c.Set(idx); Invalidate(); });
                    if (i == sel || hit == _hoverHit)
                    {
                        using var p = Theme.RoundRect(or, S(5));
                        using var b = new SolidBrush(i == sel ? Theme.Accent : Theme.CardHover);
                        g.FillPath(b, p);
                    }
                    TextRenderer.DrawText(g, c.Options[i], _fDesc, or, i == sel ? Theme.OnAccent : Theme.Text,
                        One | TextFormatFlags.HorizontalCenter);
                    ox += ow;
                }
                break;
            }
            case Info i when i.Accent() is string a:
                TextRenderer.DrawText(g, a, _fRow, new Rectangle(cx, r.Y, controlW, r.Height), Theme.Accent, One | TextFormatFlags.Right);
                break;
            case Stepper st:
            {
                var minus = new Rectangle(cx, cy - S(15), S(32), S(30));
                var plus = new Rectangle(cx + controlW - S(32), cy - S(15), S(32), S(30));
                var all = new Rectangle(cx, cy - S(15), controlW, S(30));
                using (var p = Theme.RoundRect(all, S(6)))
                using (var pen = new Pen(Theme.Border, S(1))) g.DrawPath(pen, p);
                foreach (var (box, sign, glyph) in new[] { (minus, -1, "−"), (plus, 1, "+") })
                {
                    var inner = Rectangle.Inflate(box, -S(2), -S(2));
                    int hit = AddHit(inner, () => { st.Step(sign, (ModifierKeys & Keys.Shift) != 0); Invalidate(); });
                    if (hit == _hoverHit)
                    {
                        using var hp = Theme.RoundRect(inner, S(5));
                        using var hb = new SolidBrush(Theme.CardHover);
                        g.FillPath(hb, hp);
                    }
                    TextRenderer.DrawText(g, glyph, _fRow, inner, Theme.Text, One | TextFormatFlags.HorizontalCenter);
                }
                TextRenderer.DrawText(g, st.Value(), _fRow, new Rectangle(minus.Right, all.Y, plus.X - minus.Right, all.Height), Theme.Text, One | TextFormatFlags.HorizontalCenter);
                break;
            }
            case Button b:
            {
                var br = new Rectangle(cx, cy - S(15), controlW, S(30));
                int hit = AddHit(br, () => { b.Click(); if (b.Done != "") Flash(b); });
                bool done = IsFlashing(b);
                using (var p = Theme.RoundRect(br, S(6)))
                {
                    using var fill = new SolidBrush(hit == _hoverHit && !done ? Theme.CardHover : Theme.Bg);
                    g.FillPath(fill, p);
                    using var pen = new Pen(done ? Theme.Ok : Theme.Border, S(done ? 2 : 1));
                    g.DrawPath(pen, p);
                }
                TextRenderer.DrawText(g, done ? DoneText(b) : b.Label, _fRow, br, done ? Theme.Ok : Theme.Text, One | TextFormatFlags.HorizontalCenter);
                break;
            }
        }
    }

    int ChoiceWidth(Graphics g, Choice c) =>
        c.Options.Sum(o => TextRenderer.MeasureText(g, o, _fDesc, Size.Empty, TextFormatFlags.NoPadding).Width + S(20));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int h = _hits.FindIndex(x => x.Rect.Contains(e.Location));
        Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
        if (h != _hoverHit) { _hoverHit = h; Invalidate(); }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverHit != -1) { _hoverHit = -1; Invalidate(); }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        var h = _hits.FindIndex(x => x.Rect.Contains(e.Location));
        if (h >= 0) _hits[h].Click();
    }
}
