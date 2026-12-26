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
        if (_page is { } page) { PaintPage(g, page); return; }
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

        _chipClaude = _chipTerminal = _chipFailed = _searchBox = _updateButton = Rectangle.Empty;
        bool searchShown = false;
        for (int i = 0; i < _items.Count; i++)
        {
            var it = _items[i];
            var r = it.Rect;
            r.Offset(0, -_scrollY);
            if (r.Bottom < 0 || r.Top > Height) continue;
            if (it.Kind is Kind.Header or Kind.Tabs) continue;   // fixes : dessinés après, par-dessus la liste
            if (it.Kind == Kind.HistFilter) { searchShown = DrawHistFilter(g, r); continue; }
            bool lastOfRun = i + 1 >= _items.Count || _items[i + 1].Kind != it.Kind;
            switch (it.Kind)
            {
                case Kind.Header:
                    DrawHeader(g, r);
                    break;

                case Kind.Tabs:
                    DrawTabs(g, r);
                    break;

                case Kind.TabEmpty:
                    DrawTabEmpty(g, r);
                    break;

                case Kind.Waiting:
                    DrawWaiting(g, r, Waiting[it.Index]);
                    break;

                case Kind.Quota:
                    DrawQuota(g, r, Quotas[it.Index], i == _hover, i == 0 || _items[i - 1].Kind != Kind.Quota);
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
                    TextRenderer.DrawText(g, L.T("Aucune tâche en cours", "No task running"), _fTitle,
                        new Rectangle(r.X + S(20), r.Y + S(30), r.Width - S(40), S(24)), Theme.Text, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
                    TextRenderer.DrawText(g, L.T("Une commande longue lancée dans un terminal, ou un travail d'un agent IA, apparaît ici dès qu'elle démarre.",
                        "A long command started in a terminal, or an AI agent's job, shows up here as soon as it starts."), _fText,
                        new Rectangle(r.X + S(20), r.Y + S(58), r.Width - S(40), S(60)), Theme.Sub,
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Top);
                    break;

                case Kind.RunHead:
                    DrawGroupHeader(g, r, L.T("En cours, les plus anciennes d'abord", "Running, oldest first"), [(Running.Count.ToString(), Theme.Dim)]);
                    break;

                case Kind.More:
                {
                    string more = _showAllRunning ? L.T("Réduire la liste", "Show fewer")
                        : L.T(Running.Count - MaxShown == 1 ? "Voir la 1 autre" : $"Voir les {Running.Count - MaxShown} autres", $"Show {Running.Count - MaxShown} more");
                    if (i == _hover) { using var hb = new SolidBrush(Theme.CardHover); g.FillRectangle(hb, r); }
                    Divider(g, r.Y, 0, r.Right);
                    TextRenderer.DrawText(g, more, _fTitle, new Rectangle(r.X + S(20), r.Y, r.Width - S(60), r.Height), Theme.Accent, One | TextFormatFlags.Left | TextFormatFlags.NoPadding);
                    TextRenderer.DrawText(g, _showAllRunning ? "\uE70E" : "\uE70D", new Font("Segoe MDL2 Assets", 9f), new Rectangle(r.Right - S(40), r.Y, S(24), r.Height), Theme.Accent, One | TextFormatFlags.HorizontalCenter);
                    break;
                }

                case Kind.Card:
                    DrawCard(g, r, it.Job!, i == _hover, lastOfRun);
                    break;

                case Kind.Group:
                    DrawGroup(g, r, _groups[it.Index]);
                    break;

                case Kind.Section:
                    DrawSection(g, r);
                    break;

                case Kind.Row:
                    DrawRecent(g, r, it.Job!, i == _hover, lastOfRun);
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

        // En-tête et onglets restent en haut quand la liste défile (la liste passe dessous).
        {
            using var bg = new SolidBrush(Theme.Bg);
            g.FillRectangle(bg, 0, 0, Width, FixedTop);
            foreach (var fx in _items)
            {
                if (fx.Kind == Kind.Header) DrawHeader(g, fx.Rect);
                else if (fx.Kind == Kind.Tabs) DrawTabs(g, fx.Rect);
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

    const TextFormatFlags OneLine = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;

    /// <summary>Filet horizontal pleine largeur, comme entre les lignes du design.</summary>
    void Divider(Graphics g, int y, int x0, int x1)
    {
        using var pen = new Pen(Theme.Border);
        g.DrawLine(pen, x0, y, x1, y);
    }

    enum Status { Run, Stuck, Listen, Fail, Done, Stopped }

    /// <summary>Pastille d'état de 20 px : anneau qui tourne, pause, serveur à l'écoute, échec, réussi, arrêté.</summary>
    void DrawStatus(Graphics g, Rectangle box, Status st)
    {
        float k = DeviceDpi / 96f;
        float sw = 2f * k;
        var col = st switch { Status.Run => Theme.Accent, Status.Stuck or Status.Stopped => Theme.Warn, Status.Fail => Theme.Err, _ => Theme.Ok };
        float cx = box.X + 10 * k, cy = box.Y + 10 * k;
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (st == Status.Run)
        {
            var ring = new RectangleF(cx - 7.5f * k, cy - 7.5f * k, 15 * k, 15 * k);
            using var track = new Pen(Theme.Track, 2.5f * k);
            using var arc = new Pen(col, 2.5f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawEllipse(track, ring);
            g.DrawArc(arc, ring, -90 + Phase * 24 % 360, 90);
            g.SmoothingMode = old;
            return;
        }
        using var pen = new Pen(col, sw) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawEllipse(pen, cx - 8.5f * k, cy - 8.5f * k, 17 * k, 17 * k);
        switch (st)
        {
            case Status.Stuck:
                g.DrawLine(pen, cx - 2 * k, cy - 3 * k, cx - 2 * k, cy + 3 * k);
                g.DrawLine(pen, cx + 2 * k, cy - 3 * k, cx + 2 * k, cy + 3 * k);
                break;
            case Status.Listen:
                using (var b = new SolidBrush(col)) g.FillEllipse(b, cx - 3.2f * k, cy - 3.2f * k, 6.4f * k, 6.4f * k);
                break;
            case Status.Fail:
                g.DrawLine(pen, cx - 3 * k, cy - 3 * k, cx + 3 * k, cy + 3 * k);
                g.DrawLine(pen, cx + 3 * k, cy - 3 * k, cx - 3 * k, cy + 3 * k);
                break;
            case Status.Done:
                g.DrawLines(pen, [new PointF(cx - 3.5f * k, cy + 0.3f * k), new PointF(cx - 1 * k, cy + 3 * k), new PointF(cx + 3.5f * k, cy - 2.5f * k)]);
                break;
            case Status.Stopped:
                g.DrawLine(pen, cx - 3 * k, cy, cx + 3 * k, cy);
                break;
        }
        g.SmoothingMode = old;
    }

    /// <summary>En-tête : anneau de la journée (tâches terminées sur le total), nombre en cours, ce qui attend, réglages et épingle.</summary>
    void DrawHeader(Graphics g, Rectangle r)
    {
        float k = DeviceDpi / 96f;
        int done = Today.Count + Finished.Count, total = done + Running.Count;
        double pct = total == 0 ? 0 : 100.0 * done / total;
        var ring = new RectangleF(r.X + (20 + 5) * k, r.Y + (16 + 5) * k, 38 * k, 38 * k);
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var track = new Pen(Theme.Track, 5 * k)) g.DrawEllipse(track, ring);
        if (pct > 0)
            using (var arc = new Pen(Theme.Accent, 5 * k) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (pct >= 99.5) g.DrawEllipse(arc, ring);
                else g.DrawArc(arc, ring, -90, (float)(pct * 3.6));
            }
        g.SmoothingMode = old;

        int n = Running.Count;
        string title = n == 0 ? L.T("Rien ne tourne", "Nothing running") : L.T($"{n} en cours", $"{n} running");
        int nearQuota = Quotas.Sum(q => QuotaGauges(q).Count(gq => gq.State.Percent is double pv && pv >= 80));
        DateTime? lastEnd = Finished.Concat(Today).Select(j => j.EndedAt).Where(d => d != null).Max();
        int stuck = _groups.Sum(gr => gr.Stuck);
        string sub = Waiting.Count > 0 ? L.T(Waiting.Count == 1 ? "1 réponse attendue" : $"{Waiting.Count} réponses attendues", Waiting.Count == 1 ? "1 answer needed" : $"{Waiting.Count} answers needed")
            : stuck > 0 ? L.T(stuck == 1 ? "1 tâche bloquée ?" : $"{stuck} tâches bloquées ?", stuck == 1 ? "1 task stuck?" : $"{stuck} tasks stuck?")
            : n > 0 && _shown < n ? L.T($"{_shown} affichées sur {n}", $"{_shown} shown of {n}")
            : nearQuota > 0 ? L.T(nearQuota == 1 ? "1 quota presque atteint" : $"{nearQuota} quotas presque atteints", nearQuota == 1 ? "1 quota nearly reached" : $"{nearQuota} quotas nearly reached")
            : n == 0 && lastEnd is DateTime le ? L.T("Dernière fin " + AgoText(le), "Last finished " + AgoText(le, true))
            : L.T("En arrière-plan", "In the background");
        int x = r.X + S(82), top = r.Y + S(18);
        TextRenderer.DrawText(g, title, _fHeader, new Rectangle(x, top, r.Width - S(82) - S(172), S(26)), Theme.Text, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, sub, _fText, new Rectangle(x, top + S(26), r.Width - S(82) - S(172), S(18)),
            stuck > 0 && Waiting.Count == 0 ? Theme.Warn : Theme.Sub, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);

        // Quatre boutons discrets : téléphone, thème, épingle, réglages.
        int bs = S(36), gap = S(4), by = r.Y + S(21);
        _gearButton = new Rectangle(r.Right - S(16) - bs, by, bs, bs);
        _pinButton = new Rectangle(_gearButton.X - gap - bs, by, bs, bs);
        _themeButton = new Rectangle(_pinButton.X - gap - bs, by, bs, bs);
        _phoneButton = new Rectangle(_themeButton.X - gap - bs, by, bs, bs);
        DrawPhoneIcon(g, _phoneButton, _phoneButton.Contains(_mouse));
        DrawThemeIcon(g, _themeButton, _themeButton.Contains(_mouse));
        DrawPin(g, _pinButton, _pinButton.Contains(_mouse));
        DrawGear(g, _gearButton, _gearButton.Contains(_mouse));
    }

    /// <summary>Barre d'onglets : Tâches, Quotas, Historique. L'onglet actif est en gras, souligné de la couleur d'accent.</summary>
    void DrawTabs(Graphics g, Rectangle r)
    {
        string[] names = [L.T("Tâches", "Tasks"), L.T("Quotas", "Quotas"), L.T("Historique", "History")];
        using var line = new Pen(Theme.Border, 1);
        g.DrawLine(line, r.X, r.Bottom - 1, r.Right, r.Bottom - 1);
        int tw = r.Width / 3;
        for (int i = 0; i < 3; i++)
        {
            var tr = new Rectangle(r.X + i * tw, r.Y, i == 2 ? r.Width - 2 * tw : tw, r.Height);
            _tabRects[i] = tr;
            bool on = (int)_tab == i;
            using var f = new Font(on ? "Segoe UI Semibold" : "Segoe UI", 10f);
            TextRenderer.DrawText(g, names[i], f, new Rectangle(tr.X, tr.Y, tr.Width, tr.Height - S(2)), on ? Theme.Text : Theme.Sub,
                TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (on)
            {
                using var ub = new SolidBrush(Theme.Accent);
                g.FillRectangle(ub, tr.X, tr.Bottom - S(2), tr.Width, S(2));
            }
        }
    }

    /// <summary>Onglet vide : Quotas sans aucun quota suivi, Historique sans tâche terminée aujourd'hui.</summary>
    void DrawTabEmpty(Graphics g, Rectangle r)
    {
        bool quotas = _tab == PanelTab.Quotas;
        TextRenderer.DrawText(g, quotas ? L.T("Aucun quota suivi", "No quota followed") : L.T("Rien de terminé aujourd'hui", "Nothing finished today"), _fTitle,
            new Rectangle(r.X + S(20), r.Y + S(30), r.Width - S(40), S(24)), Theme.Text, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, quotas
            ? L.T("Pas de compte à lier : BgWatch lit ce que tes outils affichent déjà.", "No account to link: BgWatch reads what your tools already show.")
            : L.T("Les tâches terminées apparaissent ici, avec leur durée.", "Finished tasks show up here, with their duration."), _fText,
            new Rectangle(r.X + S(20), r.Y + S(58), r.Width - S(40), S(60)), Theme.Sub,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.Top);
    }

    void DrawSection(Graphics g, Rectangle r)
    {
        DrawGroupHeader(g, r, L.T("Vient de se terminer", "Just finished"), [(Finished.Count.ToString(), Theme.Dim)]);
    }

    /// <summary>Intitulé d'un groupe : nom à gauche, compteurs à droite, filet dessous.</summary>
    void DrawGroupHeader(Graphics g, Rectangle r, string name, List<(string Text, Color Color)> parts)
    {
        int rx = r.Right - S(20);
        for (int i = parts.Count - 1; i >= 0; i--)
        {
            var size = TextRenderer.MeasureText(g, parts[i].Text, _fSmall, Size.Empty, TextFormatFlags.NoPadding);
            rx -= size.Width;
            TextRenderer.DrawText(g, parts[i].Text, _fSmall, new Rectangle(rx, r.Y + S(12), size.Width + S(2), S(18)), parts[i].Color, OneLine | TextFormatFlags.NoPadding);
            rx -= S(10);
        }
        TextRenderer.DrawText(g, name, _fGroup, new Rectangle(r.X + S(20), r.Y + S(12), Math.Max(S(40), rx - r.X - S(24)), S(18)), Theme.Sub,
            OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        Divider(g, r.Bottom - 1, r.X, r.Right);
    }

    void DrawCard(Graphics g, Rectangle r, JobSnapshot j, bool hover, bool last)
    {
        if (hover) { using var hb = new SolidBrush(Theme.Card); g.FillRectangle(hb, r); }
        double? pct = j.Progress?.Percent;
        bool estimated = j.Progress?.Estimated == true;
        bool stuck = j.IsStuck(StuckMinutes, DateTime.Now);
        bool listen = j.ServerUrl != null && pct == null;
        var accent = stuck ? Theme.Warn : estimated ? Color.FromArgb(160, Theme.Accent) : Theme.Accent;

        DrawStatus(g, new Rectangle(r.X + S(20), r.Y + S(14), S(20), S(20)), stuck ? Status.Stuck : listen ? Status.Listen : Status.Run);

        int x = r.X + S(52), cw = r.Right - S(20) - x, y = r.Y + S(12);
        string right = Fmt.Clock(j.Duration);
        var rightSize = TextRenderer.MeasureText(g, right, _fText, Size.Empty, TextFormatFlags.NoPadding);
        int titleX = x, titleW = cw - rightSize.Width - S(12);
        if (Watched.Contains(j.Key) || Chained.ContainsKey(j.Key))
        {
            // Cloche : « préviens-moi quand elle finit » ; maillon : une commande suit (police d'icônes de Windows 10/11).
            using var icons = new Font("Segoe MDL2 Assets", 9f);
            if (Watched.Contains(j.Key)) { TextRenderer.DrawText(g, "\uEA8F", icons, new Rectangle(titleX, y, S(18), S(22)), Theme.Warn, OneLine | TextFormatFlags.Left); titleX += S(20); titleW -= S(20); }
            if (Chained.ContainsKey(j.Key)) { TextRenderer.DrawText(g, "\uE71B", icons, new Rectangle(titleX, y, S(18), S(22)), Theme.Accent, OneLine | TextFormatFlags.Left); titleX += S(20); titleW -= S(20); }
        }
        TextRenderer.DrawText(g, j.DisplayTitle, _fTitle, new Rectangle(titleX, y, titleW, S(22)), Theme.Text, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, right, _fText, new Rectangle(x, y, cw, S(22)), Theme.Sub, OneLine | TextFormatFlags.Right | TextFormatFlags.NoPadding);
        y += S(23);
        if (LaunchedByClaude(j))
        {
            TextRenderer.DrawText(g, L.T("Lancé par Claude", "Started by Claude"), _fSmall, new Rectangle(x, y, cw, S(18)), Theme.Dim, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
            y += S(18);
        }

        // Une seule ligne d'information : le pourcentage en gras, puis le débit ou la commande (le reste est dans l'infobulle).
        string detail = stuck
            ? L.T($"Aucune activité depuis {Fmt.Duration(DateTime.Now - j.IdleSince!.Value)} : peut-être bloquée",
                  $"No activity for {Fmt.Duration(DateTime.Now - j.IdleSince!.Value)}: maybe stuck")
            : (j.ServerUrl != null ? L.T("En écoute sur ", "Listening on ") + j.ServerUrl : null)
              ?? SpeedAndEta(j, pct != null && estimated)
              ?? j.Progress?.Line
              ?? (j.IsBuiltin && !(j.FromClaude && !j.CommandLine.StartsWith('('))
                  ? L.T("Commande interne du shell", "Built-in shell command")
                  : j.CommandLine.Split('\n', 2)[0].Trim());
        int dx = x;
        if (pct is double pv && !stuck)
        {
            string pt = (estimated ? "≈ " : "") + Fmt.Percent(pv);
            var ps = TextRenderer.MeasureText(g, pt + ",", _fGroup, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, pt, _fGroup, new Rectangle(dx, y, ps.Width + S(4), S(18)), Theme.Text, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
            var ts = TextRenderer.MeasureText(g, pt, _fGroup, Size.Empty, TextFormatFlags.NoPadding);
            dx += ts.Width;
            detail = ", " + detail;
        }
        TextRenderer.DrawText(g, detail, _fText, new Rectangle(dx, y, r.Right - S(20) - dx, S(18)), stuck ? Theme.Warn : Theme.Sub, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        y += S(18) + S(8);

        if (HasBar(j))
        {
            var bar = new Rectangle(x, y, cw, S(4));
            using (var tp = Theme.RoundRect(bar, S(2)))
            using (var tb = new SolidBrush(Theme.Track)) g.FillPath(tb, tp);
            using var ab = new SolidBrush(accent);
            if (pct is double v)
            {
                int fw = Math.Max(S(4), (int)(cw * v / 100));
                using var fp = Theme.RoundRect(new Rectangle(x, y, fw, bar.Height), S(2));
                g.FillPath(ab, fp);
            }
            else
            {
                int seg = cw * 30 / 100;
                int off = stuck ? cw * 34 / 100 : Phase * S(7) % (cw + seg) - seg;   // bloquée : le segment ne bouge plus
                var old = g.Clip;
                g.SetClip(bar);
                using var sp = Theme.RoundRect(new Rectangle(x + off, y, seg, bar.Height), S(2));
                g.FillPath(ab, sp);
                g.Clip = old;
            }
            y += S(4);
        }
        if (CardDetails)
        {
            // Option « Détail technique » : une ligne de plus, discrète.
            var tech = new List<string> { "CPU " + Math.Round(j.CpuPercent).ToString(L.Culture) + (L.Fr ? " %" : "%"), "RAM " + Fmt.Bytes(j.MemoryBytes) };
            if (j.IoBytesPerSec >= 1024) tech.Add(L.T("E/S ", "I/O ") + Fmt.Bytes(j.IoBytesPerSec) + "/s");
            if (j.ProcessCount > 1) tech.Add(L.T($"{j.ProcessCount} processus", $"{j.ProcessCount} processes"));
            tech.Add(j.ShellName);
            TextRenderer.DrawText(g, string.Join("  ·  ", tech), _fSmall, new Rectangle(x, y + S(6), cw, S(18)), Theme.Dim, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        }
        if (!last) Divider(g, r.Bottom - 1, r.X, r.Right);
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
        // De gauche à droite : échecs, bloquées, puis le total (tout à droite, comme dans le design).
        var parts = new List<(string Text, Color Color)>();
        if (grp.Failed > 0) parts.Add((L.T(grp.Failed == 1 ? "1 échec" : $"{grp.Failed} échecs", grp.Failed == 1 ? "1 failure" : $"{grp.Failed} failures"), Theme.Err));
        if (grp.Stuck > 0) parts.Add((L.T(grp.Stuck == 1 ? "1 bloquée ?" : $"{grp.Stuck} bloquées ?", grp.Stuck == 1 ? "1 stuck?" : $"{grp.Stuck} stuck?"), Theme.Warn));
        parts.Add((grp.Jobs.Count.ToString(), Theme.Dim));
        DrawGroupHeader(g, r, grp.Name.Length > 0 ? grp.Name : L.T("Sans projet", "No project"), parts);
    }

    void DrawGear(Graphics g, Rectangle r, bool hover)
    {
        if (hover)
        {
            using var p = Theme.RoundRect(r, S(10));
            using var b = new SolidBrush(Theme.CardHover);
            g.FillPath(b, p);
        }
        // Trois curseurs (et non une roue dentée, qu'on prenait pour un soleil à côté du thème).
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = DeviceDpi / 96f, cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
        using var pen = new Pen(Theme.Sub, 1.6f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var fill = new SolidBrush(Theme.Sub);
        float[] ys = [-5.5f, 0f, 5.5f], xs = [-3f, 3f, -1f];
        for (int i = 0; i < 3; i++)
        {
            float y = cy + ys[i] * k;
            g.DrawLine(pen, cx - 8 * k, y, cx + 8 * k, y);
            g.FillEllipse(fill, cx + xs[i] * k - 2.6f * k, y - 2.6f * k, 5.2f * k, 5.2f * k);
        }
        g.SmoothingMode = old;
    }

    void DrawGhost(Graphics g, Rectangle r, bool hover)
    {
        if (!hover) return;
        using var p = Theme.RoundRect(r, S(10));
        using var b = new SolidBrush(Theme.CardHover);
        g.FillPath(b, p);
    }

    /// <summary>Téléphone : petit rectangle debout, haut-parleur et bouton.</summary>
    void DrawPhoneIcon(Graphics g, Rectangle r, bool hover)
    {
        DrawGhost(g, r, hover);
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = DeviceDpi / 96f, cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
        using var pen = new Pen(Theme.Sub, 1.6f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var body = Theme.RoundRect(Rectangle.Round(new RectangleF(cx - 5 * k, cy - 8 * k, 10 * k, 16 * k)), (int)(2.5f * k));
        g.DrawPath(pen, body);
        g.DrawLine(pen, cx - 1.5f * k, cy + 5 * k, cx + 1.5f * k, cy + 5 * k);
        g.SmoothingMode = old;
    }

    /// <summary>Thème en trois temps : écran (comme Windows), soleil (clair), lune (sombre).</summary>
    void DrawThemeIcon(Graphics g, Rectangle r, bool hover)
    {
        DrawGhost(g, r, hover);
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = DeviceDpi / 96f, cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
        using var pen = new Pen(Theme.Sub, 1.6f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        switch (ThemeChoice)
        {
            case ThemeMode.Light:
                g.DrawEllipse(pen, cx - 3.5f * k, cy - 3.5f * k, 7 * k, 7 * k);
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    g.DrawLine(pen, cx + (float)Math.Cos(a) * 6 * k, cy + (float)Math.Sin(a) * 6 * k, cx + (float)Math.Cos(a) * 8 * k, cy + (float)Math.Sin(a) * 8 * k);
                }
                break;
            case ThemeMode.Dark:
                {
                    using var moon = new GraphicsPath();
                    moon.AddArc(cx - 7 * k, cy - 7 * k, 14 * k, 14 * k, 60, 250);
                    moon.AddArc(cx - 3 * k, cy - 6 * k, 11 * k, 11 * k, 270, -170);
                    g.DrawPath(pen, moon);
                }
                break;
            default:
                g.DrawRectangle(pen, cx - 8 * k, cy - 6 * k, 16 * k, 10.5f * k);
                g.DrawLine(pen, cx - 3 * k, cy + 8 * k, cx + 3 * k, cy + 8 * k);
                g.DrawLine(pen, cx, cy + 4.5f * k, cx, cy + 8 * k);
                break;
        }
        g.SmoothingMode = old;
    }

    void DrawPin(Graphics g, Rectangle r, bool hover)
    {
        if (Pinned || hover)
        {
            using var p = Theme.RoundRect(r, S(10));
            using var b = new SolidBrush(Pinned ? Color.FromArgb(60, Theme.Accent) : Theme.CardHover);
            g.FillPath(b, p);
        }
        // Police d'icônes de Windows : E718 = épingle, E840 = épinglé.
        using var icons = new Font("Segoe MDL2 Assets", 11.5f);
        TextRenderer.DrawText(g, Pinned ? "\uE840" : "\uE718", icons, r, Pinned ? Theme.Accent : Theme.Sub,
            TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    /// <summary>
    /// Pastille de mise à jour du pied du panneau : « 2.22.1 disponible » (cliquable), progression pendant le téléchargement,
    /// ou échec. Null = rien à montrer. Le détail se suit dans les réglages.
    /// </summary>
    (string Text, Color Back, Color Fore, bool Clickable)? UpdatePill()
    {
        var st = UpdateState;
        if (st?.Kind == UpdateKind.Busy)
            return (L.T("Mise à jour", "Updating") + (st.Percent is double p ? " " + Fmt.Percent(Math.Round(p)) : "…"), Theme.Track, Theme.Text, false);
        if (st?.Kind == UpdateKind.Error) return (L.T("Échec de la mise à jour", "Update failed"), Theme.Err, Theme.OnAccent, true);
        if (UpdateAvailable != null) return (L.T($"{UpdateAvailable} disponible", $"{UpdateAvailable} available"), Theme.Accent, Theme.OnAccent, true);
        return null;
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
        using (var b = new SolidBrush(Theme.WarnBg)) g.FillRectangle(b, r);
        using (var b = new SolidBrush(Theme.Warn)) g.FillRectangle(b, new Rectangle(r.X, r.Y, S(4), r.Height));

        var text = new Rectangle(r.X + S(24), r.Y + S(14), r.Width - S(48), r.Height - S(14) - S(54));
        TextRenderer.DrawText(g, Warning, _fText, text, Theme.Text,
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);

        string label = L.T("Signaler le problème", "Report the problem");
        var sz = TextRenderer.MeasureText(g, label, _fGroup, Size.Empty, TextFormatFlags.NoPadding);
        _reportButton = new Rectangle(r.X + S(24), r.Bottom - S(14) - S(30), sz.Width + S(28), S(30));
        using (var bp = Theme.RoundRect(_reportButton, S(15)))
        using (var bb = new SolidBrush(Theme.Warn)) g.FillPath(bb, bp);
        TextRenderer.DrawText(g, label, _fGroup, _reportButton, Theme.OnWarn,
            TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    /// <summary>« 16:05 » aujourd'hui, « hier 16:05 », sinon « 12/12 16:05 ».</summary>
    /// <summary>« il y a 3 min », « il y a 2 h », sinon la date.</summary>
    static string AgoText(DateTime t, bool en = false)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return en ? "just now" : "à l'instant";
        if (d.TotalMinutes < 60) return en ? $"{(int)d.TotalMinutes} min ago" : $"il y a {(int)d.TotalMinutes} min";
        if (d.TotalHours < 24) return en ? $"{(int)d.TotalHours} h ago" : $"il y a {(int)d.TotalHours} h";
        return WhenText(t);
    }

    internal static string WhenText(DateTime t) =>
        t.Date == DateTime.Today ? t.ToString("HH:mm")
        : t.Date == DateTime.Today.AddDays(-1) ? L.T("hier ", "yesterday ") + t.ToString("HH:mm")
        : t.ToString(L.Fr ? "dd/MM HH:mm" : "MM/dd HH:mm");

    static bool HasErrorLines(JobSnapshot j) => Fmt.IsRealFailure(j) && j.LastLines is { Length: > 0 };

    /// <summary>Pied du panneau : le bilan du jour (un clic déplie l'historique) et la pastille de mise à jour.</summary>
    void DrawTodayHeader(Graphics g, Rectangle r, bool hover)
    {
        Divider(g, r.Y, r.X, r.Right);
        var pill = UpdatePill();
        int right = r.Right - S(12);
        if (pill is { } pl)
        {
            var ps = TextRenderer.MeasureText(g, pl.Text, _fGroup, Size.Empty, TextFormatFlags.NoPadding);
            int pw = ps.Width + S(24);
            _updateButton = new Rectangle(right - pw, r.Y + S(11), pw, S(32));
            bool over = pl.Clickable && _updateButton.Contains(_mouse);
            using (var pp = Theme.RoundRect(_updateButton, S(16)))
            using (var pb = new SolidBrush(over ? Theme.Mix(pl.Back, pl.Fore, 0.88) : pl.Back)) g.FillPath(pb, pp);
            TextRenderer.DrawText(g, pl.Text, _fGroup, _updateButton, pl.Fore,
                TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            right = _updateButton.X - S(8);
        }
        if (Today.Count == 0) return;
        if (hover && !(pill != null && _updateButton.Contains(_mouse)))
        {
            using var hb = new SolidBrush(Theme.Card);
            g.FillRectangle(hb, new Rectangle(r.X, r.Y + 1, Math.Max(0, right - r.X), r.Height - 1));
        }
        int failed = Today.Count(Fmt.IsRealFailure);
        int ok = Today.Count(t => t.State == JobState.Succeeded);
        bool onlyToday = Today.All(t => (t.EndedAt ?? t.StartedAt).Date == DateTime.Today);
        string head = onlyToday ? L.T("Aujourd'hui", "Today") : L.T("Historique", "History");
        string text = L.T($"{head} : {ok} réussie{(ok > 1 ? "s" : "")}", $"{head}: {ok} succeeded")
            + (failed > 0 ? L.T($", {failed} échec{(failed > 1 ? "s" : "")}", $", {failed} failed") : "");
        int room = Math.Max(S(40), right - r.X - S(20) - S(24));
        var tf = TextRenderer.MeasureText(g, text, _fText, Size.Empty, TextFormatFlags.NoPadding).Width > room ? _fSmall : _fText;   // pastille large : texte un peu plus petit
        int tw = Math.Min(TextRenderer.MeasureText(g, text, tf, Size.Empty, TextFormatFlags.NoPadding).Width, room);
        TextRenderer.DrawText(g, text, tf, new Rectangle(r.X + S(20), r.Y, tw + S(4), r.Height), Theme.Sub, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        // Chevron juste après le texte.
        using var pen = new Pen(Theme.Sub, S(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        int cx = r.X + S(20) + tw + S(14), cy = r.Y + r.Height / 2, k = S(4);
        var old = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_todayExpanded) g.DrawLines(pen, new[] { new Point(cx - k, cy + k / 2), new Point(cx, cy - k / 2), new Point(cx + k, cy + k / 2) });
        else g.DrawLines(pen, new[] { new Point(cx - k, cy - k / 2), new Point(cx, cy + k / 2), new Point(cx + k, cy - k / 2) });
        g.SmoothingMode = old;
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

        bool visible = r.Top >= FixedTop && r.Bottom <= Height;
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

    /// <summary>Tâche qui vient de se terminer (design) : pastille d'état, titre, « échoué (code 1), il y a 4 min » et durée.</summary>
    void DrawRecent(Graphics g, Rectangle r, JobSnapshot j, bool hover, bool last)
    {
        if (hover) { using var hb = new SolidBrush(Theme.Card); g.FillRectangle(hb, r); }
        bool failed = Fmt.IsRealFailure(j);
        var st = j.State == JobState.Succeeded ? Status.Done : failed ? Status.Fail : Status.Stopped;
        DrawStatus(g, new Rectangle(r.X + S(20), r.Y + S(14), S(20), S(20)), st);
        int x = r.X + S(52), cw = r.Right - S(20) - x, y = r.Y + S(12);
        string right = Fmt.Clock(j.Duration);
        var rs = TextRenderer.MeasureText(g, right, _fText, Size.Empty, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, j.DisplayTitle, _fTitle, new Rectangle(x, y, cw - rs.Width - S(12), S(22)), Theme.Text, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, right, _fText, new Rectangle(x, y, cw, S(22)), Theme.Sub, OneLine | TextFormatFlags.Right | TextFormatFlags.NoPadding);
        string detail = Fmt.Exit(j) + ", " + Fmt.Ago(j.EndedAt ?? DateTime.Now);
        TextRenderer.DrawText(g, detail, _fText, new Rectangle(x, y + S(23), cw, S(18)),
            failed ? Theme.Err : st == Status.Stopped ? Theme.Warn : Theme.Sub, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        if (!last) Divider(g, r.Bottom - 1, r.X, r.Right);
    }

    void DrawRow(Graphics g, Rectangle r, JobSnapshot j, bool hover, bool withTime = false, HistEntry? merged = null, bool child = false)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        if (hover)
        {
            using var path = Theme.RoundRect(r, S(8));
            using var b = new SolidBrush(Theme.Card);
            g.FillPath(b, path);
        }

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
