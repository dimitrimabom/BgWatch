namespace BgWatch;

/// <summary>Quota des agents (Claude, Antigravity) : lecture des journaux en arrière-plan, cartes du panneau et alertes.</summary>
internal sealed partial class TrayApp
{
    readonly ClaudeQuotaProvider _claudeQuota = new();
    readonly AntigravityQuotaProvider _antigravityQuota = new();
    readonly CodexQuotaProvider _codexQuota = new();
    readonly PlannedQuotaProvider _cursorQuota = PlannedQuotaProvider.Cursor();
    readonly PlannedQuotaProvider _copilotQuota = PlannedQuotaProvider.Copilot();
    readonly PlannedQuotaProvider _geminiQuota = PlannedQuotaProvider.Gemini();
    /// <summary>Dans l'ordre des cartes du panneau : ceux dont BgWatch lit le quota, puis ceux qui arrivent.</summary>
    IQuotaProvider[] QuotaProviders => [_claudeQuota, _antigravityQuota, _codexQuota, _cursorQuota, _copilotQuota, _geminiQuota];
    List<QuotaSnapshot> _quotaSnaps = new();
    /// <summary>Dernier état de chaque agent, par identifiant.</summary>
    Dictionary<string, QuotaReport> _quotas = new();
    readonly HashSet<string> _heavyNotified = new();
    readonly HashSet<string> _limitNotified = new();
    readonly AutoResetEvent _quotaWake = new(false);
    /// <summary>Du plus petit au plus grand : « Free » = pas d'abonnement payant.</summary>
    static readonly string[] QuotaPlans = ["Free", "Pro", "Max 5x", "Max 20x", "Team", "Enterprise"];

