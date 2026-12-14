using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace BgWatch;

/// <summary>Liste dessinée à la main : cartes des tâches en cours + lignes des tâches terminées.</summary>
internal sealed class JobListControl : Control
{
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<JobSnapshot> Running { get; set; } = [];
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<JobSnapshot> Finished { get; set; } = [];
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Phase { get; set; }

    /// <summary>Bandeau orange (Claude a changé) ; null = pas de bandeau.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? Warning { get; set; }
    public event Action? ReportClicked;
    Rectangle _reportButton;

    /// <summary>Tâches terminées aujourd'hui (la plus récente d'abord).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<JobSnapshot> Today { get; set; } = [];
    /// <summary>Tâches pour lesquelles l'utilisateur a demandé « préviens-moi quand elle finit ».</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlySet<string> Watched { get; set; } = new HashSet<string>();
    bool _todayExpanded;
    /// <summary>Historique du jour déplié (utilisé aussi par le rendu de test).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool TodayExpanded { get => _todayExpanded; set => _todayExpanded = value; }
    public event Action<JobSnapshot>? WatchToggled;
    public event Action? ClearTodayRequested;
    /// <summary>Le contenu a changé de hauteur (historique déplié/replié) : le panneau doit se redimensionner.</summary>
    public event Action? LayoutChanged;

    /// <summary>État de la mise à jour en cours (null = rien à montrer).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public UpdateStatus? UpdateState { get; set; }
    public event Action? UpdateDismissed;

    /// <summary>Panneau épinglé : il reste affiché même quand on clique ailleurs.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Pinned { get; set; }
    public event Action? PinToggled;
    Rectangle _pinButton, _gearButton;
    Point _mouse = new(-1, -1);
    int _hoverSub;
    public event Action? SettingsClicked;

    enum Kind { Header, Update, Warning, Empty, Card, Section, Row, TodayHeader, TodayRow }
    readonly record struct Item(Kind Kind, Rectangle Rect, JobSnapshot? Job);

    readonly List<Item> _items = new();
    readonly ToolTip _tip = new() { InitialDelay = 600, ReshowDelay = 200, AutoPopDelay = 15000, OwnerDraw = true };
    static readonly Font TipFont = new("Segoe UI", 8.25f);
    int _hover = -1;
    int _scrollY, _contentH;
    Font? _fHeader, _fTitle, _fText, _fSmall;
    int _fontDpi;

    public JobListControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Bg;
        _tipTimer.Tick += (_, _) => { _tipTimer.Stop(); ShowTipNow(); };
        // Infobulle sombre et compacte, assortie au panneau (au lieu du grand rectangle blanc de Windows).
        _tip.Popup += (_, e) =>
        {
            e.ToolTipSize = TipSize(_tipText ?? "");
        };
        _tip.Draw += (_, e) =>
        {
            using (var bg = new SolidBrush(Theme.Card)) e.Graphics.FillRectangle(bg, e.Bounds);
            using (var pen = new Pen(Theme.Faint(70))) e.Graphics.DrawRectangle(pen, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
            TextRenderer.DrawText(e.Graphics, e.ToolTipText, TipFont, new Rectangle(S(8), S(5), e.Bounds.Width - S(16), e.Bounds.Height - S(10)),
                Theme.Sub, TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.Top);
        };
    }

