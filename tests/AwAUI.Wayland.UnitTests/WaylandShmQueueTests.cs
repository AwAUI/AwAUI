namespace AwAUI.Wayland.UnitTests;

public class WaylandShmQueueTests
{
    [Fact]
    public void Delayed_release_never_overwrites_a_compositor_buffer_and_delivers_the_latest_frame()
    {
        var queue = new WaylandShmQueue();
        int first = queue.WritableSlot();
        Assert.True(queue.Submit(first, default));
        int second = queue.WritableSlot();
        Assert.NotEqual(first, second);
        Assert.True(queue.Submit(second, default));

        for (int i = 0; i < 100; i++)
        {
            int next = queue.WritableSlot();
            Assert.NotEqual(first, next);
            Assert.NotEqual(second, next);
            Assert.False(queue.Submit(next, default));
        }

        Assert.True(queue.HasPending);
        int latest = queue.LastDrawn;
        Assert.Equal(latest, queue.Release(second));
        Assert.False(queue.HasPending);
        Assert.Equal(second, queue.WritableSlot());
        Assert.Equal(-1, queue.Release(first));
        Assert.Equal(-1, queue.Release(latest));
        Assert.Equal(latest, queue.WritableSlot());
    }

    [Fact]
    public void Reusing_slots_only_copies_stale_pixels_and_coalesces_unpresented_damage()
    {
        var queue = new WaylandShmQueue();
        var full = new PixelRect(0, 0, 800, 600);
        var left = new PixelRect(15, 20, 3, 6);
        var right = new PixelRect(28, 25, 8, 2);
        Assert.True(queue.Submit(0, full));
        Assert.Equal(full, queue.TakeDamage());
        Assert.Equal(full, Assert.Single(queue.Stale(1).ToArray()));
        Assert.True(queue.Submit(1, left));
        Assert.Equal(left, queue.TakeDamage());
        Assert.Equal(left, Assert.Single(queue.Stale(0).ToArray()));
        Assert.False(queue.Submit(2, right));
        Assert.False(queue.Submit(2, left));
        Assert.True(queue.Stale(2).IsEmpty);
        Assert.Equal(new[] { left, right }, queue.Stale(0).ToArray());
        Assert.Equal(2, queue.Release(0));
        Assert.Equal(left.Union(right), queue.TakeDamage());
        Assert.Equal(default, queue.TakeDamage());
        queue.DiscardContent();
        Assert.True(queue.Stale(0).IsEmpty);
        Assert.True(queue.Stale(1).IsEmpty);
    }

    [Fact]
    public void Sparse_history_merges_adjacent_rows_and_stays_bounded_while_release_is_delayed()
    {
        var queue = new WaylandShmQueue();
        Assert.True(queue.Submit(0, default));
        Assert.True(queue.Submit(1, new PixelRect(10, 10, 40, 1)));
        Assert.False(queue.Submit(2, new PixelRect(10, 11, 40, 1)));
        Assert.Equal(new PixelRect(10, 10, 40, 2), Assert.Single(queue.Stale(0).ToArray()));
        for (int i = 0; i < 100; i++)
        {
            Assert.False(queue.Submit(2, new PixelRect(100 + i * 16, 500, 1, 1)));
            Assert.InRange(queue.Stale(0).Length, 1, 8);
        }
        var history = queue.Stale(0).ToArray();
        Assert.Contains(history, r => r.Intersect(new PixelRect(10, 10, 40, 2)) == new PixelRect(10, 10, 40, 2));
        for (int i = 0; i < 100; i++)
        {
            var point = new PixelRect(100 + i * 16, 500, 1, 1);
            Assert.Contains(history, r => r.Intersect(point) == point);
        }
        var full = new PixelRect(0, 0, 1920, 1080);
        Assert.False(queue.Submit(2, full));
        Assert.Equal(full, Assert.Single(queue.Stale(0).ToArray()));
        Assert.True(queue.Stale(2).IsEmpty);
    }

    [Fact]
    public void Replacing_the_surface_releases_the_old_queue_and_cancels_pending_content()
    {
        var queue = new WaylandShmQueue();
        Assert.True(queue.Submit(queue.WritableSlot(), default));
        Assert.True(queue.Submit(queue.WritableSlot(), default));
        Assert.False(queue.Submit(queue.WritableSlot(), default));
        queue.Reset();
        Assert.Equal(-1, queue.LastDrawn);
        Assert.Equal(0, queue.WritableSlot());
        Assert.True(queue.Submit(0, default));
        Assert.Equal(-1, queue.Release(0));
    }

    [Fact]
    public void Unmapping_or_resizing_discards_the_pending_frame_but_preserves_ownership()
    {
        var queue = new WaylandShmQueue();
        int first = queue.WritableSlot();
        Assert.True(queue.Submit(first, default));
        int second = queue.WritableSlot();
        Assert.True(queue.Submit(second, default));
        Assert.False(queue.Submit(queue.WritableSlot(), default));
        Assert.True(queue.HasPending);
        queue.DiscardContent();
        Assert.False(queue.HasPending);
        Assert.Equal(-1, queue.LastDrawn);
        Assert.NotEqual(first, queue.WritableSlot());
        Assert.NotEqual(second, queue.WritableSlot());
        Assert.Equal(-1, queue.Release(first));
        Assert.True(queue.Submit(queue.WritableSlot(), default));
    }
}
