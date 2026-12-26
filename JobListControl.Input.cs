using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace BgWatch;

internal sealed partial class JobListControl : Control
{
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button != MouseButtons.Left) return;
        if (PageClick(e.Location)) return;
        if (Warning != null && _reportButton.Contains(e.Location)) { ReportClicked?.Invoke(); return; }
        for (int t = 0; t < 3; t++)
            if (_tabRects[t].Contains(e.Location))
            {
                if ((int)_tab != t) { _tab = (PanelTab)t; _scrollY = 0; LayoutChanged?.Invoke(); }
                return;
            }
        if (e.Y < FixedTop && HitTest(e.Location) < 0) return;   // sous l'en-tête fixe : la liste a défilé dessous
        if (_todayExpanded && Today.Count > 0)
        {
            HistFilter? next = _chipFailed.Contains(e.Location) ? _filter with { FailedOnly = !_filter.FailedOnly }
                : _chipClaude.Contains(e.Location) ? _filter with { Source = _filter.Source == HistSource.Claude ? HistSource.All : HistSource.Claude }
                : _chipTerminal.Contains(e.Location) ? _filter with { Source = _filter.Source == HistSource.Terminal ? HistSource.All : HistSource.Terminal }
                : null;
            if (_searchBox.Contains(e.Location) && _search.Visible) { _search.Focus(); return; }
            if (next != null)
            {
                _filter = next;
                _scrollY = Math.Min(_scrollY, FilterTop);
                LayoutChanged?.Invoke();
                return;
            }
        }
        int h = HitTest(e.Location);
        if (h >= 0 && _items[h].Kind == Kind.Header)
        {
            if (_gearButton.Contains(e.Location)) SettingsClicked?.Invoke();
            else if (_phoneButton.Contains(e.Location)) PhoneClicked?.Invoke();
            else if (_themeButton.Contains(e.Location)) ThemeClicked?.Invoke();
            else PinToggled?.Invoke();
            return;
        }
        if (h >= 0 && _items[h].Kind == Kind.Quota && OverRefresh(h, e.Location)) { QuotaRefreshRequested?.Invoke(); return; }
        if (h >= 0 && _items[h].Kind == Kind.Quota) { QuotaClicked?.Invoke(Quotas[_items[h].Index].ProviderId); return; }
        if (h >= 0 && _items[h].Kind == Kind.Update && UpdateState?.Kind != UpdateKind.Busy) { UpdateDismissed?.Invoke(); return; }
        if (h >= 0 && _items[h].Kind is Kind.HistProject or Kind.HistMerged)
        {
            string key = _hist[_items[h].Index].Key;
            if (!_histFlipped.Remove(key)) _histFlipped.Add(key);
            LayoutChanged?.Invoke();
            return;
        }
        if (h >= 0 && _items[h].Kind == Kind.More) { _showAllRunning = !_showAllRunning; LayoutChanged?.Invoke(); return; }
        if (h >= 0 && _items[h].Kind == Kind.TodayHeader && _updateButton.Contains(e.Location))
        {
            if (UpdatePill() is { Clickable: true }) UpdateClicked?.Invoke();
            return;
        }
        if (h >= 0 && _items[h].Kind == Kind.TodayHeader && Today.Count > 0)
        {
            _tab = _tab == PanelTab.History ? PanelTab.Tasks : PanelTab.History;
            _scrollY = 0;
            LayoutChanged?.Invoke();
        }
    }

    /// <summary>Le pointeur est sur le bouton d'actualisation de la carte Claude de l'élément <paramref name="h"/>.</summary>
    bool OverRefresh(int h, Point p) =>
        _items[h].Kind == Kind.Quota && HasRefresh(Quotas[_items[h].Index]) && RefreshRect(_items[h].Rect, Quotas[_items[h].Index]).Contains(p.X, p.Y + _scrollY);

    string ThemeTip() => ThemeChoice switch
    {
        ThemeMode.Light => L.T("Thème : clair", "Theme: light"),
        ThemeMode.Dark => L.T("Thème : sombre", "Theme: dark"),
        _ => L.T("Thème : comme Windows", "Theme: like Windows"),
    };

    string UpdateTip() =>
        UpdateState is { Kind: UpdateKind.Busy } st ? st.Text + (st.Percent is double p ? $" ({p:0} %)" : "")
        : L.T($"Version {UpdateAvailable} disponible : cliquer pour l'installer", $"Version {UpdateAvailable} available: click to install it");

    int HitTest(Point p)
    {
        var drawn0 = p;
        p.Offset(0, _scrollY);
        for (int i = 0; i < _items.Count; i++)
            if ((_items[i].Job != null || _items[i].Kind is Kind.TodayHeader or Kind.Header or Kind.Update or Kind.Quota or Kind.HistProject or Kind.More)
                && (_items[i].Kind == Kind.Header ? _items[i].Rect.Contains(drawn0) : drawn0.Y >= FixedTop && _items[i].Rect.Contains(p)))
            {
                var drawn = drawn0;
                if (_items[i].Kind == Kind.Header && !_pinButton.Contains(drawn) && !_gearButton.Contains(drawn) && !_phoneButton.Contains(drawn) && !_themeButton.Contains(drawn)) continue;
                return i;
            }
        return -1;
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
        if (PageMouseMove(e.Location)) return;
        _mouse = e.Location;
        bool onChip = _chipFailed.Contains(e.Location) || _chipClaude.Contains(e.Location) || _chipTerminal.Contains(e.Location) || _tabRects.Any(tr => tr.Contains(e.Location));
        if (onChip != _overChip) { _overChip = onChip; Cursor = onChip ? Cursors.Hand : Cursors.Default; Invalidate(); }
        if (_searchBox.Contains(e.Location)) Cursor = Cursors.IBeam;
        int h = HitTest(e.Location);
        // Dans l'en-tête, passer de l'épingle à la roue dentée change d'élément survolé.
        int sub = h >= 0 && _items[h].Kind == Kind.Header ? (_gearButton.Contains(e.Location) ? 2 : _phoneButton.Contains(e.Location) ? 5 : _themeButton.Contains(e.Location) ? 6 : 1)
            : h >= 0 && _items[h].Kind == Kind.TodayHeader && _updateButton.Contains(e.Location) ? 3
            : h >= 0 && OverRefresh(h, e.Location) ? 4 : 0;
        if (h == _hover && sub == _hoverSub) return;
        _hoverSub = sub;
        _hover = h;
        string? tip = h >= 0 && _items[h].Job is { } hj ? WithResources(TipText(hj.CommandLine), hj)
            : h >= 0 && sub == 4 ? RefreshTip()
            : h >= 0 && _items[h].Kind == Kind.Quota ? QuotaTip(Quotas[_items[h].Index])
            : h >= 0 && _items[h].Kind == Kind.Advice && _advice != null ? AdviceTip(_advice)
            : h >= 0 && _items[h].Kind == Kind.Header && _gearButton.Contains(e.Location) ? L.T("Réglages", "Settings")
            : h >= 0 && _items[h].Kind == Kind.Header && _phoneButton.Contains(e.Location) ? L.T("Téléphone", "Phone")
            : h >= 0 && _items[h].Kind == Kind.Header && _themeButton.Contains(e.Location) ? ThemeTip()
            : h >= 0 && _items[h].Kind == Kind.TodayHeader && _updateButton.Contains(e.Location) ? UpdateTip()
            : h >= 0 && _items[h].Kind == Kind.Header
                ? (Pinned ? L.T("Désépingler : le panneau se fermera quand vous cliquerez ailleurs", "Unpin: the panel will close when you click elsewhere")
                          : L.T("Épingler : le panneau reste affiché", "Pin: keep the panel open"))
                : null;
        ScheduleTip(h, tip);
        Cursor = _searchBox.Contains(e.Location) ? Cursors.IBeam : onChip || h >= 0 && (_items[h].Kind is Kind.More or Kind.TodayHeader or Kind.Header or Kind.Quota or Kind.HistProject or Kind.HistMerged
                            || (_items[h].Kind == Kind.Update && UpdateState?.Kind != UpdateKind.Busy)) && !(_items[h].Kind == Kind.TodayHeader && Today.Count == 0 && !_updateButton.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    bool _overChip;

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
        if (_page != null) { _page.Wheel(e.Delta); Invalidate(); return; }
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
        if (e.Button != MouseButtons.Right || _page != null) return;
        int h = HitTest(e.Location);
        if (h < 0) return;
        var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = true };
        if (_items[h].Kind is Kind.Header or Kind.Update or Kind.Quota or Kind.HistProject or Kind.HistDay or Kind.HistEmpty or Kind.HistFilter) { menu.Dispose(); return; }
        if (_items[h].Kind == Kind.TodayHeader)
            menu.Items.Add(L.T("Effacer l'historique du jour", "Clear today's history"), null, (_, _) => ClearTodayRequested?.Invoke());
        else
        {
            var job = _items[h].Job!;
            if (JobActions.Rerun(job, GitBash.Value) is RerunPlan plan)
            {
                menu.Items.Add(new ToolStripMenuItem(L.T("Relancer…", "Run again…"), null, (_, _) => ConfirmRerun(plan)));
                menu.Items.Add(new ToolStripSeparator());
            }
            if (job.State == JobState.Running)
                menu.Items.Add(new ToolStripMenuItem(L.T("Me prévenir quand elle se termine", "Notify me when it finishes"), null,
                    (_, _) => WatchToggled?.Invoke(job)) { Checked = Watched.Contains(job.Key), CheckOnClick = true });
            if (job.State == JobState.Running && !job.IsBuiltin && JobActions.HasFolder(job))
            {
                string? chained = Chained.GetValueOrDefault(job.Key);
                string shown = chained == null ? "" : (chained.Length > 40 ? chained[..40] + "…" : chained);
                menu.Items.Add(new ToolStripMenuItem(chained == null
                    ? L.T("Enchaîner une commande à la fin…", "Run a command when it finishes…")
                    : L.T($"Annuler l'enchaînement (« {shown} »)", $"Cancel the chained command (\"{shown}\")"), null, (_, _) => ChainRequested?.Invoke(job)));
            }
            if (RulesMenu(job, menu.Renderer) is ToolStripMenuItem rules) menu.Items.Add(rules);
            menu.Items.Add(L.T("Copier la ligne de commande", "Copy command line"), null, (_, _) => Clipboard.SetText(job.CommandLine));
            if (Fmt.IsRealFailure(job))
                menu.Items.Add(L.T("Copier le rapport d'échec (pour Claude)", "Copy failure report (for Claude)"), null,
                    (_, _) => Clipboard.SetText(JobActions.FailureReport(job)));
            if (job.LastLines is { Length: > 0 } ll)
                menu.Items.Add(L.T("Copier les dernières lignes", "Copy last lines"), null, (_, _) => Clipboard.SetText(string.Join(Environment.NewLine, ll)));
            if (JobActions.HasFolder(job))
            {
                string folder = job.Cwd!;
                menu.Items.Add(L.T("Ouvrir le dossier", "Open folder"), null, (_, _) => JobActions.OpenFolder(folder));
                menu.Items.Add(L.T("Ouvrir un terminal ici", "Open a terminal here"), null, (_, _) => JobActions.OpenTerminal(folder));
            }
            if (job.State == JobState.Running && !job.IsBuiltin)
                menu.Items.Add(L.T("Arrêter le processus…", "Stop process…"), null, (_, _) => Kill(job));
        }
        DarkMenuRenderer.Style(menu);
        TrayApp.KeepOpenOnToggle(menu);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(this, e.Location);
    }

    static readonly Lazy<string?> GitBash = new(JobActions.FindGitBash);

    /// <summary>
    /// Sous-menu « Notifications » d'une tâche : une règle pour sa commande et une pour son projet
    /// (réglage général, toujours, jamais, seulement au-delà de 5 min). Null si la tâche n'a ni l'une ni l'autre clé.
    /// </summary>
    ToolStripMenuItem? RulesMenu(JobSnapshot job, ToolStripRenderer renderer)
    {
        var root = new ToolStripMenuItem(L.T("Notifications", "Notifications"));
        root.DropDown.Renderer = renderer;
        foreach (var kind in new[] { BgWatch.NotifyRules.Command, BgWatch.NotifyRules.Project })
        {
            if (BgWatch.NotifyRules.KeyFor(kind, job) is not string key) continue;
            var current = BgWatch.NotifyRules.Get(NotifyRules, kind, key);
            var sub = new ToolStripMenuItem(kind == BgWatch.NotifyRules.Command
                ? L.T($"Pour « {key} »", $"For \"{key}\"") : L.T($"Pour le projet {key}", $"For project {key}"));
            sub.DropDown.Renderer = renderer;
            void Add(string text, NotifyMode? mode, bool on)
            {
                var it = new ToolStripMenuItem(text, null, (_, _) => NotifyRuleChosen?.Invoke(kind, key, mode)) { Checked = on, ForeColor = Theme.Text };
                sub.DropDownItems.Add(it);
            }
            Add(L.T("Réglage général", "General setting"), null, current == null);
            Add(L.T("Toujours me prévenir", "Always notify me"), NotifyMode.Always, current?.Mode == NotifyMode.Always);
            Add(L.T("Ne jamais me prévenir", "Never notify me"), NotifyMode.Never, current?.Mode == NotifyMode.Never);
            Add(L.T("Seulement si plus de 5 min", "Only if longer than 5 min"), NotifyMode.Long, current?.Mode == NotifyMode.Long);
            sub.ForeColor = Theme.Text;
            root.DropDownItems.Add(sub);
        }
        root.ForeColor = Theme.Text;
        return root.DropDownItems.Count > 0 ? root : null;
    }

    /// <summary>Toujours une confirmation : la commande est montrée en entier avant d'être exécutée.</summary>
    static void ConfirmRerun(RerunPlan plan)
    {
        string cmd = plan.Command.Length > 600 ? plan.Command[..600] + "…" : plan.Command;
        var res = MessageBox.Show(
            L.T($"Relancer cette commande dans une nouvelle fenêtre ?\n\n{cmd}\n\nDossier : {plan.Folder}",
                $"Run this command again in a new window?\n\n{cmd}\n\nFolder: {plan.Folder}"),
            "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (res == DialogResult.Yes) JobActions.Start(plan);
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
}
