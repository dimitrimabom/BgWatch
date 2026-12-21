namespace BgWatch;

internal enum HistKind { Day, Project, Merged, Row }

/// <summary>Une ligne de l'historique rangé. Key sert à plier/déplier (Project, Merged).</summary>
/// <param name="Job">Tâche (la plus récente pour une ligne fusionnée), null pour un intitulé.</param>
/// <param name="Count">Nombre de tâches (projet) ou de répétitions (ligne fusionnée).</param>
/// <param name="Open">Intitulé déplié / ligne fusionnée dépliée.</param>
/// <param name="Child">Ligne détaillée sous une ligne fusionnée dépliée.</param>
/// <summary>D'où vient une tâche : tout, lancée par Claude, ou tapée dans un terminal.</summary>
internal enum HistSource { All, Claude, Terminal }

/// <summary>Filtres de l'historique. Query : mots à retrouver tous (majuscules et accents ignorés).</summary>
internal sealed record HistFilter(bool FailedOnly = false, HistSource Source = HistSource.All, string Query = "")
{
    public bool Narrowing => Source != HistSource.All || Query.Trim().Length > 0;
    public bool IsEmpty => !FailedOnly && !Narrowing;
}

internal sealed record HistEntry(HistKind Kind, string Key, string Label, JobSnapshot? Job, int Count, int Failed, bool Open, bool Child = false);

/// <summary>
/// Range l'historique : un intitulé par jour (dès qu'il y a plus qu'aujourd'hui), un par projet (dès que plusieurs
/// projets le même jour, ou pour un jour passé), et les commandes répétées fusionnées en une ligne « ×N ».
/// Aujourd'hui est déplié, les jours passés sont repliés ; « flipped » inverse l'état d'une clé.
/// </summary>
internal static class HistoryView
{
    public static List<HistEntry> Build(IReadOnlyList<JobSnapshot> jobs, bool failedOnly, ISet<string> flipped, DateTime now) =>
        Build(jobs, new HistFilter(failedOnly), flipped, now);

    /// <summary>Avec une recherche ou un filtre de source, tout est déplié : les résultats ne restent pas cachés dans un jour replié.</summary>
    public static List<HistEntry> Build(IReadOnlyList<JobSnapshot> jobs, HistFilter filter, ISet<string> flipped, DateTime now)
    {
        var list = new List<HistEntry>();
        var src = jobs.Where(j => Matches(j, filter))
                      .OrderByDescending(j => j.EndedAt ?? j.StartedAt).ToList();
        var days = src.GroupBy(j => (j.EndedAt ?? j.StartedAt).Date).ToList();
        bool showDays = days.Count > 1 || days.Any(d => d.Key != now.Date);

        foreach (var day in days)
        {
            bool today = day.Key == now.Date;
            if (showDays) list.Add(new HistEntry(HistKind.Day, "d|" + day.Key.ToString("yyyyMMdd"), DayLabel(day.Key, now), null,
                day.Count(), day.Count(Fmt.IsRealFailure), true));

            var projects = day.GroupBy(j => j.ProjectName ?? "", StringComparer.OrdinalIgnoreCase)
                              .OrderBy(g => g.Key.Length == 0 ? 1 : 0).ToList();
            bool headers = projects.Count >= 2 || !today;
            foreach (var proj in projects)
            {
                string pkey = $"p|{day.Key:yyyyMMdd}|{proj.Key.ToLowerInvariant()}";
                bool open = !headers || filter.Narrowing || (today ^ flipped.Contains(pkey));
                if (headers)
                    list.Add(new HistEntry(HistKind.Project, pkey, proj.Key, null, proj.Count(), proj.Count(Fmt.IsRealFailure), open));
                if (!open) continue;

                foreach (var same in proj.GroupBy(j => j.DisplayTitle, StringComparer.OrdinalIgnoreCase))
                {
                    // On garde la place de la première occurrence (la plus récente) : l'ordre reste chronologique.
                    var items = same.ToList();
                    if (items.Count == 1) { list.Add(new HistEntry(HistKind.Row, items[0].Key, items[0].DisplayTitle, items[0], 1, Fmt.IsRealFailure(items[0]) ? 1 : 0, false)); continue; }
                    string mkey = $"m|{day.Key:yyyyMMdd}|{proj.Key.ToLowerInvariant()}|{same.Key.ToLowerInvariant()}";
                    bool expanded = flipped.Contains(mkey);
                    list.Add(new HistEntry(HistKind.Merged, mkey, same.Key, items[0], items.Count, items.Count(Fmt.IsRealFailure), expanded));
                    if (expanded)
                        foreach (var j in items) list.Add(new HistEntry(HistKind.Row, j.Key, j.DisplayTitle, j, 1, Fmt.IsRealFailure(j) ? 1 : 0, false, Child: true));
                }
            }
        }
        return list;
    }

    static readonly System.Globalization.CompareInfo Cmp = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
    const System.Globalization.CompareOptions Loose = System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;

    public static bool Matches(JobSnapshot j, HistFilter f)
    {
        if (f.FailedOnly && !Fmt.IsRealFailure(j)) return false;
        if (f.Source == HistSource.Claude && !IsClaude(j)) return false;
        if (f.Source == HistSource.Terminal && IsClaude(j)) return false;
        var words = f.Query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return true;
        string hay = string.Join('\n', j.DisplayTitle, j.Title, j.CommandLine, j.ProjectName ?? "", j.ShellName, Fmt.Exit(j));
        return words.All(w => Cmp.IndexOf(hay, w, Loose) >= 0);
    }

    /// <summary>Lancée par Claude : directement, ou retrouvée par le hook (shell « Claude · projet »).</summary>
    public static bool IsClaude(JobSnapshot j) => j.FromClaude || j.FromAgent || j.ShellName.StartsWith("Claude", StringComparison.Ordinal);

    /// <summary>« fr » : langue imposée (les tests ne dépendent ainsi pas de la langue de la machine).</summary>
    public static string DayLabel(DateTime day, DateTime now, bool? fr = null)
    {
        bool f = fr ?? L.Fr;
        int diff = (now.Date - day.Date).Days;
        if (diff == 0) return f ? "Aujourd'hui" : "Today";
        if (diff == 1) return f ? "Hier" : "Yesterday";
        var culture = System.Globalization.CultureInfo.GetCultureInfo(f ? "fr-FR" : "en-US");
        string s = day.ToString(day.Year == now.Year ? "dddd d MMMM" : "d MMMM yyyy", culture);
        return s.Length > 0 ? char.ToUpper(s[0], culture) + s[1..] : s;
    }
}
