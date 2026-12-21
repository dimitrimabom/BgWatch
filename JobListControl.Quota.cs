namespace BgWatch;

/// <summary>Cartes de quota (une par agent : Claude, Antigravity…), sous l'en-tête du panneau.</summary>
internal sealed partial class JobListControl : Control
{
    /// <summary>Un quota par agent installé ; vide = pas de carte (réglage désactivé ou aucun agent).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<QuotaReport> Quotas { get; set; } = [];
    /// <summary>Clic sur une carte (identifiant de l'agent) : saisir le vrai chiffre.</summary>
    public event Action<string>? QuotaClicked;
    /// <summary>Clic sur le bouton d'actualisation de la carte Claude (2.19.1).</summary>
    public event Action? QuotaRefreshRequested;
    /// <summary>Une actualisation a été demandée et le relevé n'est pas encore arrivé.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool QuotaRefreshPending { get; set; }

    /// <summary>Seule la carte de Claude a le bouton : c'est la seule dont le chiffre exact passe par Claude lui-même.</summary>
    static bool HasRefresh(QuotaReport q) => q.ProviderId == "claude";

    /// <summary>Zone du bouton d'actualisation, à droite du nom de l'agent (les jauges gardent toute leur largeur).</summary>
    Rectangle RefreshRect(Rectangle card) => new(card.X + S(14) + S(66), card.Y + S(6), S(22), S(22));

    /// <summary>« 12 min », « 3 h » : ancienneté d'un relevé, pour la ligne sous le nom.</summary>
    internal static string AgeText(TimeSpan age) =>
        age < TimeSpan.FromMinutes(1) ? L.T("à l'instant", "just now")
        : age < TimeSpan.FromHours(1) ? $"{(int)age.TotalMinutes} min"
        : age < TimeSpan.FromDays(1) ? $"{(int)age.TotalHours} h"
        : $"{(int)age.TotalDays} " + L.T("j", "d");

    /// <summary>Conseil « vers qui basculer » (2.17) sous les quotas ; désactivable dans les réglages.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ShowAdvice { get; set; } = true;
    Advice? _advice;

    static string AdviceTitle(Advice a) => L.T($"Pour la suite, utilisez {a.To}", $"For what's next, use {a.To}");

    static string AdviceLine(Advice a) => L.T(
        $"{a.From} est à {Fmt.Percent(a.FromPercent)} sur {a.Window} · {a.To} à {Fmt.Percent(a.ToPercent)}",
        $"{a.From} is at {Fmt.Percent(a.FromPercent)} on {a.Window} · {a.To} at {Fmt.Percent(a.ToPercent)}");

    string AdviceTip(Advice a) => string.Join("\n",
        AdviceTitle(a) + " : " + AdviceLine(a) + ".",
        a.FromResetsAt is DateTime rs ? L.T($"{a.From} se remet à zéro {ResetText(rs.ToLocalTime())}.", $"{a.From} resets {ResetText(rs.ToLocalTime())}.") : "",
        L.T("Conseil d'après les jauges de chaque agent, jamais comparées entre elles. Désactivable : Réglages → Quotas.",
            "Advice from each agent's own gauges, never compared with one another. Turn it off in Settings → Quotas.")).Trim();

