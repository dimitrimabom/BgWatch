namespace BgWatch;

/// <summary>Quota des agents (Claude, Antigravity) : lecture des journaux en arrière-plan, cartes du panneau et alertes.</summary>
internal sealed partial class TrayApp
{
    readonly ClaudeQuotaProvider _claudeQuota = new();
    readonly AntigravityQuotaProvider _antigravityQuota = new();
    readonly CodexQuotaProvider _codexQuota = new();
    readonly ManualMonthlyQuotaProvider _cursorQuota = ManualMonthlyQuotaProvider.Cursor();
    readonly ManualMonthlyQuotaProvider _copilotQuota = ManualMonthlyQuotaProvider.Copilot();
    IQuotaProvider[] QuotaProviders => [_claudeQuota, _antigravityQuota, _codexQuota, _cursorQuota, _copilotQuota];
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
                    foreach (var p in QuotaProviders.Where(p => p.IsAvailable))
                    {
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

    // ── Rubrique « Quota » des réglages : un groupe par agent, saisie du vrai chiffre ───────────────────────

    /// <summary>Chiffres en cours de saisie pour un agent (toujours en % utilisé, même si l'écran les montre en % restant).</summary>
    sealed class QuotaDraft
    {
        public double Five, Week;
        public DateTime FiveReset, WeekReset;
        public DateTime? SavedAt;
    }

    readonly Dictionary<string, QuotaDraft> _drafts = new();

    QuotaDraft Draft(string provider)
    {
        if (!_drafts.TryGetValue(provider, out var d)) _drafts[provider] = d = NewDraft(provider);
        return d;
    }

    /// <summary>Repart de ce que BgWatch affiche : l'utilisateur n'a qu'à corriger.</summary>
    QuotaDraft NewDraft(string provider)
    {
        var now = DateTime.Now;
        var q = QuotaOf(provider);
        return new QuotaDraft
        {
            Five = Math.Clamp(Math.Round(q?.FiveHour.Percent ?? 0), 0, 100),
            Week = Math.Clamp(Math.Round(q?.SevenDay.Percent ?? 0), 0, 100),
            FiveReset = q?.FiveHour.ResetsAt?.ToLocalTime() is DateTime f && f > now ? f : RoundUp(now.AddHours(5), 15),
            WeekReset = q?.SevenDay.ResetsAt?.ToLocalTime() is DateTime w && w > now ? w
                : provider is "cursor" or "copilot" ? new DateTime(now.Year, now.Month, 1).AddMonths(1) : RoundUp(now.AddDays(7), 60),
        };
    }

    static DateTime RoundUp(DateTime t, int minutes)
    {
        var r = new DateTime(t.Year, t.Month, t.Day, t.Hour, 0, 0, t.Kind);
        while (r < t) r = r.AddMinutes(minutes);
        return r;
    }

    /// <summary>Onglet de la page Quotas (0 = premier agent installé).</summary>
    int _quotaTab;

    /// <summary>Agents dont le quota est suivi sur ce PC, dans l'ordre des onglets.</summary>
    List<(string Id, string Tab)> QuotaAgents()
    {
        var l = new List<(string, string)>();
        if (_claudeQuota.IsAvailable) l.Add((_claudeQuota.Id, _claudeQuota.Name));
        if (_antigravityQuota.IsAvailable) l.Add((_antigravityQuota.Id, _antigravityQuota.Name));
        if (_codexQuota.IsAvailable) l.Add((_codexQuota.Id, _codexQuota.Name));
        if (_cursorQuota.IsAvailable) l.Add((_cursorQuota.Id, _cursorQuota.Name));
        if (_copilotQuota.IsAvailable) l.Add((_copilotQuota.Id, _copilotQuota.Name));
        return l;
    }

    void OpenQuotaSettings(string provider)
    {
        _drafts[provider] = NewDraft(provider);
        int i = QuotaAgents().FindIndex(a => a.Id == provider);
        if (i >= 0) _quotaTab = i;
        OpenSettings(QuotaSection);
        SettingsForm.Open?.Invalidate();
    }

    /// <summary>
    /// Rubrique « Quotas » : affichage et alertes, puis un onglet par agent installé (Claude | Antigravity), côte à côte.
    /// Un clic sur un onglet change les champs en dessous.
    /// </summary>
    SettingsForm.Section QuotaSettingsSection()
    {
        var agents = QuotaAgents();
        _quotaTab = Math.Clamp(_quotaTab, 0, Math.Max(0, agents.Count - 1));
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
        if (agents.Count == 0)
            rows.Add(new SettingsForm.Info(L.T("Aucun agent compatible", "No compatible agent"),
                () => L.T("Installez un agent (Claude Code, Codex, Antigravity, Cursor, Copilot) pour suivre son quota", "Install an agent (Claude Code, Codex, Antigravity, Cursor, Copilot) to track its quota"), () => null));
        else
        {
            rows.Add(new SettingsForm.Heading(L.T("Corriger les chiffres d'un agent", "Correct an agent's figures")));
            rows.Add(new SettingsForm.Tabs(agents.Select(a => a.Tab).ToArray(), () => _quotaTab, i => _quotaTab = i));
            for (int i = 0; i < agents.Count; i++)
            {
                int tab = i;
                var agentRows = agents[i].Id == _claudeQuota.Id ? ClaudeQuotaRows() : agents[i].Id == _codexQuota.Id ? CodexQuotaRows() : agents[i].Id is "cursor" or "copilot" ? MonthlyQuotaRows(agents[i].Id, agents[i].Tab) : AntigravityQuotaRows();
                rows.AddRange(agentRows.Select(r => r with { Visible = () => _quotaTab == tab }));
            }
        }
        return new(L.T("Quotas", "Quotas"), "\uEC4A", rows.ToArray(), GroupWatch,
            L.T("Ce qu'il reste sur chaque abonnement, à caler sur le vrai chiffre.", "What is left on each plan, to calibrate on the real figure."));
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

    // ── Saisie directe : on peut taper la valeur au lieu de cliquer sur − et + ──────────────────────
    static bool TryPercent(string s, out double v)
    {
        s = s.Replace("%", "").Replace(',', '.').Trim();
        return double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && v >= 0 && v <= 100;
    }

    /// <summary>« 13:15 », « 13h15 » ou « 13 » : la prochaine fois que l'horloge affichera cette heure.</summary>
    static bool TryClock(string s, out DateTime next)
    {
        next = default;
        s = s.Trim().Replace('h', ':').Replace('H', ':');
        if (s.EndsWith(':')) s += "00";
        if (!s.Contains(':')) s += ":00";
        if (!TimeSpan.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var t) || t < TimeSpan.Zero || t >= TimeSpan.FromHours(24)) return false;
        next = DateTime.Today + t;
        if (next < DateTime.Now) next = next.AddDays(1);
        return true;
    }

    /// <summary>Une date avec ou sans heure (« 28/12 », « 28/12 06:00 »), sinon une heure seule.</summary>
    static bool TryWhen(string s, out DateTime when)
    {
        if (DateTime.TryParse(s, L.Culture, System.Globalization.DateTimeStyles.None, out when))
        {
            if (when < DateTime.Now && when.Year == DateTime.Now.Year && when.Date != DateTime.Today) { try { when = when.AddYears(1); } catch { } }
            return true;
        }
        return TryClock(s, out when);
    }

    static string In(TimeSpan d) => d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes:00}" : $"{Math.Max(0, d.Minutes)} min";

