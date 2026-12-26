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

    /// <summary>Nom de la fenêtre dans la carte de l'agent : « Session de 5 h », « Semaine », « Mois ».</summary>
    static string GaugeTitle(QuotaReport q, int i) =>
        q.HasFiveHour ? (i == 0 ? L.T("Session de 5 h", "5-hour session") : L.T("Semaine", "Week"))
        : q.Monthly ? L.T("Mois", "Month") : L.T("Semaine", "Week");

    /// <summary>Zone du bouton d'actualisation, juste après le nom de l'agent.</summary>
    Rectangle RefreshRect(Rectangle item, QuotaReport q)
    {
        EnsureFonts();
        int w = TextRenderer.MeasureText(q.Provider, _fCard, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
        return new Rectangle(item.X + S(20) + S(16) + w + S(6), item.Y + S(14), S(22), S(22));
    }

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
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.Left | TextFormatFlags.NoPadding;
        using (var b = new SolidBrush(Theme.Banner)) g.FillRectangle(b, r);
        using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, new Rectangle(r.X, r.Y, S(4), r.Height));
        int x = r.X + S(24), cw = r.Width - S(44);
        TextRenderer.DrawText(g, AdviceTitle(a), _fGroup, new Rectangle(x, r.Y + S(8), cw, S(20)), Theme.Text, One);
        TextRenderer.DrawText(g, AdviceLine(a), _fSmall, new Rectangle(x, r.Y + S(28), cw, S(16)), Theme.Sub, One);
    }

    /// <summary>Sessions Claude qui attendent une réponse de l'utilisateur.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public IReadOnlyList<ClaudeAttention> Waiting { get; set; } = [];

    void DrawWaiting(Graphics g, Rectangle r, ClaudeAttention a)
    {
        const TextFormatFlags One = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding;
        using (var b = new SolidBrush(Theme.Banner)) g.FillRectangle(b, r);
        using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, new Rectangle(r.X, r.Y, S(4), r.Height));
        using (var icons = new Font("Segoe MDL2 Assets", 12f))
            TextRenderer.DrawText(g, "\uEA8F", icons, new Rectangle(r.X + S(24), r.Y + S(14), S(20), S(22)), Theme.Accent, One | TextFormatFlags.Left);
        int x = r.X + S(56), cw = r.Right - S(20) - x;
        string title = L.T($"{a.Agent} attend votre réponse", $"{a.Agent} is waiting for you");
        string since = AgeText(DateTime.UtcNow - a.TimeUtc.ToUniversalTime());
        var ss = TextRenderer.MeasureText(g, since, _fText, Size.Empty, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, title, _fTitle, new Rectangle(x, r.Y + S(14), cw - ss.Width - S(12), S(22)), Theme.Text, One | TextFormatFlags.Left);
        TextRenderer.DrawText(g, since, _fText, new Rectangle(x, r.Y + S(14), cw, S(22)), Theme.Sub, One | TextFormatFlags.Right);
        TextRenderer.DrawText(g, WaitingLine(a), _fText, new Rectangle(x, r.Y + S(36), cw, S(36)), Theme.Sub,
            TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl);
    }

    /// <summary>« mon-appli : une autorisation est demandée… » : le projet, puis ce qui est attendu (deux lignes au plus).</summary>
    static string WaitingLine(ClaudeAttention a) => (a.Project is string p ? p + " : " : "") + TrayApp.WaitingText(a);

    /// <summary>Hauteur d'un bandeau « réponse attendue » : le titre, puis une ou deux lignes de texte.</summary>
    int WaitingHeight(ClaudeAttention a, int width)
    {
        EnsureFonts();
        int th = TextRenderer.MeasureText(WaitingLine(a), _fText, new Size(width - S(76), int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl).Height;
        return S(14) + S(22) + Math.Clamp(th, S(18), S(36)) + S(14);
    }

    static bool Calibrated(QuotaReport q) => q.Calibrated && (q.FiveHour.Percent != null || q.SevenDay.Percent != null);

    static bool HasData(QuotaReport q) => q.FiveHour.Percent != null || q.SevenDay.Percent != null;

    /// <summary>Une jauge par fenêtre : « Claude, 5 heures » puis « Claude, semaine » (design). Vide = pas encore de chiffre.</summary>
    static List<(string Label, QuotaWindowState State)> QuotaGauges(QuotaReport q)
    {
        var list = new List<(string, QuotaWindowState)>();
        if (!HasData(q)) return list;
        if (q.HasFiveHour)
        {
            list.Add((L.T($"{q.Provider}, 5 heures", $"{q.Provider}, 5 hours"), q.FiveHour));
            list.Add((L.T($"{q.Provider}, semaine", $"{q.Provider}, week"), q.SevenDay));
        }
        else list.Add((q.Monthly ? L.T($"{q.Provider}, mois", $"{q.Provider}, month") : L.T($"{q.Provider}, semaine", $"{q.Provider}, week"), q.SevenDay));
        return list;
    }

    /// <summary>Une seule carte par agent : son nom, puis une section par fenêtre (séparées par un filet).</summary>
    const int GaugeHead = 48, GaugeSection = 88;

    int QuotaHeight(QuotaReport q)
    {
        int n = QuotaGauges(q).Count;
        int body = n == 0 ? S(54) : S(GaugeHead) + n * S(GaugeSection);
        return body + (q.Heavy != null ? S(22) : 0);
    }

    /// <summary>« 2 h 10 », « 3 j » : le temps avant la remise à zéro d'une fenêtre.</summary>
    internal static string ResetIn(TimeSpan d) =>
        d.TotalMinutes < 1 ? L.T("moins d'une minute", "under a minute")
        : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min"
        : d.TotalHours < 24 ? $"{(int)d.TotalHours} h {d.Minutes:00}"
        : $"{(int)d.TotalDays} " + L.T("j", "d");

    void DrawQuota(Graphics g, Rectangle r, QuotaReport q, bool hover, bool first)
    {
        int x = r.X + S(20), cw = r.Width - S(40);
        var gauges = QuotaGauges(q);
        if (gauges.Count == 0)
        {
            var empty = new Rectangle(x, r.Y, cw, S(54));
            FillCard(g, empty, S(14), hover);
            TextRenderer.DrawText(g, q.Provider, _fCard, new Rectangle(x + S(16), r.Y, S(140), empty.Height), Theme.Text, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, L.T("Cliquez pour saisir votre quota", "Click to enter your quota"), _fSub,
                new Rectangle(x + S(160), r.Y, cw - S(176), empty.Height), Theme.Dim, OneLine | TextFormatFlags.Right | TextFormatFlags.NoPadding);
            return;
        }
        var card = new Rectangle(x, r.Y, cw, S(GaugeHead) + gauges.Count * S(GaugeSection));
        FillCard(g, card, S(14), hover);
        TextRenderer.DrawText(g, q.Provider, _fCard, new Rectangle(x + S(16), r.Y + S(16), cw - S(32), S(22)), Theme.Text, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        int y = r.Y + S(GaugeHead);
        for (int i = 0; i < gauges.Count; i++)
        {
            DrawGauge(g, new Rectangle(x, y, cw, S(GaugeSection)), GaugeTitle(q, i), gauges[i].State, GaugeLine(q, gauges[i].State, i == 0));
            y += S(GaugeSection);
        }
        if (HasRefresh(q)) DrawRefresh(g, RefreshRect(r, q), q, hover);
        if (q.Heavy is HeavySession h)
        {
            string proj = h.Project is string p ? Path.GetFileName(p.TrimEnd('\\', '/')) : "";
            string text = L.T($"Conversation lourde{(proj.Length > 0 ? " (" + proj + ")" : "")} : {h.ContextTokens / 1000} k tokens relus à chaque message",
                $"Heavy conversation{(proj.Length > 0 ? " (" + proj + ")" : "")}: {h.ContextTokens / 1000}k tokens re-read on every message");
            TextRenderer.DrawText(g, text, _fSmall, new Rectangle(x, y + S(4), cw, S(18)), Theme.Warn, OneLine | TextFormatFlags.Left | TextFormatFlags.NoPadding);
        }
    }

    /// <summary>Ligne sous la barre (design) : « Se renouvelle dans 2 h 10 », ou « vendredi à 09:00 » quand c'est loin.</summary>
    string GaugeLine(QuotaReport q, QuotaWindowState w, bool first)
    {
        if (first && HasRefresh(q) && QuotaRefreshPending) return L.T("Demande envoyée…", "Request sent…");
        if (w.ResetsAt is not DateTime rs) return w.Estimated ? L.T("Estimation", "Estimate") : "";
        var local = rs.ToLocalTime();
        var left = rs.ToUniversalTime() - DateTime.UtcNow;
        if (left < TimeSpan.FromHours(24)) return L.T($"Se renouvelle dans {ResetIn(left)}", $"Renews in {ResetIn(left)}");
        return L.T("Se renouvelle ", "Renews ") + local.ToString(L.Fr ? "dddd 'à' HH:mm" : "dddd 'at' HH:mm", L.Culture);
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

    /// <summary>Section d'une carte d'agent : filet, nom de la fenêtre et chiffre, barre de 6 px, ligne de remise à zéro.</summary>
    void DrawGauge(Graphics g, Rectangle r, string label, QuotaWindowState w, string line)
    {
        Divider(g, r.Y, r.X, r.Right);
        // Une estimation au-delà de 100 % n'a pas de sens : on affiche « ≥ 100 % » et on invite à saisir le vrai chiffre.
        string value = w.Percent is double p ? (w.Estimated && p >= 100 ? "≥ " + Fmt.Percent(100) : (w.Estimated ? "≈ " : "") + Fmt.Percent(Math.Min(p, 999))) : "-";
        var color = w.Percent is double v ? (v >= 95 ? Theme.Err : v >= 80 ? Theme.Warn : Theme.Accent) : Theme.Dim;
        if (w.Percent is double near && near >= 80 && near < 100) value += L.T("  ·  bientôt atteint", "  ·  nearly reached");
        const TextFormatFlags Pad = TextFormatFlags.NoPadding;
        int x = r.X + S(16), cw = r.Width - S(32), y = r.Y + S(12);
        TextRenderer.DrawText(g, label, _fSub, new Rectangle(x, y, cw, S(20)), Theme.Sub, OneLine | TextFormatFlags.Left | Pad);
        TextRenderer.DrawText(g, value, _fPct, new Rectangle(x, y, cw, S(20)), color, OneLine | TextFormatFlags.Right | Pad);
        y += S(20) + S(10);
        var bar = new Rectangle(x, y, cw, S(6));
        using (var tp = Theme.RoundRect(bar, S(3)))
        using (var tb = new SolidBrush(Theme.Track)) g.FillPath(tb, tp);
        if (w.Percent is double pv && pv > 0)
        {
            int fw = Math.Max(S(6), (int)(cw * Math.Min(pv, 100) / 100));
            var fill = w.Estimated ? Color.FromArgb(170, color) : color;
            using var fp = Theme.RoundRect(new Rectangle(x, bar.Y, fw, bar.Height), S(3));
            using var fb = new SolidBrush(fill);
            g.FillPath(fb, fp);
        }
        if (line.Length > 0)
            TextRenderer.DrawText(g, line, _fSub, new Rectangle(x, y + S(6) + S(8), cw, S(18)), Theme.Sub, OneLine | TextFormatFlags.Left | Pad);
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
