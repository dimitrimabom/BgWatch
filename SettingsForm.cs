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
    public sealed record Button(string Title, string? Desc, string Label, Action Click) : Row(Title, Desc);
    /// <summary>Ligne « Mises à jour » : la recherche, le téléchargement et le résultat s'affichent ici même.</summary>
    /// <summary>Valeur réglée par − / + (Maj+clic : pas plus grand). Step reçoit -1 ou +1 et l'état de Maj.</summary>
    public sealed record Stepper(string Title, string? Desc, Func<string> Value, Action<int, bool> Step) : Row(Title, Desc);
    /// <summary>Ligne d'information dont le texte change (ex. quota actuel) ; Accent : texte mis en avant à droite.</summary>
    public sealed record Info(string Title, Func<string> Live, Func<string?> Accent) : Row(Title, "");
    /// <summary>Sous-titre dans une rubrique (ex. un agent dans « Quota »), sans carte.</summary>
    public sealed record Heading(string Title) : Row(Title, null);
    public sealed record Section(string Name, string Icon, Row[] Rows);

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
        _scroll = _target = Math.Min(SectionTop(_current), MaxScroll);
        Open = this;
    }

    // ── Page unique : position de chaque rubrique ──────────────────────────────────────────────────
    const int TopPad = 16, SectionHead = 50, SectionGap = 28;

    int SectionHeight(Section s) => S(SectionHead) + s.Rows.Sum(RowHeight);

    /// <summary>Haut de la rubrique i dans la page (avant défilement).</summary>
    int SectionTop(int i)
    {
        int y = S(TopPad);
        for (int k = 0; k < i; k++) y += SectionHeight(_sections[k]) + S(SectionGap);
        return y - S(TopPad);
    }

    /// <summary>
    /// Hauteur de la page. Un vide en bas laisse la dernière rubrique remonter jusqu'en haut : chaque clic à gauche
    /// amène sa rubrique en haut, et l'onglet actif suit toujours ce qui est en haut.
    /// </summary>
    int ContentHeight => SectionTop(_sections.Length - 1) + Math.Max(ClientSize.Height, SectionHeight(_sections[^1]) + S(TopPad) * 2);

    int MaxScroll => Math.Max(0, ContentHeight - ClientSize.Height);

    /// <summary>Rubrique active : la dernière dont le titre est passé sous le haut de la page (avec un peu d'avance).</summary>
    void UpdateCurrent()
    {
        int cur = 0;
        for (int i = 0; i < _sections.Length; i++)
            if (SectionTop(i) <= _scroll + S(40)) cur = i;
        _current = cur;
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
        ScrollTo(SectionTop(Math.Clamp(section, 0, _sections.Length - 1)));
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
        for (int i = 0; i < _sections.Length; i++)
        {
            var r = new Rectangle(S(10), y, navW - S(20), S(38));
            int idx = i;
            int hit = AddHit(r, () => ScrollTo(SectionTop(idx)));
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
            y += S(42);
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
        for (int si = 0; si < _sections.Length; si++)
        {
            var sec = _sections[si];
            y = S(TopPad) + SectionTop(si) - _scroll;
            if (y > ClientSize.Height || y + SectionHeight(sec) < 0) continue;
            TextRenderer.DrawText(g, sec.Name, _fTitle, new Rectangle(x, y, w, S(36)), Theme.Text, One);
            y += S(SectionHead);
            foreach (var row in sec.Rows)
            {
                if (row.Visible?.Invoke() == false) continue;
                int h = RowHeight(row) - S(6);
                var r = new Rectangle(x, y, w, h);
                if (r.Bottom > 0 && r.Top < ClientSize.Height)
                {
                    if (row is Heading hd)
                        TextRenderer.DrawText(g, hd.Title, _fNav, new Rectangle(x + S(4), r.Y + S(4), w, h - S(4)), Theme.Sub, One);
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

    int RowHeight(Row row) => row.Visible?.Invoke() == false ? 0 : (row is Heading ? S(30) : row.Desc != null ? S(62) : S(48)) + S(6);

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
            : waiting != null && st == null ? Theme.Accent : Theme.Text;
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
        int controlW = row switch
        {
            Toggle => S(44),
            Stepper => S(172),
            Info i when i.Accent() is string a => TextRenderer.MeasureText(g, a, _fRow).Width + S(8),
            Choice c => ChoiceWidth(g, c),
            Button b => TextRenderer.MeasureText(g, b.Label, _fRow, Size.Empty, TextFormatFlags.NoPadding).Width + S(28),
            _ => 0,
        };
        var text = new Rectangle(r.X + S(16), r.Y, r.Width - controlW - S(44), r.Height);
        if (row.Desc != null)
        {
            TextRenderer.DrawText(g, row.Title, _fRow, new Rectangle(text.X, r.Y + S(10), text.Width, S(22)), Theme.Text, One);
            TextRenderer.DrawText(g, row.Desc, _fDesc, new Rectangle(text.X, r.Y + S(32), text.Width, S(20)), Theme.Dim, One);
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
                int hit = AddHit(br, b.Click);
                using (var p = Theme.RoundRect(br, S(6)))
                {
                    using var fill = new SolidBrush(hit == _hoverHit ? Theme.CardHover : Theme.Bg);
                    g.FillPath(fill, p);
                    using var pen = new Pen(Theme.Border, S(1));
                    g.DrawPath(pen, p);
                }
                TextRenderer.DrawText(g, b.Label, _fRow, br, Theme.Text, One | TextFormatFlags.HorizontalCenter);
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
