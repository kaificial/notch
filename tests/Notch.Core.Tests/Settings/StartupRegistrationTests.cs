using Notch.Core.Settings;

namespace Notch.Core.Tests.Settings;

public sealed class StartupRegistrationTests
{
    private const string Exe = @"C:\Users\Ada Lovelace\AppData\Local\NotchApp\current\Notch.exe";

    private sealed class FakeRunKey : IStartupRunKey
    {
        public Dictionary<string, string> Values { get; } = [];

        public byte[]? Approved { get; set; }

        public string? Read(string name) => Values.GetValueOrDefault(name);

        public void Write(string name, string value) => Values[name] = value;

        public void Delete(string name) => Values.Remove(name);

        public byte[]? ReadApproved(string name) => Approved;
    }

    [Theory]
    [InlineData(Exe)]
    [InlineData("\"" + Exe + "\"")]
    [InlineData("  " + Exe + "  ")]
    public void Command_quotes_the_path_and_adds_the_startup_flag(string path) =>
        StartupRegistration.CommandFor(path).Should().Be("\"" + Exe + "\" --startup");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Notch.exe")]
    [InlineData(@"C:\a""b\Notch.exe")]
    [InlineData("\"\"")]
    public void Command_rejects_unusable_paths(string path) =>
        FluentActions.Invoking(() => StartupRegistration.CommandFor(path)).Should().Throw<ArgumentException>();

    [Fact]
    public void Enable_writes_and_disable_deletes()
    {
        var key = new FakeRunKey();
        var reg = new StartupRegistration(key, Exe);

        reg.State.Should().Be(StartupRunState.Disabled);
        reg.SetEnabled(true).Should().Be(StartupRunState.Enabled);
        key.Values[StartupRegistration.ValueName].Should().Be("\"" + Exe + "\" --startup");
        reg.SetEnabled(false).Should().Be(StartupRunState.Disabled);
        key.Values.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, StartupRunState.Enabled)]
    [InlineData(new byte[0], StartupRunState.Enabled)]
    [InlineData(new byte[] { 2, 0, 0, 0 }, StartupRunState.Enabled)]
    [InlineData(new byte[] { 6, 0, 0, 0 }, StartupRunState.Enabled)]
    [InlineData(new byte[] { 3, 0, 0, 0 }, StartupRunState.DisabledByUser)]
    [InlineData(new byte[] { 7, 0, 0, 0 }, StartupRunState.DisabledByUser)]
    public void Task_manager_can_turn_it_off(byte[]? approved, StartupRunState expected)
    {
        var key = new FakeRunKey { Approved = approved };
        var reg = new StartupRegistration(key, Exe);
        reg.SetEnabled(true);

        reg.State.Should().Be(expected);
    }

    [Fact]
    public void Repair_points_a_moved_install_at_this_exe_but_never_registers_one_that_is_off()
    {
        var key = new FakeRunKey();
        var reg = new StartupRegistration(key, Exe);

        reg.Repair().Should().BeFalse();
        key.Values.Should().BeEmpty();

        key.Values[StartupRegistration.ValueName] = "\"C:\\old\\Notch.exe\" --startup";
        reg.Repair().Should().BeTrue();
        key.Values[StartupRegistration.ValueName].Should().Be(StartupRegistration.CommandFor(Exe));
        reg.Repair().Should().BeFalse();
    }

    [Fact]
    public void Startup_launch_is_detected_from_the_flag()
    {
        StartupRegistration.IsStartupLaunch(["Notch.exe", "--startup"]).Should().BeTrue();
        StartupRegistration.IsStartupLaunch(["Notch.exe"]).Should().BeFalse();
    }
}
