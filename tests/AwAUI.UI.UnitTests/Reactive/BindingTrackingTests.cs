using System.Globalization;

namespace AwAUI.UI.UnitTests;

public sealed class BindingTrackingTests
{
    [Fact]
    public void Repeated_reads_and_nested_observers_survive_dependency_changes()
    {
        var root = new UIRoot();
        var mode = new State<int>(0);
        var first = new State<int>(10);
        var second = new State<int>(20);
        var ignored = new State<int>(0);
        var doubled = new Computed<int>(() => second.Value * 2);
        root.Mount(new Div
        {
            BindClass = () => mode.Value == 0 ? "initial" : "active",
            Children =
            [
                Text.BindFormatted(() =>
                {
                    int selected = mode.Value;
                    _ = mode.Value;
                    _ = Reactive.Untrack(() => ignored.Value);
                    return selected switch
                    {
                        0 => first.Value,
                        1 => doubled.Value + first.Value,
                        _ => 0
                    };
                })
            ]
        });

        Assert.Equal("10", root.RootElement.TextContent);
        first.Value = 11;
        root.RunFrame();
        Assert.Equal("11", root.RootElement.TextContent);
        mode.Value = 1;
        root.RunFrame();
        Assert.Equal("51", root.RootElement.TextContent);
        Assert.True(root.RootElement.FirstChild!.HasClass("active"));
        ignored.Value++;
        Assert.False(root.NeedsFrame);
        second.Value++;
        root.RunFrame();
        Assert.Equal("53", root.RootElement.TextContent);
        mode.Value = 2;
        root.RunFrame();
        Assert.Equal("0", root.RootElement.TextContent);
        first.Value++;
        second.Value++;
        Assert.False(root.NeedsFrame);
        mode.Value = 0;
        root.RunFrame();
        Assert.Equal("12", root.RootElement.TextContent);
        root.Unmount();
    }

    [Fact]
    public void First_read_of_a_new_dependency_can_go_stale_before_it_is_linked()
    {
        var root = new UIRoot();
        var enabled = new State<bool>(false);
        var value = new State<int>(1);
        root.Mount(Text.BindFormatted(() =>
        {
            if (!enabled.Value) return 0;
            int read = value.Value;
            if (read == 1) value.Value = 2;
            _ = value.Value;
            return read;
        }));
        enabled.Value = true;
        root.RunFrame();
        Assert.Equal("2", root.RootElement.TextContent);
        Assert.False(root.NeedsFrame);
        root.Unmount();
    }

    [Theory]
    [InlineData(128)]
    [InlineData(129)]
    [InlineData(407)]
    [InlineData(5000)]
    public void Formatted_bindings_preserve_format_and_provider_across_buffer_sizes(int digits)
    {
        var root = new UIRoot();
        var value = new State<int>(1);
        var provider = new NumberFormatInfo { NegativeSign = "~" };
        root.Mount(Text.BindFormatted(() => value.Value, $"D{digits}", provider));
        Assert.Equal(new string('0', digits - 1) + "1", root.RootElement.TextContent);
        value.Value = -23;
        root.RunFrame();
        Assert.Equal("~" + new string('0', digits - 2) + "23", root.RootElement.TextContent);
        root.Unmount();
    }
}
