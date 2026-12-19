using System.Drawing.Drawing2D;

namespace BgWatch;

/// <summary>
/// Fenêtre de réglages, dessinée à la main comme le panneau : rubriques à gauche (façon Paramètres de Windows),
/// options de la rubrique choisie à droite. Chaque changement s'applique et s'enregistre aussitôt.
/// </summary>
internal sealed class SettingsForm : Form
{
    public abstract record Row(string Title, string? Desc);
    public sealed record Toggle(string Title, string? Desc, Func<bool> Get, Action<bool> Set) : Row(Title, Desc);
    public sealed record Choice(string Title, string? Desc, string[] Options, Func<int> Get, Action<int> Set) : Row(Title, Desc);
    public sealed record Button(string Title, string? Desc, string Label, Action Click) : Row(Title, Desc);
    /// <summary>Ligne « Mises à jour » : la recherche, le téléchargement et le résultat s'affichent ici même.</summary>
    public sealed record UpdateRow(string Title, string Idle, Func<UpdateStatus?> Get, string Label, Action Click) : Row(Title, Idle);
    /// <summary>Valeur réglée par − / + (Maj+clic : pas plus grand). Step reçoit -1 ou +1 et l'état de Maj.</summary>
    public sealed record Stepper(string Title, string? Desc, Func<string> Value, Action<int, bool> Step) : Row(Title, Desc);
    /// <summary>Ligne d'information dont le texte change (ex. quota actuel) ; Accent : texte mis en avant à droite.</summary>
    public sealed record Info(string Title, Func<string> Live, Func<string?> Accent) : Row(Title, "");
    public sealed record Section(string Name, string Icon, Row[] Rows);

    readonly Section[] _sections;
    int _current;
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
        // Assez haut pour la rubrique la plus longue (les options ne défilent pas).
        int tallest = sections.Max(sec => S(66) + sec.Rows.Sum(RowHeight) + S(20));
        ClientSize = new Size(S(720), Math.Max(S(470), tallest));
        Open = this;
    }

    int _phase;

    public void ShowSection(int section)
    {
        _current = Math.Clamp(section, 0, _sections.Length - 1);
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Invalidate();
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
        _fTitle?.Dispose(); _fRow?.Dispose(); _fDesc?.Dispose(); _fNav?.Dispose(); _fIcon?.Dispose();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) Close();
        if (e.KeyCode is Keys.Down or Keys.PageDown && _current < _sections.Length - 1) { _current++; Invalidate(); }
        if (e.KeyCode is Keys.Up or Keys.PageUp && _current > 0) { _current--; Invalidate(); }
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
            int hit = AddHit(r, () => { _current = idx; Invalidate(); });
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

        // ── Options de la rubrique
        var sec = _sections[_current];
        int x = navW + S(8), w = ClientSize.Width - x - S(24);
        y = S(16);
        TextRenderer.DrawText(g, sec.Name, _fTitle, new Rectangle(x, y, w, S(36)), Theme.Text, One);
        y += S(50);
        foreach (var row in sec.Rows)
        {
            int h = RowHeight(row) - S(6);
            var r = new Rectangle(x, y, w, h);
            using (var p = Theme.RoundRect(r, S(6)))
            using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
            DrawRow(g, row, r);
            y += h + S(6);
        }
    }

    int RowHeight(Row row) => (row is UpdateRow ? S(112) : row.Desc != null ? S(62) : S(48)) + S(6);

    int AddHit(Rectangle r, Action click)
    {
        _hits.Add((r, click));
        return _hits.Count - 1;
    }

    void DrawUpdate(Graphics g, UpdateRow u, Rectangle r)
    {
        var st = u.Get();
        bool busy = st?.Kind == UpdateKind.Busy;
        int bw = TextRenderer.MeasureText(g, u.Label, _fRow, Size.Empty, TextFormatFlags.NoPadding).Width + S(28);
        int x = r.X + S(16), w = r.Width - S(32);
        TextRenderer.DrawText(g, u.Title, _fRow, new Rectangle(x, r.Y + S(14), w - bw - S(12), S(22)), Theme.Text, One);
        if (!busy)
        {
            var br = new Rectangle(r.Right - S(16) - bw, r.Y + S(10), bw, S(30));
            int hit = AddHit(br, u.Click);
            using var p = Theme.RoundRect(br, S(6));
            using var fill = new SolidBrush(hit == _hoverHit ? Theme.CardHover : Theme.Bg);
            g.FillPath(fill, p);
            using var pen = new Pen(Theme.Border, S(1));
            g.DrawPath(pen, p);
            TextRenderer.DrawText(g, u.Label, _fRow, br, Theme.Text, One | TextFormatFlags.HorizontalCenter);
        }
        var color = st?.Kind switch
        {
            null => Theme.Dim,
            UpdateKind.Error => Theme.IsLight ? Color.FromArgb(0xc4, 0x2b, 0x1c) : Color.FromArgb(0xff, 0x99, 0xa4),
            _ => Theme.Text,
        };
        string text = st?.Text ?? u.Idle;
        if (st is { Kind: UpdateKind.Busy, Percent: double pc }) text += $" · {pc:0} %";
        TextRenderer.DrawText(g, text, _fDesc, new Rectangle(x, r.Y + S(48), w, S(20)), color, One);
        if (st?.Detail is string d)
            TextRenderer.DrawText(g, d, _fDesc, new Rectangle(x, r.Y + S(68), w, S(20)), Theme.Dim, One);
        if (!busy) return;

        var track = new Rectangle(x, r.Y + S(95), w, S(5));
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
        if (row is UpdateRow u) { DrawUpdate(g, u, r); return; }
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
