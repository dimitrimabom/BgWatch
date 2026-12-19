namespace BgWatch;

/// <summary>
/// Pondération d'une réponse Claude, en dollars équivalent API (prix publics de platform.claude.com, décembre 2026).
/// Le quota d'un abonnement n'est pas facturé ainsi : ce n'est qu'une échelle commune pour comparer Opus, Sonnet
/// et Haiku entre eux. Le passage au pourcentage du quota se fait par calibrage (voir <see cref="QuotaEstimator"/>).
/// </summary>
internal static class QuotaPricing
{
    /// <summary>Prix par million de tokens : entrée, écriture cache 5 min, écriture cache 1 h, lecture cache, sortie.</summary>
    internal readonly record struct Rates(double In, double Write5m, double Write1h, double Read, double Out);

    static readonly Rates Opus55 = new(4, 5, 8, 0.20, 20);
    static readonly Rates Opus5 = new(5, 6.25, 10, 0.50, 25);
    static readonly Rates Sonnet55 = new(2, 2.5, 4, 0.10, 10);
    static readonly Rates Sonnet46 = new(3, 3.75, 6, 0.30, 15);
    static readonly Rates Haiku55 = new(0.10, 0.125, 0.20, 0.01, 0.50);
    static readonly Rates Haiku55Long = new(0.50, 0.625, 1, 0.05, 2.50);
    static readonly Rates Haiku45 = new(1, 1.25, 2, 0.10, 5);
    static readonly Rates Fable52 = new(8, 10, 16, 0.20, 40);
    static readonly Rates Fable5 = new(10, 12.5, 20, 1, 50);

    /// <summary>Tarif du modèle ; un modèle inconnu prend celui de sa famille (Sonnet par défaut).</summary>
    internal static Rates For(string? model, long promptTokens = 0)
    {
        string m = (model ?? "").ToLowerInvariant();
        if (m.Contains("haiku"))
        {
            if (m.Contains("4-5")) return Haiku45;
            return promptTokens > 100_000 ? Haiku55Long : Haiku55;
        }
        if (m.Contains("fable") || m.Contains("mythos")) return m.Contains("5-2") ? Fable52 : Fable5;
        if (m.Contains("opus"))
        {
            if (m.Contains("5-5")) return Opus55;
            return Opus5; // Opus 4.5 à 5 : même tarif
        }
        if (m.Contains("sonnet") && (m.Contains("4-6") || m.Contains("4-5") || m.Contains("sonnet-4"))) return Sonnet46;
        return Sonnet55;
    }

    /// <summary>Coût d'une réponse, en dollars équivalent API.</summary>
    internal static double Cost(string? model, long input, long write5m, long write1h, long read, long output, bool fast = false)
    {
        var r = For(model, input + write5m + write1h + read);
        double c = (input * r.In + write5m * r.Write5m + write1h * r.Write1h + read * r.Read + output * r.Out) / 1_000_000;
        return fast ? c * 2 : c; // mode rapide : prix doublés (Opus 5.5)
    }
}
