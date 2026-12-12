using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using AwAUI.Graphics;

namespace AwAUI.UI;

public sealed partial class RenderPipeline
{
    readonly VisualSlotTable _visualSlots = new();
    int _activeVisualSlotCount;
    long _visualPaintSerial;

    /// <summary>本管线的间接合成槽表（design/39 D82）：宿主在调用 <see cref="RenderTarget.Render"/> 时通过 <see cref="RenderOptions.VisualSlots"/> 传入。</summary>
    public VisualSlotTable VisualSlots => _visualSlots;

    /// <summary>最近一帧是否命中了纯合成旁路快路径（零 StylePass、零 LayoutPass、零 PaintPass 重录与零命中表重建）。</summary>
    public bool LastFramePureComposite { get; private set; }

    /// <summary>累计命中的纯合成快路径帧数（诊断与自动化测试断言）。</summary>
    public long PureCompositeFrameCount { get; private set; }

    internal string? LastPureCompositeRejectReason { get; private set; }

    /// <summary>元素首次启用合成槽覆写时通知管线刷新层叠结构（将其纳入独立层叠上下文以录制 PushVisualSlot）。</summary>
    internal void OnVisualSlotActivated() => LayeringChanged();

    /// <summary>在标准绘制期确保元素拥有合成槽并同步最新 <see cref="VisualSlotData"/> 与局部矩阵缓存。</summary>
    void SyncVisualSlotForPaint(RenderBox box, out uint slotId, out uint generation)
    {
        slotId = box.VisualSlotId;
        if (slotId == 0)
        {
            slotId = _visualSlots.Allocate(out generation);
            box.VisualSlotId = slotId;
            box.VisualSlotGeneration = generation;
            _activeVisualSlotCount++;
        }
        else
        {
            generation = box.VisualSlotGeneration;
        }
        WriteVisualSlot(box, slotId);
        _effectsSeen = true;
    }

    void WriteVisualSlot(RenderBox box, uint slotId)
    {
        var props = box.Element.VisualOverride;
        ref var slot = ref _visualSlots.GetRef(slotId);
        props.WriteToSlot(ref slot, box.Border);
        box.VisualOpacity = slot.Opacity;
        if ((slot.Flags & VisualSlotFlags.HasTransform) != 0)
        {
            box.VisualMatrix = slot.Transform;
            box.HasVisualMatrix = true;
            box.VisualInverseMatrix = Matrix3x2.Invert(slot.Transform, out var inv) ? inv : Matrix3x2.Identity;
        }
        else
        {
            box.VisualMatrix = Matrix3x2.Identity;
            box.VisualInverseMatrix = Matrix3x2.Identity;
            box.HasVisualMatrix = false;
        }
    }

    void SyncVisualMatrixOnly(RenderBox box)
    {
        _effectsSeen = true;
        if (box.VisualSlotId != 0)
        {
            WriteVisualSlot(box, box.VisualSlotId);
            return;
        }
        var props = box.Element.VisualOverride;
        box.VisualOpacity = float.IsNaN(props.Opacity) ? 1f : Math.Clamp(props.Opacity, 0f, 1f);
        if (props.HasTransform)
        {
            var mat = props.ComputeMatrix(box.Border);
            box.VisualMatrix = mat;
            box.HasVisualMatrix = true;
            box.VisualInverseMatrix = Matrix3x2.Invert(mat, out var inv) ? inv : Matrix3x2.Identity;
        }
        else
        {
            box.VisualMatrix = Matrix3x2.Identity;
            box.VisualInverseMatrix = Matrix3x2.Identity;
            box.HasVisualMatrix = false;
        }
    }

    void ReleaseVisualSlot(Element e)
    {
        if (e.Render is not { HasVisualSlot: true } box) return;
        uint id = box.VisualSlotId;
        if (id != 0)
        {
            _visualSlots.Free(id);
            box.VisualSlotId = 0;
            box.VisualSlotGeneration = 0;
            box.HasVisualMatrix = false;
            box.VisualMatrix = Matrix3x2.Identity;
            box.VisualInverseMatrix = Matrix3x2.Identity;
            box.VisualOpacity = 1f;
            box.VisualRecordedPaintSerial = 0;
            box.CompositeQueued = false;
            if (_activeVisualSlotCount > 0) _activeVisualSlotCount--;
        }
    }