    void StartQuota()
    {
        var t = new Thread(QuotaLoop) { IsBackground = true, Name = "BgWatch quota", Priority = ThreadPriority.BelowNormal };
        t.Start();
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
        try
        {
            // Première fois : reprend ce que les journaux gardent encore (90 jours), pour que l'historique ne parte pas de zéro.
            if (UsageHistory.NeedsBackfill)
            {
                var back = TimeSpan.FromDays(90);
                var c = new ClaudeUsageLog(keep: back); if (c.Exists) UsageHistory.Record("claude", c.Refresh(DateTime.UtcNow));
                var a = new AntigravityUsageLog(keep: back); if (a.Exists) UsageHistory.Record("antigravity", a.Refresh(DateTime.UtcNow));
            }
        }
        catch (Exception ex) { Log.Error(ex); }
        while (!_stop)
        {
            try
            {
                var reports = new List<QuotaReport>();
                IReadOnlyDictionary<string, DateTime>? lastReply = null;
                var snaps = _quotaSnaps;
                if (_settings.ShowQuota)
                {
                    if (_settings.ClaudeOAuthUsage && _claudeQuota.IsAvailable) ClaudeOAuthUsage.Poll(DateTime.UtcNow);
                    snaps = QuotaSnapshots.Load();
                    if (_settings.ClaudeDesktopUsage && ClaudeDesktopUsage.Read(snaps, DateTime.UtcNow) is { } ds
                        && !snaps.Any(x => x.Provider == ds.Provider && x.TakenAt == ds.TakenAt))
                    { QuotaSnapshots.Add(snaps, ds); QuotaSnapshots.Save(snaps); }
                    if (_settings.AntigravityLocalUsage && AntigravityLocalQuota.Read(DateTime.UtcNow) is { } ag)
                    {
                        snaps.RemoveAll(x => x.Provider == "antigravity" && x.Source == AntigravityLocalQuota.Source); // un seul relevé local gardé
                        QuotaSnapshots.Add(snaps, ag); QuotaSnapshots.Save(snaps);
                    }
                    foreach (var p in QuotaProviders)
                    {
                        if (!p.IsAvailable) { reports.Add(QuotaReport.NotAvailable(p.Name, p.Id, QuotaReport.Missing)); continue; }
                        try { reports.Add(p.Read(snaps, DateTime.UtcNow, _settings.PlanFor(p.Id, DefaultPlan(p.Id)))); }
                        catch (Exception ex) { Log.Error(ex); } // un agent en panne ne prive pas les autres de leur carte
                    }
                    if (_claudeQuota.IsAvailable) lastReply = _claudeQuota.LastReplies;
                }
                if (!_stop && _popup.IsHandleCreated)
                    _popup.BeginInvoke(() => { ApplyQuota(reports, snaps); if (lastReply != null) ClearAnsweredSessions(lastReply); });
            }
            catch (Exception ex) { Log.Error(ex); }
            _quotaWake.WaitOne(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>Abonnement supposé avant tout choix : Pro pour Claude (réglage historique), gratuit pour Antigravity.</summary>
    static string DefaultPlan(string provider) => provider == "antigravity" ? "Free" : "Pro";

    /// <summary>Relit tout de suite (après une saisie ou un changement de réglage).</summary>
    void RefreshQuotaSoon() => _quotaWake.Set();

    QuotaReport? QuotaOf(string provider) => _quotas.GetValueOrDefault(provider);

    void ApplyQuota(List<QuotaReport> reports, List<QuotaSnapshot> snaps)
    {
        _quotaSnaps = snaps;
        UpdateRefreshState(snaps);
        _quotas = reports.ToDictionary(r => r.ProviderId);
        _popup.List.Quotas = _settings.ShowQuota ? reports : [];
        PushPhoneState();
        if (_popup.Visible) _popup.Relayout();
        SettingsForm.Open?.Invalidate();
        if (_settings.QuotaAlerts)
            foreach (var r in reports) QuotaAlerts(r);
    }

    void QuotaAlerts(QuotaReport q)
    {
        foreach (var w in q.HasFiveHour ? new[] { q.FiveHour, q.SevenDay } : new[] { q.SevenDay })
        {
            if (w.LimitAt is not DateTime at || w.Percent is not double p || p < 50) continue;
            string key = $"{q.ProviderId}:{w.Kind}:{w.ResetsAt:O}";
            if (!_limitNotified.Add(key)) continue;
            string win = w.Kind == QuotaKind.FiveHour ? L.T("5 heures", "5-hour") : q.Monthly ? L.T("du mois", "monthly") : L.T("de la semaine", "weekly");
            Balloon(L.T($"Quota {q.Provider} {win} : ≈ {Fmt.Percent(p)}", $"{q.Provider} {win} quota: ≈ {Fmt.Percent(p)}"),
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

    /// <summary>Ce que dit un agent dans la rubrique : « Indisponible pour le moment » ou d'où vient son chiffre.</summary>
    string AgentState(string id) => QuotaOf(id) switch
    {
        null => L.T("Pas encore de données", "No data yet"),
        { Unavailable: not null } => L.T("Indisponible pour le moment", "Unavailable for now"),
        { Calibrated: true } q when (q.HasFiveHour ? q.FiveHour.MeasuredAt : q.SevenDay.MeasuredAt) != null => L.T("Chiffre exact", "Exact figure"),
        _ => L.T("Estimation", "Estimate"),
    };

    string? AgentFigures(string id) => QuotaOf(id) switch
    {
        { Unavailable: QuotaReport.Planned } => L.T("Prévu", "Planned"),
        { Unavailable: not null } => L.T("Non installé", "Not installed"),
        QuotaReport q when q.FiveHour.Percent != null || q.SevenDay.Percent != null =>
            (q.HasFiveHour ? $"5 h {QuotaValue(q.FiveHour)}  ·  " : "") + $"{L.T("semaine", "week")} {QuotaValue(q.SevenDay)}",
        _ => null,
    };

    /// <summary>
    /// Rubrique « Quotas » : affichage et alertes, puis l'état de chaque agent. Aucun chiffre ne se saisit à la main :
    /// il vient de l'agent lui-même, sinon la carte dit « Indisponible pour le moment ».
    /// </summary>
    SettingsForm.Section QuotaSettingsSection()
    {
        var rows = new List<SettingsForm.Row>
        {
            new SettingsForm.Toggle(L.T("Afficher les quotas dans le panneau", "Show quotas in the panel"),
                L.T("Une ligne par agent, avec les jauges 5 heures et semaine", "One line per agent, with the 5-hour and weekly gauges"),
                () => _settings.ShowQuota, v => { _settings.ShowQuota = v; _settings.Save(); RefreshQuotaSoon(); }),
            new SettingsForm.Toggle(L.T("Me prévenir quand une limite approche", "Alert me when a limit is near"),
                L.T("Avant la remise à zéro, ou quand une conversation devient très lourde", "Before the reset, or when a conversation gets very heavy"),
                () => _settings.QuotaAlerts, v => { _settings.QuotaAlerts = v; _settings.Save(); }) { Enabled = () => _settings.ShowQuota },
            new SettingsForm.Toggle(L.T("Conseiller vers quel agent basculer", "Suggest which agent to switch to"),
                L.T("Dans le panneau, quand un agent approche de sa limite et qu'un autre a de la marge (chiffres relevés seulement)", "In the panel, when one agent nears its limit and another has room (measured figures only)"),
                () => _settings.QuotaAdvice, v => { _settings.QuotaAdvice = v; _settings.Save(); PushToList(); }) { Enabled = () => _settings.ShowQuota },
        };
        foreach (var h in HistoryRows()) rows.Add(h);
        rows.Add(new SettingsForm.Heading(L.T("Agents suivis", "Tracked agents")));
        foreach (var p in QuotaProviders)
        {
            string id = p.Id;
            rows.Add(new SettingsForm.Info(p.Name, () => AgentState(id), () => AgentFigures(id)));
        }
        rows.Add(new SettingsForm.Heading("Claude"));
        rows.AddRange(ClaudeQuotaRows());
        return new(L.T("Quotas", "Quotas"), "\uEC4A", rows.ToArray(), GroupWatch,
            L.T("Ce qu'il reste sur chaque abonnement, tel que l'agent le donne.", "What is left on each plan, as the agent reports it."));
    }

    /// <summary>Consommation passée de chaque agent dont BgWatch lit les journaux, au-delà des 8 jours relus (coût équivalent tarif API).</summary>
    IEnumerable<SettingsForm.Row> HistoryRows()
    {
        var shown = new[] { (Id: "claude", Name: "Claude"), (Id: "antigravity", Name: "Antigravity") }
            .Where(a => UsageHistory.Since(a.Id) != null).ToList();
        if (shown.Count == 0) yield break;
        yield return new SettingsForm.Heading(L.T("Consommation passée (équivalent tarif API)", "Past usage (API-rate equivalent)"));
        foreach (var a in shown)
        {
            var id = a.Id;
            yield return new SettingsForm.Info(a.Name,
                () => L.T("Depuis le ", "Since ") + (UsageHistory.Since(id) is DateTime d ? d.ToString("d MMM yyyy") : "-"),
                () => $"7 {L.T("j", "d")} {Usd(UsageHistory.Total(id, 7))}  ·  30 {L.T("j", "d")} {Usd(UsageHistory.Total(id, 30))}  ·  90 {L.T("j", "d")} {Usd(UsageHistory.Total(id, 90))}  ·  12 {L.T("mois", "mo")} {Usd(UsageHistory.Total(id, 365))}");
        }
    }

    static string Usd(double v) => v < 10 ? $"${v:0.00}" : $"${v:0}";

    /// <summary>Claude : l'abonnement (base des estimations quand aucun chiffre exact n'arrive) et la barre d'état du terminal.</summary>
    SettingsForm.Row[] ClaudeQuotaRows()
    {
        string id = _claudeQuota.Id;
        return
        [
            new SettingsForm.Choice(L.T("Abonnement", "Plan"),
                L.T("Base des estimations", "Basis for estimates"),
                QuotaPlans,
                () => Math.Max(0, Array.IndexOf(QuotaPlans, _settings.PlanFor(id, DefaultPlan(id)))),
                i => { _settings.SetPlan(id, QuotaPlans[i]); _settings.Save(); RefreshQuotaSoon(); }),
            new SettingsForm.Toggle(L.T("Quota exact en terminal (barre d'état)", "Exact quota in terminal (status line)"),
                ClaudeStatusLine.HasOther()
                    ? L.T("Vous avez déjà votre propre barre d'état : elle est conservée", "You already have your own status line: it is kept")
                    : L.T("Claude Code en terminal transmet le vrai % à BgWatch", "Claude Code in a terminal sends the real % to BgWatch"),
                ClaudeStatusLine.IsInstalled, ToggleStatusLine),
        ];
    }

    static string QuotaValue(QuotaWindowState w) =>
        w.Percent is double p ? (w.Estimated ? "≈ " : "") + Fmt.Percent(Math.Round(p, p < 10 ? 1 : 0)) : "-";
}
