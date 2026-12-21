using System.Text.Json.Nodes;
using BgWatch;
using Xunit;

namespace BgWatch.Tests;

[Collection("Language")]
public class AgentInboxTests : IDisposable
{
    readonly bool _old = L.Fr;
    public AgentInboxTests() => L.Fr = true;
    public void Dispose() => L.Fr = _old;

    static AgentEvent Ev(string op, string id = "t1", string? title = null, string? detail = null, double? pct = null, string? status = null, string? project = null) =>
        new(op, id, "Claude Code", DateTime.UtcNow, title, detail, pct, status, project);

    [Fact]
    public void Parse_clamps_the_percent_and_keeps_only_a_safe_id()
    {
        var e = AgentInbox.Parse("""{"op":"start","id":"a b/../c","agent":"X","title":"T","percent":250}""", DateTime.UtcNow)!;
        Assert.Equal("abc", e.Id);
        Assert.Equal(100, e.Percent);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"op":"explode","id":"x"}""")]
    [InlineData("""{"op":"start"}""")]
    public void Parse_refuses_malformed_messages(string json) => Assert.Null(AgentInbox.Parse(json, DateTime.UtcNow));

    [Fact]
    public void Texts_are_shortened_cleaned_and_secrets_masked()
    {
        string longTitle = new string('x', 500);
        var e = AgentInbox.Parse($$"""{"op":"start","id":"a","title":"{{longTitle}}","detail":"line1\nline2 --password hunter2"}""", DateTime.UtcNow)!;
        Assert.True(e.Title!.Length <= 120);
        Assert.DoesNotContain('\n', e.Detail!);
        Assert.DoesNotContain("hunter2", e.Detail);
    }

    [Fact]
    public void Start_update_end_makes_a_running_then_a_finished_task()
    {
        var inbox = new AgentInbox();
        inbox.Apply(Ev("start", title: "Refonte", detail: "étape 1", pct: 10));
        inbox.Apply(Ev("update", detail: "étape 2", pct: 50));
        var running = Assert.Single(inbox.Poll().Running);
        Assert.Equal("Refonte", running.Title);
        Assert.Equal(50, running.Progress!.Percent);
        Assert.Equal("étape 2", running.Progress.Line);
        Assert.True(running.FromAgent);

        inbox.Apply(Ev("end", detail: "ok", status: "success"));
        var r = inbox.Poll();
        Assert.Empty(r.Running);
        var done = Assert.Single(r.Finished);
        Assert.Equal(JobState.Succeeded, done.State);
        Assert.NotNull(done.EndedAt);
    }

    [Fact]
    public void Failure_status_makes_a_failed_task()
    {
        var inbox = new AgentInbox();
        inbox.Apply(Ev("start", title: "Build"));
        inbox.Apply(Ev("end", status: "failure"));
        Assert.Equal(JobState.Failed, Assert.Single(inbox.Poll().Finished).State);
    }

    [Fact]
    public void Needs_input_is_an_attention_and_any_later_message_answers_it()
    {
        var inbox = new AgentInbox();
        inbox.Apply(Ev("needs_input", id: "w1", detail: "Valider le plan ?", project: "bgwatch"));
        var r = inbox.Poll();
        var att = Assert.Single(r.Attention);
        Assert.Equal("Claude Code", att.Agent);
        Assert.Equal("agent:w1", att.SessionId);

        inbox.Apply(Ev("update", id: "w1"));
        Assert.Contains("agent:w1", inbox.Poll().Answered);
    }

    [Fact]
    public void Update_of_an_unknown_task_creates_it()
    {
        var inbox = new AgentInbox();
        inbox.Apply(Ev("update", id: "late", title: "Reprise", pct: 30));
        Assert.Equal("Reprise", Assert.Single(inbox.Poll().Running).Title);
    }
}

public class McpServerTests
{
    static JsonObject Reply(string request) => (JsonObject)JsonNode.Parse(McpServer.Handle(request)!)!;

    [Fact]
    public void Initialize_answers_with_the_server_info_and_tools_capability()
    {
        var r = Reply("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","clientInfo":{"name":"claude-code"}}}""");
        Assert.Equal("bgwatch", r["result"]!["serverInfo"]!["name"]!.GetValue<string>());
        Assert.NotNull(r["result"]!["capabilities"]!["tools"]);
    }

    [Fact]
    public void Tools_list_offers_the_five_tools()
    {
        var names = Reply("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""")["result"]!["tools"]!.AsArray().Select(t => t!["name"]!.GetValue<string>());
        Assert.Equal(["task_start", "task_update", "task_end", "needs_input", "report_quota"], names);
    }

    [Fact]
    public void A_notification_gets_no_reply() => Assert.Null(McpServer.Handle("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));

    [Fact]
    public void Unknown_method_is_an_error_and_garbage_does_not_crash()
    {
        Assert.Equal(-32601, Reply("""{"jsonrpc":"2.0","id":3,"method":"nope"}""")["error"]!["code"]!.GetValue<int>());
        Assert.NotNull(McpServer.Handle("{{{"));
    }

    [Fact]
    public void Calling_a_tool_with_a_missing_argument_is_a_tool_error()
    {
        var r = Reply("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"task_start","arguments":{}}}""");
        Assert.True(r["result"]!["isError"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("claude-code", "Claude Code")]
    [InlineData("gemini_cli", "Gemini Cli")]
    [InlineData("", "Agent")]
    public void Pretty_makes_a_readable_agent_name(string raw, string expected) => Assert.Equal(expected, McpServer.Pretty(raw));
}
