using System.Text.RegularExpressions;

namespace BgWatch;

/// <summary>
/// Masque les mots de passe et les jetons avant qu'une commande soit affichée ou enregistrée (historique).
/// Reconnaît les formes courantes ; un secret passé comme simple mot, sans rien qui l'annonce, ne peut pas être reconnu.
/// </summary>
internal static partial class Secrets
{
    public const string Mask = "••••";

    // Une valeur : entre guillemets, ou une suite sans espace. Les références (« $VAR », « %VAR% ») ne sont pas des secrets.
    const string Value = @"(?<v>""(?![$%])[^""\r\n]+""|'(?![$%])[^'\r\n]+'|(?![$%""'\-•])[^\s""';&|,)}]+)";

    const string Names = @"(?:password|passwd|passphrase|pwd|secret|token|api[_-]?key|access[_-]?key|private[_-]?key|credential)s?";

    /// <summary>Jetons reconnaissables à leur préfixe (GitHub, OpenAI, Anthropic, Slack, AWS, Google, GitLab, npm, PyPI, JWT).</summary>
    [GeneratedRegex(@"\b(?:gh[pousr]_[A-Za-z0-9]{8,}|github_pat_[A-Za-z0-9_]{12,}|sk-[A-Za-z0-9_\-]{12,}|xox[abprs]-[A-Za-z0-9\-]{8,}|AKIA[0-9A-Z]{12,}|AIza[0-9A-Za-z_\-]{20,}|glpat-[A-Za-z0-9_\-]{12,}|npm_[A-Za-z0-9]{20,}|pypi-[A-Za-z0-9_\-]{20,}|eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}(?:\.[A-Za-z0-9_\-]*)?)")]
    private static partial Regex TokenRx();

    /// <summary>Mot de passe dans une adresse : « https://nom:secret@hote » ou « https://jeton@hote ».</summary>
    [GeneratedRegex(@"(?<k>[a-z][a-z0-9+.\-]*://[^/\s:@""']*:)(?<v>[^/\s@""']+)(?=@)", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPasswordRx();

    [GeneratedRegex(@"(?<k>[a-z][a-z0-9+.\-]*://)(?<v>[^/\s:@""'•]{16,})(?=@)", RegexOptions.IgnoreCase)]
    private static partial Regex UrlTokenRx();

    /// <summary>« Authorization: Bearer x », « X-Api-Key: x ».</summary>
    [GeneratedRegex(@"(?<k>\b(?:authorization|x-api-key|api-key|x-auth-token|private-token|cookie)\s*:\s*(?:(?:bearer|basic|token)\s+)?)(?<v>(?!(?:bearer|basic|token)\b)[^\s""'•][^""'\r\n]*)", RegexOptions.IgnoreCase)]
    private static partial Regex HeaderRx();

    [GeneratedRegex(@"(?<k>\bbearer\s+)(?<v>[A-Za-z0-9._~+/\-]{12,}=*)", RegexOptions.IgnoreCase)]
    private static partial Regex BearerRx();

    /// <summary>« PASSWORD=x », « api_key: x », « $env:GITHUB_TOKEN = 'x' », « Pwd=x; », « ?access_token=x ».</summary>
    [GeneratedRegex(@"(?<k>[\w.\-]*" + Names + @"[""']?\s*[=:]\s*)" + Value, RegexOptions.IgnoreCase)]
    private static partial Regex AssignRx();

    /// <summary>« --password x », « --api-key=x », « -Token x ».</summary>
    [GeneratedRegex(@"(?<k>(?<![\w])--?[\w\-]*(?:password|passwd|passphrase|secret|token|api-?key|access-?key)(?![\w\-])[ =]+)" + Value, RegexOptions.IgnoreCase)]
    private static partial Regex OptionRx();

    /// <summary>« curl -u nom:secret » (seulement curl et wget : ailleurs, « -u » veut dire autre chose).</summary>
    [GeneratedRegex(@"(?<k>\b(?:curl|wget)(?:\.exe)?\b[^;&|\r\n]*?\s(?:-u|--user)[ =]+[""']?[^\s:""']+:)(?<v>[^\s""'•]+)", RegexOptions.IgnoreCase)]
    private static partial Regex UserPassRx();

    /// <summary>« docker login … -p x », « sshpass -p x ».</summary>
    [GeneratedRegex(@"(?<k>\b(?:docker|podman)\s+login\b[^;&|\r\n]*?\s-p\s+|\bsshpass\s+-p\s*)" + Value, RegexOptions.IgnoreCase)]
    private static partial Regex LoginRx();

    /// <summary>« mysql -pSECRET » (le mot de passe est collé à l'option).</summary>
    [GeneratedRegex(@"(?<k>\b(?:mysql|mysqldump|mariadb)\b[^;&|\r\n]*?\s-p)(?<v>[^\s""'\-•][^\s""']*)", RegexOptions.IgnoreCase)]
    private static partial Regex MySqlRx();

    /// <summary>« ConvertTo-SecureString "x" -AsPlainText ».</summary>
    [GeneratedRegex(@"(?<k>ConvertTo-SecureString\s+(?:-String\s+)?)" + Value, RegexOptions.IgnoreCase)]
    private static partial Regex SecureStringRx();

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        foreach (var rx in new[] { UrlPasswordRx(), UrlTokenRx(), HeaderRx(), BearerRx(), LoginRx(), MySqlRx(), SecureStringRx(), UserPassRx(), OptionRx(), AssignRx() })
            text = rx.Replace(text, m => m.Groups["k"].Value + Quoted(m.Groups["v"].Value));
        return TokenRx().Replace(text, Mask);
    }

    static string Quoted(string value) =>
        value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0] ? value[0] + Mask + value[0] : Mask;

    static string? Maybe(string? s) => s == null ? null : Redact(s);

    /// <summary>Tous les textes d'une tâche qui peuvent être affichés ou enregistrés.</summary>
    public static JobSnapshot Redact(JobSnapshot j) => j with
    {
        Title = Redact(j.Title),
        CommandLine = Redact(j.CommandLine),
        LabelCommand = Maybe(j.LabelCommand),
        Label = Maybe(j.Label),
        ServerUrl = Maybe(j.ServerUrl),
        LastLines = j.LastLines?.Select(Redact).ToArray(),
        Progress = j.Progress is { } p ? p with { Line = Maybe(p.Line) } : null,
    };
}
