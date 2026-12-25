using Notch.Core.Settings;

namespace Notch.Core.Tests.Settings;

public sealed class UpdateScheduleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Never_checked_checks_after_the_startup_delay() =>
        UpdateSchedule.DelayUntilNext(null, Now, justStarted: true).Should().Be(UpdateSchedule.StartupDelay);

    [Fact]
    public void A_recent_check_from_an_earlier_run_waits_out_the_six_hours() =>
        UpdateSchedule.DelayUntilNext(Now.AddHours(-2), Now, justStarted: true).Should().Be(TimeSpan.FromHours(4));

    [Fact]
    public void An_old_check_runs_soon_after_launch_but_not_during_cold_start() =>
        UpdateSchedule.DelayUntilNext(Now.AddDays(-3), Now, justStarted: true).Should().Be(UpdateSchedule.StartupDelay);

    [Fact]
    public void While_running_the_next_check_is_six_hours_after_the_last()
    {
        UpdateSchedule.DelayUntilNext(Now, Now, justStarted: false).Should().Be(UpdateSchedule.Interval);
        UpdateSchedule.DelayUntilNext(Now.AddHours(-7), Now, justStarted: false).Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void A_clock_that_moved_back_does_not_block_checks() =>
        UpdateSchedule.DelayUntilNext(Now.AddDays(1), Now, justStarted: false).Should().Be(TimeSpan.Zero);

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("not a url", false)]
    [InlineData("ftp://example.com/notch", false)]
    [InlineData("https://example.com/notch/releases", true)]
    [InlineData(@"C:\releases", true)]
    public void Feed_must_be_configured(string? url, bool expected) =>
        UpdateSchedule.HasFeed(url).Should().Be(expected);
}
