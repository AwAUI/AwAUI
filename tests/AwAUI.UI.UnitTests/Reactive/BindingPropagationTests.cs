namespace AwAUI.UI.UnitTests;

public sealed class BindingPropagationTests
{
    const int Count = 320;

    static UIRoot Mount(State<int> value, List<int>? order = null, TestDispatcher? dispatcher = null)
    {
        var root = new UIRoot(dispatcher);
        var panel = new Div();
        for (int i = 0; i < Count; i++)
        {
            int index = i;
            panel.Children.Add(Text.BindFormatted(() =>
            {
                order?.Add(index);
                return value.Value;
            }));
        }
        root.Mount(panel);
        return root;
    }

    static void Warm(State<int> value, params UIRoot[] roots)
    {
        for (int i = 1; i <= 10; i++)
        {
            value.Value = i;
            foreach (var root in roots) root.RunFrame();
        }
    }

    [Fact]
    public void Stable_fanout_preserves_subscription_order_and_reentrant_writes()
    {
        var value = new State<int>(0);
        var order = new List<int>();
        var root = Mount(value, order);
        order.Clear();
        value.Value = 1;
        root.RunFrame();
        var expected = order.ToArray();
        Assert.Equal(Count, expected.Length);
        Warm(value, root);
        order.Clear();
        int requests = 0;
        root.FrameRequested += sender =>
        {
            if (++requests != 1) return;
            sender.RunFrame();
            Assert.Equal(expected[0], Assert.Single(order));
            order.Clear();
            value.Value = 7;
        };
        value.Value = 6;
        Assert.Equal(2, requests);
        root.RunFrame();
        Assert.Equal(expected, order);
        Assert.Equal(new string('7', Count), root.RootElement.TextContent);
        Assert.False(root.NeedsFrame);
        root.Unmount();
    }

    [Fact]
    public void Removing_current_edge_in_callback_observes_its_updated_next()
    {
        var value = new State<int>(0);
        var older = Mount(value);
        var recent = Mount(value);
        Warm(value, older, recent);
        recent.FrameRequested += sender => sender.Unmount();
        value.Value = 6;
        // Unlink clears the current edge's Next, so the previous linked-list traversal ends here.
        Assert.False(older.NeedsFrame);
        value.Value = 7;
        older.RunFrame();
        Assert.Equal(new string('7', Count), older.RootElement.TextContent);
        older.Unmount();
    }

    [Fact]
    public void Adding_a_computed_subscriber_during_notification_keeps_existing_subscribers_and_check_semantics()
    {
        var value = new State<int>(0);
        var first = Mount(value);
        var second = Mount(value);
        Warm(value, first, second);
        var parity = new Computed<int>(() => value.Value % 2);
        var seen = new List<int>();
        IDisposable? effect = null;
        second.FrameRequested += _ => effect ??= Reactive.Effect(() => seen.Add(parity.Value));
        value.Value = 6;
        first.RunFrame();
        second.RunFrame();
        Assert.Equal(new string('6', Count), first.RootElement.TextContent);
        value.Value = 8;
        value.Value = 9;
        Assert.Equal(new[] { 0, 1 }, seen);
        effect!.Dispose();
        first.Unmount();
        second.Unmount();
    }

    [Fact]
    public void Request_failure_does_not_discard_the_pending_binding_or_poison_next_write()
    {
        var value = new State<int>(0);
        var root = Mount(value);
        Warm(value, root);
        int requests = 0;
        root.FrameRequested += _ =>
        {
            if (++requests == 1) throw new InvalidOperationException("request failed");
        };
        Assert.Throws<InvalidOperationException>(() => value.Value = 6);
        Assert.True(root.NeedsFrame);
        value.Value = 7;
        Assert.Equal(2, requests);
        root.RunFrame();
        Assert.Equal(new string('7', Count), root.RootElement.TextContent);
        Assert.False(root.NeedsFrame);
        root.Unmount();
    }

    [Fact]
    public void Cached_fanout_dispatches_each_root_and_ignores_detached_bindings()
    {
        var previous = Reactive.CurrentThreadDispatcher;
        try
        {
            var value = new State<int>(0, dispatcher: null, pinDispatcher: true);
            var a = new TestDispatcher();
            var b = new TestDispatcher();
            var first = Mount(value, dispatcher: a);
            var second = Mount(value, dispatcher: b);
            Warm(value, first, second);
            var thread = new Thread(() => value.Value = 6);
            thread.Start();
            thread.Join();
            Assert.False(first.NeedsFrame);
            Assert.False(second.NeedsFrame);
            second.Unmount();
            Assert.Equal(Count, b.Pump());
            Assert.False(second.NeedsFrame);
            Assert.Equal(Count, a.Pump());
            first.RunFrame();
            Assert.Equal(new string('6', Count), first.RootElement.TextContent);
            first.Unmount();
        }
        finally
        {
            Reactive.CurrentThreadDispatcher = previous;
        }
    }
}
