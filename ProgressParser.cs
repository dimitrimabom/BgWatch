using System.Globalization;
using System.Text.RegularExpressions;

namespace BgWatch;

/// <summary>Repère une progression dans le texte d'une console : « 45% », « 12.3/80 MB », « [3/10] », barres PowerShell…</summary>
internal static partial class ProgressParser
{
    [GeneratedRegex(@"(?<![\w.,])(\d{1,3}(?:[.,]\d+)?)\s?%")]
    private static partial Regex PercentRx();

    [GeneratedRegex(@"(?<a>\d+(?:[.,]\d+)?)\s*(?<ua>[kKMGT]i?B|B|bytes)?\s*/\s*(?<b>\d+(?:[.,]\d+)?)\s*(?<ub>[kKMGT]i?B|B|bytes)\b")]
    private static partial Regex SizeRx();

    [GeneratedRegex(@"[\[(]\s*(\d+)\s*/\s*(\d+)\s*[\])]|\b(\d+)\s+(?:of|sur)\s+(\d+)\b")]
    private static partial Regex CountRx();

    [GeneratedRegex(@"\[(o+)(\s*)\]")]
    private static partial Regex PsBarRx();

    [GeneratedRegex(@"\d+(?:[.,]\d+)?\s?(?:[kKMGT]i?B/s|[kKMGT]?bps|[kKMGT]i?o/s)")]
    private static partial Regex SpeedRx();

    [GeneratedRegex(@"(?i)\b(?:eta|remaining|reste|left)\b[:\s]*(\d+(?::\d{2}){1,2}|\d+\s?[smh]\b(?:\s?\d+\s?[sm]\b)?)")]
    private static partial Regex EtaRx();

    [GeneratedRegex(@"[━─╺╸█▉▊▋▌▍▎▏▓▒░■□#=·•●○\-]{4,}")]
    private static partial Regex BarGlyphsRx();

    /// <summary>Une barre de progression dessinée : ━━━╺, ████, [####   ], [===>  ], &lt;====-&gt; (Gradle)…</summary>
    [GeneratedRegex(@"[━╺╸█▉▊▋▌▍▎▏▓▒░■]{2,}|\[[#=>\-.\s]{3,}\]|\|[#█=\s]{3,}\||<=+[-=>]*")]
    private static partial Regex BarRx();

    /// <summary>Mots qui accompagnent un vrai avancement (git, pip, npm, docker, Gradle, curl, PowerShell…).</summary>
    [GeneratedRegex(@"(?i)download|upload|receiving|resolving|compressing|counting|writing|extract|unpack|progress|t[ée]l[ée]charg|install|copying|copie|building|compil|executing|configuring|initializing|pulling|pushing|fetching|transferr|processing|traitement|encoding|indexing|syncing|\beta\b")]
    private static partial Regex ProgressWordsRx();

    /// <summary>Lignes qui affichent une mesure en % sans être un avancement.</summary>
    [GeneratedRegex(@"(?i)coverage|couverture|\bdisk|disque|\bcpu\b|\bmem(ory)?\b|m[ée]moire|\bram\b|batter|\bused\b|utilis|\bfree\b|libre|\bload\b|accuracy|pr[ée]cision|pass(ed)?\s*rate|\btaux\b|similar|confidence|probab|opacity|volume|zoom|humidit|discount|remise|\btva\b|\bvat\b")]
    private static partial Regex NotProgressRx();

    [GeneratedRegex(@"^(?:PS [^>]*>|[A-Za-z]:\\[^>]*>|[$#❯»λ➜](?=\s|$)|\S+@\S+[^\n]*?[$#](?=\s|$))\s?(?<cmd>.*)$")]
    private static partial Regex PromptRx();

    public static bool IsPrompt(string line) => PromptRx().IsMatch(line.TrimStart());

    /// <summary>La dernière commande tapée au-dessus du curseur (texte après l'invite).</summary>
    public static string? LastTypedCommand(ConsoleTail t)
    {
        for (int i = Math.Min(t.CursorIndex, t.Lines.Length - 1); i >= 0; i--)
        {
            var m = PromptRx().Match(t.Lines[i].TrimStart());
            if (m.Success)
            {
                var cmd = m.Groups["cmd"].Value.Trim();
                return cmd.Length > 0 ? cmd : null;
            }
        }
        return null;
    }

