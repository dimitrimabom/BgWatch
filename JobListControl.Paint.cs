using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace BgWatch;

internal sealed partial class JobListControl : Control
{
    protected override void OnPaint(PaintEventArgs e)
    {
        EnsureFonts();
        if (_items.Count == 0) LayoutItems(Width);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Bg);
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

        _chipClaude = _chipTerminal = _chipFailed = _searchBox = Rectangle.Empty;
        bool searchShown = false;
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var r = it.Rect;
            r.Offset(0, -_scrollY);
            if (r.Bottom < 0 || r.Top > Height) continue;
            if (it.Kind == Kind.HistFilter) { searchShown = DrawHistFilter(g, r); continue; }
            switch (it.Kind)
            {
                case Kind.Header:
                    TextRenderer.DrawText(g, L.T("En arrière-plan", "In the background"), _fHeader, r, Theme.Text, One | TextFormatFlags.Left);
                    // Bouton d'épingle à droite, le nombre de tâches juste avant.
                    _pinButton = new Rectangle(r.Right - S(30), r.Y - S(2), S(30), S(30));
                    _gearButton = new Rectangle(_pinButton.X - S(34), _pinButton.Y, S(30), S(30));
                    // Le bouton ⬇ n'apparaît que lorsqu'une nouvelle version attend.
                    _updateButton = UpdateAvailable != null ? new Rectangle(_gearButton.X - S(34), _pinButton.Y, S(30), S(30)) : Rectangle.Empty;
                    DrawPin(g, _pinButton, _pinButton.Contains(_mouse));
                    DrawGear(g, _gearButton, _gearButton.Contains(_mouse));
                    if (!_updateButton.IsEmpty) DrawUpdateButton(g, _updateButton, _updateButton.Contains(_mouse));
                    string cnt = Running.Count switch { 0 => "", 1 => L.T("1 en cours", "1 running"), var n => L.T($"{n} en cours", $"{n} running") };
                    TextRenderer.DrawText(g, cnt, _fSmall, new Rectangle(r.X, r.Y, r.Width - S(_updateButton.IsEmpty ? 74 : 108), r.Height), Theme.Sub, One | TextFormatFlags.Right);
                    break;

                case Kind.Waiting:
                    DrawWaiting(g, r, Waiting[it.Index]);
                    break;

                case Kind.Quota:
                    DrawQuota(g, r, Quotas[it.Index], i == _hover, i == 0 || _items[i - 1].Kind != Kind.Quota, i + 1 >= _items.Count || _items[i + 1].Kind != Kind.Quota);
                    break;

                case Kind.Advice:
                    if (_advice != null) DrawAdvice(g, r, _advice);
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

                case Kind.Group:
                    DrawGroup(g, r, _groups[it.Index]);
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

                case Kind.HistDay:
                    DrawHistDay(g, r, _hist[it.Index]);
                    break;

                case Kind.HistProject:
                    DrawHistProject(g, r, _hist[it.Index], i == _hover);
                    break;

                case Kind.HistEmpty:
                    TextRenderer.DrawText(g, _filter.Narrowing ? L.T("Aucun résultat", "No results") : L.T("Aucun échec dans l'historique", "No failures in the history"), _fText, r, Theme.Dim,
                        One | TextFormatFlags.HorizontalCenter);
                    break;

                case Kind.HistMerged:
                    DrawRow(g, r, it.Job!, i == _hover, withTime: true, merged: _hist[it.Index]);
                    break;

                case Kind.TodayRow:
                    DrawRow(g, r, it.Job!, i == _hover, withTime: true, child: _hist.Count > it.Index && _hist[it.Index].Child);
                    break;
            }
        }

        if (!searchShown && _search.Visible)
        {
            if (_search.Focused) Focus();
            _search.Visible = false;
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
        bool chained = Chained.ContainsKey(j.Key);
        int shift = 0;
        if (watched || chained)
        {
            // Cloche : « préviens-moi quand elle finit » ; maillon : une commande suit (police d'icônes de Windows 10/11).
            using var icons = new Font("Segoe MDL2 Assets", 9f);
            if (watched) { TextRenderer.DrawText(g, "\uEA8F", icons, new Rectangle(x + shift, y, S(18), S(22)), Theme.Warn, One | TextFormatFlags.Left); shift += S(20); }
            if (chained) { TextRenderer.DrawText(g, "\uE71B", icons, new Rectangle(x + shift, y, S(18), S(22)), Theme.Accent, One | TextFormatFlags.Left); shift += S(20); }
            x += shift; titleW -= shift;
        }
        TextRenderer.DrawText(g, j.DisplayTitle, _fTitle, new Rectangle(x, y, titleW, S(22)), Theme.Text, One | TextFormatFlags.Left);
        x -= shift;
        TextRenderer.DrawText(g, right, _fText, new Rectangle(x, y, cw, S(22)), Theme.Dim, One | TextFormatFlags.Right);
        if (pctText.Length > 0)
            TextRenderer.DrawText(g, pctText, _fTitle, new Rectangle(x, y, cw - rightSize.Width - S(10), S(22)), accent, One | TextFormatFlags.Right);
        y += S(28);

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

        // Une seule ligne d'information (2.11) : le reste (commande, CPU, mémoire, E/S) est dans l'infobulle.
        bool stuck = j.IsStuck(StuckMinutes, DateTime.Now);
        string detail = stuck
            ? L.T($"Aucune activité depuis {Fmt.Duration(DateTime.Now - j.IdleSince!.Value)} — peut-être bloquée",
                  $"No activity for {Fmt.Duration(DateTime.Now - j.IdleSince!.Value)} — maybe stuck")
            : (j.ServerUrl != null ? L.T("En écoute sur ", "Listening on ") + j.ServerUrl : null)
              ?? SpeedAndEta(j, pct != null && estimated)
              ?? j.Progress?.Line
              ?? (j.IsBuiltin && !(j.FromClaude && !j.CommandLine.StartsWith('('))
                  ? L.T("Commande interne du shell", "Built-in shell command")
                  : j.CommandLine.Split('\n', 2)[0].Trim());
        TextRenderer.DrawText(g, detail, _fSmall, new Rectangle(x, y, cw, S(18)), stuck ? Theme.Warn : Theme.Sub, One | TextFormatFlags.Left);
        if (CardDetails)
        {
            // Option « Détail technique » : une ligne de plus, discrète.
            var tech = new List<string> { "CPU " + Math.Round(j.CpuPercent).ToString(L.Culture) + (L.Fr ? " %" : "%"), "RAM " + Fmt.Bytes(j.MemoryBytes) };
            if (j.IoBytesPerSec >= 1024) tech.Add(L.T("E/S ", "I/O ") + Fmt.Bytes(j.IoBytesPerSec) + "/s");
            if (j.ProcessCount > 1) tech.Add(L.T($"{j.ProcessCount} processus", $"{j.ProcessCount} processes"));
            tech.Add(j.ShellName);
            TextRenderer.DrawText(g, string.Join("  ·  ", tech), _fSmall, new Rectangle(x, y + S(18), cw, S(18)), Theme.Dim, One | TextFormatFlags.Left);
        }
    }

    /// <summary>« 12,4 Mio/s · reste 0:58 » : débit et temps restant, ou null quand la commande n'en annonce aucun.</summary>
    internal static string? SpeedAndEta(JobSnapshot j, bool estimated)
    {
        var parts = new List<string>();
        if (j.Progress?.Speed is string speed) parts.Add(speed);
        if (j.Progress?.Eta is string eta)
            parts.Add(eta.StartsWith('≈') || char.IsDigit(eta[0]) ? L.T("reste ", "ETA ") + eta : eta);
        if (parts.Count == 0) return null;
        if (estimated) parts.Add(L.T("estimation", "estimate"));
        return string.Join("  ·  ", parts);
    }

    /// <summary>Intitulé d'un projet : son nom à gauche, son état global à droite (en cours, bloquées, échecs).</summary>
    void DrawGroup(Graphics g, Rectangle r, ProjectGroup grp)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        var dot = grp.Failed > 0 ? Theme.Err : grp.Stuck > 0 ? Theme.Warn : Theme.Ok;
        using (var b = new SolidBrush(dot)) g.FillEllipse(b, r.X + S(2), r.Y + r.Height / 2 - S(3), S(7), S(7));

        var parts = new List<(string Text, Color Color)> { (L.T($"{grp.Jobs.Count} en cours", $"{grp.Jobs.Count} running"), Theme.Dim) };
        if (grp.Stuck > 0) parts.Add((L.T(grp.Stuck == 1 ? "1 bloquée ?" : $"{grp.Stuck} bloquées ?", grp.Stuck == 1 ? "1 stuck?" : $"{grp.Stuck} stuck?"), Theme.Warn));
        if (grp.Failed > 0) parts.Add((L.T(grp.Failed == 1 ? "1 échec" : $"{grp.Failed} échecs", grp.Failed == 1 ? "1 failure" : $"{grp.Failed} failures"), Theme.Err));
        int rx = r.Right;
        for (int i = parts.Count - 1; i >= 0; i--)
        {
            var size = TextRenderer.MeasureText(g, parts[i].Text, _fSmall, Size.Empty, TextFormatFlags.NoPadding);
            rx -= size.Width;
            TextRenderer.DrawText(g, parts[i].Text, _fSmall, new Rectangle(rx, r.Y, size.Width + S(2), r.Height), parts[i].Color, One | TextFormatFlags.NoPadding);
            rx -= S(10);
        }
        string name = grp.Name.Length > 0 ? grp.Name : L.T("Sans projet", "No project");
        TextRenderer.DrawText(g, name, _fTitle, new Rectangle(r.X + S(16), r.Y, Math.Max(S(40), rx - r.X - S(20)), r.Height), Theme.Sub, One | TextFormatFlags.Left);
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

    /// <summary>
    /// Bouton de mise à jour de l'en-tête, seulement quand une version attend : flèche et point bleu ; pendant le
    /// téléchargement, un anneau se remplit (ou tourne). Le détail se suit dans les réglages.
    /// </summary>
    void DrawUpdateButton(Graphics g, Rectangle r, bool hover)
    {
        var st = UpdateState;
        bool busy = st?.Kind == UpdateKind.Busy;
        if (hover && !busy)
        {
            using var p = Theme.RoundRect(r, S(6));
            using var b = new SolidBrush(Theme.CardHover);
            g.FillPath(b, p);
        }
        Color ink = busy || UpdateAvailable != null ? Theme.Accent : st?.Kind == UpdateKind.Error ? Theme.Err : Theme.Sub;
        using var icons = new Font("Segoe MDL2 Assets", busy ? 8f : 10f);
        TextRenderer.DrawText(g, "\uE896", icons, r, ink,
            TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        var old = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if (busy)
        {
            var ring = Rectangle.Inflate(r, -S(4), -S(4));
            using (var track = new Pen(Color.FromArgb(50, Theme.Accent), S(2))) g.DrawEllipse(track, ring);
            using var arc = new Pen(Theme.Accent, S(2)) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            if (st!.Percent is double pct) g.DrawArc(arc, ring, -90, (float)Math.Clamp(pct * 3.6, 4, 360));
            else g.DrawArc(arc, ring, Phase * 24 % 360, 90);
        }
        else if (UpdateAvailable != null)
        {
            int d = S(7);
            using var dot = new SolidBrush(Theme.Accent);
            g.FillEllipse(dot, r.Right - d - S(3), r.Y + S(3), d, d);
        }
        g.SmoothingMode = old;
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
        int textRight = r.Right - S(36);
        TextRenderer.DrawText(g, text, _fText, new Rectangle(r.X + S(14), r.Y, Math.Max(S(40), textRight - r.X - S(14)), r.Height), failed > 0 ? Theme.Sub : Theme.Dim, One | TextFormatFlags.Left);
        // Chevron
        using var pen = new Pen(Theme.Sub, S(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        int cx = r.Right - S(22), cy = r.Y + r.Height / 2, k = S(4);
        if (_todayExpanded) g.DrawLines(pen, new[] { new Point(cx - k, cy + k / 2), new Point(cx, cy - k / 2), new Point(cx + k, cy + k / 2) });
        else g.DrawLines(pen, new[] { new Point(cx - k, cy - k / 2), new Point(cx, cy + k / 2), new Point(cx + k, cy - k / 2) });
    }

    /// <summary>
    /// Ligne de filtres de l'historique : champ de recherche (vrai TextBox posé dessus) puis puces Claude, Terminal, Échecs.
    /// Renvoie faux si la ligne n'est pas entièrement visible (le champ est alors caché).
    /// </summary>
    bool DrawHistFilter(Graphics g, Rectangle r)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        int right = r.Right;
        Rectangle Chip(string label, bool on, Color onColor)
        {
            var ls = TextRenderer.MeasureText(g, label, _fSmall, Size.Empty, TextFormatFlags.NoPadding);
            var c = new Rectangle(right - ls.Width - S(26), r.Y, ls.Width + S(26), r.Height);
            using (var fp = Theme.RoundRect(c, S(8)))
            using (var fb = new SolidBrush(on ? onColor : c.Contains(_mouse) ? Theme.CardHover : Theme.Card)) g.FillPath(fb, fp);
            TextRenderer.DrawText(g, label, _fSmall, c, on ? Theme.OnAccent : Theme.Sub, One | TextFormatFlags.HorizontalCenter);
            right = c.X - S(6);
            return c;
        }
        _chipFailed = Chip(L.T("Échecs", "Failures"), _filter.FailedOnly, Theme.Err);
        _chipTerminal = Chip(L.T("Terminal", "Terminal"), _filter.Source == HistSource.Terminal, Theme.Accent);
        _chipClaude = Chip(L.T("Agents", "Agents"), _filter.Source == HistSource.Claude, Theme.Accent);

        var box = _searchBox = new Rectangle(r.X, r.Y, right - r.X, r.Height);
        bool focused = _search.Focused;
        using (var bp = Theme.RoundRect(box, S(8)))
        {
            using (var bb = new SolidBrush(Theme.Card)) g.FillPath(bb, bp);
            if (focused) { using var pen = new Pen(Theme.Accent, Math.Max(1, S(1))); g.DrawPath(pen, bp); }
        }
        // Loupe
        using (var pen = new Pen(Theme.Dim, Math.Max(1.5f, S(2) * 0.75f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            int cx = box.X + S(15), cy = box.Y + box.Height / 2 - S(1), rad = S(5);
            g.DrawEllipse(pen, cx - rad, cy - rad, rad * 2, rad * 2);
            g.DrawLine(pen, cx + rad * 0.7f, cy + rad * 0.7f, cx + rad * 1.6f, cy + rad * 1.6f);
        }

        bool visible = r.Top >= 0 && r.Bottom <= Height;
        if (_search.Font != _fText) _search.Font = _fText;
        if (_search.BackColor != Theme.Card) _search.BackColor = Theme.Card;
        if (_search.ForeColor != Theme.Text) _search.ForeColor = Theme.Text;
        int th = _search.PreferredHeight;
        var bounds = new Rectangle(box.X + S(30), box.Y + (box.Height - th) / 2, Math.Max(S(40), box.Width - S(38)), th);
        if (_search.Bounds != bounds) _search.Bounds = bounds;
        if (_search.Visible != visible) _search.Visible = visible;
        return visible;
    }

    /// <summary>Intitulé d'un jour de l'historique.</summary>
    void DrawHistDay(Graphics g, Rectangle r, HistEntry e)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        string right = L.T($"{e.Count} tâche{(e.Count > 1 ? "s" : "")}", $"{e.Count} task{(e.Count > 1 ? "s" : "")}");
        TextRenderer.DrawText(g, right, _fSmall, r, Theme.Dim, One | TextFormatFlags.Right);
        TextRenderer.DrawText(g, e.Label, _fTitle, new Rectangle(r.X + S(2), r.Y, r.Width - S(90), r.Height), Theme.Text, One | TextFormatFlags.Left);
    }

    /// <summary>Intitulé d'un projet dans l'historique : plie/déplie ses tâches, avec le nombre d'échecs.</summary>
    void DrawHistProject(Graphics g, Rectangle r, HistEntry e, bool hover)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        if (hover)
        {
            using var hp = Theme.RoundRect(r, S(6));
            using var hb = new SolidBrush(Theme.CardHover);
            g.FillPath(hb, hp);
        }
        using (var icons = new Font("Segoe MDL2 Assets", 8f))
            TextRenderer.DrawText(g, e.Open ? "\uE70D" : "\uE76C", icons, new Rectangle(r.X + S(6), r.Y, S(16), r.Height), Theme.Sub,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
        int rx = r.Right - S(8);
        var parts = new List<(string, Color)> { (L.T($"{e.Count} tâche{(e.Count > 1 ? "s" : "")}", $"{e.Count} task{(e.Count > 1 ? "s" : "")}"), Theme.Dim) };
        if (e.Failed > 0) parts.Add((L.T(e.Failed == 1 ? "1 échec" : $"{e.Failed} échecs", e.Failed == 1 ? "1 failure" : $"{e.Failed} failures"), Theme.Err));
        for (int i = parts.Count - 1; i >= 0; i--)
        {
            var size = TextRenderer.MeasureText(g, parts[i].Item1, _fSmall, Size.Empty, TextFormatFlags.NoPadding);
            rx -= size.Width;
            TextRenderer.DrawText(g, parts[i].Item1, _fSmall, new Rectangle(rx, r.Y, size.Width + S(2), r.Height), parts[i].Item2, One | TextFormatFlags.NoPadding);
            rx -= S(10);
        }
        string name = e.Label.Length > 0 ? e.Label : L.T("Sans projet", "No project");
        TextRenderer.DrawText(g, name, _fTitle, new Rectangle(r.X + S(26), r.Y, Math.Max(S(40), rx - r.X - S(30)), r.Height), Theme.Sub, One | TextFormatFlags.Left);
    }

    void DrawRow(Graphics g, Rectangle r, JobSnapshot j, bool hover, bool withTime = false, HistEntry? merged = null, bool child = false)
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
        if (merged is { Failed: > 0 } && color == Theme.Ok) color = Theme.Warn;   // dernier essai réussi, mais des échecs avant
        var line = new Rectangle(r.X, r.Y, r.Width, S(40));
        int d = S(8);
        using (var b = new SolidBrush(color)) g.FillEllipse(b, r.X + S(14), line.Y + (line.Height - d) / 2, d, d);

        string when = withTime ? WhenText(j.EndedAt ?? DateTime.Now) : Fmt.Ago(j.EndedAt ?? DateTime.Now);
        string right = $"{Fmt.Exit(j)}  ·  {Fmt.Duration(j.Duration)}  ·  {when}";
        if (merged != null)   // ligne fusionnée : combien de fois, dont combien d'échecs ; le détail s'ouvre d'un clic
            right = L.T($"×{merged.Count}", $"×{merged.Count}") + (merged.Failed > 0 ? L.T(merged.Failed == 1 ? "  ·  1 échec" : $"  ·  {merged.Failed} échecs", merged.Failed == 1 ? "  ·  1 failure" : $"  ·  {merged.Failed} failures") : "") + "  ·  " + L.T("dernier : ", "last: ") + right;
        var rs = TextRenderer.MeasureText(g, right, _fSmall, Size.Empty, TextFormatFlags.NoPadding);
        int x = r.X + S(32), cw = r.Width - S(46);
        TextRenderer.DrawText(g, j.DisplayTitle, _fText, new Rectangle(x, line.Y, cw - rs.Width - S(10), line.Height), Theme.Sub, One | TextFormatFlags.Left);
        TextRenderer.DrawText(g, right, _fSmall, new Rectangle(x, line.Y, cw, line.Height), color == Theme.Dim ? Theme.Dim : color, One | TextFormatFlags.Right);

        // Échec : la dernière ligne affichée par la commande, pour comprendre sans rouvrir le terminal.
        if (withTime && merged == null && HasErrorLines(j))
            TextRenderer.DrawText(g, j.LastLines![^1], _fSmall, new Rectangle(x, r.Y + S(34), cw, S(18)),
                Color.FromArgb(200, Theme.Err), One | TextFormatFlags.Left);
    }
}