    int S(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    void EnsureFonts()
    {
        if (_fontDpi == DeviceDpi && _fHeader != null) return;
        _fontDpi = DeviceDpi;
        _fHeader?.Dispose(); _fTitle?.Dispose(); _fText?.Dispose(); _fSmall?.Dispose();
        // Polices en points : TextRenderer les met à l'échelle selon le DPI du contexte.
        _fHeader = new Font("Segoe UI Semibold", 11.5f);
        _fTitle = new Font("Segoe UI Semibold", 10f);
        _fText = new Font("Segoe UI", 9f);
        _fSmall = new Font("Segoe UI", 8.25f);
    }

    public int LayoutItems(int width)
    {
        _items.Clear();
        int pad = S(12), y = S(12), w = width - 2 * pad;
        _items.Add(new Item(Kind.Header, new Rectangle(pad, y, w, S(26)), null));
        y += S(26) + S(10);
        if (UpdateState != null)
        {
            int h = UpdateState.Detail != null ? S(76) : S(58);
            _items.Add(new Item(Kind.Update, new Rectangle(pad, y, w, h), null));
            y += h + S(10);
        }
        if (Warning != null)
        {
            EnsureFonts();
            int th = TextRenderer.MeasureText(Warning, _fText, new Size(w - S(28), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl).Height;
            int h = S(12) + th + S(10) + S(30) + S(12);
            _items.Add(new Item(Kind.Warning, new Rectangle(pad, y, w, h), null));
            y += h + S(10);
        }
        if (Running.Count == 0)
        {
            _items.Add(new Item(Kind.Empty, new Rectangle(pad, y, w, S(64)), null));
            y += S(64) + S(8);
        }
        foreach (var j in Running)
        {
            int ch = S(96) + (j.CommandText != null ? S(18) : 0);
            _items.Add(new Item(Kind.Card, new Rectangle(pad, y, w, ch), j));
            y += ch + S(8);
        }
        if (Finished.Count > 0 && !_todayExpanded)
        {
            y += S(4);
            _items.Add(new Item(Kind.Section, new Rectangle(pad, y, w, S(22)), null));
            y += S(24);
            foreach (var j in Finished)
            {
                _items.Add(new Item(Kind.Row, new Rectangle(pad, y, w, S(40)), j));
                y += S(40) + S(4);
            }
        }
        if (Today.Count > 0)
        {
            y += S(6);
            _items.Add(new Item(Kind.TodayHeader, new Rectangle(pad, y, w, S(32)), null));
            y += S(32) + S(6);
            if (_todayExpanded)
                foreach (var j in Today)
                {
                    int h = HasErrorLines(j) ? S(58) : S(40);
                    _items.Add(new Item(Kind.TodayRow, new Rectangle(pad, y, w, h), j));
                    y += h + S(4);
                }
        }
        _contentH = y + S(8);
        ClampScroll();
        return _contentH;
    }

    int MaxScroll => Math.Max(0, _contentH - Height);

    public void ClampScroll() => _scrollY = Math.Clamp(_scrollY, 0, MaxScroll);

    protected override void OnPaint(PaintEventArgs e)
    {
        EnsureFonts();
        if (_items.Count == 0) LayoutItems(Width);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Bg);
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var r = it.Rect;
            r.Offset(0, -_scrollY);
            if (r.Bottom < 0 || r.Top > Height) continue;
            switch (it.Kind)
            {
                case Kind.Header:
                    TextRenderer.DrawText(g, L.T("En arrière-plan", "In the background"), _fHeader, r, Theme.Text, One | TextFormatFlags.Left);
                    // Bouton d'épingle à droite, le nombre de tâches juste avant.
                    _pinButton = new Rectangle(r.Right - S(30), r.Y - S(2), S(30), S(30));
                    _gearButton = new Rectangle(_pinButton.X - S(34), _pinButton.Y, S(30), S(30));
                    DrawPin(g, _pinButton, _pinButton.Contains(_mouse));
                    DrawGear(g, _gearButton, _gearButton.Contains(_mouse));
                    string cnt = Running.Count switch { 0 => "", 1 => L.T("1 en cours", "1 running"), var n => L.T($"{n} en cours", $"{n} running") };
                    TextRenderer.DrawText(g, cnt, _fSmall, new Rectangle(r.X, r.Y, r.Width - S(74), r.Height), Theme.Sub, One | TextFormatFlags.Right);
                    break;

                case Kind.Update:
                    DrawUpdate(g, r);
                    break;

                case Kind.Warning:
                    DrawWarning(g, r);
                    break;

                case Kind.Empty:
                    using (var path = Theme.RoundRect(r, S(8)))
                    using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, path);
                    TextRenderer.DrawText(g, L.T("Rien ne tourne en arrière-plan", "Nothing running in the background"), _fText, r, Theme.Sub,
                        One | TextFormatFlags.HorizontalCenter);
                    break;

                case Kind.Card:
                    DrawCard(g, r, it.Job!, i == _hover);
                    break;

                case Kind.Section:
                    TextRenderer.DrawText(g, L.T("Vient de se terminer", "Just finished"), _fSmall, r, Theme.Dim, One | TextFormatFlags.Left);
                    break;

                case Kind.Row:
                    DrawRow(g, r, it.Job!, i == _hover);
                    break;

                case Kind.TodayHeader:
                    DrawTodayHeader(g, r, i == _hover);
                    break;

                case Kind.TodayRow:
                    DrawRow(g, r, it.Job!, i == _hover, withTime: true);
                    break;
            }
        }