    /// <summary>Ligne « Selon BgWatch » : ce que l'agent affiche aujourd'hui, et d'où vient le chiffre.</summary>
    SettingsForm.Info StatusRow(string provider, string uncalibrated) =>
        new(L.T("Selon BgWatch", "According to BgWatch"),
            () =>
            {
                var q = QuotaOf(provider);
                if (Draft(provider).SavedAt is DateTime saved) return L.T("Relevé enregistré à ", "Reading saved at ") + saved.ToString("HH:mm");
                if (q == null) return L.T("Pas encore de données", "No data yet");
                DateTime? m = q.FiveHour.MeasuredAt ?? q.SevenDay.MeasuredAt;
                return !q.Calibrated ? uncalibrated
                    : m is DateTime t ? L.T("Dernier relevé exact : ", "Last exact reading: ") + JobListControl.WhenText(t.ToLocalTime())
                    : L.T("Estimation", "Estimate");
            },
            () => QuotaOf(provider) is not QuotaReport q ? null
                : (q.HasFiveHour ? $"5 h {QuotaValue(q.FiveHour)}  ·  " : "") + $"{L.T("semaine", "week")} {QuotaValue(q.SevenDay)}");

    /// <summary>
    /// Les quatre saisies d'un agent. <paramref name="remaining"/> : l'agent affiche le % restant (Antigravity) ;
    /// la saisie suit son écran, BgWatch stocke le % utilisé. <paramref name="five"/> grise la fenêtre de 5 h
    /// quand l'abonnement n'en a pas.
    /// </summary>
    IEnumerable<SettingsForm.Row> DraftRows(string provider, bool remaining, Func<bool>? five = null)
    {
        var d = Draft(provider);
        void Clamp5() { var now = DateTime.Now; if (d.FiveReset < now) d.FiveReset = RoundUp(now, 15); if (d.FiveReset > now.AddHours(5)) d.FiveReset = RoundUp(now.AddHours(5), 15).AddMinutes(-15); }
        void ClampWeek() { var now = DateTime.Now; if (d.WeekReset < now) d.WeekReset = RoundUp(now, 60); if (d.WeekReset > now.AddDays(7)) d.WeekReset = now.AddDays(7); }
        string Shown(double used) => Fmt.Percent(remaining ? 100 - used : used);
        double Step(double used, int dir, bool big) => Math.Clamp(used + (remaining ? -dir : dir) * (big ? 10 : 1), 0, 100);
        string pct = remaining ? L.T("% restant", "% left") : L.T("% utilisé", "% used");

        yield return new SettingsForm.Stepper(L.T($"Session (5 h) : {pct}", $"Session (5 h): {pct}"),
            L.T("Cliquez sur la valeur pour la taper. Maj+clic sur − ou + : pas plus grand", "Click the value to type it. Shift+click on − or +: bigger steps"),
            () => Shown(d.Five), (dir, big) => { d.Five = Step(d.Five, dir, big); d.SavedAt = null; },
            t => { if (!TryPercent(t, out var v)) return false; d.Five = remaining ? 100 - v : v; d.SavedAt = null; return true; },
            () => Math.Round(remaining ? 100 - d.Five : d.Five).ToString()) { Enabled = five };
        yield return new SettingsForm.Stepper(L.T("Session (5 h) : remise à zéro", "Session (5 h): resets"), null,
            () => $"{d.FiveReset:HH:mm} ({In(d.FiveReset - DateTime.Now)})",
            (dir, big) => { d.FiveReset = d.FiveReset.AddMinutes(dir * (big ? 60 : 15)); Clamp5(); d.SavedAt = null; },
            t => { if (!TryClock(t, out var n)) return false; d.FiveReset = n; Clamp5(); d.SavedAt = null; return true; },
            () => d.FiveReset.ToString("HH:mm")) { Enabled = five };
        yield return new SettingsForm.Stepper(L.T($"Semaine : {pct}", $"Week: {pct}"), null,
            () => Shown(d.Week), (dir, big) => { d.Week = Step(d.Week, dir, big); d.SavedAt = null; },
            t => { if (!TryPercent(t, out var v)) return false; d.Week = remaining ? 100 - v : v; d.SavedAt = null; return true; },
            () => Math.Round(remaining ? 100 - d.Week : d.Week).ToString());
        yield return new SettingsForm.Stepper(L.T("Semaine : remise à zéro", "Week: resets"), null,
            () => d.WeekReset.ToString("ddd HH:mm", L.Culture),
            (dir, big) => { d.WeekReset = d.WeekReset.AddHours(dir * (big ? 24 : 1)); ClampWeek(); d.SavedAt = null; },
            t => { if (!TryWhen(t, out var n)) return false; d.WeekReset = n; ClampWeek(); d.SavedAt = null; return true; },
            () => d.WeekReset.ToString("g", L.Culture));
    }

