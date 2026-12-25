using Notch.Core.Layout;

namespace Notch.Core.Tests;

public sealed class MonitorLabelsTests
{
    [Fact]
    public void Shows_the_name_and_resolution() =>
        MonitorLabels.For([("LG ULTRAGEAR", new(0, 0, 1920, 1080)), ("Built-in display", new(-3200, -493, 3200, 2000))])
            .Should().Equal("LG ULTRAGEAR (1920 × 1080)", "Built-in display (3200 × 2000)");

    [Fact]
    public void Identical_monitors_say_where_they_stand() =>
        MonitorLabels.For([("Dell", new(0, 0, 1920, 1080)), ("LG", new(1920, 0, 2560, 1440)), ("Dell", new(-1920, 0, 1920, 1080))])
            .Should().Equal("Dell (1920 × 1080), 2nd from left", "LG (2560 × 1440)", "Dell (1920 × 1080), 1st from left");

    [Fact]
    public void No_monitors_no_labels() => MonitorLabels.For([]).Should().BeEmpty();
}
