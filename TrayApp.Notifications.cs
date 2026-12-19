namespace BgWatch;

internal sealed partial class TrayApp
{
    // ── Historique du jour et « préviens-moi » ─────────────────────────────────────────────────────────
    readonly List<JobSnapshot> _today = new();
    readonly HashSet<string> _watched = new();
    DateTime _todayDate = DateTime.Today;

    void PushToList()
    {
        _popup.List.GroupByProject = _settings.GroupByProject;
        _popup.List.StuckMinutes = _settings.StuckMinutes;
        _popup.List.Running = _running;
        _popup.List.Finished = _finished.ToList();
        _popup.List.Today = _today.ToList();
        _popup.List.Watched = new HashSet<string>(_watched);
        _popup.List.NotifyRules = _settings.NotifyRules;
        if (_popup.Visible) _popup.Relayout();
    }

    readonly HashSet<string> _stuckNotified = new();

    /// <summary>Une seule notification par tâche qui semble bloquée ; elle repart de zéro si la tâche se remet en route.</summary>
    void CheckStuck()
    {
        var now = DateTime.Now;
        _stuckNotified.IntersectWith(_running.Where(j => j.IdleSince != null).Select(j => j.Key));
        if (!_settings.Notify || !_settings.NotifyStuck) return;
        foreach (var j in _running)
        {
            if (!j.IsStuck(_settings.StuckMinutes, now) || !_stuckNotified.Add(j.Key)) continue;
            if (NotifyRules.Find(_settings.NotifyRules, j)?.Mode == NotifyMode.Never) continue; // « jamais » vaut aussi pour « bloquée »
            Balloon(L.T("Peut-être bloquée : ", "Maybe stuck: ") + j.DisplayTitle,
                L.T($"Aucune activité depuis {Fmt.Duration(now - j.IdleSince!.Value)}. Cliquez pour voir.",
                    $"No activity for {Fmt.Duration(now - j.IdleSince!.Value)}. Click to see."),
                ToolTipIcon.Warning, ShowPopup);
            Phone(L.T("Peut-être bloquée : ", "Maybe stuck: ") + j.DisplayTitle,
                L.T($"Aucune activité depuis {Fmt.Duration(now - j.IdleSince!.Value)}", $"No activity for {Fmt.Duration(now - j.IdleSince!.Value)}"), true);
        }
    }

    void NotifyWatched(JobSnapshot f)
    {
        string title = (Fmt.IsInterrupted(f) ? L.T("Interrompu : ", "Interrupted: ")
                       : f.State == JobState.Failed ? L.T("Échec : ", "Failed: ")
                       : L.T("Terminé : ", "Finished: ")) + f.DisplayTitle;
        Balloon(title, $"{Fmt.Exit(f)} · {L.T("durée", "duration")} {Fmt.Duration(f.Duration)}",
            Fmt.IsRealFailure(f) ? ToolTipIcon.Warning : ToolTipIcon.Info, ShowPopup);
        Phone(title, $"{Fmt.Exit(f)} · {L.T("durée", "duration")} {Fmt.Duration(f.Duration)}", Fmt.IsRealFailure(f), force: true);
    }

    // ── Notifications de fin de tâche (issue #1 : trop de notifications d'erreur) ──────────────────────
    static readonly TimeSpan NotifyGap = TimeSpan.FromSeconds(30);
    readonly List<JobSnapshot> _pendingNotify = new();
    DateTime _lastNotify = DateTime.MinValue;

    /// <summary>Arrêt voulu par l'utilisateur (Ctrl+C, fenêtre fermée, kill) : pas une erreur à signaler.</summary>
    static bool IsInterrupted(JobSnapshot f) => Fmt.IsInterrupted(f);

