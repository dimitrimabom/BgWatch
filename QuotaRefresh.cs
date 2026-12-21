namespace BgWatch;

/// <summary>
/// Bouton d'actualisation de la carte Claude (2.19.1). BgWatch ne peut pas interroger Claude : le bouton note une
/// « demande » dans <c>~/.bgwatch/quota-refresh-request</c> et copie un prompt. Le serveur MCP la rappelle à Claude
/// dans ses réponses (task_start, task_end…) tant qu'aucun relevé n'est arrivé ; <c>report_quota</c> l'efface.
/// </summary>
internal static class QuotaRefresh
{
    /// <summary>Au-delà, une demande est oubliée (personne n'y a répondu).</summary>
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);

    static string FilePath => Path.Combine(QuotaSnapshots.Dir, "quota-refresh-request");

    public static void Request(DateTime nowUtc)
    {
        try
        {
            Directory.CreateDirectory(QuotaSnapshots.Dir);
            File.WriteAllText(FilePath, nowUtc.ToString("O"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error(ex); }
    }

    /// <summary>Date de la demande en attente ; null s'il n'y en a pas ou si elle est trop vieille.</summary>
    public static DateTime? Pending(DateTime nowUtc)
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            if (!DateTime.TryParse(File.ReadAllText(FilePath).Trim(), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var t)) return null;
            t = t.ToUniversalTime();
            return nowUtc - t <= Ttl && t <= nowUtc.AddMinutes(1) ? t : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Clear()
    {
        try { File.Delete(FilePath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Ce que le bouton copie : à coller dans n'importe quelle conversation Claude.</summary>
    public static string Prompt() => L.T(
        "Relève mon quota Claude : appelle get_usage, puis envoie ses chiffres exacts à BgWatch avec l'outil bgwatch report_quota (sans rien deviner). Dis-moi ensuite les pourcentages.",
        "Read my Claude quota: call get_usage, then send its exact numbers to BgWatch with the bgwatch report_quota tool (guess nothing). Then tell me the percentages.");

    /// <summary>Phrase ajoutée aux réponses du serveur MCP pendant une demande (toujours en anglais : c'est à l'agent qu'elle parle).</summary>
    public const string AgentHint =
        "BgWatch: the user asked for a fresh quota reading. If you are Claude and have a tool that returns the plan limits (for example get_usage), call it now and pass its exact numbers to report_quota. Otherwise ignore this.";
}
