using System.Text.Json.Nodes;
using Notch.Core.Settings;

namespace Notch.Core.Tests.Settings;

/// <summary>Reading, checking each key, and writing.</summary>
public sealed class SettingsSerializerTests
{
    [Theory]
    [InlineData("""{ "version": 10, "hideHotkey": "ctrl+alt+j" }""", "Ctrl+Alt+J")]
    [InlineData("""{ "version": 10 }""", "Win+Alt+H")]
    [InlineData("""{ "version": 10, "hideHotkey": "Shift+J" }""", "Win+Alt+H")]
    public void The_hide_hotkey_is_read_or_falls_back_and_survives_a_save(string json, string expected)
    {
        var s = SettingsSerializer.Read((JsonObject)JsonNode.Parse(json)!);

        s.HideHotkey.Should().Be(expected);
        SettingsSerializer.Read((JsonObject)JsonNode.Parse(SettingsSerializer.Write(s))!).Should().Be(s);
    }

    [Fact]
    public void A_full_file_is_read_and_round_trips()
    {
        var root = Obj("""
            {
              "version": 10,
              "placement": { "mode": "floating", "monitor": "primary", "floating": { "\\\\?\\DISPLAY#ABC": { "x": 960, "y": 8 } } },
              "theme": { "style": "acrylic", "accent": "#ff8800" },
              "hotkey": "Win+Shift+Space",
              "hideInFullscreen": false,
              "excludedApps": ["C:\\Program Files\\VideoLAN\\vlc.exe", "obs64.exe"],
              "startWithWindows": false,
              "someUnknownKey": false
            }
            """);

        var s = SettingsSerializer.Read(root);

        s.Placement.Mode.Should().Be(PlacementMode.Floating);
        s.Placement.Monitor.Should().Be("primary");
        s.Placement.Floating.Should().ContainKey(@"\\?\DISPLAY#ABC").WhoseValue.Should().Be(new FloatingPosition(960, 8));
        s.Theme.Should().Be(new ThemeSettings(PillStyle.Acrylic, "#FF8800"));
        s.Hotkey.Should().Be("Win+Shift+Space", "a hand-picked hotkey is kept");
        s.HideInFullscreen.Should().BeFalse();
        s.ExcludedApps.Should().Equal("vlc.exe", "obs64.exe");
        s.StartWithWindows.Should().BeFalse();

        // And it round-trips.
        var written = Obj(SettingsSerializer.Write(s));
        SettingsSerializer.ReadVersion(written).Should().Be(SettingsSerializer.CurrentVersion);
        SettingsSerializer.Read(written).Should().Be(s);
    }

    [Fact]
    public void Invalid_values_fall_back_per_key_without_losing_the_valid_ones()
    {
        var root = Obj("""
            {
              "version": 10,
              "placement": { "mode": "sideways", "monitor": 3, "floating": { "a": { "x": "left", "y": 1 }, "b": { "x": 5, "y": 6 } } },
              "theme": { "style": "1", "accent": "orange" },
              "hotkey": "Shift+A",
              "hideInFullscreen": "yes",
              "excludedApps": ["notepad", 42, "Code.exe", "code.EXE"],
              "agents": { "port": "high", "approveFromNotch": "no", "answerFromNotch": false, "grok": { "enabled": 0 } },
              "startWithWindows": false
            }
            """);

        var s = SettingsSerializer.Read(root);
        var d = NotchSettings.Default;

        s.Placement.Mode.Should().Be(d.Placement.Mode);
        s.Placement.Monitor.Should().Be(d.Placement.Monitor);
        s.Placement.Floating.Should().ContainSingle().Which.Key.Should().Be("b");
        s.Theme.Style.Should().Be(d.Theme.Style, "numeric strings aren't enum names");
        s.Theme.Accent.Should().Be(d.Theme.Accent);
        s.Hotkey.Should().Be(d.Hotkey, "Shift alone is not a usable modifier");
        s.HideInFullscreen.Should().Be(d.HideInFullscreen);
        s.ExcludedApps.Should().Equal("Code.exe");
        s.Agents.Should().Be(d.Agents with { AnswerFromNotch = false });
        s.StartWithWindows.Should().BeFalse("valid keys still apply");
    }

    [Fact]
    public void The_written_file_stays_hand_editable()
    {
        var text = SettingsSerializer.Write(NotchSettings.Default with { ExcludedApps = new(["Café.exe"]) });

        text.Should().Contain("\"hotkey\": \"Win+Alt+N\"", "+ is not escaped");
        text.Should().Contain("Café.exe", "non-ASCII names are not escaped");
        text.Should().Contain(Environment.NewLine, "indented");
    }

    [Fact]
    public void Writing_uses_documented_key_names_and_camel_case_enums()
    {
        var s = NotchSettings.Default with
        {
            Placement = PlacementSettings.Default with { Mode = PlacementMode.Floating, Monitor = @"\\?\DISPLAY#ABC" },
        };

        var json = Obj(SettingsSerializer.Write(s));

        json["placement"]!["mode"]!.GetValue<string>().Should().Be("floating");
        json["placement"]!["monitor"]!.GetValue<string>().Should().Be(@"\\?\DISPLAY#ABC");
        SettingsSerializer.Read(json).Should().Be(s);
        json["theme"]!["style"]!.GetValue<string>().Should().Be("hardware");
        json["agents"]!["approveFromNotch"]!.GetValue<bool>().Should().BeTrue();
        json["agents"]!["codex"]!["connected"]!.GetValue<bool>().Should().BeFalse();
        json["usage"].Should().BeNull();
        json["activities"].Should().BeNull();
    }

    [Theory]
    [InlineData("\"two\"")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("null")]
    public void A_bad_version_counts_as_0(string version)
    {
        var root = Obj($$"""{ "version": {{version}}, "hideInFullscreen": false }""");

        SettingsSerializer.ReadVersion(root).Should().Be(0);
        SettingsSerializer.Read(root).HideInFullscreen.Should().BeFalse();
    }

    [Fact]
    public void Show_mascot_defaults_on_and_round_trips()
    {
        NotchSettings.Default.Theme.ShowMascot.Should().BeTrue();

        var s = NotchSettings.Default with { Theme = NotchSettings.Default.Theme with { ShowMascot = false } };
        var json = Obj(SettingsSerializer.Write(s));

        json["theme"]!["showMascot"]!.GetValue<bool>().Should().BeFalse();
        SettingsSerializer.Read(json).Should().Be(s);
    }

    [Fact]
    public void Settings_without_show_mascot_read_it_as_on()
    {
        var json = Obj(SettingsSerializer.Write(NotchSettings.Default));
        ((JsonObject)json["theme"]!).Remove("showMascot");

        SettingsSerializer.Read(json).Theme.ShowMascot.Should().BeTrue();
    }

    private static JsonObject Obj(string json) => (JsonObject)JsonNode.Parse(json)!;
}
