using System;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

internal sealed partial class RasterContext
{
    // 只索引根列表中的第一段连续平移填充。编译过的形状不持有画刷或位图资源。
    sealed class FillRun
    {
        internal struct Item
        {
            public uint Slot, Generation;
            public FillRoundRectCmd Fill;
            public bool AntiAlias;
            public Matrix3x2 Matrix;
            public float Top, Bottom;
        }

        const int MinItems = 16, MaxItems = 4096;
        public Item[] Items = Array.Empty<Item>();
        public int Start, Count;
        public int End;
        public Matrix3x2 Root;
        public bool Active;
        uint _revision;
        readonly WeakReference<DisplayList> _list = new(DisplayList.Empty);

        public void Prepare(DisplayList list, VisualSlotTable slots, float scale)
        {
            Active = false;
            if (!_list.TryGetTarget(out var previous) || !ReferenceEquals(previous, list) || _revision != list.CommandRevision)
            {
                Count = 0;
                var reader = list.GetReader();
                while (reader.MoveNext())
                {
                    if (reader.Op != DrawOp.PushVisualSlot) continue;
                    Start = reader.Index;
                    var probe = reader;
                    do
                    {
                        var push = probe.Read<PushVisualSlotCmd>();
                        if (push.Flags != 0 || !probe.MoveNext() || probe.Op != DrawOp.FillRoundRect) break;
                        var fill = probe.Read<FillRoundRectCmd>();
                        bool aa = (probe.Flags & DrawFlags.AntiAlias) != 0;
                        if (fill.Paint.BrushRef >= 0 || !probe.MoveNext() || probe.Op != DrawOp.PopVisualSlot) break;
                        if (Count == Items.Length) Array.Resize(ref Items, Math.Max(MinItems, Count * 2));
                        Items[Count++] = new Item { Slot = push.SlotId, Generation = push.Generation, Fill = fill, AntiAlias = aa };
                        End = probe.Index;
                        reader = probe;
                    } while (Count < MaxItems && probe.MoveNext() && probe.Op == DrawOp.PushVisualSlot);
                    if (Count >= MinItems) break;
                    Count = 0;
                }
                _list.SetTarget(list);
                _revision = list.CommandRevision;
            }
            if (Count == 0) return;
            Root = Matrix3x2.CreateScale(scale);
            for (int i = 0; i < Count; i++)
            {
                ref var item = ref Items[i];
                if (!slots.TryGet(item.Slot, item.Generation, out var slot)
                    || slot.Flags != (VisualSlotFlags.AffineOnly | VisualSlotFlags.HasTransform) || slot.Opacity != 1f)
                    return;
                var m = slot.Transform;
                if (m.M11 != 1 || m.M22 != 1 || m.M12 != 0 || m.M21 != 0) return;
                item.Matrix = m * Root;
                var bounds = item.Fill.Shape.Rect.TransformBounds(item.Matrix);
                if (!bounds.IsFinite) return;
                item.Top = bounds.Top - 1;
                item.Bottom = bounds.Bottom + 1;
            }
            Active = true;
        }
    }

    FillRun? _fillRun;

    void PrepareFillRun(DisplayList list, float scale)
    {
        if (list.CommandCount >= 48 && _visualSlots is { } slots && slots.Count >= 16 && !list.HasBackdrop)
            (_fillRun ??= new FillRun()).Prepare(list, slots, scale);
        else if (_fillRun is not null) _fillRun.Active = false;
    }

    bool TryReplayFillRun(FillRun run, ref DisplayListReader reader)
    {
        var saved = _state;
        int remaining = run.Count * 3 - 1;
        if (saved.Ctm != run.Root || saved.IsLayer || _commandBudget < remaining) return false;
        var clip = saved.Clip;
        var bounds = clip.Bounds;
        _insideSlotFill = true;
        try
        {
            for (int i = 0; i < run.Count; ++i)
            {
                ref readonly var item = ref run.Items[i];
                if (item.Bottom <= bounds.Y || item.Top >= bounds.Bottom) continue;
                _state = new State(item.Matrix, clip, false, saved.Opacity);
                if (!clip.IsEmpty && IntersectsClip(item.Fill.Shape.Rect))
                    FillRoundRect(item.Fill.Shape, item.Fill.Paint, null, item.AntiAlias);
                if (FrameWork > _workBudget)
                {
                    if (!_budgetReported) _degraded?.Invoke($"Frame exceeded the work limit of {_workBudget} pixel operations; the rest of the frame was skipped.");
                    _budgetReported = true;
                    _frameCommands += i * 3 + 2;
                    _commandBudget = 0;
                    while (reader.Index < run.End && reader.MoveNext()) { }
                    return true;
                }
            }
        }
        finally { _insideSlotFill = false; _state = saved; }
        while (reader.Index < run.End && reader.MoveNext()) { }
        _frameCommands += remaining;
        _commandBudget -= remaining;
        return true;
    }
}
