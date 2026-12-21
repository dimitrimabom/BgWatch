namespace BgWatch;

/// <summary>Sessions Claude qui attendent l'utilisateur (autorisation, question), signalées par le hook Notification.</summary>
internal sealed partial class TrayApp
{
    readonly Dictionary<string, ClaudeAttention> _waiting = new();
    static readonly TimeSpan WaitingFor = TimeSpan.FromMinutes(20);

    void ApplyAttention(TickResult r)
    {
        bool changed = false;
        foreach (var s in r.ActiveSessions ?? []) changed |= _waiting.Remove(s);
        foreach (var a in r.Attention ?? [])
        {
            _waiting[a.SessionId] = a;
            changed = true;
            if (_settings.NotifyClaudeWaiting)
            {
                string head = L.T($"{a.Agent} attend votre réponse", $"{a.Agent} is waiting for you") + (a.Project is string p ? " · " + p : "");
                Balloon(head, WaitingText(a), ToolTipIcon.Info);
                Phone(head, WaitingText(a), false);
            }
        }
        foreach (var k in _waiting.Where(kv => DateTime.UtcNow - kv.Value.TimeUtc > WaitingFor).Select(kv => kv.Key).ToList())
            changed |= _waiting.Remove(k);
        if (DateTime.UtcNow - _lastTranscriptCheck > TimeSpan.FromSeconds(3)) { _lastTranscriptCheck = DateTime.UtcNow; changed |= ClearAnsweredByTranscript(); }
        if (changed) PushWaiting();
    }

    DateTime _lastTranscriptCheck;

    /// <summary>
    /// L'utilisateur a répondu : le journal de la conversation s'est enrichi (résultat de l'outil ou de la question) après la demande.
    /// Retire l'attente tout de suite, même si Claude travaille encore et n'a pas fini sa réponse.
    /// </summary>
    bool ClearAnsweredByTranscript()
    {
        bool changed = false;
        foreach (var (id, a) in _waiting.ToList())
            if (SessionTranscript.LastActivityUtc(id) is DateTime t && t > a.TimeUtc.AddSeconds(2)) changed |= _waiting.Remove(id);
        return changed;
    }

    /// <summary>Claude a répondu dans cette session après la demande (lu dans ses journaux) : elle n'attend plus.</summary>
    void ClearAnsweredSessions(IReadOnlyDictionary<string, DateTime> lastReplyBySession)
    {
        bool changed = false;
        foreach (var (id, a) in _waiting.ToList())
            if (lastReplyBySession.TryGetValue(id, out var t) && t > a.TimeUtc.AddSeconds(2)) changed |= _waiting.Remove(id);
        if (changed) PushWaiting();
    }

    void PushWaiting()
    {
        _popup.List.Waiting = _waiting.Values.OrderBy(a => a.TimeUtc).ToList();
        if (_popup.Visible) _popup.Relayout();
    }

    internal static string WaitingText(ClaudeAttention a) => a.Type switch
    {
        "permission_prompt" => a.Message.Length > 0 && !a.Message.StartsWith("Claude needs your permission", StringComparison.OrdinalIgnoreCase)
            ? a.Message : L.T("Une autorisation est demandée", "A permission is requested")
                          + (a.Message.Length > 0 && a.Message.Contains(" use ") ? " : " + a.Message[(a.Message.IndexOf(" use ") + 5)..] : ""),
        "elicitation_dialog" or "elicitation_url_dialog" => L.T("Une question vous est posée", "A question is waiting for you"),
        "agent_needs_input" => a.Message.Length > 0 ? a.Message : L.T("Un agent a besoin de vous", "An agent needs your input"),
        _ => a.Message.Length > 0 ? a.Message : L.T("Une réponse est attendue", "A reply is expected"),
    };
}
