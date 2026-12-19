using System.Text;
using BgWatch;
using Xunit;

namespace BgWatch.Tests;

public class QuotaTests
{
    static readonly DateTime T0 = new(2026, 12, 19, 8, 0, 0, DateTimeKind.Utc);

    static UsageEntry E(DateTime t, double cost, string session = "s1", long ctx = 10_000) =>
        new(Guid.NewGuid().ToString(), t, session, @"C:\Dev\proj", "claude-opus-5-5", cost, ctx);

    static QuotaSnapshot Snap(DateTime at, double five, DateTime fiveReset, double week, DateTime weekReset) =>
        new("claude", at, "Pro", "manual",
            [new QuotaReading("five_hour", five, fiveReset), new QuotaReading("seven_day", week, weekReset)]);

    [Fact]
    public void Pricing_matches_published_rates()
    {
        // 1 M tokens en entrée + 1 M en sortie sur Opus 5.5 : 4 $ + 20 $.
        Assert.Equal(24, QuotaPricing.Cost("claude-opus-5-5", 1_000_000, 0, 0, 0, 1_000_000), 6);
        Assert.Equal(48, QuotaPricing.Cost("claude-opus-5-5", 1_000_000, 0, 0, 0, 1_000_000, fast: true), 6);
        Assert.Equal(0.10, QuotaPricing.Cost("claude-sonnet-5-5", 0, 0, 0, 1_000_000, 0), 6);
        Assert.Equal(25, QuotaPricing.Cost("claude-opus-4-7", 0, 0, 0, 0, 1_000_000), 6);
        // Haiku 5.5 : tarif long contexte au-delà de 100 k tokens.
        Assert.Equal(0.01, QuotaPricing.Cost("claude-haiku-5-5", 100_000, 0, 0, 0, 0), 6);
        Assert.Equal(0.10, QuotaPricing.Cost("claude-haiku-5-5", 200_000, 0, 0, 0, 0), 6);
    }

    [Fact]
    public void Parses_assistant_line_with_cache_split()
    {
        const string line = """{"type":"assistant","timestamp":"2026-12-19T08:00:00.000Z","sessionId":"abc","cwd":"C:\\Dev\\x","requestId":"r1","message":{"id":"m1","model":"claude-opus-5-5","usage":{"input_tokens":1000,"cache_creation_input_tokens":2000,"cache_read_input_tokens":100000,"output_tokens":500,"cache_creation":{"ephemeral_5m_input_tokens":0,"ephemeral_1h_input_tokens":2000},"speed":"standard"}}}""";
        var e = ClaudeUsageLog.TryParse(Encoding.UTF8.GetBytes(line));
        Assert.NotNull(e);
        Assert.Equal("m1", e!.Id);
        Assert.Equal("abc", e.SessionId);
        Assert.Equal(103_000, e.ContextTokens);
        Assert.Equal(T0, e.Utc);
        double expected = (1000 * 4 + 2000 * 8 + 100_000 * 0.20 + 500 * 20) / 1e6;
        Assert.Equal(expected, e.Cost, 9);
    }

    [Theory]
    [InlineData("""{"type":"user","message":{"content":"usage"}}""")]
    [InlineData("""{"type":"assistant","timestamp":"2026-12-19T08:00:00Z","message":{"id":"m","model":"<synthetic>","usage":{"input_tokens":0}}}""")]
    [InlineData("not json \"usage\" \"assistant\"")]
    public void Ignores_non_responses(string line) =>
        Assert.Null(ClaudeUsageLog.TryParse(Encoding.UTF8.GetBytes(line)));