    public static ProgressInfo Parse(ConsoleTail t)
    {
        int last = Math.Min(t.Lines.Length - 1, t.CursorIndex + 2);
        var candidates = new List<string>();
        for (int i = last; i >= 0 && candidates.Count < 5; i--)
            if (!string.IsNullOrWhiteSpace(t.Lines[i]) && !IsPrompt(t.Lines[i])) candidates.Add(t.Lines[i]);
        // Barre Write-Progress (PowerShell) : dessinée en haut de la fenêtre.
        var all = candidates.Concat(t.TopLines.Where(l => !string.IsNullOrWhiteSpace(l))).ToList();

        string? speed = null, eta = null;
        foreach (var l in all)
        {
            speed ??= LastMatch(SpeedRx(), l);
            eta ??= EtaRx().Match(l) is { Success: true } m ? m.Groups[1].Value : null;
        }

        foreach (var line in all)
        {
            bool bar = BarRx().IsMatch(line);
            // « Coverage: 87% », « Disk: 45% used », « Memory 3/16 GB »… : des valeurs, pas un avancement.
            bool notProgress = NotProgressRx().IsMatch(line) && !bar;
            bool words = ProgressWordsRx().IsMatch(line);

            if (!notProgress)
            {
                // Pourcentage ou « 12/80 MB » : fiable s'il y a une barre, des mots de progression, une vitesse ou un ETA.
                // Sinon (« 45% » tout seul), le scanner attend de le voir bouger avant d'y croire.
                var size = FindSize(line);
                var p = FindPercent(line) ?? size;
                if (p is double v)
                    return new ProgressInfo(Math.Clamp(v, 0, 100), speed, eta, Clean(line),
                        Strong: bar || words || size != null || speed != null || eta != null);
                // « [3/10] », « 3 of 10 » : souvent un avancement, mais pas toujours (dates, versions…).
                if (FindCount(line) is double c)
                    return new ProgressInfo(Math.Clamp(c, 0, 100), speed, eta, Clean(line), Strong: bar || words);
            }
            if (FindPsBar(line) is double pb)
            {
                // Write-Progress : afficher « Activité · statut » plutôt que la barre « [oooo   ] ».
                var label = string.Join("  ·  ", t.TopLines.Select(l => l.Trim())
                    .Where(l => l.Length > 0 && !PsBarRx().IsMatch(l)));
                return new ProgressInfo(Math.Clamp(pb, 0, 100), speed, eta, label.Length > 0 ? Clean(label) : null);
            }
        }
        return new ProgressInfo(null, speed, eta, candidates.Count > 0 ? Clean(candidates[0]) : null);
    }

    static double? FindPercent(string l)
    {
        double? found = null;
        foreach (Match m in PercentRx().Matches(l))
            if (Num(m.Groups[1].Value) is double v && v <= 100) found = v;
        return found;
    }

    static double? FindSize(string l)
    {
        foreach (Match m in SizeRx().Matches(l).Reverse())
        {
            if (Num(m.Groups["a"].Value) is not double a || Num(m.Groups["b"].Value) is not double b || b <= 0) continue;
            string ub = m.Groups["ub"].Value, ua = m.Groups["ua"].Success ? m.Groups["ua"].Value : ub;
            double pct = a * Mult(ua) / (b * Mult(ub)) * 100;
            if (pct is >= 0 and <= 100) return pct;
        }
        return null;
    }

    static double? FindCount(string l)
    {
        foreach (Match m in CountRx().Matches(l).Reverse())
        {
            var ga = m.Groups[1].Success ? m.Groups[1] : m.Groups[3];
            var gb = m.Groups[2].Success ? m.Groups[2] : m.Groups[4];
            if (double.TryParse(ga.Value, out var a) && double.TryParse(gb.Value, out var b) && b > 0 && a <= b)
                return a / b * 100;
        }
        return null;
    }

    static double? FindPsBar(string l)
    {
        var m = PsBarRx().Match(l);
        if (!m.Success) return null;
        double filled = m.Groups[1].Length, total = filled + m.Groups[2].Length;
        return total > 0 ? filled / total * 100 : null;
    }

    static double Mult(string unit) => unit.Length == 0 ? 1 : char.ToUpperInvariant(unit[0]) switch
    {
        'K' => 1024, 'M' => 1024 * 1024, 'G' => 1024d * 1024 * 1024, 'T' => 1024d * 1024 * 1024 * 1024, _ => 1,
    };

    static double? Num(string s) =>
        double.TryParse(s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    static string? LastMatch(Regex rx, string s)
    {
        var ms = rx.Matches(s);
        return ms.Count > 0 ? ms[^1].Value : null;
    }

    static string Clean(string line)
    {
        var s = BarGlyphsRx().Replace(line, " ");
        s = Regex.Replace(s, @"[\[|]\s*[\]|]", " ");
        s = Regex.Replace(s, @"\s{2,}", "  ").Trim();
        return s.Length > 160 ? s[..159] + "…" : s;
    }
}
