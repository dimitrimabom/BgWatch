namespace BgWatch;

/// <summary>Quota Claude : lecture des journaux en arrière-plan, carte du panneau et alertes.</summary>
internal sealed partial class TrayApp
{
    readonly ClaudeUsageLog _usageLog = new();
    List<QuotaSnapshot> _quotaSnaps = new();
    QuotaReport? _quota;
    readonly HashSet<string> _heavyNotified = new();
    readonly HashSet<string> _limitNotified = new();
    readonly AutoResetEvent _quotaWake = new(false);
    static readonly string[] QuotaPlans = ["Pro", "Max 5x", "Max 20x", "Team", "Enterprise", "Free"];

    void StartQuota()
    {
        var t = new Thread(QuotaLoop) { IsBackground = true, Name = "BgWatch quota", Priority = ThreadPriority.BelowNormal };
        t.Start();
        _popup.List.QuotaClicked += OpenQuotaInput;
        OfferStatusLineOnce();
    }

    /// <summary>
    /// Utilisateurs qui avaient déjà accepté le hook avant la 2.5 : on leur propose une fois la barre d'état
    /// (les nouveaux l'acceptent avec le hook, dans le même message).
    /// </summary>
    void OfferStatusLineOnce()
    {
        if (_settings.StatusLineOffered || !ClaudeHooks.IsInstalled() || ClaudeStatusLine.IsInstalled()) return;
        _settings.StatusLineOffered = true;
        _settings.Save();
        if (ClaudeStatusLine.HasOther()) return;
        _popup.BeginInvoke(() =>
        {
            var msg = L.T(
                "Nouveau : BgWatch affiche votre quota Claude.\n\nPour le chiffre exact quand vous utilisez Claude Code en terminal, BgWatch peut se brancher sur sa barre d'état (" + ClaudeHooks.SettingsPath + "). Sans cela, il l'estime d'après la consommation de ce PC.\n\nUne copie de vos réglages est gardée à côté (settings.json.bgwatch-backup).\n\nBrancher la barre d'état ?",
                "New: BgWatch shows your Claude quota.\n\nFor the exact figure when you use Claude Code in a terminal, BgWatch can plug into its status line (" + ClaudeHooks.SettingsPath + "). Otherwise it estimates it from this PC's usage.\n\nA copy of your settings is kept next to it (settings.json.bgwatch-backup).\n\nPlug in the status line?");
            if (MessageBox.Show(msg, "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
            try { ClaudeStatusLine.Install(); RefreshQuotaSoon(); }
            catch (Exception ex) { Log.Error(ex); }
        });
    }

    void ToggleStatusLine(bool on)
    {
        try
        {
            if (!on) { ClaudeStatusLine.Uninstall(); return; }
            if (!ClaudeStatusLine.Install())
                MessageBox.Show(L.T("Vous avez déjà votre propre barre d'état Claude Code : BgWatch ne la remplace pas.",
                    "You already have your own Claude Code status line: BgWatch does not replace it."), "BgWatch");
            RefreshQuotaSoon();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            MessageBox.Show(L.T("Impossible de modifier les réglages de Claude : ", "Could not change Claude settings: ") + ex.Message, "BgWatch");
        }
    }

    void QuotaLoop()
    {
        while (!_stop)
        {
            try
            {
                if (_settings.ShowQuota && _usageLog.Exists)
                {
                    var snaps = QuotaSnapshots.Load();
                    var entries = _usageLog.Refresh(DateTime.UtcNow);
                    var report = QuotaEstimator.Compute(entries, snaps, DateTime.UtcNow, plan: _settings.QuotaPlan);
                    var lastReply = entries.Where(e => e.SessionId.Length > 0).GroupBy(e => e.SessionId).ToDictionary(g => g.Key, g => g.Max(e => e.Utc));
                    if (!_stop && _popup.IsHandleCreated) _popup.BeginInvoke(() => { ApplyQuota(report, snaps); ClearAnsweredSessions(lastReply); });
                }
                else if (!_stop && _popup.IsHandleCreated) _popup.BeginInvoke(() => ApplyQuota(null, _quotaSnaps));
            }
            catch (Exception ex) { Log.Error(ex); }
            _quotaWake.WaitOne(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>Relit tout de suite (après une saisie ou un changement de réglage).</summary>
    void RefreshQuotaSoon() => _quotaWake.Set();

    void ApplyQuota(QuotaReport? report, List<QuotaSnapshot> snaps)
    {
        _quotaSnaps = snaps;
        _quota = report;
        _popup.List.Quota = _settings.ShowQuota ? report : null;
        if (_popup.Visible) _popup.Relayout();
        if (report != null && _settings.QuotaAlerts) QuotaAlerts(report);
    }

    void QuotaAlerts(QuotaReport q)
    {
        foreach (var w in new[] { q.FiveHour, q.SevenDay })
        {
            if (w.LimitAt is not DateTime at || w.Percent is not double p || p < 50) continue;
            string key = $"{w.Kind}:{w.ResetsAt:O}";
            if (!_limitNotified.Add(key)) continue;
            string win = w.Kind == QuotaKind.FiveHour ? L.T("5 heures", "5-hour") : L.T("de la semaine", "weekly");
            Balloon(L.T($"Quota Claude {win} : ≈ {Fmt.Percent(p)}", $"Claude {win} quota: ≈ {Fmt.Percent(p)}"),
                L.T($"À ce rythme, la limite sera atteinte vers {JobListControl.WhenText(at.ToLocalTime())}, avant la remise à zéro.",
                    $"At this pace, you will hit the limit around {JobListControl.WhenText(at.ToLocalTime())}, before it resets."),
                ToolTipIcon.Warning, ShowPopup);
            return; // une alerte à la fois
        }
        if (q.Heavy is HeavySession h && _heavyNotified.Add(h.SessionId))
        {
            string proj = h.Project is string pr ? Path.GetFileName(pr.TrimEnd('\\', '/')) : "Claude";
            Balloon(L.T($"Conversation lourde : {proj}", $"Heavy conversation: {proj}"),
                L.T($"Chaque message relit {h.ContextTokens / 1000} k tokens. Une nouvelle conversation (ou /compact) consommera beaucoup moins de quota.",
                    $"Every message re-reads {h.ContextTokens / 1000}k tokens. A new conversation (or /compact) will use much less quota."),
                ToolTipIcon.Info, ShowPopup);
        }
    }

    void OpenQuotaInput()
    {
        using var f = new QuotaInputForm(_quota);
        if (f.ShowDialog() != DialogResult.OK || f.Result is not QuotaSnapshot s) return;
        if (s.Plan != null) { _settings.QuotaPlan = s.Plan; _settings.Save(); }
        var list = QuotaSnapshots.Load();
        QuotaSnapshots.Add(list, s);
        QuotaSnapshots.Save(list);
        RefreshQuotaSoon();
    }
}
