namespace BgWatch;

/// <summary>Cartes de quota (une par agent : Claude, Antigravity…), sous l'en-tête du panneau.</summary>
internal sealed partial class JobListControl : Control
{
    /// <summary>Un quota par agent installé ; vide = pas de carte (réglage désactivé ou aucun agent).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<QuotaReport> Quotas { get; set; } = [];
    /// <summary>Clic sur une carte (identifiant de l'agent) : saisir le vrai chiffre.</summary>
    public event Action<string>? QuotaClicked;

    /// <summary>Sessions Claude qui attendent une réponse de l'utilisateur.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<ClaudeAttention> Waiting { get; set; } = [];

    void DrawWaiting(Graphics g, Rectangle r, ClaudeAttention a)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        using (var path = Theme.RoundRect(r, S(8)))
        using (var b = new SolidBrush(Theme.WarnBg)) g.FillPath(b, path);
        using (var path = Theme.RoundRect(new Rectangle(r.X, r.Y, S(4), r.Height), S(2)))
        using (var b = new SolidBrush(Theme.Warn)) g.FillPath(b, path);
        int x = r.X + S(14), cw = r.Width - S(28);
        string title = L.T("Claude attend votre réponse", "Claude is waiting for you") + (a.Project is string p ? " · " + p : "");
        string since = L.T("depuis ", "since ") + WhenText(a.TimeUtc.ToLocalTime());
        var ss = TextRenderer.MeasureText(g, since, _fSmall, Size.Empty, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, title, _fTitle, new Rectangle(x, r.Y + S(7), cw - ss.Width - S(10), S(20)), Theme.Text, One | TextFormatFlags.Left);
        TextRenderer.DrawText(g, since, _fSmall, new Rectangle(x, r.Y + S(7), cw, S(20)), Theme.Sub, One | TextFormatFlags.Right);
        TextRenderer.DrawText(g, TrayApp.WaitingText(a), _fSmall, new Rectangle(x, r.Y + S(29), cw, S(18)), Theme.Sub, One | TextFormatFlags.Left);
    }

    int QuotaHeight(QuotaReport q) => S(80) + (q.Heavy != null ? S(22) : 0);

    static bool Calibrated(QuotaReport q) => q.Calibrated && (q.FiveHour.Percent != null || q.SevenDay.Percent != null);

    void DrawQuota(Graphics g, Rectangle r, QuotaReport q, bool hover)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        using (var path = Theme.RoundRect(r, S(8)))
        using (var b = new SolidBrush(hover ? Theme.CardHover : Theme.Card)) g.FillPath(b, path);

        int x = r.X + S(14), cw = r.Width - S(28), y = r.Y + S(8);
        string title = q.Provider + (q.Plan != null ? " · " + q.Plan : "");
        TextRenderer.DrawText(g, title, _fTitle, new Rectangle(x, y, cw / 2, S(20)), Theme.Text, One | TextFormatFlags.Left);
        // L'heure du relevé ne s'affiche que s'il concerne la fenêtre de 5 h en cours (sinon c'est une estimation).
        DateTime? measured = q.HasFiveHour ? q.FiveHour.MeasuredAt : q.SevenDay.MeasuredAt;
        string note = q.FiveHour.Percent == null && q.SevenDay.Percent == null ? L.T("Cliquez pour saisir votre quota", "Click to enter your quota")
            : !q.Calibrated ? L.T("estimation approximative", "rough estimate")
            : measured is DateTime m ? L.T("relevé ", "measured ") + WhenText(m.ToLocalTime()) : L.T("estimation", "estimate");
        TextRenderer.DrawText(g, note, _fSmall, new Rectangle(x + cw / 3, y, cw - cw / 3, S(20)), Theme.Dim, One | TextFormatFlags.Right);
        y += S(26);

        int gap = S(16), half = (cw - gap) / 2;
        if (q.HasFiveHour)
        {
            DrawGauge(g, new Rectangle(x, y, half, S(40)), L.T("5 heures", "5 hours"), q.FiveHour);
            DrawGauge(g, new Rectangle(x + half + gap, y, half, S(40)), L.T("Semaine", "Week"), q.SevenDay);
        }
        else DrawGauge(g, new Rectangle(x, y, cw, S(40)), L.T("Semaine", "Week"), q.SevenDay); // gratuit, AI Plus : pas de fenêtre de 5 h
        y += S(44);

        if (q.Heavy is HeavySession h)
        {
            string proj = h.Project is string p ? Path.GetFileName(p.TrimEnd('\\', '/')) : "";
            string text = L.T($"Conversation lourde{(proj.Length > 0 ? " (" + proj + ")" : "")} : {h.ContextTokens / 1000} k tokens relus à chaque message",
                $"Heavy conversation{(proj.Length > 0 ? " (" + proj + ")" : "")}: {h.ContextTokens / 1000}k tokens re-read on every message");
            TextRenderer.DrawText(g, text, _fSmall, new Rectangle(x, y, cw, S(18)), Theme.Warn, One | TextFormatFlags.Left);
        }
    }

    void DrawGauge(Graphics g, Rectangle r, string label, QuotaWindowState w)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        string value = w.Percent is double p ? (w.Estimated ? "≈ " : "") + Fmt.Percent(Math.Min(p, 999)) : "—";
        var color = w.Percent is double v ? (v >= 95 ? Theme.Err : v >= 80 ? Theme.Warn : Theme.Accent) : Theme.Dim;
        TextRenderer.DrawText(g, label, _fSmall, new Rectangle(r.X, r.Y, r.Width, S(18)), Theme.Sub, One | TextFormatFlags.Left);
        TextRenderer.DrawText(g, value, _fTitle, new Rectangle(r.X, r.Y, r.Width, S(18)), color, One | TextFormatFlags.Right);

        var bar = new Rectangle(r.X, r.Y + S(21), r.Width, S(4));
        using (var tp = Theme.RoundRect(bar, S(2)))
        using (var tb = new SolidBrush(Theme.Track)) g.FillPath(tb, tp);
        if (w.Percent is double pv && pv > 0)
        {
            int fw = Math.Max(S(4), (int)(r.Width * Math.Min(pv, 100) / 100));
            var fill = w.Estimated ? Color.FromArgb(170, color) : color;
            using var fp = Theme.RoundRect(new Rectangle(r.X, bar.Y, fw, bar.Height), S(2));
            using var fb = new SolidBrush(fill);
            g.FillPath(fb, fp);
        }

        string sub = w.LimitAt is DateTime lim ? L.T("limite vers ", "limit around ") + WhenText(lim.ToLocalTime())
            : w.ResetsAt is DateTime rs ? L.T("remise à zéro ", "resets ") + ResetText(rs.ToLocalTime())
            : w.Percent == null && w.LocalCost > 0 ? L.T($"{CostText(w.LocalCost)} sur ce PC", $"{CostText(w.LocalCost)} on this PC")
            : "";
        TextRenderer.DrawText(g, sub, _fSmall, new Rectangle(r.X, r.Y + S(27), r.Width, S(16)),
            w.LimitAt != null ? Theme.Warn : Theme.Dim, One | TextFormatFlags.Left);
    }

    /// <summary>« 11:00 » aujourd'hui, sinon « sam. 06:00 ».</summary>
    internal static string ResetText(DateTime t) =>
        t.Date == DateTime.Today ? t.ToString("HH:mm")
        : t.ToString("ddd HH:mm", L.Culture);

    internal static string CostText(double usd) => "≈ " + usd.ToString(usd < 10 ? "0.00" : "0", L.Culture) + " $";

    string QuotaTip(QuotaReport q)
    {
        if (q.ProviderId == "antigravity") return AntigravityTip(q);
        var lines = new List<string>
        {
            L.T("Quota de votre abonnement Claude (claude.ai, appli et Claude Code ensemble).",
                "Your Claude plan's quota (claude.ai, app and Claude Code together)."),
        };
        if (!Calibrated(q))
            lines.Add(L.T("Estimation d'après la consommation de ce PC et votre abonnement. Pour un chiffre juste,\ncliquez et recopiez celui de l'appli Claude (Réglages → Utilisation) : BgWatch se cale dessus.\nEn terminal, Claude Code le transmet tout seul (Réglages → Suivi).",
                "Estimated from this PC's usage and your plan. For an accurate figure, click and copy\nthe one from the Claude app (Settings → Usage): BgWatch calibrates on it.\nIn a terminal, Claude Code sends it automatically (Settings → Tracking)."));
        else
            lines.Add(L.T("« ≈ » : dernier relevé + consommation de Claude Code sur ce PC depuis.\nL'usage sur claude.ai ou le téléphone n'apparaît qu'au relevé suivant. Cliquez pour en saisir un.",
                "\"≈\": last reading + Claude Code usage on this PC since then.\nUsage on claude.ai or your phone only shows at the next reading. Click to enter one."));
        lines.Add(L.T($"Sur ce PC : {CostText(q.FiveHour.LocalCost)} sur 5 h, {CostText(q.SevenDay.LocalCost)} sur 7 jours (équivalent API).",
            $"On this PC: {CostText(q.FiveHour.LocalCost)} over 5 h, {CostText(q.SevenDay.LocalCost)} over 7 days (API equivalent)."));
        return string.Join("\n", lines);
    }

    string AntigravityTip(QuotaReport q)
    {
        var lines = new List<string>
        {
            L.T("Quota d'Antigravity (modèles Gemini), d'après ses conversations sur ce PC.",
                "Antigravity's quota (Gemini models), from its conversations on this PC."),
            Calibrated(q)
                ? L.T("« ≈ » : dernier relevé + consommation d'Antigravity sur ce PC depuis. Cliquez pour en saisir un nouveau.",
                      "\"≈\": last reading + Antigravity usage on this PC since then. Click to enter a new one.")
                : L.T("Google ne publie pas la taille des quotas : cliquez et recopiez ce qu'affiche Antigravity\n(sélecteur de modèle → View Usage, groupe Gemini). BgWatch se cale dessus.",
                      "Google does not publish quota sizes: click and copy what Antigravity shows\n(model picker → View Usage, Gemini group). BgWatch calibrates on it."),
            L.T($"Sur ce PC : {CostText(q.SevenDay.LocalCost)} sur 7 jours (équivalent API, tarif Gemini Pro).",
                $"On this PC: {CostText(q.SevenDay.LocalCost)} over 7 days (API equivalent, Gemini Pro pricing)."),
        };
        return string.Join("\n", lines);
    }
}
