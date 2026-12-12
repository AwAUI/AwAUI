using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Graphics.UnitTests;

public class VisualSlotTests
{
    [Fact]
    public void PushVisualSlot_and_PopVisualSlot_encode_payload_and_preserve_state_across_transforms_and_clips()
    {
        var dc = new DrawingContext();
        dc.PushVisualSlot(slotId: 7, generation: 3, localBounds: new Rect(10, 20, 100, 40), canNeedLayer: true);
        dc.Transform(Matrix3x2.CreateTranslation(5, 6));
        dc.ClipRect(new Rect(0, 0, 80, 30));
        dc.FillRect(new Rect(10, 20, 50, 20), Color.Parse("#ff0000"));
        dc.PopVisualSlot();
        var list = dc.Finish();

        var r = list.GetReader();
        Assert.True(r.MoveNext());
        Assert.Equal(DrawOp.PushVisualSlot, r.Op);
        var cmd = r.Read<PushVisualSlotCmd>();
        Assert.Equal(7u, cmd.SlotId);
        Assert.Equal(3u, cmd.Generation);
        Assert.Equal(new Rect(10, 20, 100, 40), cmd.LocalBounds);
        Assert.Equal((byte)1, cmd.Flags);

        Assert.True(r.MoveNext()); Assert.Equal(DrawOp.Transform, r.Op);
        Assert.True(r.MoveNext()); Assert.Equal(DrawOp.ClipRect, r.Op);
        Assert.True(r.MoveNext()); Assert.Equal(DrawOp.FillRect, r.Op);
        Assert.True(r.MoveNext()); Assert.Equal(DrawOp.PopVisualSlot, r.Op);
        Assert.False(r.MoveNext());
    }

    [Fact]
    public void Unbalanced_PushVisualSlot_is_auto_closed_by_Finish_and_mismatched_Restore_throws()
    {
        var dc = new DrawingContext();
        dc.PushVisualSlot(1, 1, new Rect(0, 0, 10, 10));
        Assert.Throws<InvalidOperationException>(() => dc.Restore());
        dc.FillRect(new Rect(0, 0, 10, 10), Color.Black);
        var list = dc.Finish();

        var ops = new List<DrawOp>();
        var r = list.GetReader();
        while (r.MoveNext()) ops.Add(r.Op);
        Assert.Equal(new[] { DrawOp.PushVisualSlot, DrawOp.FillRect, DrawOp.PopVisualSlot }, ops);
    }

    [Fact]
    public void VisualSlotTable_allocates_reuses_and_guards_against_ABA_with_generation()
    {
        var table = new VisualSlotTable();
        uint id1 = table.Allocate(out uint gen1);
        Assert.Equal(1u, id1);
        Assert.True(gen1 >= 1u);

        ref var data = ref table.GetRef(id1);
        data.Transform = Matrix3x2.CreateTranslation(12, 34);
        data.Opacity = 0.75f;
        data.Flags = VisualSlotFlags.HasTransform | VisualSlotFlags.HasOpacity | VisualSlotFlags.AffineOnly;

        Assert.True(table.TryGet(id1, gen1, out var read));
        Assert.Equal(0.75f, read.Opacity);
        Assert.Equal(12f, read.Transform.M31);
        Assert.False(table.TryGet(id1, gen1 + 1, out _));

        // Free and re-allocate: gets same slot ID with incremented Generation so stale DisplayList cmds are safely ignored.
        table.Free(id1);
        Assert.False(table.TryGet(id1, gen1, out _));

        uint id2 = table.Allocate(out uint gen2);
        Assert.Equal(id1, id2);
        Assert.True(gen2 > gen1);
        Assert.False(table.TryGet(id2, gen1, out _));
        Assert.True(table.TryGet(id2, gen2, out var fresh));
        Assert.Equal(1f, fresh.Opacity);
        Assert.Equal(VisualSlotFlags.AffineOnly, fresh.Flags);
    }

    [Fact]
    public void DisplayListSlicing_TruncateBalanced_never_cuts_inside_PushVisualSlot()
    {
        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 10, 10), Color.Parse("#ff0000")); // cmd 1 (balanced)
        dc.PushVisualSlot(1, 1, new Rect(0, 0, 50, 50));      // cmd 2 (depth=1)
        dc.FillRect(new Rect(0, 0, 50, 50), Color.Black);     // cmd 3 (depth=1)
        dc.PopVisualSlot();                                    // cmd 4 (balanced)
        dc.FillRect(new Rect(10, 10, 10, 10), Color.White);   // cmd 5 (balanced)
        var full = dc.Finish();

        // Cutting at 3 commands lands inside PushVisualSlot -> rounds down to 1 balanced command!
        var sliced = DisplayListSlicing.TruncateBalanced(full, maxCommands: 3);
        var ops = new List<DrawOp>();
        var r = sliced.GetReader();
        while (r.MoveNext()) ops.Add(r.Op);
        Assert.Equal(new[] { DrawOp.FillRect }, ops);

        // Cutting at 4 commands includes the full PushVisualSlot..PopVisualSlot block!
        var sliced4 = DisplayListSlicing.TruncateBalanced(full, maxCommands: 4);
        ops.Clear();
        r = sliced4.GetReader();
        while (r.MoveNext()) ops.Add(r.Op);
        Assert.Equal(new[] { DrawOp.FillRect, DrawOp.PushVisualSlot, DrawOp.FillRect, DrawOp.PopVisualSlot }, ops);
    }
}
