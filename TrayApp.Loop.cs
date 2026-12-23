namespace BgWatch;

internal sealed partial class TrayApp
{
    void WorkerLoop()
    {
        while (!_stop)
        {
            try
            {
                _scanner.MissedLogEnabled = _settings.MissedLog;
                var r = _scanner.Tick(_settings.IncludeNonInteractive, _settings.ShowClaude);
                if (!_stop && _popup.IsHandleCreated) _popup.BeginInvoke(() => Apply(r));
            }
            catch (Exception ex) { Log.Error(ex); }
            Thread.Sleep(1000);
        }
    }

    void Apply(TickResult r)
    {
        // Tâches annoncées par les agents (serveur MCP) : elles s'ajoutent à ce que le scanner a vu.
        var ag = _agents.Poll();
        if (_settings.AgentsEnabled)
            r = r with
            {
                Running = r.Running.Concat(ag.Running).ToList(),
                Finished = r.Finished.Concat(ag.Finished).ToList(),
                Attention = (r.Attention ?? []).Concat(ag.Attention).ToList(),
                ActiveSessions = (r.ActiveSessions ?? []).Concat(ag.Answered).ToList(),
            };
        ApplyAttention(r);
        _running = r.Running;
        _claudeVersion = r.ClaudeCodeVersion ?? _claudeVersion;
        if (r.ClaudeCompat != _compat) { _compat = r.ClaudeCompat; OnCompatChanged(); }
        foreach (var f in r.Finished)
        {
            _finished.Insert(0, f);
            _today.Insert(0, f);
            RunChain(f);
            if (_watched.Remove(f.Key)) NotifyWatched(f);   // demandé explicitement : tout de suite, sans filtre
            else if (ShouldNotify(f)) _pendingNotify.Add(f);
        }
        FlushNotifications();
        // Une commande terminée reste affichée quelques secondes (le temps de voir son résultat), puis disparaît.
        _finished.RemoveAll(f => f.EndedAt is DateTime t && (DateTime.Now - t).TotalSeconds > _settings.FinishedLingerSeconds);
        if (_finished.Count > 5) _finished.RemoveRange(5, _finished.Count - 5);

        if (_todayDate != DateTime.Today || r.Finished.Count > 0)
        {
            _todayDate = DateTime.Today;
            var kept = HistoryStore.Trim(_today, _settings.HistoryDays);
            _today.Clear();
            _today.AddRange(kept);
            if (r.Finished.Count > 0) HistoryStore.Save(_today);
        }
        _watched.IntersectWith(_running.Select(j => j.Key));
        DropVanishedChains();
        CheckDaySummary();
        PushToList();
        PushPhoneState();
        if (_popup.Visible) _popup.Relayout();
        UpdateIcon();
    }

    void OnAnim(object? s, EventArgs e)
    {
        _phase++;
        _popup.List.Phase = _phase;
        SettingsForm.Open?.Animate(_phase, _popup.List.UpdateState);
        if (_phase % 11 == 0) FlushNotifications(); // ~1 s : notifications mises en attente par l'anti-rafale
        bool indeterminate = _running.Any(j => j.Progress?.Percent == null)
                             || _popup.List.UpdateState is { Kind: UpdateKind.Busy, Percent: null };
        if (_popup.Visible && indeterminate) _popup.List.Invalidate();
        if (_running.Count > 0 && OverallPercent() == null && _phase % 3 == 0) UpdateIcon();
    }

    double? OverallPercent()
    {
        if (_running.Count == 0 || _running.Any(j => j.Progress?.Percent == null)) return null;
        return _running.Average(j => j.Progress!.Percent!.Value);
    }

    void UpdateIcon()
    {
        using var bmp = IconRenderer.Render(_running.Count, OverallPercent(), _phase / 3, _light);
        IntPtr h = bmp.GetHicon();
        var icon = Icon.FromHandle(h);
        _icon.Icon = icon;
        _iconObj?.Dispose();
        if (_hicon != IntPtr.Zero) Native.DestroyIcon(_hicon);
        _iconObj = icon;
        _hicon = h;

        string tip = _running.Count == 0
            ? L.T("BgWatch — rien en cours", "BgWatch — nothing running")
            : "BgWatch\n" + string.Join("\n", _running.Select(j =>
                j.Progress?.Percent is double p ? $"{j.Title} — {Fmt.Percent(p)}" : $"{j.Title} — {Fmt.Clock(j.Duration)}"));
        _icon.Text = tip.Length > 127 ? tip[..126] + "…" : tip;
    }

    void TogglePopup()
    {
        if (_popup.Visible) { _popup.Hide(); return; }
        // Le clic sur l'icône a déjà fermé le panneau (perte de focus) : ne pas le rouvrir aussitôt.
        if ((DateTime.Now - _popup.LastHidden).TotalMilliseconds < 250) return;
        ShowPopup();
    }

    void ShowPopup()
    {
        PushToList();
        _popup.ShowNearTray();
    }
}
