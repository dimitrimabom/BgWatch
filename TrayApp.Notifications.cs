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
            Balloon(L.T("Peut-être bloquée : ", "Maybe stuck: ") + j.DisplayTitle,
                L.T($"Aucune activité depuis {Fmt.Duration(now - j.IdleSince!.Value)}. Cliquez pour voir.",
                    $"No activity for {Fmt.Duration(now - j.IdleSince!.Value)}. Click to see."),
                ToolTipIcon.Warning, ShowPopup);
        }
    }

    void NotifyWatched(JobSnapshot f)
    {
        string title = (Fmt.IsInterrupted(f) ? L.T("Interrompu : ", "Interrupted: ")
                       : f.State == JobState.Failed ? L.T("Échec : ", "Failed: ")
                       : L.T("Terminé : ", "Finished: ")) + f.DisplayTitle;
        Balloon(title, $"{Fmt.Exit(f)} · {L.T("durée", "duration")} {Fmt.Duration(f.Duration)}",
            Fmt.IsRealFailure(f) ? ToolTipIcon.Warning : ToolTipIcon.Info, ShowPopup);
    }

    // ── Notifications de fin de tâche (issue #1 : trop de notifications d'erreur) ──────────────────────
    static readonly TimeSpan NotifyGap = TimeSpan.FromSeconds(30);
    readonly List<JobSnapshot> _pendingNotify = new();
    DateTime _lastNotify = DateTime.MinValue;

    /// <summary>Arrêt voulu par l'utilisateur (Ctrl+C, fenêtre fermée, kill) : pas une erreur à signaler.</summary>
    static bool IsInterrupted(JobSnapshot f) => Fmt.IsInterrupted(f);

    bool ShouldNotify(JobSnapshot f) =>
        _settings.Notify
        // Un échec se signale quelle que soit sa durée (sauf réglage contraire) : c'est justement quand ça casse vite qu'on le rate.
        && (f.Duration.TotalSeconds >= _settings.NotifyMinSeconds || (_settings.NotifyFailuresAlways && Fmt.IsRealFailure(f)))
        && (!f.FromClaude || _settings.NotifyClaude)   // Claude affiche déjà lui-même le résultat de ses commandes
        && !f.IsBuiltin                                // résultat inconnu
        && f.State != JobState.Unknown
        && !IsInterrupted(f);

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
            return;
        }

        int failed = list.Count(f => f.State == JobState.Failed);
        string summary = L.T($"{list.Count} tâches terminées", $"{list.Count} tasks finished")
            + (failed > 0 ? L.T($", dont {failed} en échec", $", {failed} failed") : "");
        string names = string.Join(", ", list.Take(3).Select(f => f.DisplayTitle.Length > 30 ? f.DisplayTitle[..29] + "…" : f.DisplayTitle))
            + (list.Count > 3 ? "…" : "");
        Balloon(summary, names, failed > 0 ? ToolTipIcon.Warning : ToolTipIcon.Info);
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