    /// <summary>
    /// 纯合成旁路快路径（design/39 D83）：当一帧有且仅有合成槽变化（无结构/样式/布局/自绘/滚动/视口变化）时，
    /// 跳过 StylePass、LayoutPass、PaintPass 重录与整页命中表重建，以 O(K) 原地更新 <see cref="VisualSlots"/>、
    /// <c>HitSpace.Inverse</c>、墨迹与损伤区域，直接复用上一帧 <see cref="Frame"/>。
    /// 若检测到曾被视口剔除的元素移入视口，立即回退到标准绘制路径保证不错画。
    /// </summary>
    bool TryRunPureCompositePass(UIRoot root, List<Element> dirtyComposite, long frameStartTicks)
    {
        LastPureCompositeRejectReason = null;
        if (dirtyComposite.Count == 0) { LastPureCompositeRejectReason = "empty-dirty"; return false; }
        if (_frame.IsEmpty || _visualPaintSerial == 0) { LastPureCompositeRejectReason = "empty-frame"; return false; }

        var rootEl = root.RootElement;
        var nonCompositeDirty = (rootEl.DirtyFlags | rootEl.DescendantDirtyFlags) & ~ElementDirtyFlags.Composite;
        if (nonCompositeDirty != ElementDirtyFlags.None) { LastPureCompositeRejectReason = $"dirty={nonCompositeDirty}"; return false; }
        if (_fullRestyle || _viewportChanged || _forceRepaint || _scrollRepaint || _scrollInkFull
            || _scrollbarVisualChanged || _viewportRestyle || _fontMetricsRestyle
            || _engine.InputGeneration != _resolvedInputGeneration
            || root.HasPendingAfterLayout
            || _cssAnimations.Count > 0)
        {
            LastPureCompositeRejectReason = $"flags: full={_fullRestyle},vp={_viewportChanged},force={_forceRepaint},scroll={_scrollRepaint},anim={_cssAnimations.Count},afterLayout={root.HasPendingAfterLayout}";
            return false;
        }

        // 预检：所有待更新的存活元素必须已拥有合法 VisualSlotId 与 2D HitSpace，且无 3D 透视/背景滤镜复杂度
        int validCount = 0;
        for (int i = 0; i < dirtyComposite.Count; i++)
        {
            var e = dirtyComposite[i];
            if (!e.IsAttached || !ReferenceEquals(e.Root, root)) continue;
            if (e.Render is not { HasBox: true, HasVisualSlot: true, Style: not null } box)
            {
                LastPureCompositeRejectReason = $"no-slot(hasBox={e.Render?.HasBox},slot={e.Render?.VisualSlotId})";
                return false;
            }
            if (box.HasPerspectiveTransform || box.BackdropFilter is not null)
            {
                LastPureCompositeRejectReason = "3d-or-backdrop";
                return false;
            }
            if (box.VisualRecordedPaintSerial == _visualPaintSerial && box.Cached2DHitSpace is null)
            {
                LastPureCompositeRejectReason = "no-hitspace";
                return false;
            }
            validCount++;
        }

        if (validCount == 0)
        {
            for (int i = 0; i < dirtyComposite.Count; i++)
            {
                var e = dirtyComposite[i];
                e.ClearDirty(ElementDirtyFlags.Composite);
                if (e.Render is { } b) b.CompositeQueued = false;
            }
            LastFramePureComposite = true;
            return true;
        }

        bool trackDamage = _incremental && !SuppressDamageTracking && !_damageAll;
        if (trackDamage)
        {
            _damage = Rect.Empty;
            _damageRects.Clear();
        }

        var cull = new Rect(0, 0, Math.Max(1, _viewport.Width), Math.Max(1, _viewport.Height));
        _compositeParents.Clear();
        Element? singleParent = null;
        bool multiParent = false;

        for (int i = 0; i < dirtyComposite.Count; i++)
        {
            var e = dirtyComposite[i];
            if (!e.IsAttached || !ReferenceEquals(e.Root, root)) continue;
            var box = e.Render!;

            // 1. 收集变化前的根空间墨迹作为旧损伤
            if (trackDamage && box.VisualRecordedPaintSerial == _visualPaintSerial)
                AddDamage(InkInRoot(box));

            // 2. 更新 VisualSlotTable 与 RenderBox 矩阵缓存
            WriteVisualSlot(box, box.VisualSlotId);

            // 3. 原地更新 2D HitSpace 逆矩阵（零分配、不重建 _hits）
            if (box.Cached2DHitSpace is { } hitSpace)
            {
                Matrix3x2 combinedInv;
                bool hasInv;
                if (box.HasTransform && box.HasVisualMatrix)
                {
                    combinedInv = box.VisualInverseMatrix * box.InverseTransform;
                    hasInv = IsFinite(combinedInv);
                }
                else if (box.HasVisualMatrix)
                {
                    combinedInv = box.VisualInverseMatrix;
                    hasInv = IsFinite(combinedInv);
                }
                else if (box.HasTransform)
                {
                    combinedInv = box.InverseTransform;
                    hasInv = true;
                }
                else
                {
                    combinedInv = Matrix3x2.Identity;
                    hasInv = true;
                }
                hitSpace.UpdateInverse2D(in combinedInv, hasInv);
            }

            // 4. 更新元素墨迹（含新 VisualMatrix）并记录需向上合并墨迹的父节点
            FinishInk(box, box.ContentInk);
            if (e.Parent is { } p)
            {
                if (!multiParent)
                {
                    if (singleParent is null) singleParent = p;
                    else if (!ReferenceEquals(singleParent, p))
                    {
                        multiParent = true;
                        _compositeParents.Add(singleParent);
                        _compositeParents.Add(p);
                    }
                }
                else _compositeParents.Add(p);
            }

            bool needCullCheck = box.VisualRecordedPaintSerial != _visualPaintSerial;
            if (trackDamage || needCullCheck)
            {
                var newRootInk = InkInRoot(box);
                // 5. 剔除安全守卫：上一轮绘制时在视口外被剔除、但本帧平移进了视口 -> 回退标准 PaintPass 纳入 DisplayList
                if (needCullCheck && newRootInk.Intersects(cull))
                {
                    if (!multiParent)
                    {
                        if (singleParent is not null) RecomputeInkUpward(singleParent);
                    }
                    else
                    {
                        foreach (var cp in _compositeParents) RecomputeInkUpward(cp);
                        _compositeParents.Clear();
                    }
                    LastPureCompositeRejectReason = "cull-entered";
                    e.MarkDirty(ElementDirtyFlags.Paint);
                    return false;
                }

                // 6. 收集变化后的根空间墨迹作为新损伤
                if (trackDamage)
                    AddDamage(newRootInk);
            }
        }

        if (!multiParent)
        {
            if (singleParent is not null) RecomputeInkUpward(singleParent);
        }
        else
        {
            foreach (var cp in _compositeParents) RecomputeInkUpward(cp);
            _compositeParents.Clear();
        }

        for (int i = 0; i < dirtyComposite.Count; i++)
        {
            var e = dirtyComposite[i];
            e.ClearDirty(ElementDirtyFlags.Composite);
            if (e.Render is { } b) b.CompositeQueued = false;
        }

        _visualSlots.TouchVersion();
        _frameVersion++;

        if (_damageAll || !trackDamage)
        {
            _lastDamage = null;
            _lastDamageRects = null;
        }
        else
        {
            _cull = cull;
            var d = _damage.Intersect(cull);
            _lastDamage = d.Width > 0 && d.Height > 0 ? d : Rect.Empty;
            _lastDamageRects = DecomposeDamage(d);
        }
        _damageAll = false;
        _damage = Rect.Empty;
        _damageRects.Clear();
        _damageRectsCollapsed = false;

        LastFramePureComposite = true;
        PureCompositeFrameCount++;
        double ms = FrameClock.ElapsedMs(frameStartTicks);
        LastTimings = new FrameTimings(0, 0, ms, 0, 0, layoutRan: false, repainted: false, _frame.CommandCount, 0, 0);
        return true;
    }

    /// <summary>纯合成旁路回退到标准绘制帧时，清理合成队列标志并将存活元素标脏 Paint，确保绝不丢帧跳过 PaintPass。</summary>
    static void FallbackDirtyCompositeToPaint(List<Element> dirtyComposite)
    {
        for (int i = 0; i < dirtyComposite.Count; i++)
        {
            var e = dirtyComposite[i];
            e.ClearDirty(ElementDirtyFlags.Composite);
            if (e.Render is { } b) b.CompositeQueued = false;
            if (e.IsAttached) e.MarkDirty(ElementDirtyFlags.Paint);
        }
    }

    /// <summary>标准绘制帧结束时清理残留的合成脏标志。</summary>
    static void ClearCompositeQueueFlags(List<Element> dirtyComposite)
    {
        for (int i = 0; i < dirtyComposite.Count; i++)
        {
            var e = dirtyComposite[i];
            e.ClearDirty(ElementDirtyFlags.Composite);
            if (e.Render is { } b) b.CompositeQueued = false;
        }
    }
}