        // Indicateur de défilement fin, façon Windows 11 (pas de barre de défilement classique).
        if (MaxScroll > 0)
        {
            int track = Height - S(16);
            int thumb = Math.Max(S(28), track * Height / _contentH);
            int ty = S(8) + (int)((long)(track - thumb) * _scrollY / MaxScroll);
            using var tp = Theme.RoundRect(new Rectangle(Width - S(7), ty, S(4), thumb), S(2));
            using var tb = new SolidBrush(Theme.Faint(110));
            g.FillPath(tb, tp);
        }
    }

    void DrawCard(Graphics g, Rectangle r, JobSnapshot j, bool hover)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        using (var path = Theme.RoundRect(r, S(8)))
        using (var b = new SolidBrush(hover ? Theme.CardHover : Theme.Card)) g.FillPath(b, path);

        int x = r.X + S(14), cw = r.Width - S(28), y = r.Y + S(10);
        double? pct = j.Progress?.Percent;

        string right = Fmt.Clock(j.Duration);
        var rightSize = TextRenderer.MeasureText(g, right, _fText, Size.Empty, TextFormatFlags.NoPadding);
        bool estimated = j.Progress?.Estimated == true;
        string pctText = pct is double p ? (estimated ? "≈ " : "") + Fmt.Percent(p) : "";
        var accent = estimated ? Color.FromArgb(160, Theme.Accent) : Theme.Accent;
        var pctSize = pctText.Length > 0 ? TextRenderer.MeasureText(g, pctText, _fTitle, Size.Empty, TextFormatFlags.NoPadding) : Size.Empty;

        int titleW = cw - rightSize.Width - pctSize.Width - S(pctText.Length > 0 ? 24 : 12);
        bool watched = Watched.Contains(j.Key);
        if (watched)
        {
            // Cloche : « préviens-moi quand elle finit » (police d'icônes de Windows 10/11).
            using var icons = new Font("Segoe MDL2 Assets", 9f);
            TextRenderer.DrawText(g, "\uEA8F", icons, new Rectangle(x, y, S(18), S(22)), Theme.Warn, One | TextFormatFlags.Left);
            x += S(20); titleW -= S(20);
        }
        TextRenderer.DrawText(g, j.DisplayTitle, _fTitle, new Rectangle(x, y, titleW, S(22)), Theme.Text, One | TextFormatFlags.Left);
        if (watched) x -= S(20);
        TextRenderer.DrawText(g, right, _fText, new Rectangle(x, y, cw, S(22)), Theme.Dim, One | TextFormatFlags.Right);
        if (pctText.Length > 0)
            TextRenderer.DrawText(g, pctText, _fTitle, new Rectangle(x, y, cw - rightSize.Width - S(10), S(22)), accent, One | TextFormatFlags.Right);
        y += S(24);
        // La commande, juste sous l'étiquette : on sait toujours ce qui tourne exactement.
        if (j.CommandText is string cmdText)
        {
            TextRenderer.DrawText(g, cmdText, _fSmall, new Rectangle(x, y, cw, S(16)), Theme.Dim, One | TextFormatFlags.Left);
            y += S(18);
        }
        y += S(4);

        // Barre de progression
        var bar = new Rectangle(x, y, cw, S(4));
        using (var tp = Theme.RoundRect(bar, S(2)))
        using (var tb = new SolidBrush(Theme.Track)) g.FillPath(tb, tp);
        using (var ab = new SolidBrush(accent))
        {
            if (j.ServerUrl != null && pct == null)
            {
                // Serveur de développement : il tourne jusqu'à ce qu'on l'arrête, pas de barre qui défile sans fin.
                using var ok = new SolidBrush(Color.FromArgb(120, Theme.Ok));
                using var fp = Theme.RoundRect(bar, S(2));
                g.FillPath(ok, fp);
            }
            else if (pct is double v)
            {
                int fw = Math.Max(S(4), (int)(cw * v / 100));
                using var fp = Theme.RoundRect(new Rectangle(x, y, fw, bar.Height), S(2));
                g.FillPath(ab, fp);
            }
            else
            {
                int seg = cw / 4, span = cw + seg;
                int off = Phase * S(7) % span - seg;
                var old = g.Clip;
                g.SetClip(bar);
                using var sp = Theme.RoundRect(new Rectangle(x + off, y, seg, bar.Height), S(2));
                g.FillPath(ab, sp);
                g.Clip = old;
            }
        }
        y += S(12);

        string detail = (j.ServerUrl != null ? L.T("En écoute sur ", "Listening on ") + j.ServerUrl : null)
            ?? j.Progress?.Line
            ?? (j.IsBuiltin && !(j.FromClaude && !j.CommandLine.StartsWith('('))
                ? L.T("Commande interne du shell", "Built-in shell command")
                : j.CommandLine.Split('\n', 2)[0].Trim());
        TextRenderer.DrawText(g, detail, _fText, new Rectangle(x, y, cw, S(20)), Theme.Sub, One | TextFormatFlags.Left);
        y += S(22);

        var parts = new List<string>();
        if (j.Progress?.Speed is string sp1) parts.Add(sp1);
        if (j.Progress?.Eta is string eta)
            parts.Add(eta.StartsWith('≈') ? L.T("reste ", "ETA ") + eta
                    : char.IsDigit(eta[0]) ? L.T("reste ", "ETA ") + eta : eta);
        if (estimated && pct != null) parts.Add(L.T("estimation", "estimate"));
        parts.Add("CPU " + Math.Round(j.CpuPercent).ToString(L.Culture) + (L.Fr ? " %" : "%"));
        parts.Add("RAM " + Fmt.Bytes(j.MemoryBytes));
        if (j.IoBytesPerSec >= 1024) parts.Add(L.T("E/S ", "I/O ") + Fmt.Bytes(j.IoBytesPerSec) + "/s");
        if (j.ProcessCount > 1) parts.Add(L.T($"{j.ProcessCount} processus", $"{j.ProcessCount} processes"));
        parts.Add(j.ShellName);
        TextRenderer.DrawText(g, string.Join("  ·  ", parts), _fSmall, new Rectangle(x, y, cw, S(18)), Theme.Dim, One | TextFormatFlags.Left);
    }

    void DrawGear(Graphics g, Rectangle r, bool hover)
    {
        if (hover)
        {
            using var p = Theme.RoundRect(r, S(6));
            using var b = new SolidBrush(Theme.CardHover);
            g.FillPath(b, p);
        }
        using var icons = new Font("Segoe MDL2 Assets", 10f);
        TextRenderer.DrawText(g, "\uE713", icons, r, Theme.Sub,
            TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    void DrawPin(Graphics g, Rectangle r, bool hover)
    {
        if (Pinned || hover)
        {
            using var p = Theme.RoundRect(r, S(6));
            using var b = new SolidBrush(Pinned ? Color.FromArgb(60, Theme.Accent) : Theme.CardHover);
            g.FillPath(b, p);
        }
        // Police d'icônes de Windows : E718 = épingle, E840 = épinglé.
        using var icons = new Font("Segoe MDL2 Assets", 10f);
        TextRenderer.DrawText(g, Pinned ? "\uE840" : "\uE718", icons, r, Pinned ? Theme.Accent : Theme.Sub,
            TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    void DrawUpdate(Graphics g, Rectangle r)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        var st = UpdateState!;
        var color = st.Kind switch { UpdateKind.Error => Theme.Err, UpdateKind.Done => Theme.Ok, _ => Theme.Accent };
        using (var path = Theme.RoundRect(r, S(8)))
        using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, path);
        using (var path = Theme.RoundRect(new Rectangle(r.X, r.Y, S(4), r.Height), S(2)))
        using (var b = new SolidBrush(color)) g.FillPath(b, path);

        int x = r.X + S(16), cw = r.Width - S(30), y = r.Y + S(10);
        string right = st.Percent is double p && st.Kind == UpdateKind.Busy ? Fmt.Percent(p) : "";
        TextRenderer.DrawText(g, st.Text, _fTitle, new Rectangle(x, y, cw - S(60), S(22)), Theme.Text, One | TextFormatFlags.Left);
        if (right.Length > 0) TextRenderer.DrawText(g, right, _fTitle, new Rectangle(x, y, cw, S(22)), color, One | TextFormatFlags.Right);
        y += S(28);

        if (st.Kind == UpdateKind.Busy)
        {
            var bar = new Rectangle(x, y, cw, S(4));
            using (var tp = Theme.RoundRect(bar, S(2)))
            using (var tb = new SolidBrush(Theme.Track)) g.FillPath(tb, tp);
            using var ab = new SolidBrush(color);
            if (st.Percent is double v)
            {
                using var fp = Theme.RoundRect(new Rectangle(x, y, Math.Max(S(4), (int)(cw * v / 100)), bar.Height), S(2));
                g.FillPath(ab, fp);
            }
            else
            {
                int seg = cw / 4, span = cw + seg, off = Phase * S(7) % span - seg;
                var old = g.Clip;
                g.SetClip(bar);
                using var sp = Theme.RoundRect(new Rectangle(x + off, y, seg, bar.Height), S(2));
                g.FillPath(ab, sp);
                g.Clip = old;
            }
            y += S(12);
        }
        else y += S(2);

        if (st.Detail != null)
            TextRenderer.DrawText(g, st.Detail, _fSmall, new Rectangle(x, y, cw, S(18)),
                st.Kind == UpdateKind.Error ? Color.FromArgb(200, Theme.Err) : Theme.Dim, One | TextFormatFlags.Left);
    }

    void DrawWarning(Graphics g, Rectangle r)
    {
        using (var path = Theme.RoundRect(r, S(8)))
        using (var b = new SolidBrush(Theme.WarnBg)) g.FillPath(b, path);
        using (var path = Theme.RoundRect(new Rectangle(r.X, r.Y, S(4), r.Height), S(2)))
        using (var b = new SolidBrush(Theme.Warn)) g.FillPath(b, path);

        var text = new Rectangle(r.X + S(14), r.Y + S(12), r.Width - S(28), r.Height - S(12) - S(52));
        TextRenderer.DrawText(g, Warning, _fText, text, Theme.Text,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);

        string label = L.T("Signaler le problème", "Report the problem");
        var sz = TextRenderer.MeasureText(g, label, _fTitle, Size.Empty, TextFormatFlags.NoPadding);
        _reportButton = new Rectangle(r.X + S(14), r.Bottom - S(12) - S(30), sz.Width + S(28), S(30));
        _reportButton.Offset(0, 0);
        using (var bp = Theme.RoundRect(_reportButton, S(6)))
        using (var bb = new SolidBrush(Theme.Warn)) g.FillPath(bb, bp);
        TextRenderer.DrawText(g, label, _fTitle, _reportButton, Theme.OnWarn,
            TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        if (Warning != null && _reportButton.Contains(e.Location)) { ReportClicked?.Invoke(); return; }
        int h = HitTest(e.Location);
        if (h >= 0 && _items[h].Kind == Kind.Header)
        {
            if (_gearButton.Contains(e.Location)) SettingsClicked?.Invoke(); else PinToggled?.Invoke();
            return;
        }
        if (h >= 0 && _items[h].Kind == Kind.Update && UpdateState?.Kind != UpdateKind.Busy) { UpdateDismissed?.Invoke(); return; }
        if (h >= 0 && _items[h].Kind == Kind.TodayHeader)
        {
            _todayExpanded = !_todayExpanded;
            LayoutChanged?.Invoke();
        }
    }

    /// <summary>« 16:05 » aujourd'hui, « hier 16:05 », sinon « 12/12 16:05 ».</summary>
    internal static string WhenText(DateTime t) =>
        t.Date == DateTime.Today ? t.ToString("HH:mm")
        : t.Date == DateTime.Today.AddDays(-1) ? L.T("hier ", "yesterday ") + t.ToString("HH:mm")
        : t.ToString(L.Fr ? "dd/MM HH:mm" : "MM/dd HH:mm");

    static bool HasErrorLines(JobSnapshot j) => Fmt.IsRealFailure(j) && j.LastLines is { Length: > 0 };

    void DrawTodayHeader(Graphics g, Rectangle r, bool hover)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        using (var path = Theme.RoundRect(r, S(8)))
        using (var b = new SolidBrush(hover ? Theme.CardHover : Theme.Row)) g.FillPath(b, path);
        int failed = Today.Count(Fmt.IsRealFailure);
        bool onlyToday = Today.All(t => (t.EndedAt ?? t.StartedAt).Date == DateTime.Today);
        string head = onlyToday ? L.T("Aujourd'hui", "Today") : L.T("Historique", "History");
        string text = L.T($"{head}  ·  {Today.Count} terminée{(Today.Count > 1 ? "s" : "")}", $"{head}  ·  {Today.Count} finished")
            + (failed > 0 ? L.T($"  ·  {failed} en échec", $"  ·  {failed} failed") : "");
        TextRenderer.DrawText(g, text, _fText, new Rectangle(r.X + S(14), r.Y, r.Width - S(50), r.Height), failed > 0 ? Theme.Sub : Theme.Dim, One | TextFormatFlags.Left);
        // Chevron
        using var pen = new Pen(Theme.Sub, S(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        int cx = r.Right - S(22), cy = r.Y + r.Height / 2, k = S(4);
        if (_todayExpanded) g.DrawLines(pen, new[] { new Point(cx - k, cy + k / 2), new Point(cx, cy - k / 2), new Point(cx + k, cy + k / 2) });
        else g.DrawLines(pen, new[] { new Point(cx - k, cy - k / 2), new Point(cx, cy + k / 2), new Point(cx + k, cy - k / 2) });
    }

    void DrawRow(Graphics g, Rectangle r, JobSnapshot j, bool hover, bool withTime = false)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        using (var path = Theme.RoundRect(r, S(8)))
        using (var b = new SolidBrush(hover ? Theme.CardHover : Theme.Row)) g.FillPath(b, path);

        var color = j.State switch
        {
            JobState.Succeeded => Theme.Ok,
            JobState.Failed => Fmt.IsInterrupted(j) ? Theme.Warn : Theme.Err,
            _ => Theme.Dim,
        };
        var line = new Rectangle(r.X, r.Y, r.Width, S(40));
        int d = S(8);
        using (var b = new SolidBrush(color)) g.FillEllipse(b, r.X + S(14), line.Y + (line.Height - d) / 2, d, d);

        string when = withTime ? WhenText(j.EndedAt ?? DateTime.Now) : Fmt.Ago(j.EndedAt ?? DateTime.Now);
        string right = $"{Fmt.Exit(j)}  ·  {Fmt.Duration(j.Duration)}  ·  {when}";
        var rs = TextRenderer.MeasureText(g, right, _fSmall, Size.Empty, TextFormatFlags.NoPadding);
        int x = r.X + S(32), cw = r.Width - S(46);
        TextRenderer.DrawText(g, j.DisplayTitle, _fText, new Rectangle(x, line.Y, cw - rs.Width - S(10), line.Height), Theme.Sub, One | TextFormatFlags.Left);
        TextRenderer.DrawText(g, right, _fSmall, new Rectangle(x, line.Y, cw, line.Height), color == Theme.Dim ? Theme.Dim : color, One | TextFormatFlags.Right);

        // Échec : la dernière ligne affichée par la commande, pour comprendre sans rouvrir le terminal.
        if (withTime && HasErrorLines(j))
            TextRenderer.DrawText(g, j.LastLines![^1], _fSmall, new Rectangle(x, r.Y + S(34), cw, S(18)),
                Color.FromArgb(200, Theme.Err), One | TextFormatFlags.Left);
    }

    /// <summary>
    /// Infobulle courte : une commande de Claude peut faire des dizaines de lignes et couvrirait l'écran.
    /// Au plus 4 lignes de 100 caractères ; la commande complète se copie par clic droit.
    /// </summary>
    internal static string TipText(string command)
    {
        const int MaxLines = 3, Width = 60;
        // Coupe entre les mots, à environ 60 caractères ; au plus 3 lignes.
        var wrapped = new List<string>();
        foreach (var raw in command.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            while (line.Length > Width)
            {
                int cut = line.LastIndexOf(' ', Width);
                if (cut < Width / 2) cut = Width;
                wrapped.Add(line[..cut].TrimEnd());
                line = line[cut..].TrimStart();
            }
            if (line.Length > 0) wrapped.Add(line);
        }
        if (wrapped.Count <= MaxLines) return string.Join("\n", wrapped);
        var shown = wrapped.Take(MaxLines).ToList();
        shown[^1] = (shown[^1].Length > Width - 2 ? shown[^1][..(Width - 2)] : shown[^1]) + " …";
        shown.Add(L.T("Clic droit → Copier la ligne de commande", "Right-click → Copy command line"));
        return string.Join("\n", shown);
    }

    int HitTest(Point p)
    {
        p.Offset(0, _scrollY);
        for (int i = 0; i < _items.Count; i++)
            if ((_items[i].Job != null || _items[i].Kind is Kind.TodayHeader or Kind.Header or Kind.Update) && _items[i].Rect.Contains(p))
            {
                var drawn = new Point(p.X, p.Y - _scrollY);
                if (_items[i].Kind == Kind.Header && !_pinButton.Contains(drawn) && !_gearButton.Contains(drawn)) continue;
                return i;
            }
        return -1;
    }

    // ── Infobulle ────────────────────────────────────────────────────────────────────────────────────
    // Affichée À CÔTÉ du panneau (à gauche), alignée sur l'élément survolé, jamais sous le curseur :
    // une infobulle sous la souris lui « vole » le survol, disparaît, réapparaît… et clignote.
    readonly System.Windows.Forms.Timer _tipTimer = new() { Interval = 450 };
    string? _tipText;
    int _tipItem = -1;

    Size TipSize(string text)
    {
        var sz = TextRenderer.MeasureText(text, TipFont, Size.Empty, TextFormatFlags.NoPrefix);
        return new Size(sz.Width + S(16), sz.Height + S(10));
    }

    void ScheduleTip(int item, string? text)
    {
        HideTip();
        if (item < 0 || string.IsNullOrEmpty(text)) return;
        _tipItem = item;
        _tipText = text;
        _tipTimer.Start();
    }

    void ShowTipNow()
    {
        if (_tipText == null || _tipItem < 0 || _tipItem >= _items.Count || !Visible) return;
        var r = _items[_tipItem].Rect;
        r.Offset(0, -_scrollY);
        var size = TipSize(_tipText);
        var screenLeft = PointToScreen(Point.Empty).X;
        var area = Screen.FromControl(this).WorkingArea;
        // À gauche du panneau ; s'il n'y a pas la place, au-dessus de l'élément (toujours hors du curseur).
        var pos = screenLeft - size.Width - S(10) >= area.Left
            ? new Point(-size.Width - S(10), Math.Max(0, r.Top))
            : new Point(r.Left, r.Top - size.Height - S(4));
        _tip.Show(_tipText, this, pos, 15000);
    }

    void HideTip()
    {
        _tipTimer.Stop();
        _tipItem = -1;
        _tipText = null;
        _tip.Hide(this);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) HideTip();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        HideTip();
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _mouse = e.Location;
        int h = HitTest(e.Location);
        // Dans l'en-tête, passer de l'épingle à la roue dentée change d'élément survolé.
        int sub = h >= 0 && _items[h].Kind == Kind.Header ? (_gearButton.Contains(e.Location) ? 2 : 1) : 0;
        if (h == _hover && sub == _hoverSub) return;
        _hoverSub = sub;
        _hover = h;
        string? tip = h >= 0 && _items[h].Job is { } hj ? TipText(hj.CommandLine)
            : h >= 0 && _items[h].Kind == Kind.Header && _gearButton.Contains(e.Location) ? L.T("Réglages", "Settings")
            : h >= 0 && _items[h].Kind == Kind.Header
                ? (Pinned ? L.T("Désépingler : le panneau se fermera quand vous cliquerez ailleurs", "Unpin: the panel will close when you click elsewhere")
                          : L.T("Épingler : le panneau reste affiché", "Pin: keep the panel open"))
                : null;
        ScheduleTip(h, tip);
        Cursor = h >= 0 && (_items[h].Kind is Kind.TodayHeader or Kind.Header
                            || (_items[h].Kind == Kind.Update && UpdateState?.Kind != UpdateKind.Busy)) ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _mouse = new Point(-1, -1);
        HideTip();
        if (_hover != -1) { _hover = -1; Invalidate(); }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        HideTip();
        if (MaxScroll > 0)
        {
            _scrollY = Math.Clamp(_scrollY - e.Delta * S(60) / 120, 0, MaxScroll);
            _hover = HitTest(e.Location);
            Invalidate();
        }
        base.OnMouseWheel(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Right) return;
        int h = HitTest(e.Location);
        if (h < 0) return;
        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = true };
        if (_items[h].Kind is Kind.Header or Kind.Update) { menu.Dispose(); return; }
        if (_items[h].Kind == Kind.TodayHeader)
            menu.Items.Add(L.T("Effacer l'historique du jour", "Clear today's history"), null, (_, _) => ClearTodayRequested?.Invoke());
        else
        {
            var job = _items[h].Job!;
            if (job.State == JobState.Running)
                menu.Items.Add(new ToolStripMenuItem(L.T("Me prévenir quand elle se termine", "Notify me when it finishes"), null,
                    (_, _) => WatchToggled?.Invoke(job)) { Checked = Watched.Contains(job.Key), CheckOnClick = true });
            menu.Items.Add(L.T("Copier la ligne de commande", "Copy command line"), null, (_, _) => Clipboard.SetText(job.CommandLine));
            if (job.LastLines is { Length: > 0 } ll)
                menu.Items.Add(L.T("Copier les dernières lignes", "Copy last lines"), null, (_, _) => Clipboard.SetText(string.Join(Environment.NewLine, ll)));
            if (job.State == JobState.Running && !job.IsBuiltin)
                menu.Items.Add(L.T("Arrêter le processus…", "Stop process…"), null, (_, _) => Kill(job));
        }
        foreach (ToolStripItem i in menu.Items) i.ForeColor = Theme.Text;
        TrayApp.KeepOpenOnToggle(menu);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(this, e.Location);
    }

    static void Kill(JobSnapshot job)
    {
        var res = MessageBox.Show(L.T($"Arrêter « {job.Title} » (PID {job.Pid}) et tous ses sous-processus ?", $"Stop \"{job.Title}\" (PID {job.Pid}) and all its child processes?"),
            "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (res != DialogResult.Yes) return;
        try
        {
            using var p = Process.GetProcessById((int)job.Pid);
            if (Math.Abs((p.StartTime - job.StartedAt).TotalSeconds) > 2)
            {
                MessageBox.Show(L.T("Ce processus s'est déjà terminé.", "This process has already exited."), "BgWatch");
                return;
            }
            p.Kill(entireProcessTree: true);
        }
        catch (ArgumentException) { /* déjà terminé */ }
        catch (Exception ex) { MessageBox.Show(L.T("Impossible d'arrêter le processus : ", "Could not stop the process: ") + ex.Message, "BgWatch"); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tip.Dispose();
            _tipTimer.Dispose();
            _fHeader?.Dispose(); _fTitle?.Dispose(); _fText?.Dispose(); _fSmall?.Dispose();
        }
        base.Dispose(disposing);
    }
}
