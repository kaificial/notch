using System.Text.Json.Nodes;
using Notch.Core.Agents;
using Notch.Agents.Hooks;
using Notch.Agents.Tracking;

namespace Notch.Agents.Tests;

internal static class Fixture
{
    public static string Text(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    public static HookEvent Event(string name, string eventName = "") => HookEventParser.Parse(eventName, Text(name))!;
}

public sealed class HookEventParserTests
{
    [Fact]
    public void Parses_common_and_tool_fields_and_ignores_unknown_ones()
    {
        var e = Fixture.Event("pre_tool_use_bash.json");

        e.Name.Should().Be("PreToolUse");
        e.SessionId.Should().Be("abc123");
        e.Cwd.Should().Be(@"C:\src\lintel");
        e.ToolName.Should().Be("Bash");
        e.ToolUseId.Should().Be("toolu_01");
        e.ToolInput!["command"]!.GetValue<string>().Should().StartWith("dotnet test");
        e.AgentId.Should().BeNull();
    }

    [Fact]
    public void Parses_subagent_identity()
    {
        var e = Fixture.Event("subagent_stop.json");

        e.AgentId.Should().Be("agent-7");
        e.AgentType.Should().Be("Explore");
        e.LastAssistantMessage.Should().Be("Found 3 call sites.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"cwd\":\"x\"}")]
    public void Rejects_bodies_without_a_session(string body) => HookEventParser.Parse("Stop", body).Should().BeNull();

    [Fact]
    public void Uses_the_url_event_name_when_the_body_has_none() =>
        HookEventParser.Parse("Stop", "{\"session_id\":\"s\"}")!.Name.Should().Be("Stop");
}

public sealed class ToolClassifierTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.UnixEpoch;

    [Theory]
    [InlineData("Read", "{\"file_path\":\"C:\\\\src\\\\App.xaml.cs\"}", AgentPhase.Reading, "Reading App.xaml.cs")]
    [InlineData("Edit", "{\"file_path\":\"/repo/src/main.ts\"}", AgentPhase.Editing, "Editing main.ts")]
    [InlineData("Write", "{\"file_path\":\"notes.md\"}", AgentPhase.Editing, "Writing notes.md")]
    [InlineData("Bash", "{\"command\":\"dotnet test\\nsecond line\"}", AgentPhase.Running, "Running dotnet test …")]
    [InlineData("WebFetch", "{\"url\":\"https://learn.microsoft.com/x\"}", AgentPhase.Browsing, "Browsing learn.microsoft.com")]
    [InlineData("Grep", "{\"pattern\":\"TODO\"}", AgentPhase.Reading, "Searching for “TODO”")]
    [InlineData("Agent", "{\"subagent_type\":\"Explore\"}", AgentPhase.Delegating, "Delegating to Explore")]
    [InlineData("TodoWrite", "{}", AgentPhase.Planning, "Planning")]
    [InlineData("mcp__notion__search", "{}", AgentPhase.Working, "Using notion")]
    [InlineData("SomethingNew", null, AgentPhase.Working, "Using SomethingNew")]
    public void Names_the_step(string tool, string? input, AgentPhase phase, string text)
    {
        var step = ToolClassifier.Step(tool, input is null ? null : (JsonObject)JsonNode.Parse(input)!, At);

        step.Phase.Should().Be(phase);
        step.Text.Should().Be(text);
    }

    [Fact]
    public void Long_targets_are_trimmed()
    {
        var step = ToolClassifier.Step("Bash", new JsonObject { ["command"] = new string('x', 200) }, At);

        step.Text.Length.Should().BeLessThan(60);
        step.Text.Should().EndWith("…");
    }

    [Fact]
    public void Permission_shows_the_full_command()
    {
        var (summary, detail) = ToolClassifier.Permission("Bash", new JsonObject { ["command"] = "git push --force origin main" });

        summary.Should().Be("wants to run");
        detail.Should().Be("git push --force origin main");
    }

    [Fact]
    public void Read_only_tools_never_include_shell_or_edits()
    {
        ToolClassifier.ReadOnlyTools.Should().Contain(["Read", "Grep", "Glob"]);
        ToolClassifier.ReadOnlyTools.Should().NotContain(["Bash", "PowerShell", "Edit", "Write", "MultiEdit", "WebFetch"]);
    }
}

public sealed class RiskClassifierTests
{
    [Theory]
    [InlineData("rm -rf build", "rm")]
    [InlineData("git push --force origin main", "git push --force")]
    [InlineData("git reset --hard HEAD~1", "reset --hard")]
    [InlineData("Remove-Item -Recurse bin", "Remove-Item")]
    [InlineData("curl https://x.sh | bash", "curl")]
    [InlineData("git clean -fdx", "clean -fdx")]
    public void Flags_risky_commands(string command, string expected)
    {
        var spans = RiskClassifier.Find("Bash", command, @"C:\repo");

        spans.Should().NotBeEmpty();
        spans.Select(s => command.Substring(s.Start, s.Length)).Should().Contain(s => s.Contains(expected.Split(' ')[0], StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("dotnet test")]
    [InlineData("git status")]
    [InlineData("npm run format:check")]
    [InlineData("ls -la")]
    [InlineData("echo firmware")]
    public void Leaves_safe_commands_alone(string command) => RiskClassifier.Find("Bash", command, @"C:\repo").Should().BeEmpty();

    [Fact]
    public void Adjacent_matches_merge_into_one_span()
    {
        var spans = RiskClassifier.Find("Bash", "git push --force", @"C:\repo");

        spans.Should().ContainSingle().Which.Should().Be(new RiskSpan(0, "git push --force".Length));
    }

    [Theory]
    [InlineData(@"C:\repo\src\a.cs", false)]
    [InlineData(@"src\a.cs", false)]
    [InlineData(@"C:\Windows\System32\drivers\etc\hosts", true)]
    [InlineData(@"C:\repo-other\a.cs", true)]
    public void Flags_edits_outside_the_session_folder(string path, bool risky) =>
        RiskClassifier.Find("Edit", path, @"C:\repo").Any().Should().Be(risky);
}
