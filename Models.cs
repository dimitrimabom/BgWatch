using System.Globalization;

namespace BgWatch;

public enum JobState { Running, Succeeded, Failed, Unknown }

/// <param name="Strong">Pourcentage clairement présenté comme un avancement (barre, mots, vitesse…).
/// Sinon le scanner attend de le voir changer avant de l'afficher.</param>
/// <param name="Estimated">Pourcentage estimé d'après la durée habituelle de la commande, pas lu à l'écran.</param>
public sealed record ProgressInfo(double? Percent, string? Speed, string? Eta, string? Line,
    bool Strong = true, bool Estimated = false);

public sealed record JobSnapshot
{
    public required string Key { get; init; }
    public uint Pid { get; init; }
    public required string Title { get; init; }
    public required string CommandLine { get; init; }
    public required string ExeName { get; init; }
    public required string ShellName { get; init; }
    public DateTime StartedAt { get; init; }
    public DateTime? EndedAt { get; init; }
    public uint? ExitCode { get; init; }
    public JobState State { get; init; } = JobState.Running;
    public double CpuPercent { get; init; }
    public long MemoryBytes { get; init; }
    public double IoBytesPerSec { get; init; }
    /// <summary>Plus grande mémoire occupée depuis le départ (2.11), enregistrée dans l'historique.</summary>
    public long PeakMemoryBytes { get; init; }
    /// <summary>CPU moyen depuis le départ (2.11).</summary>
    public double AvgCpuPercent { get; init; }
    /// <summary>Volume lu et écrit depuis le départ (2.11).</summary>
    public long IoTotalBytes { get; init; }
    public int ProcessCount { get; init; }
    public ProgressInfo? Progress { get; init; }
    /// <summary>Commande interne du shell (ex. Invoke-WebRequest) : pas de processus enfant.</summary>
    public bool IsBuiltin { get; init; }
    /// <summary>Commande lancée par Claude Code.</summary>
    public bool FromClaude { get; init; }
    /// <summary>Tâche annoncée par un agent via le serveur MCP de BgWatch (2.12) : pas de processus derrière.</summary>
    public bool FromAgent { get; init; }
    /// <summary>Fichier de sortie d'une tâche de fond de Claude, s'il a été retrouvé.</summary>
    public string? OutputFile { get; init; }
    /// <summary>Clé courte pour l'historique des durées (« flutter build apk »), null si trop vague.</summary>
    public string? HistoryKey { get; init; }
    /// <summary>Dernières lignes affichées par la commande (montrées dans l'historique en cas d'échec).</summary>
    public string[]? LastLines { get; init; }
    /// <summary>Étiquette explicite (« Installation de torch »), null si la commande n'est pas reconnue.</summary>
    public string? Label { get; init; }
    /// <summary>Adresse annoncée par un serveur de développement (« http://localhost:5173 »).</summary>
    public string? ServerUrl { get; init; }
    /// <summary>Dossier de travail de la commande (nom du projet).</summary>
    public string? Cwd { get; init; }
    /// <summary>Texte servant à l'étiquette : commande normalisée, ou commande exacte transmise par le hook.</summary>
    public string? LabelCommand { get; init; }
    /// <summary>Le titre est la description donnée par Claude (hook) : déjà explicite.</summary>
    public bool HasDescription { get; init; }
    /// <summary>
    /// Shell qui a interprété <see cref="CommandLine"/> tel quel (« bash.exe », « powershell.exe »…) : commande tapée ou
    /// transmise par le hook. Null : CommandLine est la ligne de commande d'un processus (ou une commande inconnue).
    /// </summary>
    public string? ShellExe { get; init; }

    /// <summary>Ce que le panneau affiche en titre : la description de Claude, sinon l'étiquette, sinon la commande.</summary>
    public string DisplayTitle => HasDescription ? Title : Label ?? Title;
    /// <summary>La commande, affichée sous le titre quand celui-ci n'est pas déjà la commande.</summary>
    public string? CommandText => DisplayTitle == Title && !HasDescription ? null
        : (HasDescription ? CommandLine.Split('\n', 2)[0].Trim() : Title);

    /// <summary>Depuis quand la commande ne fait plus rien (ni CPU, ni disque, ni nouvelle ligne) ; null = active.</summary>
    public DateTime? IdleSince { get; init; }

