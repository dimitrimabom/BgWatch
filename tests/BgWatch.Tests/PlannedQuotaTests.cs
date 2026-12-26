using BgWatch;
using Xunit;

namespace BgWatch.Tests;

public class PlannedQuotaTests
{
    [Theory]
    [InlineData("cursor", "Cursor")]
    [InlineData("copilot", "Copilot")]
    [InlineData("gemini", "Gemini CLI")]
    public void A_planned_agent_shows_no_figure_at_all(string id, string name)
    {
        var p = id switch { "cursor" => PlannedQuotaProvider.Cursor(), "copilot" => PlannedQuotaProvider.Copilot(), _ => PlannedQuotaProvider.Gemini() };
        Assert.Equal(id, p.Id);
        Assert.Equal(name, p.Name);
        Assert.True(p.IsAvailable);
        // Même avec un relevé enregistré pour cet agent (ancienne saisie manuelle), rien n'est affiché.
        var old = new QuotaSnapshot(id, DateTime.UtcNow, null, "manual", [new QuotaReading("seven_day", 64, DateTime.UtcNow.AddDays(9))]);
        var q = p.Read([old], DateTime.UtcNow, null);
        Assert.Equal(QuotaReport.Planned, q.Unavailable);
        Assert.Null(q.FiveHour.Percent);
        Assert.Null(q.SevenDay.Percent);
        Assert.False(q.Calibrated);
    }

    [Fact]
    public void A_missing_agent_is_unavailable_too()
    {
        var q = QuotaReport.NotAvailable("Codex", "codex", QuotaReport.Missing);
        Assert.Equal(QuotaReport.Missing, q.Unavailable);
        Assert.Null(q.SevenDay.Percent);
        Assert.Equal("codex", q.ProviderId);
    }
}