    void DrawAdvice(Graphics g, Rectangle r, Advice a)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.Left;
        using (var path = Theme.RoundRect(r, S(8)))
        using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, path);
        using (var path = Theme.RoundRect(new Rectangle(r.X, r.Y, S(4), r.Height), S(2)))
        using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, path);
        int x = r.X + S(14), cw = r.Width - S(28);
        TextRenderer.DrawText(g, AdviceTitle(a), _fTitle, new Rectangle(x, r.Y + S(5), cw, S(20)), Theme.Text, One);
        TextRenderer.DrawText(g, AdviceLine(a), _fSmall, new Rectangle(x, r.Y + S(25), cw, S(16)), Theme.Sub, One);
    }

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
        string title = L.T($"{a.Agent} attend votre réponse", $"{a.Agent} is waiting for you") + (a.Project is string p ? " · " + p : "");
        string since = L.T("depuis ", "since ") + WhenText(a.TimeUtc.ToLocalTime());
        var ss = TextRenderer.MeasureText(g, since, _fSmall, Size.Empty, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, title, _fTitle, new Rectangle(x, r.Y + S(7), cw - ss.Width - S(10), S(20)), Theme.Text, One | TextFormatFlags.Left);
        TextRenderer.DrawText(g, since, _fSmall, new Rectangle(x, r.Y + S(7), cw, S(20)), Theme.Sub, One | TextFormatFlags.Right);
        TextRenderer.DrawText(g, TrayApp.WaitingText(a), _fSmall, new Rectangle(x, r.Y + S(29), cw, S(18)), Theme.Sub, One | TextFormatFlags.Left);
    }

    /// <summary>Une ligne par agent (2.11) : le nom, puis deux jauges fines. Les heures de remise à zéro sont dans l'infobulle.</summary>
    int QuotaHeight(QuotaReport q) => S(46) + (q.Heavy != null ? S(20) : 0);

    static bool Calibrated(QuotaReport q) => q.Calibrated && (q.FiveHour.Percent != null || q.SevenDay.Percent != null);

    /// <summary>Rectangle aux coins arrondis seulement en haut et/ou en bas (les lignes d'agents forment un seul bloc).</summary>
    static System.Drawing.Drawing2D.GraphicsPath BlockPath(Rectangle r, int radius, bool roundTop, bool roundBottom)
    {
        var p = new System.Drawing.Drawing2D.GraphicsPath();
        int d = radius * 2;
        if (roundTop) { p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); }
        else { p.AddLine(r.X, r.Y, r.Right, r.Y); }
        if (roundBottom) { p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); }
        else { p.AddLine(r.Right, r.Bottom, r.X, r.Bottom); }
        p.CloseFigure();
        return p;
    }

    void DrawQuota(Graphics g, Rectangle r, QuotaReport q, bool hover, bool first, bool last)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        using (var path = BlockPath(r, S(8), first, last))
        using (var b = new SolidBrush(hover ? Theme.CardHover : Theme.Card)) g.FillPath(b, path);
        if (!first)
            using (var line = new Pen(Theme.Faint(40))) g.DrawLine(line, r.X + S(14), r.Y, r.Right - S(14), r.Y);

        int x = r.X + S(14), cw = r.Width - S(28), top = r.Y + S(6), nameW = S(104);
        TextRenderer.DrawText(g, q.Provider, _fTitle, new Rectangle(x, top, nameW, S(20)), Theme.Text, One | TextFormatFlags.Left);
        // « Pro », « Free »… sous le nom ; sans relevé, on invite à saisir le vrai chiffre.
        string sub = q.Plan ?? (q.FiveHour.Percent == null && q.SevenDay.Percent == null ? "" : L.T("estimation", "estimate"));
        if (HasRefresh(q))
        {
            DateTime? at = q.HasFiveHour ? q.FiveHour.MeasuredAt : q.SevenDay.MeasuredAt;
            if (QuotaRefreshPending) sub = L.T("demande envoyée…", "request sent…");
            else if (q.Calibrated && at is DateTime m) sub = (q.Plan is string pl ? pl + " · " : "") + AgeText(DateTime.UtcNow - m.ToUniversalTime());
        }
        if (sub.Length > 0)
            TextRenderer.DrawText(g, sub, _fSmall, new Rectangle(x, top + S(19), nameW, S(16)), Theme.Dim, One | TextFormatFlags.Left);

        int gx = x + nameW + S(10), gw = r.Right - S(14) - gx;
        if (HasRefresh(q)) DrawRefresh(g, RefreshRect(r), q, hover);
        if (q.FiveHour.Percent == null && q.SevenDay.Percent == null)
        {
            TextRenderer.DrawText(g, L.T("Cliquez pour saisir votre quota", "Click to enter your quota"), _fSmall,
                new Rectangle(gx, top, gw, S(34)), Theme.Dim, One | TextFormatFlags.Right);
        }
        else if (q.HasFiveHour)
        {
            int gap = S(14), half = (gw - gap) / 2;
            DrawGauge(g, new Rectangle(gx, top + S(2), half, S(28)), L.T("5 h", "5 h"), q.FiveHour);
            DrawGauge(g, new Rectangle(gx + half + gap, top + S(2), half, S(28)), L.T("Sem.", "Week"), q.SevenDay);
        }
        else DrawGauge(g, new Rectangle(gx, top + S(2), gw, S(28)), q.Monthly ? L.T("Mois", "Month") : L.T("Semaine", "Week"), q.SevenDay); // gratuit, AI Plus : pas de fenêtre de 5 h

        if (q.Heavy is HeavySession h)
        {
            string proj = h.Project is string p ? Path.GetFileName(p.TrimEnd('\\', '/')) : "";
            string text = L.T($"Conversation lourde{(proj.Length > 0 ? " (" + proj + ")" : "")} : {h.ContextTokens / 1000} k tokens relus à chaque message",
                $"Heavy conversation{(proj.Length > 0 ? " (" + proj + ")" : "")}: {h.ContextTokens / 1000}k tokens re-read on every message");
            TextRenderer.DrawText(g, text, _fSmall, new Rectangle(x, r.Y + S(44), cw, S(18)), Theme.Warn, One | TextFormatFlags.Left);
        }
    }

    void DrawRefresh(Graphics g, Rectangle r, QuotaReport q, bool cardHover)
    {
        bool over = cardHover && _hoverSub == 4;
        if (over)
            using (var path = Theme.RoundRect(r, S(6))) using (var b = new SolidBrush(Theme.Faint(30))) g.FillPath(b, path);
        using var icons = new Font("Segoe MDL2 Assets", 10f);
        TextRenderer.DrawText(g, "\uE72C", icons, r, QuotaRefreshPending ? Theme.Accent : over ? Theme.Text : Theme.Dim,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
    }

    string RefreshTip() => QuotaRefreshPending
        ? L.T("Demande envoyée. Collez le prompt copié dans une conversation Claude, ou attendez : Claude répondra à son prochain travail annoncé à BgWatch.",
              "Request sent. Paste the copied prompt into a Claude conversation, or wait: Claude will answer at its next task announced to BgWatch.")
        : L.T("Actualiser avec le chiffre réel : copie un prompt à coller dans Claude (une toute petite requête), et le demande aussi à Claude au prochain travail qu'il annonce.",
              "Refresh with the real figure: copies a prompt to paste into Claude (one tiny request), and also asks Claude at the next task it announces.");

    void DrawGauge(Graphics g, Rectangle r, string label, QuotaWindowState w)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        // Une estimation au-delà de 100 % n'a pas de sens (la limite n'est pas dépassée de 72 %) : le rapport
        // % / dollar par défaut est trop haut pour cet usage. On affiche « ≥ 100 % » et on invite à saisir le vrai chiffre.
        string value = w.Percent is double p ? (w.Estimated && p >= 100 ? "≥ " + Fmt.Percent(100) : (w.Estimated ? "≈ " : "") + Fmt.Percent(Math.Min(p, 999))) : "—";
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
    }

    /// <summary>Quand les fenêtres se remettent à zéro et d'où vient le chiffre : ce qui encombrait les cartes avant la 2.11.</summary>
    string QuotaTimes(QuotaReport q)
    {
        var lines = new List<string>();
        void Add(string label, QuotaWindowState w)
        {
            string s = w.LimitAt is DateTime lim ? L.T("limite vers ", "limit around ") + WhenText(lim.ToLocalTime())
                : w.ResetsAt is DateTime rs ? L.T("remise à zéro ", "resets ") + ResetText(rs.ToLocalTime())
                : w.Percent == null && w.LocalCost > 0 ? L.T($"{CostText(w.LocalCost)} sur ce PC", $"{CostText(w.LocalCost)} on this PC")
                : "";
            if (s.Length > 0) lines.Add(label + " : " + s);
        }
        if (q.HasFiveHour) Add(L.T("5 heures", "5 hours"), q.FiveHour);
        Add(q.Monthly ? L.T("Mois", "Month") : L.T("Semaine", "Week"), q.SevenDay);
        // L'heure du relevé ne s'affiche que s'il concerne la fenêtre de 5 h en cours (sinon c'est une estimation).
        DateTime? measured = q.HasFiveHour ? q.FiveHour.MeasuredAt : q.SevenDay.MeasuredAt;
        lines.Add(!q.Calibrated ? L.T("Estimation approximative", "Rough estimate")
            : measured is DateTime m ? L.T("Relevé ", "Measured ") + WhenText(m.ToLocalTime()) : L.T("Estimation", "Estimate"));
        return string.Join("\n", lines);
    }

    /// <summary>« 11:00 » aujourd'hui, sinon « sam. 06:00 ».</summary>
    internal static string ResetText(DateTime t) =>
        t.Date == DateTime.Today ? t.ToString("HH:mm")
        : t.ToString("ddd HH:mm", L.Culture);

    internal static string CostText(double usd) => "≈ " + usd.ToString(usd < 10 ? "0.00" : "0", L.Culture) + " $";

    string QuotaTip(QuotaReport q)
    {
        if (q.ProviderId == "antigravity") return AntigravityTip(q);
        if (q.ProviderId == "codex") return CodexTip(q);
        if (q.Monthly) return ManualTip(q);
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
        if (q.FiveHour.Estimated && q.FiveHour.Percent >= 100 || q.SevenDay.Estimated && q.SevenDay.Percent >= 100)
            lines.Add(L.T("« ≥ 100 % » : l'estimation dépasse la limite, donc elle est trop haute. Cliquez et saisissez le vrai chiffre\nde l'appli Claude : BgWatch se cale dessus et l'écart disparaît.",
                "\"≥ 100%\": the estimate is above the limit, so it is too high. Click and enter the real figure\nfrom the Claude app: BgWatch calibrates on it and the gap goes away."));
        lines.Add(L.T($"Sur ce PC : {CostText(q.FiveHour.LocalCost)} sur 5 h, {CostText(q.SevenDay.LocalCost)} sur 7 jours (équivalent API).",
            $"On this PC: {CostText(q.FiveHour.LocalCost)} over 5 h, {CostText(q.SevenDay.LocalCost)} over 7 days (API equivalent)."));
        lines.Add(QuotaTimes(q));
        return string.Join("\n", lines);
    }

    string ManualTip(QuotaReport q) => string.Join("\n",
        L.T($"Quota mensuel de {q.Provider}, tel que vous l'avez saisi : {q.Provider} ne l'écrit pas sur ce PC.",
            $"{q.Provider}'s monthly quota, as you entered it: {q.Provider} does not write it on this PC."),
        L.T("Cliquez pour mettre le chiffre à jour (depuis la page d'usage de votre compte). Après la remise à zéro, la jauge repart de 0.",
            "Click to update the figure (from your account's usage page). After the reset, the gauge starts again at 0."),
        QuotaTimes(q));

    string CodexTip(QuotaReport q) => string.Join("\n",
        L.T("Quota de Codex (OpenAI), tel que Codex le note lui-même dans ses sessions sur ce PC.",
            "Codex's quota (OpenAI), as Codex itself records it in its sessions on this PC."),
        L.T("Chiffre exact au dernier échange de Codex : rien à saisir. Il se met à jour dès que vous utilisez Codex.",
            "Exact figure at Codex's last exchange: nothing to enter. It updates as soon as you use Codex."),
        QuotaTimes(q));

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
            QuotaTimes(q),
        };
        return string.Join("\n", lines);
    }
}