    /// <summary>Nom du dossier de travail (le « projet »), null si inconnu.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ProjectName => string.IsNullOrWhiteSpace(Cwd) ? null
        : Path.GetFileName(Cwd.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : Cwd;

    /// <summary>À l'arrêt depuis au moins <paramref name="minutes"/> (0 = détection coupée). Un serveur qui attend n'est jamais bloqué.</summary>
    public bool IsStuck(int minutes, DateTime now) =>
        minutes > 0 && State == JobState.Running && ServerUrl == null && IdleSince is DateTime t && (now - t).TotalMinutes >= minutes;

    public TimeSpan Duration => (EndedAt ?? DateTime.Now) - StartedAt;
}

public enum UpdateKind { Busy, Done, Error }

/// <summary>Où en est la mise à jour, affiché en haut du panneau (Percent null = barre animée).</summary>
public sealed record UpdateStatus(string Text, double? Percent, UpdateKind Kind, string? Detail = null);

public sealed record TickResult(List<JobSnapshot> Running, List<JobSnapshot> Finished,
    ClaudeCompatState ClaudeCompat = ClaudeCompatState.Ok, string? ClaudeCodeVersion = null,
    List<ClaudeAttention>? Attention = null, List<string>? ActiveSessions = null);

/// <summary>Une session Claude attend l'utilisateur : autorisation d'un outil, question, saisie.</summary>
public sealed record ClaudeAttention(string SessionId, string? Cwd, string Message, string Type, DateTime TimeUtc)
{
    /// <summary>Agent qui attend (« Claude » pour le hook de Claude Code).</summary>
    public string Agent { get; init; } = "Claude";
    public string? Project => string.IsNullOrWhiteSpace(Cwd) ? null : Path.GetFileName(Cwd.TrimEnd('\\', '/'));
}

internal static class Fmt
{
    static CultureInfo C => L.Culture;

    public static string Clock(TimeSpan d) =>
        d.TotalHours >= 1 ? $"{(int)d.TotalHours}:{d.Minutes:00}:{d.Seconds:00}" : $"{d.Minutes}:{d.Seconds:00}";

    public static string Duration(TimeSpan d)
    {
        if (d.TotalSeconds < 60) return $"{Math.Max(0, (int)d.TotalSeconds)} s";
        if (d.TotalHours < 1) return $"{d.Minutes} min {d.Seconds:00} s";
        return $"{(int)d.TotalHours} h {d.Minutes:00} min";
    }

    public static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalSeconds < 45) return L.T("à l'instant", "just now");
        if (d.TotalMinutes < 60) return L.T($"il y a {(int)Math.Round(d.TotalMinutes)} min", $"{(int)Math.Round(d.TotalMinutes)} min ago");
        return L.T($"il y a {(int)d.TotalHours} h", $"{(int)d.TotalHours} h ago");
    }

    public static string Bytes(double b)
    {
        string[] u = L.Fr ? ["o", "Ko", "Mo", "Go", "To"] : ["B", "KB", "MB", "GB", "TB"];
        int i = 0;
        while (b >= 1024 && i < u.Length - 1) { b /= 1024; i++; }
        return (b >= 100 || i == 0 ? b.ToString("0", C) : b.ToString("0.#", C)) + " " + u[i];
    }

    public static string Percent(double p) =>
        p.ToString(p < 10 && p % 1 != 0 ? "0.#" : "0", C) + (L.Fr ? " %" : "%");

    public static string Exit(JobSnapshot j) => j.ExitCode switch
    {
        null => L.T("terminé", "finished"),
        0 => L.T("réussi", "succeeded"),
        0xC000013A => L.T("interrompu (Ctrl+C)", "interrupted (Ctrl+C)"),
        1073807364 => L.T("interrompu", "interrupted"),
        uint c when c > 0x7FFFFFFF => L.T($"échec (0x{c:X8})", $"failed (0x{c:X8})"),
        uint c => L.T($"échec (code {c})", $"failed (code {c})"),
    };

    /// <summary>Arrêt voulu par l'utilisateur (Ctrl+C, fenêtre fermée, kill) : pas un échec.</summary>
    public static bool IsInterrupted(JobSnapshot j) => j.ExitCode is 0xC000013A or 1073807364 or 130 or 137 or 143 or 0xFFFFFFFF;

    /// <summary>Vrai échec (code d'erreur), hors arrêt volontaire.</summary>
    public static bool IsRealFailure(JobSnapshot j) => j.State == JobState.Failed && !IsInterrupted(j);

    public static JobState StateFromExit(uint? code) => code switch
    {
        null => JobState.Unknown,
        0 => JobState.Succeeded,
        _ => JobState.Failed,
    };
}