    bool ShouldNotify(JobSnapshot f) =>
        _settings.Notify
        && !f.IsBuiltin                                // résultat inconnu
        && f.State != JobState.Unknown
        && !IsInterrupted(f)
        // Une règle de la commande ou du projet passe avant le réglage général (2.9).
        && (NotifyRules.Decide(_settings.NotifyRules, f, _settings.NotifyFailuresAlways)
            // Un échec se signale quelle que soit sa durée (sauf réglage contraire) : c'est justement quand ça casse vite qu'on le rate.
            ?? ((f.Duration.TotalSeconds >= _settings.NotifyMinSeconds || (_settings.NotifyFailuresAlways && Fmt.IsRealFailure(f)))
                && (!f.FromClaude || _settings.NotifyClaude)));   // Claude affiche déjà lui-même le résultat de ses commandes

    /// <summary>Bilan de la journée, une fois par jour à l'heure choisie (rien si aucune tâche ne s'est terminée).</summary>
    void CheckDaySummary()
    {
        var now = DateTime.Now;
        if (!DaySummary.Due(_settings.DailySummaryHour, _settings.DailySummaryShown, now)) return;
        _settings.DailySummaryShown = now.ToString("yyyy-MM-dd");
        _settings.Save();
        ShowDaySummary(now, manual: false);
    }

    /// <summary>Montre le bilan du jour ; un clic ouvre le panneau, historique déplié.</summary>
    void ShowDaySummary(DateTime day, bool manual)
    {
        if (DaySummary.Build(_today, day) is not DayReport r)
        {
            if (manual) Balloon("BgWatch", L.T("Aucune tâche terminée aujourd'hui.", "No task finished today."), ToolTipIcon.Info);
            return;
        }
        Balloon(r.Title, r.Text, r.Failed > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info, () =>
        {
            _popup.List.TodayExpanded = true;
            ShowPopup();
        });
        if (!manual) Phone(r.Title, r.Counts, r.Failed > 0);   // sur le téléphone : les chiffres seulement
    }

    // ── Téléphone (ntfy) ─────────────────────────────────────────────────────────────────────────────────

    bool PhoneOn() => _settings.NtfyEnabled && _settings.NtfyTopic != null;

