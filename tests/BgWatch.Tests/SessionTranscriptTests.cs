using BgWatch;
using Xunit;

namespace BgWatch.Tests;

[Collection("Language")]
public sealed class SessionTranscriptTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "bgw-tr-" + Guid.NewGuid().ToString("N"));
    public SessionTranscriptTests() { Directory.CreateDirectory(Path.Combine(_root, "proj")); SessionTranscript.RootOverride = _root; }
    public void Dispose() { SessionTranscript.RootOverride = null; try { Directory.Delete(_root, true); } catch { } }

    string Write(string session, params string[] lines)
    {
        string p = Path.Combine(_root, "proj", session + ".jsonl");
        File.WriteAllText(p, string.Join("\n", lines) + "\n");
        return p;
    }

    [Fact]
    public void Gives_the_time_of_the_last_user_or_assistant_entry()
    {
        Write("s1",
            """{"type":"assistant","timestamp":"2026-12-21T12:19:00.000Z","message":{"content":"secret"}}""",
            """{"type":"file-history-snapshot","timestamp":"2026-12-21T12:30:00.000Z"}""",
            """{"type":"user","timestamp":"2026-12-21T12:21:30.000Z"}""");
        Assert.Equal(new DateTime(2026, 12, 21, 12, 21, 30, DateTimeKind.Utc), SessionTranscript.LastActivityUtc("s1"));
    }

    [Fact]
    public void Unknown_session_or_odd_id_gives_nothing()
    {
        Assert.Null(SessionTranscript.LastActivityUtc("nope"));
        Assert.Null(SessionTranscript.LastActivityUtc(@"..\evil"));
        Assert.Null(SessionTranscript.LastActivityUtc(""));
    }

    [Fact]
    public void A_broken_line_is_skipped()
    {
        Write("s2", "{not json", """{"type":"user","timestamp":"2026-12-21T12:00:00Z"}""");
        Assert.NotNull(SessionTranscript.LastActivityUtc("s2"));
    }
}
