using Notch.Core.Activities;
using Notch.Core.Collections;

namespace Notch.Core.Tests;

public class EquatableListTests
{
    private sealed record Holder(EquatableList<string> Items) : ActivityState;

    [Fact]
    public void Lists_with_the_same_items_are_equal()
    {
        var a = new EquatableList<string>(["x", "y"]);
        var b = new EquatableList<string>(new List<string> { "x", "y" });

        a.Should().Equal(b);
        a.Equals(b).Should().BeTrue();
        a.GetHashCode().Should().Be(b.GetHashCode());
    }

    [Fact]
    public void Order_and_contents_matter()
    {
        var a = new EquatableList<string>(["x", "y"]);
        a.Equals(new EquatableList<string>(["y", "x"])).Should().BeFalse();
        a.Equals(new EquatableList<string>(["x"])).Should().BeFalse();
        a.Equals(null).Should().BeFalse();
    }

    [Fact]
    public void Records_holding_lists_compare_by_value()
    {
        new Holder(new(["a"])).Should().Be(new Holder(new(["a"])));
    }

    [Fact]
    public void Copies_its_input()
    {
        var source = new List<string> { "a" };
        var list = new EquatableList<string>(source);
        source.Add("b");

        list.Count.Should().Be(1);
        list[0].Should().Be("a");
    }
}
