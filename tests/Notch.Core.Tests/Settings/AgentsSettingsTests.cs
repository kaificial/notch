using System.Text.Json.Nodes;
using Notch.Core.Agents;
using Notch.Core.Settings;

namespace Notch.Core.Tests.Settings;

/// <summary><c>agents</c>.</summary>
public sealed class AgentsSettingsTests
{
    private static JsonObject Obj(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void Missing_section_gets_defaults_on_and_not_connected()
    {
        var s = SettingsSerializer.Read(Obj("{}"));

        s.Agents.Should().Be(AgentsSettings.Default);
        s.Agents.Port.Should().Be(0);
        s.Agents.ApproveFromNotch.Should().BeTrue();
        foreach (var vendor in Enum.GetValues<AgentVendor>())
        {
            s.Agents.For(vendor).Should().Be(new AgentVendorSettings(Enabled: true, Connected: false));
        }

    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(49152, 49152)]
    [InlineData(80, 0)]
    [InlineData(70000, 0)]
    public void Ports_outside_the_user_range_fall_back(int written, int read) =>
        SettingsSerializer.Read(Obj($$"""{ "agents": { "port": {{written}} } }""")).Agents.Port.Should().Be(read);

    [Fact]
    public void With_changes_only_the_named_vendor()
    {
        var a = AgentsSettings.Default.With(AgentVendor.Codex, new AgentVendorSettings(Enabled: false, Connected: true));

        a.Codex.Should().Be(new AgentVendorSettings(false, true));
        a.Claude.Should().Be(AgentsSettings.Default.Claude);
        a.Grok.Should().Be(AgentsSettings.Default.Grok);
        a.For(AgentVendor.Codex).Should().Be(a.Codex);
    }

    [Fact]
    public void Round_trips()
    {
        var settings = SettingsSerializer.Read(Obj("{}"));
        settings = settings with
        {
            Agents = new AgentsSettings(Port: 51234, ApproveFromNotch: false, AnswerFromNotch: true)
            {
                Claude = new AgentVendorSettings(Enabled: true, Connected: true),
                Codex = new AgentVendorSettings(Enabled: false, Connected: false),
                Grok = new AgentVendorSettings(Enabled: true, Connected: true),
            },
        };

        var back = SettingsSerializer.Read(Obj(SettingsSerializer.Write(settings)));

        back.Agents.Should().Be(settings.Agents);
    }
}
