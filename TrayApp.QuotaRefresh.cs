namespace BgWatch;

/// <summary>Bouton d'actualisation de la carte Claude (2.19.1) : voir <see cref="QuotaRefresh"/>.</summary>
internal sealed partial class TrayApp
{
    DateTime? _refreshSince;
    static readonly TimeSpan RefreshWait = TimeSpan.FromMinutes(5);

    void QuotaRefreshRequested()
    {
        _refreshSince = DateTime.UtcNow;
        QuotaRefresh.Request(_refreshSince.Value);
        RefreshQuotaSoon(); // relit tout de suite les journaux locaux : l'estimation se met à jour
        try { Clipboard.SetText(QuotaRefresh.Prompt()); } catch (Exception ex) { Log.Error(ex); }
        Balloon(L.T("Actualisation du quota Claude demandée", "Claude quota refresh requested"),
            L.T("Prompt copié : collez-le dans une conversation Claude pour un chiffre tout de suite.", "Prompt copied: paste it into a Claude conversation for a figure right away."),
            ToolTipIcon.Info);
        PushToList();
    }

    /// <summary>Un relevé de Claude est arrivé après la demande (ou l'attente a trop duré) : la carte reprend son aspect normal.</summary>
    void UpdateRefreshState(IReadOnlyList<QuotaSnapshot> snaps)
    {
        if (_refreshSince is not DateTime since) return;
        bool answered = snaps.Any(s => s.Provider == "claude" && s.TakenAt.ToUniversalTime() >= since);
        if (answered || DateTime.UtcNow - since > RefreshWait)
        {
            _refreshSince = null;
            if (answered) QuotaRefresh.Clear();
            PushToList();
        }
    }
}
