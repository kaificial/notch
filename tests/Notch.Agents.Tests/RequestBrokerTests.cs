using System.Text.Json.Nodes;
using Notch.Agents.Adapters;
using Notch.Agents.Install;
using Notch.Agents.Requests;
using Notch.Core.Agents;
using Notch.Core.Collections;
using Microsoft.Extensions.Time.Testing;

namespace Notch.Agents.Tests;

public sealed class RequestBrokerTests
{
    private static readonly IHookReplies Replies = new ClaudeAdapter(new ClaudeHookInstaller(Path.GetTempPath(), "notch-hook.exe", TimeProvider.System));

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(50);
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero));

    private static PermissionAsk Ask(string id = "r1", string tool = "Bash", bool readOnly = false) =>
        new(id, tool, "wants to run", "git status", new EquatableList<RiskSpan>([]), readOnly);

    private static JsonObject Decision(string? reply) =>
        (JsonObject)JsonNode.Parse(reply!)!["hookSpecificOutput"]!["decision"]!;

    [Fact]
    public async Task Allow_replies_allow()
    {
        var broker = new RequestBroker(_time);
        var task = broker.HoldPermissionAsync("s", Ask(), Wait, Replies, CancellationToken.None);

        broker.Resolve("r1", UserDecision.Allow).Should().BeTrue();

        var reply = await task;
        JsonNode.Parse(reply!)!["hookSpecificOutput"]!["hookEventName"]!.GetValue<string>().Should().Be("PermissionRequest");
        Decision(reply)["behavior"]!.GetValue<string>().Should().Be("allow");
        Decision(reply)["updatedPermissions"].Should().BeNull();
    }

    [Fact]
    public async Task Deny_replies_deny_with_a_message()
    {
        var broker = new RequestBroker(_time);
        var task = broker.HoldPermissionAsync("s", Ask(), Wait, Replies, CancellationToken.None);
        broker.Resolve("r1", UserDecision.Deny);

        var decision = Decision(await task);
        decision["behavior"]!.GetValue<string>().Should().Be("deny");
        decision["message"]!.GetValue<string>().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Timeout_replies_empty_and_never_allows()
    {
        var broker = new RequestBroker(_time);
        var task = broker.HoldPermissionAsync("s", Ask(), Wait, Replies, CancellationToken.None);

        _time.Advance(Wait + TimeSpan.FromSeconds(1));

        (await task).Should().BeNull();
        broker.Resolve("r1", UserDecision.Allow).Should().BeFalse("a late click must not reach a request that already timed out");
        broker.Count.Should().Be(0);
    }

    [Fact]
    public async Task A_cancelled_hook_replies_empty_and_drops_the_card()
    {
        var broker = new RequestBroker(_time);
        using var cts = new CancellationTokenSource();
        var task = broker.HoldPermissionAsync("s", Ask(), Wait, Replies, cts.Token);

        await cts.CancelAsync();

        (await task).Should().BeNull();
        broker.Count.Should().Be(0);
    }

    [Fact]
    public async Task Terminal_replies_empty()
    {
        var broker = new RequestBroker(_time);
        var task = broker.HoldPermissionAsync("s", Ask(), Wait, Replies, CancellationToken.None);
        broker.Resolve("r1", UserDecision.Terminal);

        (await task).Should().BeNull();
    }

    [Fact]
    public async Task Allow_for_session_adds_a_session_rule_only_for_read_only_tools()
    {
        var broker = new RequestBroker(_time);
        var read = broker.HoldPermissionAsync("s", Ask("r1", "Read", readOnly: true), Wait, Replies, CancellationToken.None);
        var bash = broker.HoldPermissionAsync("s", Ask("r2", "Bash", readOnly: false), Wait, Replies, CancellationToken.None);
        broker.Resolve("r1", UserDecision.AllowForSession);
        broker.Resolve("r2", UserDecision.AllowForSession);

        var rule = Decision(await read)["updatedPermissions"]![0]!;
        rule["destination"]!.GetValue<string>().Should().Be("session");
        rule["rules"]![0]!["toolName"]!.GetValue<string>().Should().Be("Read");
        Decision(await bash)["updatedPermissions"].Should().BeNull("Bash is never allowed for the rest of a session");
    }

    [Fact]
    public async Task Stop_replies_continue_false()
    {
        var broker = new RequestBroker(_time);
        var task = broker.HoldPermissionAsync("s", Ask(), Wait, Replies, CancellationToken.None);

        broker.ReleaseSession("s", UserDecision.Stop);

        var reply = JsonNode.Parse((await task)!)!;
        reply["continue"]!.GetValue<bool>().Should().BeFalse();
        reply["stopReason"]!.GetValue<string>().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task An_answer_echoes_the_questions_and_adds_answers()
    {
        var input = (JsonObject)JsonNode.Parse(Fixture.Text("ask_user_question.json"))!["tool_input"]!;
        var questions = AgentProvider.QuestionsFrom(input)!;
        var broker = new RequestBroker(_time);
        var task = broker.HoldQuestionAsync("s", new QuestionAsk("q1", questions), input, Wait, Replies, CancellationToken.None);

        broker.Resolve("q1", UserDecision.Answer(new Dictionary<string, string>
        {
            ["Which framework?"] = "React",
            ["Which extras?"] = "Tests, Docs",
        }));

        var output = JsonNode.Parse((await task)!)!["hookSpecificOutput"]!;
        output["hookEventName"]!.GetValue<string>().Should().Be("PreToolUse");
        output["permissionDecision"]!.GetValue<string>().Should().Be("allow");
        output["updatedInput"]!["questions"]!.AsArray().Should().HaveCount(2);
        output["updatedInput"]!["answers"]!["Which extras?"]!.GetValue<string>().Should().Be("Tests, Docs");
        input["answers"].Should().BeNull("the original input is not modified");
    }

    [Fact]
    public async Task A_question_timeout_hands_back_to_the_terminal()
    {
        var input = (JsonObject)JsonNode.Parse(Fixture.Text("ask_user_question.json"))!["tool_input"]!;
        var broker = new RequestBroker(_time);
        var task = broker.HoldQuestionAsync("s", new QuestionAsk("q1", AgentProvider.QuestionsFrom(input)!), input, Wait, Replies, CancellationToken.None);

        _time.Advance(Wait);

        (await task).Should().BeNull();
    }

    [Fact]
    public void Questions_are_read_with_options_and_multi_select()
    {
        var input = (JsonObject)JsonNode.Parse(Fixture.Text("ask_user_question.json"))!["tool_input"]!;

        var questions = AgentProvider.QuestionsFrom(input)!;

        questions.Should().HaveCount(2);
        questions[0].Header.Should().Be("Framework");
        questions[0].Options.Select(o => o.Label).Should().Equal("React", "Vue");
        questions[1].MultiSelect.Should().BeTrue();
    }
}
