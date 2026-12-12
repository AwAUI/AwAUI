using AwAUI.Controls.Primitives;
using AwAUI.UI;

namespace AwAUI.Controls.UnitTests.Primitives;

public partial class VirtualizerRecyclingPoolTests
{
    [Fact]
    public void RecyclingPool_keeps_visible_slots_stable_and_recycles_exited_slots_in_O1_across_10k_rows()
    {
        var v = new Virtualizer(10_000, new VirtualizerOptions
        {
            ItemSize = 40,
            Overscan = 2,
            RecyclingMode = VirtualizerRecyclingMode.ReuseElements,
        });
        v.ViewportSize = 400; // 10 visible + 2..4 overscan = ~14 slots
        var pool = new VirtualizerRecyclingPool();

        v.ScrollOffset = 0;
        var frame0 = pool.Reconcile(v.GetVirtualItems());
        int initialSlotCount = pool.TotalSlotCount;
        Assert.True(initialSlotCount is >= 10 and <= 16, $"Unexpected initial slot count: {initialSlotCount}");
        Assert.Equal(0, pool.RecycleCount);
        Assert.All(frame0, r => Assert.False(r.IsRebound));

        var indexToKeyBefore = frame0.ToDictionary(r => r.Item.Index, r => r.SlotKey);

        // Small scroll by 1 row (40px): overlapping items MUST retain their exact SlotKey (IsRebound == false)!
        v.ScrollOffset = 120;
        var frame1 = pool.Reconcile(v.GetVirtualItems());
        foreach (var r in frame1)
        {
            if (indexToKeyBefore.TryGetValue(r.Item.Index, out var prevKey))
            {
                Assert.Same(prevKey, r.SlotKey);
                Assert.False(r.IsRebound);
            }
        }

        // High-speed fling across 10,000 rows: TotalSlotCount MUST stay tightly bounded (no unbounded growth)!
        for (double offset = 200; offset <= 390_000; offset += 360)
        {
            v.ScrollOffset = offset;
            var items = pool.Reconcile(v.GetVirtualItems());
            Assert.True(items.Count > 0);
        }

        Assert.True(pool.TotalSlotCount <= 18, $"Slot pool grew unexpectedly to {pool.TotalSlotCount}");
        Assert.True(pool.RecycleCount > 500, $"Expected heavy recycling during 10k-row fling, got {pool.RecycleCount}");
    }

    [Fact]
    public void Pin_protects_focused_or_editing_row_from_being_recycled_when_scrolled_offscreen()
    {
        var v = new Virtualizer(1000, new VirtualizerOptions { ItemSize = 40, Overscan = 1 });
        v.ViewportSize = 200;
        var pool = new VirtualizerRecyclingPool();

        v.ScrollOffset = 0;
        var initial = pool.Reconcile(v.GetVirtualItems());
        int focusedIndex = 2;
        Assert.True(pool.TryGetSlotForIndex(focusedIndex, out int pinnedSlot));
        pool.Pin(focusedIndex);
        Assert.True(pool.IsPinned(focusedIndex));

        // Scroll far away so row 2 is completely offscreen
        v.ScrollOffset = 8000;
        var far = pool.Reconcile(v.GetVirtualItems());
        Assert.DoesNotContain(far, r => r.SlotIndex == pinnedSlot);
        Assert.True(pool.TryGetSlotForIndex(focusedIndex, out int stillPinnedSlot));
        Assert.Equal(pinnedSlot, stillPinnedSlot);

        // Scroll back to row 2: gets its EXACT original slot back with IsRebound == false!
        v.ScrollOffset = 0;
        var back = pool.Reconcile(v.GetVirtualItems());
        var row2 = Assert.Single(back, r => r.Item.Index == focusedIndex);
        Assert.Equal(pinnedSlot, row2.SlotIndex);
        Assert.False(row2.IsRebound);

        // Unpin and scroll far away again -> slot is now recycled!
        pool.Unpin(focusedIndex);
        v.ScrollOffset = 8000;
        pool.Reconcile(v.GetVirtualItems());
        Assert.False(pool.TryGetSlotForIndex(focusedIndex, out _));
    }

    [Fact]
    public void OrderBySlot_emits_monotonic_slot_indices_for_zero_child_reorder_reconciliation()
    {
        var v = new Virtualizer(500, new VirtualizerOptions { ItemSize = 50, Overscan = 1 });
        v.ViewportSize = 200;
        var pool = new VirtualizerRecyclingPool();

        v.ScrollOffset = 0;
        pool.Reconcile(v.GetVirtualItems(), orderBySlot: true);
        v.ScrollOffset = 150;
        var ordered = pool.Reconcile(v.GetVirtualItems(), orderBySlot: true);

        for (int i = 1; i < ordered.Count; i++)
            Assert.True(ordered[i - 1].SlotIndex < ordered[i].SlotIndex);
    }

    sealed partial class TrackedRow : Component
    {
        public static int Mounts;
        public static int Unmounts;

        public int RowIndex { get; set; }
        protected override void OnMount() => Mounts++;
        protected override void OnUnmount() => Unmounts++;
        protected override Node Build() => new Div { Children = [new AwAUI.UI.Text($"Row {RowIndex}")] };
    }

    sealed partial class RecycledListHost : Component
    {
        public Virtualizer Virtualizer { get; set; } = null!;
        public VirtualizerRecyclingPool Pool { get; set; } = null!;
        public State<double> ScrollOffset { get; set; } = null!;

        protected override Node Build()
        {
            Virtualizer.ScrollOffset = ScrollOffset.Value;
            var items = Pool.Reconcile(Virtualizer.GetVirtualItems(), orderBySlot: true);
            var children = new NodeList();
            foreach (var r in items)
                children.Add(new TrackedRow { Key = r.SlotKey, RowIndex = r.Item.Index });
            return new Div { Children = children };
        }
    }

    [Fact]
    public void Reconciler_with_SlotKey_performs_zero_mounts_and_zero_unmounts_during_scrolling()
    {
        TrackedRow.Mounts = 0;
        TrackedRow.Unmounts = 0;

        var v = new Virtualizer(1000, new VirtualizerOptions { ItemSize = 40, Overscan = 1 });
        v.ViewportSize = 200;
        var pool = new VirtualizerRecyclingPool();
        var scrollOffset = new State<double>(0);

        var root = new UIRoot();
        root.Mount(new RecycledListHost { Virtualizer = v, Pool = pool, ScrollOffset = scrollOffset });
        root.RunUntilIdle();

        // Warm up to steady-state viewport + overscan count (scroll slightly into middle so both top & bottom overscan exist)
        scrollOffset.Value = 400;
        root.RunUntilIdle();
        int mountsSteady = TrackedRow.Mounts;
        int unmountsSteady = TrackedRow.Unmounts;

        // Fling 20 steps through the middle of the 1000-row list -> ZERO new mounts and ZERO unmounts!
        for (int step = 1; step <= 20; step++)
        {
            scrollOffset.Value = 400 + step * 200;
            root.RunUntilIdle();
        }

        Assert.Equal(mountsSteady, TrackedRow.Mounts);
        Assert.Equal(unmountsSteady, TrackedRow.Unmounts);
    }
}
