namespace AwAUI.UI.UnitTests;

public sealed class BindingRemovalTests
{
    [Theory]
    [InlineData(1, false)]
    [InlineData(320, true)]
    public void Replacing_dirty_bindings_with_static_values_does_not_resubscribe(int count, bool formatted)
    {
        var value = new State<int>(0);
        var root = new UIRoot();
        var bound = new Div();
        var plain = new Div();
        for (int i = 0; i < count; i++)
        {
            var text = formatted ? Text.BindFormatted(() => value.Value) : Text.Bind(() => value.Value.ToString());
            text.BindClass = () => "tone" + value.Value;
            text.BindStyle = () => $"width:{value.Value}px";
            bound.Children.Add(text);
            plain.Children.Add(new Text("fixed") { Class = "plain", Style = "width:80px" });
        }
        root.Mount(bound);
        var panel = root.RootElement.FirstChild!;
        var first = panel.FirstChild;
        for (int i = 1; i <= 10; i++)
        {
            value.Value = i;
            root.RunFrame();
        }

        value.Value = 11; // 先排队；下一帧协调节点时解绑，同一批旧工作还在队列中
        root.Mount(plain);
        Assert.Same(first, panel.FirstChild);
        foreach (var child in panel.Children)
        {
            Assert.Equal("fixed", child.TextContent);
            Assert.True(child.HasClass("plain"));
            Assert.Equal("width:80px", child.InlineStyle);
        }
        Assert.False(value.HasSubscribers);
        value.Value = 12;
        Assert.False(root.NeedsFrame);
        root.Unmount();
        Assert.False(value.HasSubscribers);
    }

    [Fact]
    public void Frame_request_can_replace_a_binding_during_propagation()
    {
        var value = new State<string>("start");
        var root = new UIRoot();
        root.Mount(Text.Bind(() => value.Value));
        var text = root.RootElement.FirstChild!;
        root.FrameRequested += sender => sender.Mount(new Text("fixed"));
        value.Value = "queued";
        Assert.Same(text, root.RootElement.FirstChild);
        Assert.Equal("fixed", text.TextContent);
        Assert.False(value.HasSubscribers);
        root.Unmount();
    }

    [Fact]
    public void Posted_callback_for_a_removed_binding_cannot_schedule_a_reused_element()
    {
        var previous = Reactive.CurrentThreadDispatcher;
        try
        {
            var dispatcher = new TestDispatcher();
            var root = new UIRoot(dispatcher);
            var value = new State<string>("start", dispatcher: null, pinDispatcher: true);
            root.Mount(Text.Bind(() => value.Value));
            var text = root.RootElement.FirstChild!;
            var worker = new Thread(() => value.Value = "queued");
            worker.Start();
            worker.Join();
            Assert.Equal(1, dispatcher.Pending);
            root.Mount(new Text("fixed"));
            Assert.Same(text, root.RootElement.FirstChild);
            Assert.Equal(1, dispatcher.Pump());
            Assert.False(root.NeedsFrame);
            root.RunFrame();
            Assert.Equal("fixed", text.TextContent);
            root.Unmount();
            Assert.False(value.HasSubscribers);
        }
        finally
        {
            Reactive.CurrentThreadDispatcher = previous;
        }
    }
}
