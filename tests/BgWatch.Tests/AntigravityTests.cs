using System.Text;
using Xunit;

namespace BgWatch.Tests;

/// <summary>2.8 : quota d'Antigravity (Gemini) à partir de ses transcriptions locales.</summary>
public class AntigravityTests
{
    static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    static string Step(int i, DateTime t, long input, long cache, long output, string source = "MODEL") =>
        $$"""{"step_index":{{i}},"source":"{{source}}","type":"PLANNER_RESPONSE","status":"DONE","created_at":"{{t:yyyy-MM-ddTHH:mm:ssZ}}","input_tokens":{{input}},"cache_read_tokens":{{cache}},"output_tokens":{{output}},"content":"texte jamais lu"}""";

    [Fact]
    public void Step_line_gives_time_tokens_and_cost_but_no_text()
    {
        var e = AntigravityUsageLog.TryParse(Encoding.UTF8.GetBytes(Step(3, Now, 2_000_000, 10_000_000, 100_000)), "conv")!;
        Assert.Equal("conv:3", e.Id);
        Assert.Equal(Now, e.Utc);
        Assert.Equal("conv", e.SessionId);
        // 2 M × 1,25 + 10 M × 0,125 + 0,1 M × 10 = 2,5 + 1,25 + 1 = 4,75 $
        Assert.Equal(4.75, e.Cost, 3);
        Assert.Equal(12_000_000, e.ContextTokens);
    }

    [Fact]
    public void User_steps_and_empty_steps_are_ignored()
    {
        Assert.Null(AntigravityUsageLog.TryParse(Encoding.UTF8.GetBytes(Step(1, Now, 10, 0, 0, source: "USER")), "c"));
        Assert.Null(AntigravityUsageLog.TryParse(Encoding.UTF8.GetBytes(Step(1, Now, 0, 0, 0)), "c"));
        Assert.Null(AntigravityUsageLog.TryParse("pas du json"u8, "c"));
    }

    [Fact]
    public void Reads_only_full_transcripts_of_each_conversation()
    {
        string root = Path.Combine(Path.GetTempPath(), "bgw-ag-" + Guid.NewGuid().ToString("N"));
        try
        {
            string logs = Path.Combine(root, "abc", ".system_generated", "logs");
            Directory.CreateDirectory(Path.Combine(logs, "chunks"));
            File.WriteAllText(Path.Combine(logs, "transcript_full.jsonl"), Step(1, Now.AddHours(-1), 1000, 0, 10) + "\n" + Step(2, Now.AddMinutes(-30), 1000, 0, 10) + "\n");
            // Copies : ne doivent pas compter deux fois.
            File.WriteAllText(Path.Combine(logs, "transcript.jsonl"), Step(1, Now.AddHours(-1), 1000, 0, 10) + "\n");
            File.WriteAllText(Path.Combine(logs, "chunks", "00000000.jsonl"), Step(1, Now.AddHours(-1), 1000, 0, 10) + "\n");

            var entries = new AntigravityUsageLog(root).Refresh(Now);
            Assert.Equal(2, entries.Count);
            Assert.All(entries, e => Assert.Equal("abc", e.SessionId));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void No_percentage_until_a_reading_then_calibrated_on_it()
    {
        // 40 étapes de 0,1 $ dans la semaine, sans relevé : la consommation, pas de %.
        var entries = Enumerable.Range(0, 40).Select(i => new UsageEntry($"c:{i}", Now.AddHours(-40 + i), "c", null, "antigravity", 0.1, 0)).ToList();
        var none = QuotaEstimator.Compute(entries, [], Now, provider: "antigravity", defaults: (_, _) => null);
        Assert.Null(none.SevenDay.Percent);
        Assert.False(none.Calibrated);

        // Relevé saisi : 20 % de la semaine utilisés (80 % restants à l'écran), il y a 10 h.
        var reset = Now.AddDays(3);
        var snap = new QuotaSnapshot("antigravity", Now.AddHours(-10), "Free", "manual",
            [new QuotaReading("seven_day", 20, reset)]);
        // Un relevé de Claude ne doit pas servir à Antigravity.
        var claude = new QuotaSnapshot("claude", Now.AddHours(-1), "Pro", "manual", [new QuotaReading("seven_day", 90, reset)]);
        var q = QuotaEstimator.Compute(entries, [claude, snap], Now, provider: "antigravity", defaults: (_, _) => null);
        Assert.True(q.Calibrated);
        // 31 étapes (3,10 $) jusqu'au relevé → 20 % pour 3,10 $ ; 9 étapes (0,90 $) depuis → ≈ 25,8 %.
        Assert.Equal(20 + 0.9 * 20 / 3.1, q.SevenDay.Percent!.Value, 3);
    }

    [Theory]
    [InlineData("Free", false)]
    [InlineData("AI Plus", false)]
    [InlineData("AI Pro", true)]
    [InlineData("AI Ultra", true)]
    public void Only_pro_and_ultra_have_a_five_hour_window(string plan, bool five) =>
        Assert.Equal(five, AntigravityQuotaProvider.HasFiveHour(plan));

    [Fact]
    public void Plan_defaults_differ_per_agent()
    {
        var s = new Settings { QuotaPlan = "Max 5x" };
        Assert.Equal("Max 5x", s.PlanFor("claude", "Pro"));
        Assert.Equal("Free", s.PlanFor("antigravity", "Free"));
    }
}
