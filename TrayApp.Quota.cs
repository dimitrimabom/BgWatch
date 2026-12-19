namespace BgWatch;

/// <summary>Quota Claude : lecture des journaux en arrière-plan, carte du panneau et alertes.</summary>
internal sealed partial class TrayApp
{
    readonly ClaudeQuotaProvider _claudeQuota = new();
    List<QuotaSnapshot> _quotaSnaps = new();
    QuotaReport? _quota;
    readonly HashSet<string> _heavyNotified = new();
    readonly HashSet<string> _limitNotified = new();
    readonly AutoResetEvent _quotaWake = new(false);
    /// <summary>Du plus petit au plus grand : « Free » = pas d'abonnement payant.</summary>
    static readonly string[] QuotaPlans = ["Free", "Pro", "Max 5x", "Max 20x", "Team", "Enterprise"];

    void StartQuota()
    {
        var t = new Thread(QuotaLoop) { IsBackground = true, Name = "BgWatch quota", Priority = ThreadPriority.BelowNormal };
        t.Start();
        _popup.List.QuotaClicked += OpenQuotaSettings;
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
                if (_settings.ShowQuota && _claudeQuota.IsAvailable)
                {
                    var snaps = QuotaSnapshots.Load();
                    var report = _claudeQuota.Read(snaps, DateTime.UtcNow, _settings.PlanFor(_claudeQuota.Id));
                    var lastReply = _claudeQuota.LastReplies;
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
        SettingsForm.Open?.Invalidate();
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

    // ── Rubrique « Quota » des réglages, groupe Claude : saisie du vrai chiffre, dessinée comme le reste ─────────
    double _draft5, _draftWeek;
    DateTime _draft5Reset, _draftWeekReset;
    DateTime? _quotaSavedAt;

    /// <summary>Repart de ce que BgWatch affiche : l'utilisateur n'a qu'à corriger.</summary>
    void InitQuotaDraft()
    {
        var now = DateTime.Now;
        _draft5 = Math.Clamp(Math.Round(_quota?.FiveHour.Percent ?? 0), 0, 100);
        _draftWeek = Math.Clamp(Math.Round(_quota?.SevenDay.Percent ?? 0), 0, 100);
        _draft5Reset = _quota?.FiveHour.ResetsAt?.ToLocalTime() is DateTime f && f > now ? f : RoundUp(now.AddHours(5), 15);
        _draftWeekReset = _quota?.SevenDay.ResetsAt?.ToLocalTime() is DateTime w && w > now ? w : RoundUp(now.AddDays(7), 60);
        _quotaSavedAt = null;
    }

    static DateTime RoundUp(DateTime t, int minutes)
    {
        var r = new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Kind);
        while (r < t) r = r.AddMinutes(minutes);
        return r;
    }

    void OpenQuotaSettings()
    {
        InitQuotaDraft();
        OpenSettings(QuotaSection);
        SettingsForm.Open?.Invalidate();
    }

    /// <summary>
    /// Rubrique « Quota » : un groupe par agent installé sur ce PC (Claude aujourd'hui ; Gemini et d'autres ensuite).
    /// </summary>
    SettingsForm.Section QuotaSettingsSection()
    {
        var rows = new List<SettingsForm.Row>
        {
            new SettingsForm.Toggle(L.T("Afficher le quota dans le panneau", "Show quota in the panel"),
                L.T("Jauges 5 h et semaine de chaque agent installé", "5-hour and weekly gauges for each installed agent"),
                () => _settings.ShowQuota, v => { _settings.ShowQuota = v; _settings.Save(); RefreshQuotaSoon(); }),
            new SettingsForm.Toggle(L.T("Alertes de quota", "Quota alerts"),
                L.T("Limite proche avant la remise à zéro, conversation très lourde", "Limit near before reset, very heavy conversation"),
                () => _settings.QuotaAlerts, v => { _settings.QuotaAlerts = v; _settings.Save(); }) { Enabled = () => _settings.ShowQuota },
        };
        int agents = rows.Count;
        if (_claudeQuota.IsAvailable) rows.AddRange(ClaudeQuotaRows());
        if (rows.Count == agents)
            rows.Add(new SettingsForm.Info(L.T("Aucun agent compatible", "No compatible agent"),
                () => L.T("Installez Claude Code pour suivre son quota", "Install Claude Code to track its quota"), () => null));
        return new(L.T("Quota", "Quota"), "\uEC4A", rows.ToArray());
    }

    SettingsForm.Row[] ClaudeQuotaRows()
    {
        if (_draft5Reset == default) InitQuotaDraft();
        string Pct(double p) => Fmt.Percent(p);
        static string In(TimeSpan d) => d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes:00}" : $"{Math.Max(0, d.Minutes)} min";
        void Clamp5() { var now = DateTime.Now; if (_draft5Reset < now) _draft5Reset = RoundUp(now, 15); if (_draft5Reset > now.AddHours(5)) _draft5Reset = RoundUp(now.AddHours(5), 15).AddMinutes(-15); }
        void ClampWeek() { var now = DateTime.Now; if (_draftWeekReset < now) _draftWeekReset = RoundUp(now, 60); if (_draftWeekReset > now.AddDays(7)) _draftWeekReset = now.AddDays(7); }

        return
        [
            new SettingsForm.Heading(_claudeQuota.Name),
            new SettingsForm.Info(L.T("Selon BgWatch", "According to BgWatch"),
                () =>
                {
                    if (_quotaSavedAt is DateTime saved) return L.T("Relevé enregistré à ", "Reading saved at ") + saved.ToString("HH:mm");
                    if (_quota == null) return L.T("Pas encore de données", "No data yet");
                    DateTime? m = _quota.FiveHour.MeasuredAt ?? _quota.SevenDay.MeasuredAt;
                    return !_quota.Calibrated ? L.T("Estimation à corriger ci-dessous", "Estimate: correct it below")
                        : m is DateTime t ? L.T("Dernier relevé exact : ", "Last exact reading: ") + JobListControl.WhenText(t.ToLocalTime())
                        : L.T("Estimation", "Estimate");
                },
                () => _quota == null ? null
                    : $"5 h {QuotaValue(_quota.FiveHour)}  ·  {L.T("semaine", "week")} {QuotaValue(_quota.SevenDay)}"),
            new SettingsForm.Stepper(L.T("Session (5 h) : % utilisé", "Session (5 h): % used"),
                L.T("Maj+clic sur − ou + : pas plus grand", "Shift+click on − or +: bigger steps"),
                () => Pct(_draft5), (d, big) => { _draft5 = Math.Clamp(_draft5 + d * (big ? 10 : 1), 0, 100); _quotaSavedAt = null; }),
            new SettingsForm.Stepper(L.T("Session (5 h) : remise à zéro", "Session (5 h): resets"), null,
                () => $"{_draft5Reset:HH:mm} ({In(_draft5Reset - DateTime.Now)})",
                (d, big) => { _draft5Reset = _draft5Reset.AddMinutes(d * (big ? 60 : 15)); Clamp5(); _quotaSavedAt = null; }),
            new SettingsForm.Stepper(L.T("Semaine : % utilisé", "Week: % used"), null,
                () => Pct(_draftWeek), (d, big) => { _draftWeek = Math.Clamp(_draftWeek + d * (big ? 10 : 1), 0, 100); _quotaSavedAt = null; }),
            new SettingsForm.Stepper(L.T("Semaine : remise à zéro", "Week: resets"), null,
                () => _draftWeekReset.ToString("ddd HH:mm", L.Culture),
                (d, big) => { _draftWeekReset = _draftWeekReset.AddHours(d * (big ? 24 : 1)); ClampWeek(); _quotaSavedAt = null; }),
            new SettingsForm.Button(L.T("Enregistrer ces chiffres", "Save these figures"),
                L.T("Depuis l'appli Claude → Réglages → Utilisation", "From the Claude app → Settings → Usage"),
                L.T("Enregistrer", "Save"), SaveQuotaDraft),
            new SettingsForm.Choice(L.T("Abonnement", "Plan"),
                L.T("Base des estimations", "Basis for estimates"),
                QuotaPlans,
                () => Math.Max(0, Array.IndexOf(QuotaPlans, _settings.PlanFor(_claudeQuota.Id))),
                i => { _settings.SetPlan(_claudeQuota.Id, QuotaPlans[i]); _settings.Save(); RefreshQuotaSoon(); }),
            new SettingsForm.Toggle(L.T("Quota exact en terminal (barre d'état)", "Exact quota in terminal (status line)"),
                ClaudeStatusLine.HasOther()
                    ? L.T("Vous avez déjà votre propre barre d'état : elle est conservée", "You already have your own status line: it is kept")
                    : L.T("Claude Code en terminal transmet le vrai % à BgWatch", "Claude Code in a terminal sends the real % to BgWatch"),
                ClaudeStatusLine.IsInstalled, ToggleStatusLine),
        ];
    }

    static string QuotaValue(QuotaWindowState w) =>
        w.Percent is double p ? (w.Estimated ? "≈ " : "") + Fmt.Percent(Math.Round(p, p < 10 ? 1 : 0)) : "—";

    void SaveQuotaDraft()
    {
        var s = new QuotaSnapshot(_claudeQuota.Id, DateTime.UtcNow, _settings.PlanFor(_claudeQuota.Id), "manual",
        [
            new QuotaReading(QuotaEstimator.Key(QuotaKind.FiveHour), _draft5, _draft5Reset.ToUniversalTime()),
            new QuotaReading(QuotaEstimator.Key(QuotaKind.SevenDay), _draftWeek, _draftWeekReset.ToUniversalTime()),
        ]);
        var list = QuotaSnapshots.Load();
        QuotaSnapshots.Add(list, s);
        QuotaSnapshots.Save(list);
        _quotaSavedAt = DateTime.Now;
        RefreshQuotaSoon();
    }
}