    [Fact]
    public void Reads_files_incrementally_and_dedupes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "bgwatch-usage-" + Guid.NewGuid());
        Directory.CreateDirectory(Path.Combine(dir, "proj"));
        try
        {
            string L(string id, int sec) => "{\"type\":\"assistant\",\"timestamp\":\"" + DateTime.UtcNow.AddSeconds(-sec).ToString("O") + "\",\"sessionId\":\"s\",\"message\":{\"id\":\"" + id
                + "\",\"model\":\"claude-sonnet-5-5\",\"usage\":{\"input_tokens\":1000000,\"output_tokens\":0}}}\n";
            var f = Path.Combine(dir, "proj", "a.jsonl");
            File.WriteAllText(f, L("m1", 60) + L("m1", 60) + """{"type":"user"}""" + "\n");
            var log = new ClaudeUsageLog(dir);
            var r1 = log.Refresh(DateTime.UtcNow);
            Assert.Single(r1);
            Assert.Equal(2.0, r1[0].Cost, 6);

            File.AppendAllText(f, L("m2", 30) + L("m3", 10)[..40]); // dernière ligne incomplète
            Assert.Equal(2, log.Refresh(DateTime.UtcNow).Count);
            File.AppendAllText(f, L("m3", 10)[40..]);
            Assert.Equal(3, log.Refresh(DateTime.UtcNow).Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Without_reading_shows_only_local_cost()
    {
        var entries = new[] { E(T0.AddMinutes(-30), 1.5) };
        var r = QuotaEstimator.Compute(entries, [], T0);
        Assert.Null(r.FiveHour.Percent);
        Assert.Equal(1.5, r.FiveHour.LocalCost, 6);
        Assert.Equal(T0.AddHours(-1).AddHours(5), r.FiveHour.ResetsAt);   // début arrondi à l'heure pile
    }

    [Fact]
    public void Fresh_reading_is_shown_as_measured()
    {
        var snap = Snap(T0, 12, T0.AddHours(2), 2, T0.AddDays(6));
        var r = QuotaEstimator.Compute([E(T0.AddHours(-2), 1)], [snap], T0.AddMinutes(1));
        Assert.Equal(12, r.FiveHour.Percent);
        Assert.False(r.FiveHour.Estimated);
        Assert.Equal(T0, r.FiveHour.MeasuredAt);
        Assert.Equal("Pro", r.Plan);
    }

    [Fact]
    public void Adds_usage_since_reading_with_calibrated_ratio()
    {
        // 10 $ dans la fenêtre au moment du relevé à 20 % → 2 points par dollar.
        var entries = new List<UsageEntry> { E(T0.AddHours(-2), 10) };
        var snap = Snap(T0, 20, T0.AddHours(3), 4, T0.AddDays(5));
        entries.Add(E(T0.AddMinutes(30), 5));
        var r = QuotaEstimator.Compute(entries, [snap], T0.AddHours(1));
        Assert.True(r.FiveHour.Estimated);
        Assert.Equal(30, r.FiveHour.Percent!.Value, 6);
        Assert.Equal(15, r.FiveHour.LocalCost, 6);
    }

    [Fact]
    public void Small_readings_are_not_used_for_calibration()
    {
        var snap = Snap(T0, 2, T0.AddHours(3), 0.5, T0.AddDays(5));
        Assert.Null(QuotaEstimator.Ratio(QuotaKind.FiveHour, [E(T0.AddHours(-1), 10)], [snap]));
        var snap2 = Snap(T0, 50, T0.AddHours(3), 10, T0.AddDays(5));
        Assert.Null(QuotaEstimator.Ratio(QuotaKind.FiveHour, [E(T0.AddHours(-1), 0.01)], [snap2]));
    }

    /// <summary>
    /// Cas réel du 19/12/2026 : relevé à 12 % (5 h) et 2 % (semaine) alors que ce PC n'avait consommé que 0,51 $.
    /// L'ancien calcul en tirait 23 %/$ et affichait ≈ 100 % pour 4,44 $ d'Opus, quand Claude disait 14 %.
    /// </summary>
    [Fact]
    public void Reading_mostly_made_elsewhere_does_not_inflate_the_estimate()
    {
        var day = new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc);
        var entries = new List<UsageEntry> { E(day.AddHours(5.5), 0.51) };
        var morning = Snap(day.AddHours(7.72), 12, day.AddHours(10), 2, day.AddDays(7).AddHours(5));
        entries.Add(E(day.AddHours(10.15), 2.0));
        entries.Add(E(day.AddHours(10.45), 2.44));
        var now = day.AddHours(10.5);

        var r = QuotaEstimator.Compute(entries, [morning], now, plan: "Pro");
        Assert.False(r.Calibrated);                                         // 0,51 $ : trop peu pour calibrer
        Assert.Equal(4.44 * QuotaEstimator.DefaultRatio(QuotaKind.FiveHour, "Pro")!.Value, r.FiveHour.Percent!.Value, 6); // ≈ 20 %, pas 104 %
        Assert.Equal(day.AddHours(15), r.FiveHour.ResetsAt);                // 16:00 heure de Paris, comme Claude (pas 16:09)
        Assert.Null(r.FiveHour.MeasuredAt);                                 // le relevé du matin est d'une fenêtre terminée

        // L'utilisateur recopie les vrais chiffres (14 %) : le calcul se recale aussitôt dessus.
        var real = Snap(now, 14, day.AddHours(15), 9, day.AddDays(7).AddHours(5));
        entries.Add(E(now.AddMinutes(20), 1));
        var after = QuotaEstimator.Compute(entries, [morning, real], now.AddMinutes(30), plan: "Pro");
        Assert.True(after.Calibrated);
        Assert.Equal(14 / 4.44, QuotaEstimator.Ratio(QuotaKind.FiveHour, entries, [morning, real])!.Value, 6);
        Assert.Equal(14 + 14 / 4.44, after.FiveHour.Percent!.Value, 6);
    }

    [Fact]
    public void Ratio_weights_readings_by_their_consumption()
    {
        // 10 % pour 2 $ puis 40 % pour 20 $ : (10 + 40) / (2 + 20), pas la médiane des deux rapports (5 et 2).
        var entries = new List<UsageEntry> { E(T0.AddHours(-1), 2) };
        var a = Snap(T0, 10, T0.AddHours(4), 1, T0.AddDays(5));
        entries.Add(E(T0.AddHours(5), 20));
        var b = Snap(T0.AddHours(6), 40, T0.AddHours(9), 5, T0.AddDays(5));
        Assert.Equal(50 / 22.0, QuotaEstimator.Ratio(QuotaKind.FiveHour, entries, [a, b])!.Value, 6);
    }

    [Fact]
    public void After_reset_new_five_hour_window_starts_at_next_message()
    {
        var entries = new List<UsageEntry> { E(T0.AddHours(-2), 10) };
        var snap = Snap(T0, 20, T0.AddHours(3), 4, T0.AddDays(5));
        entries.Add(E(T0.AddHours(2), 3));   // avant la remise à zéro (T0 + 3 h)
        entries.Add(E(T0.AddHours(6), 1));   // nouvelle fenêtre
        var r = QuotaEstimator.Compute(entries, [snap], T0.AddHours(7));
        Assert.Equal(T0.AddHours(11), r.FiveHour.ResetsAt);
        Assert.Equal(1, r.FiveHour.LocalCost, 6);
        Assert.Equal(2, r.FiveHour.Percent!.Value, 6);
    }

    [Fact]
    public void Weekly_reset_rolls_forward_by_seven_days()
    {
        var reset = T0.AddDays(1);
        var snap = Snap(T0, 20, T0.AddHours(3), 10, reset);
        var r = QuotaEstimator.Compute([], [snap], T0.AddDays(2));
        Assert.Equal(reset.AddDays(7), r.SevenDay.ResetsAt);
        Assert.Equal(0, r.SevenDay.Percent);
    }

    [Fact]
    public void Projects_limit_before_reset()
    {
        // 50 % en 1 h, remise à zéro dans 4 h → limite dans 1 h.
        var at = QuotaEstimator.LimitAt(50, T0, T0.AddHours(1), T0.AddHours(5));
        Assert.Equal(T0.AddHours(2), at!.Value, TimeSpan.FromSeconds(1));
        Assert.Null(QuotaEstimator.LimitAt(10, T0, T0.AddHours(1), T0.AddHours(5)));
        Assert.Null(QuotaEstimator.LimitAt(50, T0, T0.AddMinutes(20), T0.AddHours(5)));
        Assert.Null(QuotaEstimator.LimitAt(7, T0, T0.AddHours(5), T0.AddDays(7)));
    }

    [Fact]
    public void Flags_heavy_recent_conversation()
    {
        var entries = new[]
        {
            E(T0.AddMinutes(-5), 1, "big", 180_000),
            E(T0.AddMinutes(-4), 1, "small", 20_000),
            E(T0.AddHours(-2), 1, "old", 500_000),
        };
        var r = QuotaEstimator.Compute(entries, [], T0);
        Assert.Equal("big", r.Heavy?.SessionId);
    }

    [Fact]
    public void Snapshot_history_is_capped_and_sorted()
    {
        var list = new List<QuotaSnapshot>();
        for (int i = 60; i > 0; i--) QuotaSnapshots.Add(list, Snap(T0.AddMinutes(-i), i, T0, i, T0));
        Assert.Equal(50, list.Count);
        Assert.True(list.Zip(list.Skip(1)).All(p => p.First.TakenAt < p.Second.TakenAt));
    }

    [Fact]
    public void Status_line_json_gives_exact_reading()
    {
        const string json = """{"rate_limits":{"five_hour":{"used_percentage":23.5,"resets_at":1797674400},"seven_day":{"used_percentage":4,"resets_at":"2026-12-26T05:00:00Z"}}}""";
        var s = ClaudeStatusLine.Parse(json, T0)!;
        Assert.Equal("statusline", s.Source);
        Assert.Equal(23.5, s.Windows[0].Percent);
        Assert.Equal(new DateTime(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc), s.Windows[0].ResetsAt);
        Assert.Equal(new DateTime(2026, 12, 26, 5, 0, 0, DateTimeKind.Utc), s.Windows[1].ResetsAt);
        Assert.Null(ClaudeStatusLine.Parse("""{"model":{"id":"x"}}""", T0));
    }

    [Fact]
    public void Plan_gives_rough_estimate_before_any_reading()
    {
        var entries = new[] { E(T0.AddMinutes(-30), 2) };
        var pro = QuotaEstimator.Compute(entries, [], T0, plan: "Pro");
        Assert.False(pro.Calibrated);
        Assert.Equal(2 * QuotaEstimator.DefaultRatio(QuotaKind.FiveHour, "Pro")!.Value, pro.FiveHour.Percent!.Value, 6);
        var max = QuotaEstimator.Compute(entries, [], T0, plan: "Max 20x");
        Assert.Equal(pro.FiveHour.Percent!.Value / 20, max.FiveHour.Percent!.Value, 6);
        Assert.Null(QuotaEstimator.Compute(entries, [], T0).FiveHour.Percent);
        Assert.Null(pro.SevenDay.Percent); // semaine : remise à zéro inconnue
    }

    [Theory]
    [InlineData("permission_prompt", "Claude needs your permission to use Bash", true)]
    [InlineData("elicitation_dialog", "", true)]
    [InlineData("idle_prompt", "Claude is waiting for your input", false)]
    [InlineData("", "Claude needs your permission to use Edit", true)]
    [InlineData("", "Done", false)]
    public void Notification_hook_marks_waiting_sessions(string type, string message, bool waiting)
    {
        var json = "{\"hook_event_name\":\"Notification\",\"session_id\":\"s1\",\"cwd\":\"C:\\\\Dev\\\\bgwatch\",\"message\":\"" + message + "\""
            + (type.Length > 0 ? ",\"notification_type\":\"" + type + "\"" : "") + "}";
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var a = HookInbox.ParseNotification(doc.RootElement, T0);
        Assert.Equal(waiting, a != null);
        if (a != null)
        {
            Assert.Equal("s1", a.SessionId);
            Assert.Equal("bgwatch", a.Project);
            Assert.False(string.IsNullOrEmpty(TrayApp.WaitingText(a)));
        }
    }
}
