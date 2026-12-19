using System.Text;
using System.Text.Json;

namespace BgWatch;

/// <summary>
/// Lit la consommation d'Antigravity (l'agent de Google, modèles Gemini) dans ses transcriptions locales
/// (<c>~/.gemini/antigravity/brain/&lt;conversation&gt;/.system_generated/logs/transcript_full.jsonl</c>), sans jamais
/// lire le texte : seulement l'heure et les compteurs de tokens (entrée, cache, sortie) de chaque étape du modèle.
/// Les transcriptions ne disent pas quel modèle a répondu : le coût est un équivalent API au tarif d'un Gemini Pro,
/// qui ne sert qu'à convertir la consommation en % une fois calibré sur un vrai relevé.
/// </summary>
internal sealed class AntigravityUsageLog : JsonlUsageLog
{
    // Dollars par million de tokens (ordre de grandeur Gemini Pro) : entrée, lecture du cache, sortie.
    const double InputPrice = 1.25, CachePrice = 0.125, OutputPrice = 10;

    public AntigravityUsageLog(string? root = null, TimeSpan? keep = null)
        : base(root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity", "brain"), keep) { }

    // Seulement transcript_full.jsonl : transcript.jsonl et le dossier chunks en sont des copies.
    protected override IEnumerable<string> Files() =>
        Directory.EnumerateDirectories(Root)
            .Select(d => Path.Combine(d, ".system_generated", "logs", "transcript_full.jsonl"))
            .Where(File.Exists);

    static readonly byte[] TokensKey = Encoding.UTF8.GetBytes("\"input_tokens\"");

    protected override UsageEntry? Parse(ReadOnlySpan<byte> line, string path) =>
        line.IndexOf(TokensKey) < 0 ? null : TryParse(line, ConversationOf(path));

    /// <summary>Le dossier de la conversation (son identifiant) : brain/&lt;id&gt;/.system_generated/logs/…</summary>
    internal static string ConversationOf(string path) =>
        Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(path))) ?? "") ?? "";

    internal static UsageEntry? TryParse(ReadOnlySpan<byte> line, string conversation)
    {
        try
        {
            using var doc = JsonDocument.Parse(line.ToArray());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Str(root, "source") != "MODEL") return null;
            if (!DateTime.TryParse(Str(root, "created_at"), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var ts)) return null;
            long input = Num(root, "input_tokens"), cache = Num(root, "cache_read_tokens"), output = Num(root, "output_tokens");
            if (input + cache + output == 0) return null;
            double cost = (input * InputPrice + cache * CachePrice + output * OutputPrice) / 1_000_000;
            string id = conversation + ":" + Num(root, "step_index");
            return new UsageEntry(id, ts, conversation, null, "antigravity", cost, input + cache);
        }
        catch (JsonException) { return null; }
    }
}
