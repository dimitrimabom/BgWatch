using System.Text.Json;
using Xunit;

namespace BgWatch.Tests;

public class NtfyTests
{
    [Fact]
    public void Topics_are_random_long_and_valid()
    {
        var a = Ntfy.NewTopic();
        var b = Ntfy.NewTopic();
        Assert.NotEqual(a, b);
        Assert.StartsWith("bgwatch-", a);
        Assert.Equal(28, a.Length);
        Assert.True(Ntfy.ValidTopic(a));
        Assert.False(Ntfy.ValidTopic("a/b"));
        Assert.False(Ntfy.ValidTopic(""));
        Assert.False(Ntfy.ValidTopic(null));
    }

    [Theory]
    [InlineData("https://ntfy.sh", true)]
    [InlineData("https://ntfy.example.org/", true)]
    [InlineData("http://localhost:8080", true)]
    [InlineData("http://ntfy.sh", false)]          // en clair sur Internet : refusé
    [InlineData("https://ntfy.sh/?x=1", false)]
    [InlineData("ftp://ntfy.sh", false)]
    [InlineData("ntfy.sh", false)]
    [InlineData(null, false)]
    public void Only_https_or_a_local_server_is_accepted(string? server, bool ok) => Assert.Equal(ok, Ntfy.ValidServer(server));

    [Fact]
    public void Payload_carries_only_topic_title_message_tag_and_priority()
    {
        using var doc = JsonDocument.Parse(Ntfy.Payload("bgwatch-x", "Échec : npm test", "échec (code 1) · durée 12 s", true));
        var root = doc.RootElement;
        Assert.Equal(["message", "priority", "tags", "title", "topic"], root.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("bgwatch-x", root.GetProperty("topic").GetString());
        Assert.Equal("Échec : npm test", root.GetProperty("title").GetString());
        Assert.Equal(4, root.GetProperty("priority").GetInt32());
        Assert.Equal("x", root.GetProperty("tags")[0].GetString());
    }

    [Fact]
    public void Long_titles_are_clipped()
    {
        using var doc = JsonDocument.Parse(Ntfy.Payload("t", new string('a', 500), new string('b', 900), false));
        Assert.True(doc.RootElement.GetProperty("title").GetString()!.Length <= 120);
        Assert.True(doc.RootElement.GetProperty("message").GetString()!.Length <= 300);
    }

    [Fact]
    public void Phone_notifications_are_off_by_default()
    {
        var s = new Settings();
        Assert.False(s.NtfyEnabled);
        Assert.Null(s.NtfyTopic);
        Assert.Equal("https://ntfy.sh", s.NtfyServer);
        Assert.Equal(0, s.DailySummaryHour);
    }

    [Fact]
    public void Sending_to_an_invalid_server_fails_without_any_request() =>
        Assert.False(Ntfy.SendAsync("http://ntfy.sh", "bgwatch-x", "t", "m", false).GetAwaiter().GetResult());
}
