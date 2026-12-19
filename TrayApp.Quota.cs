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

    void StartQuota()
    {
        var t = new Thread(QuotaLoop) { IsBackground = true, Name = "BgWatch quota", Priority = ThreadPriority.BelowNormal };
        t.Start();
        _popup.List.QuotaClicked += OpenQuotaInput;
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
                    var report = QuotaEstimator.Compute(entries, snaps, DateTime.UtcNow);
                    if (!_stop && _popup.IsHandleCreated) _popup.BeginInvoke(() => ApplyQuota(report, snaps));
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
        var list = QuotaSnapshots.Load();
        QuotaSnapshots.Add(list, s);
        QuotaSnapshots.Save(list);
        RefreshQuotaSoon();
    }
}