    /// <summary>Lignes « Sur le téléphone » : activation, puis (une fois activé) sujet, test, absence et nouveau sujet.</summary>
    IEnumerable<SettingsForm.Row> PhoneRows()
    {
        yield return new SettingsForm.Heading(L.T("Sur le téléphone (ntfy)", "On your phone (ntfy)"));
        yield return new SettingsForm.Toggle(L.T("Envoyer aussi sur mon téléphone", "Also send to my phone"),
            L.T("Titre, résultat et durée seulement, via ntfy.sh", "Title, result and duration only, via ntfy.sh"),
            PhoneOn, v =>
            {
                if (v && !ConfirmPhone()) return;
                _settings.NtfyEnabled = v;
                if (v && !Ntfy.ValidTopic(_settings.NtfyTopic)) _settings.NtfyTopic = Ntfy.NewTopic();
                _settings.Save();
                SettingsForm.Open?.ReplaceSection(NotificationsIndex, NotificationsSection());
            });
        if (!PhoneOn()) yield break;
        string url = Ntfy.SubscribeUrl(_settings.NtfyServer, _settings.NtfyTopic!);
        yield return new SettingsForm.Button(_settings.NtfyTopic!,
            L.T("Votre sujet : abonnez-vous-y dans l'appli ntfy", "Your topic: subscribe to it in the ntfy app"),
            L.T("Copier", "Copy"), () => Clipboard.SetText(url));
        yield return new SettingsForm.Button(L.T("Envoyer un essai", "Send a test"), null, L.T("Essayer", "Try"), async () =>
        {
            bool ok = await Ntfy.SendAsync(_settings.NtfyServer, _settings.NtfyTopic!, "BgWatch",
                L.T("Les notifications arrivent bien sur ce téléphone.", "Notifications reach this phone."), false);
            Balloon("BgWatch", ok ? L.T("Essai envoyé : il doit apparaître sur votre téléphone.", "Test sent: it should appear on your phone.")
                : L.T("Envoi impossible : vérifiez la connexion à Internet.", "Could not send: check the Internet connection."),
                ok ? ToolTipIcon.Info : ToolTipIcon.Warning);
        });
        yield return new SettingsForm.Toggle(L.T("Seulement quand je ne suis pas au PC", "Only when I'm away from the PC"),
            L.T("Aucune action au clavier ou à la souris depuis 2 min", "No keyboard or mouse input for 2 min"),
            () => _settings.NtfyOnlyAway, v => { _settings.NtfyOnlyAway = v; _settings.Save(); });
        yield return new SettingsForm.Button(L.T("Nouveau sujet", "New topic"),
            L.T("Si quelqu'un d'autre connaît le vôtre", "If someone else knows yours"), L.T("Changer", "Change"), () =>
            {
                if (MessageBox.Show(L.T("Changer de sujet ? Il faudra vous abonner au nouveau dans l'appli ntfy.",
                        "Change topic? You will need to subscribe to the new one in the ntfy app."),
                        "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                _settings.NtfyTopic = Ntfy.NewTopic();
                _settings.Save();
                SettingsForm.Open?.ReplaceSection(NotificationsIndex, NotificationsSection());
            });
    }

    /// <summary>Avant le premier envoi : ce qui part, et où.</summary>
    static bool ConfirmPhone() => MessageBox.Show(L.T(
            "BgWatch enverra au service ntfy (ntfy.sh) le titre, le résultat et la durée des tâches dont il vous prévient. "
            + "Jamais la ligne de commande, le dossier ni la sortie.\n\n"
            + "Installez l'appli ntfy sur votre téléphone, puis abonnez-vous au sujet que BgWatch va créer (bouton « Copier »). "
            + "Qui connaît ce sujet peut lire ces notifications : gardez-le pour vous.\n\nActiver ?",
            "BgWatch will send the ntfy service (ntfy.sh) the title, result and duration of the tasks it notifies you about. "
            + "Never the command line, the folder or the output.\n\n"
            + "Install the ntfy app on your phone, then subscribe to the topic BgWatch will create (\"Copy\" button). "
            + "Anyone who knows this topic can read these notifications: keep it to yourself.\n\nTurn on?"),
        "BgWatch", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes;

    // ── Règles par commande et par projet ─────────────────────────────────────────────────────────────

    internal static readonly string[] RuleChoices = [L.T("Toujours", "Always"), L.T("Jamais", "Never"), "> 5 min", "> 15 min", "✕"];

    static int RuleIndex(NotifyRule r) => r.Mode switch
    {
        NotifyMode.Always => 0,
        NotifyMode.Never => 1,
        _ => r.Minutes >= 15 ? 3 : 2,
    };

    /// <summary>Sous-titre d'une règle : ce qu'elle vise (le titre est la commande ou le projet lui-même).</summary>
    internal static string RuleDesc(string kind) =>
        kind == NotifyRules.Command ? L.T("Commande · ✕ retire la règle", "Command · ✕ removes the rule") : L.T("Projet · ✕ retire la règle", "Project · ✕ removes the rule");

    /// <summary>Ajoute, change ou retire une règle (menu d'une tâche ou réglages), puis rafraîchit la rubrique.</summary>
    void SetNotifyRule(string kind, string match, NotifyMode? mode, int minutes = 5)
    {
        _settings.NotifyRules = NotifyRules.Set(_settings.NotifyRules, kind, match, mode, minutes);
        _settings.Save();
        _popup.List.NotifyRules = _settings.NotifyRules;
        SettingsForm.Open?.ReplaceSection(NotificationsIndex, NotificationsSection());
    }

    /// <summary>Lignes des règles dans « Notifications » : un intitulé, une aide quand il n'y en a pas, puis une ligne par règle.</summary>
    IEnumerable<SettingsForm.Row> NotifyRuleRows()
    {
        yield return new SettingsForm.Heading(L.T("Règles par commande ou par projet (passent avant le reste)", "Rules per command or project (override the rest)"));
        if (_settings.NotifyRules.Count == 0)
            yield return new SettingsForm.Info(L.T("Aucune règle", "No rule"),
                () => L.T("Clic droit sur une tâche → Notifications", "Right-click a task → Notifications"), () => null);
        foreach (var r in _settings.NotifyRules)
        {
            var rule = r;
            yield return new SettingsForm.Choice(rule.Match, RuleDesc(rule.Kind), RuleChoices,
                () => RuleIndex(NotifyRules.Get(_settings.NotifyRules, rule.Kind, rule.Match) ?? rule),
                i => SetNotifyRule(rule.Kind, rule.Match, i switch { 0 => NotifyMode.Always, 1 => NotifyMode.Never, 4 => null, _ => NotifyMode.Long }, i == 3 ? 15 : 5))
            { Enabled = () => _settings.Notify };
        }
    }

    /// <summary>Au plus une notification toutes les 30 s ; plusieurs fins rapprochées sont résumées en une seule.</summary>
    void FlushNotifications()
    {
        if (_pendingNotify.Count == 0 || DateTime.Now - _lastNotify < NotifyGap) return;
        _lastNotify = DateTime.Now;
        var list = _pendingNotify.ToList();
        _pendingNotify.Clear();

        if (list.Count == 1)
        {
            var f = list[0];
            string title = (f.State == JobState.Failed ? L.T("Échec : ", "Failed: ") : L.T("Terminé : ", "Finished: ")) + f.DisplayTitle;
            Balloon(title, $"{Fmt.Exit(f)} · {L.T("durée", "duration")} {Fmt.Duration(f.Duration)}",
                f.State == JobState.Failed ? ToolTipIcon.Warning : ToolTipIcon.Info);
            Phone(title, $"{Fmt.Exit(f)} · {L.T("durée", "duration")} {Fmt.Duration(f.Duration)}", f.State == JobState.Failed);
            return;
        }

        int failed = list.Count(f => f.State == JobState.Failed);
        string summary = L.T($"{list.Count} tâches terminées", $"{list.Count} tasks finished")
            + (failed > 0 ? L.T($", dont {failed} en échec", $", {failed} failed") : "");
        string names = string.Join(", ", list.Take(3).Select(f => f.DisplayTitle.Length > 30 ? f.DisplayTitle[..29] + "…" : f.DisplayTitle))
            + (list.Count > 3 ? "…" : "");
        Balloon(summary, names, failed > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
        Phone(summary, names, failed > 0);
    }

    /// <summary>
    /// Copie de la notification sur le téléphone (ntfy), si activé. <paramref name="force"/> : demandé explicitement
    /// (« me prévenir quand elle se termine »), envoyé même quand l'utilisateur est au PC.
    /// </summary>
    void Phone(string title, string text, bool failed, bool force = false)
    {
        if (!_settings.NtfyEnabled || _settings.NtfyTopic is not string topic) return;
        if (_settings.NtfyOnlyAway && !force && !Ntfy.UserAway()) return;
        string server = _settings.NtfyServer;
        _ = Task.Run(() => Ntfy.SendAsync(server, topic, title, text, failed));
    }

    void SetPinned(bool pinned)
    {
        _settings.PanelPinned = pinned;
        _settings.Save();
        _popup.Pinned = _popup.List.Pinned = pinned;
        _popup.List.Invalidate();
    }

    /// <summary>
    /// Cocher / décocher une option ne ferme pas le menu : on peut en régler plusieurs d'affilée.
    /// Un clic ailleurs, Échap ou une commande (Ouvrir, Quitter…) le ferment normalement.
    /// </summary>
    internal static void KeepOpenOnToggle(ToolStrip menu)
    {
        bool keep = false;
        menu.ItemClicked += (_, e) => keep = e.ClickedItem is ToolStripMenuItem { CheckOnClick: true };
        if (menu is ToolStripDropDown dd)
            dd.Closing += (_, e) =>
            {
                if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && keep) e.Cancel = true;
                keep = false;
            };
    }

    void Balloon(string title, string text, ToolTipIcon icon, Action? onClick = null)
    {
        _balloonAction = onClick;
        _icon.ShowBalloonTip(6000, title.Length > 63 ? title[..62] + "…" : title, text, icon);
    }
}