    SettingsForm.Row[] ClaudeQuotaRows()
    {
        string id = _claudeQuota.Id;
        return
        [
            StatusRow(id, L.T("Estimation à corriger ci-dessous", "Estimate: correct it below")),
            .. DraftRows(id, remaining: false),
            new SettingsForm.Button(L.T("Enregistrer ces chiffres", "Save these figures"),
                L.T("Depuis l'appli Claude → Réglages → Utilisation", "From the Claude app → Settings → Usage"),
                L.T("Enregistrer", "Save"), () => SaveQuotaDraft(id, withFive: true), L.T("Enregistré ✓", "Saved ✓")),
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

    /// <summary>Codex donne lui-même ses limites exactes : rien à saisir, seulement l'état de la lecture.</summary>
    SettingsForm.Row[] CodexQuotaRows() =>
    [
        new SettingsForm.Info(L.T("Selon Codex", "According to Codex"),
            () => QuotaOf(_codexQuota.Id) is QuotaReport q && q.HasLogs
                ? L.T("Chiffres exacts, lus dans ses sessions", "Exact figures, read from its sessions")
                : L.T("Aucune session récente : lancez Codex une fois", "No recent session: run Codex once"),
            () => QuotaOf(_codexQuota.Id) is not QuotaReport q ? null
                : (q.HasFiveHour ? $"5 h {QuotaValue(q.FiveHour)}  ·  " : "") + $"{L.T("semaine", "week")} {QuotaValue(q.SevenDay)}"),
        new SettingsForm.Info(L.T("Rien à corriger", "Nothing to correct"),
            () => L.T("Codex note lui-même ses limites : BgWatch les recopie sans rien estimer.", "Codex writes its own limits: BgWatch copies them without estimating anything."), () => null),
    ];

    /// <summary>Cursor et Copilot : quota mensuel que BgWatch ne peut pas lire, on le saisit depuis la page d'usage du compte.</summary>
    SettingsForm.Row[] MonthlyQuotaRows(string id, string name)
    {
        var d = Draft(id);
        return
        [
            new SettingsForm.Info(L.T("Selon BgWatch", "According to BgWatch"),
                () => d.SavedAt is DateTime s ? L.T("Relevé enregistré à ", "Reading saved at ") + s.ToString("HH:mm")
                    : QuotaOf(id)?.SevenDay.MeasuredAt is DateTime t ? L.T("Dernière saisie : ", "Last entry: ") + JobListControl.WhenText(t.ToLocalTime())
                    : L.T("Saisissez votre usage du mois", "Enter this month's usage"),
                () => QuotaOf(id) is QuotaReport q ? $"{L.T("mois", "month")} {QuotaValue(q.SevenDay)}" : null),
            new SettingsForm.Stepper(L.T("Mois : % utilisé", "Month: % used"),
                L.T($"Sur la page d'usage de votre compte {name}. Cliquez sur la valeur pour la taper. Maj+clic : pas plus grand", $"On your {name} account's usage page. Click the value to type it. Shift+click: bigger steps"),
                () => Fmt.Percent(d.Week), (dir, big) => { d.Week = Math.Clamp(d.Week + dir * (big ? 10 : 1), 0, 100); d.SavedAt = null; },
                t => { if (!TryPercent(t, out var v)) return false; d.Week = v; d.SavedAt = null; return true; },
                () => Math.Round(d.Week).ToString()),
            new SettingsForm.Stepper(L.T("Mois : remise à zéro", "Month: resets"),
                L.T("Le jour où votre quota se renouvelle. Maj+clic : une semaine", "The day your quota renews. Shift+click: one week"),
                () => d.WeekReset.ToString("d MMM", L.Culture),
                (dir, big) =>
                {
                    var n = d.WeekReset.AddDays(dir * (big ? 7 : 1));
                    d.WeekReset = n <= DateTime.Now ? DateTime.Now.Date.AddDays(1) : n > DateTime.Now.AddDays(33) ? DateTime.Now.AddDays(33).Date : n;
                    d.SavedAt = null;
                },
                t =>
                {
                    if (!TryWhen(t, out var n)) return false;
                    d.WeekReset = n.Date <= DateTime.Now.Date ? DateTime.Now.Date.AddDays(1) : n.Date > DateTime.Now.AddDays(33).Date ? DateTime.Now.AddDays(33).Date : n.Date;
                    d.SavedAt = null; return true;
                },
                () => d.WeekReset.ToString("d", L.Culture)),
            new SettingsForm.Button(L.T("Enregistrer ces chiffres", "Save these figures"),
                L.T("Sans enregistrement, la jauge garde l'ancien chiffre", "Without saving, the gauge keeps the old figure"),
                L.T("Enregistrer", "Save"), () => SaveQuotaDraft(id, withFive: false), L.T("Enregistré ✓", "Saved ✓")),
        ];
    }

    SettingsForm.Row[] AntigravityQuotaRows()
    {
        string id = _antigravityQuota.Id;
        string[] plans = AntigravityQuotaProvider.Plans;
        bool Five() => AntigravityQuotaProvider.HasFiveHour(_settings.PlanFor(id, DefaultPlan(id)));
        return
        [
            StatusRow(id, L.T("Saisissez un relevé pour avoir un %", "Enter a reading to get a %")),
            .. DraftRows(id, remaining: true, Five),
            new SettingsForm.Button(L.T("Enregistrer ces chiffres", "Save these figures"),
                L.T("Antigravity → modèle → View Usage, groupe Gemini", "Antigravity → model picker → View Usage, Gemini group"),
                L.T("Enregistrer", "Save"), () => SaveQuotaDraft(id, withFive: Five()), L.T("Enregistré ✓", "Saved ✓")),
            new SettingsForm.Choice(L.T("Abonnement", "Plan"),
                L.T("AI Pro et AI Ultra : 5 h et semaine ; sinon la semaine", "AI Pro and AI Ultra: 5 h and week; otherwise week only"),
                plans,
                () => Math.Max(0, Array.IndexOf(plans, _settings.PlanFor(id, DefaultPlan(id)))),
                i => { _settings.SetPlan(id, plans[i]); _settings.Save(); RefreshQuotaSoon(); }),
        ];
    }

    static string QuotaValue(QuotaWindowState w) =>
        w.Percent is double p ? (w.Estimated ? "≈ " : "") + Fmt.Percent(Math.Round(p, p < 10 ? 1 : 0)) : "-";

    void SaveQuotaDraft(string provider, bool withFive)
    {
        var d = Draft(provider);
        var windows = new List<QuotaReading>();
        if (withFive) windows.Add(new QuotaReading(QuotaEstimator.Key(QuotaKind.FiveHour), d.Five, d.FiveReset.ToUniversalTime()));
        windows.Add(new QuotaReading(QuotaEstimator.Key(QuotaKind.SevenDay), d.Week, d.WeekReset.ToUniversalTime()));
        var s = new QuotaSnapshot(provider, DateTime.UtcNow, _settings.PlanFor(provider, DefaultPlan(provider)), "manual", windows.ToArray());
        var list = QuotaSnapshots.Load();
        QuotaSnapshots.Add(list, s);
        QuotaSnapshots.Save(list);
        d.SavedAt = DateTime.Now;
        RefreshQuotaSoon();
    }
}
