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
    /// <summary>Champ avec − et +. Edit (facultatif) : on peut aussi cliquer sur la valeur et la taper ; EditText donne le texte de départ ; Edit rend false si le texte n'est pas valide.</summary>
    public sealed record Stepper(string Title, string? Desc, Func<string> Value, Action<int, bool> Step, Func<string, bool>? Edit = null, Func<string>? EditText = null) : Row(Title, Desc);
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
    Font? _fTitle, _fRow, _fDesc, _fNav, _fNavB, _fIcon, _fGroup, _fHead, _fCtl, _fIntro, _fNote, _fSmall;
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
        ClientSize = new Size(S(900), Math.Min(S(680), screenH - S(80)));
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
    /// <summary>Hauteur de la page affichée : tout ce que Place() pose, plus un peu d'air en bas.</summary>
    int ContentHeight { get { EnsureFonts(); return Place(0, ClientSize.Width - S(236) - S(80)).Bottom + S(32); } }

    int MaxScroll => Math.Max(0, ContentHeight - ClientSize.Height);

    /// <summary>Rubrique active : la dernière dont le titre est passé sous le haut de la page (avec un peu d'avance).</summary>
    void UpdateCurrent() { }

    void SelectSection(int i)
    {
        CloseEdit(true);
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
        CloseEdit(true);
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
        DisposeFonts();
    }

    void DisposeFonts()
    {
        foreach (var f in new[] { _fTitle, _fRow, _fDesc, _fNav, _fNavB, _fIcon, _fGroup, _fHead, _fCtl, _fIntro, _fNote, _fSmall }) f?.Dispose();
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
        DisposeFonts();
        _fTitle = new Font("Segoe UI Semibold", 20f);
        _fIntro = new Font("Segoe UI", 10.5f);
        _fRow = new Font("Segoe UI Semibold", 10.75f);
        _fDesc = new Font("Segoe UI", 9.25f);
        _fCtl = new Font("Segoe UI", 9.75f);
        _fNav = new Font("Segoe UI", 10.5f);
        _fNavB = new Font("Segoe UI Semibold", 10.5f);
        _fGroup = new Font("Segoe UI Semibold", 9f);
        _fHead = new Font("Segoe UI Semibold", 9.75f);
        _fNote = new Font("Segoe UI Semibold", 9.75f);
        _fSmall = new Font("Segoe UI", 8.5f);
        _fIcon = new Font("Segoe MDL2 Assets", 11.5f);
    }

    const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

    protected override void OnPaint(PaintEventArgs e)
    {
        EnsureFonts();
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Bg);
        _hits.Clear();

        // ── Rubriques (à gauche) : un titre par groupe, puis une ligne de 40 px par page
        int navW = S(236), y = S(12);
        string? lastGroup = null;
        for (int i = 0; i < _sections.Length; i++)
        {
            if (_sections[i].Group is string grp && grp != lastGroup)
            {
                y += S(i == 0 ? 8 : 6);
                TextRenderer.DrawText(g, grp, _fGroup, new Rectangle(S(36), y, navW - S(48), S(24)), Theme.Dim, One);
                y += S(26);
            }
            lastGroup = _sections[i].Group ?? lastGroup;
            var r = new Rectangle(S(24), y, navW - S(36), S(40));
            int idx = i;
            int hit = AddHit(r, () => SelectSection(idx));
            bool sel = i == _current, hov = hit == _hoverHit;
            if (sel || hov)
            {
                using var p = Theme.RoundRect(r, S(8));
                using var b = new SolidBrush(sel ? Theme.CardHover : Theme.Mix(Theme.CardHover, Theme.Bg, 0.5));
                g.FillPath(b, p);
            }
            if (sel)
            {
                using var p = Theme.RoundRect(new Rectangle(S(12), r.Y + S(10), S(4), S(20)), S(2));
                using var b = new SolidBrush(Theme.Accent);
                g.FillPath(b, p);
            }
            TextRenderer.DrawText(g, _sections[i].Icon, _fIcon, new Rectangle(r.X + S(12), r.Y, S(22), r.Height), sel ? Theme.Text : Theme.Sub, One);
            TextRenderer.DrawText(g, _sections[i].Name, sel ? _fNavB : _fNav, new Rectangle(r.X + S(42), r.Y, r.Width - S(46), r.Height), sel ? Theme.Text : Theme.Sub, One);
            y += S(42);
        }
        if (UpdateClick != null) DrawUpdateBox(g, new Rectangle(S(24), ClientSize.Height - S(44) - S(128), navW - S(36), S(128)));
        // « Développé par altplus » : « altplus » est un lien vers le site de l'entreprise.
        string by = L.T("Développé par ", "Developed by ");
        int byY = ClientSize.Height - S(34);
        var bySize = TextRenderer.MeasureText(g, by, _fSmall, Size.Empty, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, by, _fSmall, new Rectangle(S(36), byY, bySize.Width + S(2), S(20)), Theme.Dim, One | TextFormatFlags.NoPadding);
        var nameSize = TextRenderer.MeasureText(g, AppInfo.Company, _fSmall, Size.Empty, TextFormatFlags.NoPadding);
        var link = new Rectangle(S(36) + bySize.Width + S(1), byY, nameSize.Width + S(2), S(20));
        int linkHit = AddHit(link, () => Updater.OpenUrl(AppInfo.CompanyUrl));
        TextRenderer.DrawText(g, AppInfo.Company, _fSmall, link, Theme.Accent, One | TextFormatFlags.NoPadding);
        if (linkHit == _hoverHit)
        {
            using var underline = new Pen(Theme.Accent, 1);
            int uy = byY + S(10) + nameSize.Height / 2;
            g.DrawLine(underline, link.X, uy, link.X + nameSize.Width, uy);
        }
        using (var sep = new Pen(Theme.Border, 1)) g.DrawLine(sep, navW - 1, 0, navW - 1, ClientSize.Height);

        // ── La page choisie : titre, phrase d'intro, puis des cartes (une carte = les lignes d'un même groupe)
        var pane = new Rectangle(navW, 0, ClientSize.Width - navW, ClientSize.Height);
        _pane = pane;
        g.SetClip(pane);
        int x = navW + S(40), w = ClientSize.Width - x - S(40), oy = -_scroll;
        var sec = _sections[_current];
        TextRenderer.DrawText(g, sec.Name, _fTitle, new Rectangle(x, S(28) + oy, w, S(44)), Theme.Text, One);
        if (sec.Intro != null)
            TextRenderer.DrawText(g, sec.Intro, _fIntro, new Rectangle(x + S(2), S(72) + oy, w, S(24)), Theme.Sub, One);
        var (items, cards, _) = Place(x, w);
        foreach (var c0 in cards)
        {
            var c = new Rectangle(c0.X, c0.Y + oy, c0.Width, c0.Height);
            if (c.Bottom < 0 || c.Top > ClientSize.Height) continue;
            using var cp = Theme.RoundRect(new RectangleF(c.X + 0.5f, c.Y + 0.5f, c.Width - 1, c.Height - 1), S(10));
            using var cb = new SolidBrush(Theme.Card);
            using var cpen = new Pen(Theme.Border, 1);
            g.FillPath(cb, cp);
            g.DrawPath(cpen, cp);
        }
        foreach (var it in items)
        {
            var r = new Rectangle(it.R.X, it.R.Y + oy, it.R.Width, it.R.Height);
            if (r.Bottom < 0 || r.Top > ClientSize.Height) continue;
            if (it.Row is Heading hd)
            {
                TextRenderer.DrawText(g, hd.Title, _fHead, new Rectangle(r.X + S(6), r.Y, r.Width - S(6), r.Height), Theme.Sub, One);
                continue;
            }
            if (it.Row is Tabs tabs) { DrawTabs(g, tabs, r); continue; }
            if (!it.First)
            {
                using var sep = new Pen(Theme.Border, 1);
                g.DrawLine(sep, r.X + 1, r.Y, r.Right - 2, r.Y);
            }
            int hitsBefore = _hits.Count;
            DrawRow(g, it.Row, r);
            if (it.Row.Enabled?.Invoke() == false)
            {
                // Grisée : un voile couleur de carte par-dessus, et ses zones de clic retirées.
                _hits.RemoveRange(hitsBefore, _hits.Count - hitsBefore);
                if (_hoverHit >= _hits.Count) _hoverHit = -1;
                using var veil = new SolidBrush(Color.FromArgb(150, Theme.Card));
                g.FillRectangle(veil, Rectangle.Inflate(r, -1, -1));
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

    sealed record Placed(Row Row, Rectangle R, bool First);

    /// <summary>
    /// Pose toutes les lignes de la page choisie, de haut en bas (sans défilement) : les intitulés de groupe, les onglets,
    /// et les lignes d'un même groupe réunies dans une carte. Sert à la fois à dessiner et à mesurer la page.
    /// </summary>
    (List<Placed> Items, List<Rectangle> Cards, int Bottom) Place(int x, int w)
    {
        var sec = _sections[_current];
        var items = new List<Placed>();
        var cards = new List<Rectangle>();
        var rows = sec.Rows.Where(r => r.Visible?.Invoke() != false).ToList();
        int y = S(72) + (sec.Intro != null ? S(24) : 0) + S(8), cardTop = -1;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row is Heading)
            {
                y += S(i == 0 ? 10 : 24);
                items.Add(new Placed(row, new Rectangle(x, y, w, S(24)), false));
                y += S(24) + S(6);
                continue;
            }
            if (row is Tabs)
            {
                items.Add(new Placed(row, new Rectangle(x, y, w, S(34)), false));
                y += S(34) + S(8);
                continue;
            }
            bool first = i == 0 || rows[i - 1] is Heading or Tabs;
            bool last = i == rows.Count - 1 || rows[i + 1] is Heading or Tabs;
            int h = RowH(row);
            if (first) cardTop = y;
            items.Add(new Placed(row, new Rectangle(x, y, w, h), first));
            y += h;
            if (last) cards.Add(new Rectangle(x, cardTop, w, y - cardTop));
        }
        return (items, cards, y);
    }

    int RowH(Row row) => row.Desc == null ? S(64) : DescLines(row) switch { >= 3 => S(130), 2 => S(108), _ => S(86) };

    /// <summary>Largeur de la zone de texte d'une ligne (carte moins le contrôle à droite).</summary>
    int TextWidth(Row row)
    {
        int contentW = ClientSize.Width - S(236) - S(80);
        return contentW - ControlWidth(row) - S(48) - S(16);
    }

    /// <summary>Nombre de lignes (1 à 3) que prend la description une fois coupée aux mots : la ligne grandit au lieu de couper le texte.</summary>
    int DescLines(Row row)
    {
        string? d = row is Info i ? i.Live() : row.Desc;
        if (string.IsNullOrEmpty(d)) return 1;
        var size = TextRenderer.MeasureText(d, _fDesc ?? Font, new Size(Math.Max(S(60), TextWidth(row)), 0),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        int lineH = TextRenderer.MeasureText("Ag", _fDesc ?? Font, Size.Empty, TextFormatFlags.NoPadding).Height;
        return Math.Clamp((int)Math.Ceiling(size.Height / (double)lineH - 0.1), 1, 3);
    }

    int ControlWidth(Row row, Graphics? g = null) => row switch
    {
        Toggle => S(44),
        Stepper => S(172),
        Info i when i.Accent() is string a => TextRenderer.MeasureText(a, _fCtl ?? Font).Width + S(8),
        Choice c => c.Options.Sum(o => TextRenderer.MeasureText(o, _fCtl ?? Font, Size.Empty, TextFormatFlags.NoPadding).Width + S(24)),
        Button b => Math.Max(TextRenderer.MeasureText(b.Label, _fCtl ?? Font, Size.Empty, TextFormatFlags.NoPadding).Width,
            TextRenderer.MeasureText(DoneText(b), _fCtl ?? Font, Size.Empty, TextFormatFlags.NoPadding).Width) + S(32),
        _ => 0,
    };

    /// <summary>Onglets côte à côte, de même largeur ; celui qui est choisi est plein.</summary>
    void DrawTabs(Graphics g, Tabs t, Rectangle r)
    {
        // De petits liens cliquables, le choisi souligné : pas de gros boutons.
        int x = r.X + S(4), sel = t.Get();
        for (int i = 0; i < t.Names.Length; i++)
        {
            int w = TextRenderer.MeasureText(t.Names[i], _fCtl, Size.Empty, TextFormatFlags.NoPadding).Width + S(8);
            var tr = new Rectangle(x, r.Y, w, S(30));
            int idx = i;
            int hit = AddHit(tr, () => { t.Set(idx); Invalidate(); });
            Color c = i == sel ? Theme.Accent : hit == _hoverHit ? Theme.Text : Theme.Sub;
            TextRenderer.DrawText(g, t.Names[i], _fCtl, tr, c, One | TextFormatFlags.HorizontalCenter);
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
        using (var sep = new Pen(Theme.Border, 1)) g.DrawLine(sep, r.X, r.Y, r.Right, r.Y);
        int x = r.X, w = r.Width;

        // Titre sur deux lignes au plus : état, version en attente, ou rien de particulier.
        string title = st?.Text
            ?? (waiting != null ? L.T($"Version {waiting} disponible", $"Version {waiting} available") : L.T("Mises à jour", "Updates"));
        var color = st?.Kind == UpdateKind.Error ? Theme.Err
            : st?.Kind == UpdateKind.Done ? Theme.Ok
            : waiting != null && st == null ? Theme.Accent : Theme.Text;
        if (st?.Kind == UpdateKind.Done) title = "✓ " + title;
        TextRenderer.DrawText(g, title, _fNote, new Rectangle(x, r.Y + S(12), w, S(40)), color,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        string sub = st is { Kind: UpdateKind.Busy, Percent: double pc } ? $"{pc:0} %" + (st.Detail != null ? " · " + st.Detail : "")
            : st?.Detail ?? L.T("Version ", "Version ") + AppInfo.VersionText;
        TextRenderer.DrawText(g, sub, _fSmall, new Rectangle(x, r.Y + S(54), w, S(20)), Theme.Sub, One | TextFormatFlags.NoPadding);

        var bottom = new Rectangle(x, r.Bottom - S(38), w, S(36));
        if (!busy)
        {
            string label = waiting != null ? L.T($"Installer la {waiting}", $"Install {waiting}") : L.T("Rechercher", "Check now");
            int hit = AddHit(bottom, UpdateClick!);
            using var p = Theme.RoundRect(bottom, S(8));
            bool accent = waiting != null;
            using var fill = new SolidBrush(accent ? Theme.Accent : hit == _hoverHit ? Theme.Mix(Theme.Text, Theme.CardHover, 0.06) : Theme.CardHover);
            g.FillPath(fill, p);
            if (!accent) { using var pen = new Pen(Theme.Border, S(1)); g.DrawPath(pen, p); }
            TextRenderer.DrawText(g, label, _fCtl, bottom, accent ? Theme.OnAccent : Theme.Text, One | TextFormatFlags.HorizontalCenter);
            return;
        }

        var track = new Rectangle(x, bottom.Y + bottom.Height / 2 - S(3), w, S(6));
        using (var p = Theme.RoundRect(track, S(3)))
        using (var b = new SolidBrush(Theme.Track)) g.FillPath(b, p);
        Rectangle bar;
        if (st!.Percent is double pct) bar = new Rectangle(track.X, track.Y, (int)(track.Width * Math.Clamp(pct, 0, 100) / 100), track.Height);
        else
        {
            int seg = track.Width / 4;
            bar = new Rectangle(track.X + (int)((track.Width - seg) * (0.5 + 0.5 * Math.Sin(_phase * 0.12))), track.Y, seg, track.Height);
        }
        if (bar.Width < S(4)) return;
        using var bp = Theme.RoundRect(bar, S(3));
        using var bb = new SolidBrush(Theme.Accent);
        g.FillPath(bb, bp);
    }

    void DrawRow(Graphics g, Row row, Rectangle r)
    {
        if (row is Info info) row = info with { Desc = info.Live() };
        int controlW = ControlWidth(row, g);
        int tx = r.X + S(24), tw = r.Width - controlW - S(48) - S(16);
        if (row.Desc != null)
        {
            int nLines = DescLines(row); bool two = nLines > 1;
            TextRenderer.DrawText(g, row.Title, _fRow, new Rectangle(tx, r.Y + S(16), tw, S(26)), Theme.Text, One | TextFormatFlags.NoPadding);
            if (two)
                TextRenderer.DrawText(g, row.Desc, _fDesc, new Rectangle(tx, r.Y + S(44), tw, S(20) * nLines), Theme.Dim,
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.Top | TextFormatFlags.NoPadding);
            else TextRenderer.DrawText(g, row.Desc, _fDesc, new Rectangle(tx, r.Y + S(44), tw, S(24)), Theme.Dim, One | TextFormatFlags.NoPadding);
        }
        else TextRenderer.DrawText(g, row.Title, _fRow, new Rectangle(tx, r.Y, tw, r.Height), Theme.Text, One | TextFormatFlags.NoPadding);

        int cx = r.Right - S(24) - controlW, cy = r.Y + r.Height / 2;
        switch (row)
        {
            case Toggle t:
            {
                bool on = t.Get();
                var sw = new Rectangle(cx, cy - S(12), S(44), S(24));
                int hit = AddHit(Rectangle.Inflate(sw, S(6), S(8)), () => { t.Set(!t.Get()); Invalidate(); });
                using (var p = Theme.RoundRect(sw, S(12)))
                {
                    using var b = new SolidBrush(on ? Theme.Accent : hit == _hoverHit ? Theme.Mix(Theme.Text, Theme.Track, 0.1) : Theme.Track);
                    g.FillPath(b, p);
                }
                int k = S(16), kx = on ? sw.Right - S(4) - k : sw.X + S(4);
                using (var kb = new SolidBrush(on ? Theme.OnAccent : Theme.Sub)) g.FillEllipse(kb, kx, cy - k / 2, k, k);
                break;
            }
            case Choice c:
            {
                int sel = c.Get(), ox = cx;
                var all = new Rectangle(cx, cy - S(18), controlW, S(36));
                using (var p = Theme.RoundRect(all, S(8)))
                using (var pen = new Pen(Theme.Border, S(1))) g.DrawPath(pen, p);
                for (int i = 0; i < c.Options.Length; i++)
                {
                    int ow = TextRenderer.MeasureText(g, c.Options[i], _fCtl, Size.Empty, TextFormatFlags.NoPadding).Width + S(24);
                    var or = new Rectangle(ox + S(3), cy - S(15), ow - S(6), S(30));
                    int idx = i;
                    int hit = AddHit(or, () => { c.Set(idx); Invalidate(); });
                    if (i == sel || hit == _hoverHit)
                    {
                        using var p = Theme.RoundRect(or, S(6));
                        using var b = new SolidBrush(i == sel ? Theme.Accent : Theme.CardHover);
                        g.FillPath(b, p);
                    }
                    TextRenderer.DrawText(g, c.Options[i], _fCtl, or, i == sel ? Theme.OnAccent : Theme.Text,
                        One | TextFormatFlags.HorizontalCenter);
                    ox += ow;
                }
                break;
            }
            case Info i when i.Accent() is string a:
                TextRenderer.DrawText(g, a, _fCtl, new Rectangle(cx, r.Y, controlW, r.Height), Theme.Accent, One | TextFormatFlags.Right);
                break;
            case Stepper st:
            {
                var minus = new Rectangle(cx, cy - S(18), S(36), S(36));
                var plus = new Rectangle(cx + controlW - S(36), cy - S(18), S(36), S(36));
                var all = new Rectangle(cx, cy - S(18), controlW, S(36));
                using (var p = Theme.RoundRect(all, S(8)))
                using (var pen = new Pen(Theme.Border, S(1))) g.DrawPath(pen, p);
                foreach (var (box, sign, glyph) in new[] { (minus, -1, "−"), (plus, 1, "+") })
                {
                    var inner = Rectangle.Inflate(box, -S(3), -S(3));
                    int hit = AddHit(inner, () => { st.Step(sign, (ModifierKeys & Keys.Shift) != 0); Invalidate(); });
                    if (hit == _hoverHit)
                    {
                        using var hp = Theme.RoundRect(inner, S(6));
                        using var hb = new SolidBrush(Theme.CardHover);
                        g.FillPath(hb, hp);
                    }
                    TextRenderer.DrawText(g, glyph, _fCtl, inner, Theme.Text, One | TextFormatFlags.HorizontalCenter);
                }
                var valueR = new Rectangle(minus.Right, all.Y, plus.X - minus.Right, all.Height);
                if (st.Edit != null && st.Enabled?.Invoke() != false) AddHit(Rectangle.Inflate(valueR, 0, -S(3)), () => BeginEdit(st, valueR));
                TextRenderer.DrawText(g, st.Value(), _fCtl, valueR, Theme.Text, One | TextFormatFlags.HorizontalCenter);
                break;
            }
            case Button b:
            {
                var br = new Rectangle(cx, cy - S(18), controlW, S(36));
                int hit = AddHit(br, () => { b.Click(); if (b.Done != "") Flash(b); });
                bool done = IsFlashing(b);
                using (var p = Theme.RoundRect(br, S(8)))
                {
                    using var fill = new SolidBrush(hit == _hoverHit && !done ? Theme.Mix(Theme.Text, Theme.CardHover, 0.06) : Theme.CardHover);
                    g.FillPath(fill, p);
                    using var pen = new Pen(done ? Theme.Ok : Theme.Border, S(done ? 2 : 1));
                    g.DrawPath(pen, p);
                }
                TextRenderer.DrawText(g, done ? DoneText(b) : b.Label, _fCtl, br, done ? Theme.Ok : Theme.Text, One | TextFormatFlags.HorizontalCenter);
                break;
            }
        }
    }

    // ── Saisie directe dans un champ − / + : un petit champ de texte posé sur la valeur ───────────────
    TextBox? _edit;

    void BeginEdit(Stepper st, Rectangle r)
    {
        CloseEdit(true);
        var tb = new TextBox
        {
            Bounds = new Rectangle(r.X + S(4), r.Y + (r.Height - _fCtl!.Height - S(2)) / 2, r.Width - S(8), _fCtl.Height + S(2)),
            BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, Font = _fCtl,
            TextAlign = HorizontalAlignment.Center, Text = (st.EditText ?? st.Value)(),
        };
        tb.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CloseEdit(true); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; CloseEdit(false); }
        };
        tb.LostFocus += (_, _) => CloseEdit(true);
        _edit = tb; _editStepper = st;
        Controls.Add(tb);
        tb.Focus(); tb.SelectAll();
    }

    Stepper? _editStepper;

    void CloseEdit(bool commit)
    {
        if (_edit is not { } tb) return;
        var st = _editStepper; string text = tb.Text;
        _edit = null; _editStepper = null;
        Controls.Remove(tb);
        tb.Dispose();
        if (commit && st?.Edit != null && text.Trim().Length > 0) st.Edit(text.Trim());   // texte invalide : on garde l'ancienne valeur
        Invalidate();
    }

    int ChoiceWidth(Graphics g, Choice c) =>
        c.Options.Sum(o => TextRenderer.MeasureText(g, o, _fCtl, Size.Empty, TextFormatFlags.NoPadding).Width + S(24));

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
