using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using AwAUI.Css.Values;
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
        // 只有半透明的槽才开离屏图层；祖先的槽由 RecomputeInkUpward 经 FinishInk 走到这里，纯合成帧里也保持最新
        slot.LayerBounds = (slot.Flags & VisualSlotFlags.HasOpacity) != 0 ? VisualSlotLayerBounds(box) : default;
        box.VisualOpacity = slot.Opacity;
        if ((slot.Flags & VisualSlotFlags.HasTransform) != 0)
        {
            var m = slot.Transform;
            box.VisualMatrix = m;
            box.HasVisualMatrix = true;
            if (m.M12 == 0f && m.M21 == 0f)
            {
                if (m.M11 != 0f && m.M22 != 0f)
                {
                    float invX = 1f / m.M11;
                    float invY = 1f / m.M22;
                    box.VisualInverseMatrix = new Matrix3x2(invX, 0f, 0f, invY, -m.M31 * invX, -m.M32 * invY);
                }
                else
                {
                    box.VisualInverseMatrix = Matrix3x2.Identity;
                }
            }
            else
            {
                box.VisualInverseMatrix = Matrix3x2.Invert(m, out var inv) ? inv : Matrix3x2.Identity;
            }
        }
        else
        {
            box.VisualMatrix = Matrix3x2.Identity;
            box.VisualInverseMatrix = Matrix3x2.Identity;
            box.HasVisualMatrix = false;
        }
    }

    /// <summary>元素在合成槽变换之内的全部墨迹（内容墨迹经滤镜与 CSS 变换）。要求效果与内容墨迹已是最新。</summary>
    Rect VisualSlotLayerBounds(RenderBox box)
    {
        if (box.EffectsInvisible) return default;
        var ink = EffectsInk(box, box.ContentInk);
        return ink.IsFinite ? ink : Rect.FromLTRB(-1e7f, -1e7f, 1e7f, 1e7f);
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

    int _slotDepth;
    bool _recordingSnapshot;

    /// <summary>录制时有内容落在剔除范围之外的槽（<see cref="RenderBox.SlotCull"/>）。通常为空。</summary>
    readonly List<RenderBox> _culledSlots = new();
    readonly List<RenderBox> _cullPath = new();

    /// <summary>
    /// 进入槽之后（<see cref="_cull"/> 已换算到元素自己的空间）记下剔除范围：范围之外的后代没有录制，
    /// 之后的纯合成帧若让它们露出来就必须重录（<see cref="RevealsCulledContent"/>）。
    /// </summary>
    void RecordSlotCull(RenderBox box)
    {
        // 子树快照不剔除，也不影响屏幕上那一帧的录制
        if (_recordingSnapshot) return;
        var cull = _cull.Offset(-box.Border.X, -box.Border.Y);
        // 复用缓存的单元时只遍历、不录制：命中表按现在的范围登记，命令仍是原来的范围，两者都要满足
        if (_dc is null && box.SlotCull is { } recorded) cull = cull.Intersect(recorded);
        bool complete = ContainsRect(cull, box.ContentInkLocal);
        bool listed = box.SlotCull is not null;
        box.SlotCull = complete ? null : cull;
        if (!complete && !listed) _culledSlots.Add(box);
        else if (complete && listed) _culledSlots.Remove(box);
    }

    /// <summary>本帧移动槽之后，是否有录制时被剔除的内容进入了视口。</summary>
    bool RevealsCulledContent(Rect viewport)
    {
        for (int i = _culledSlots.Count - 1; i >= 0; i--)
        {
            var box = _culledSlots[i];
            if (box.SlotCull is not { } recorded || !box.Element.IsAttached || !ReferenceEquals(box.Element.Render, box))
            {
                _culledSlots.RemoveAt(i);
                continue;
            }
            var visible = box.ContentInk.Intersect(VisibleIn(box, viewport));
            if (visible.Width > 0 && visible.Height > 0 && !ContainsRect(recorded, visible.Offset(-box.Border.X, -box.Border.Y))) return true;
        }
        return false;
    }

    /// <summary>视口换算到元素自己的（未变换的）空间，与 <see cref="EnterEffects(RenderBox, ref EffectsScope)"/> 对剔除矩形的换算一致。</summary>
    Rect VisibleIn(RenderBox box, Rect viewport)
    {
        _cullPath.Clear();
        for (var x = box.Element; x is not null; x = x.Parent)
            if (x.Render is { } b && (b.HasEffects || b.HasVisualMatrix)) _cullPath.Add(b);
        var r = viewport;
        for (int i = _cullPath.Count - 1; i >= 0; i--)
        {
            var b = _cullPath[i];
            if (b.HasPerspectiveTransform || UsedPreserve3D(b) || IsParentPreserve3D(b)) return s_noClip;
            if (b.HasVisualMatrix) r = r.TransformBounds(b.VisualInverseMatrix);
            if (b.HasTransform) r = r.TransformBounds(b.InverseTransform);
            if (!r.IsFinite) return s_noClip;
        }
        return r;
    }

    void ReleaseVisualSlot(Element e)
    {
        if (e.Render is not { } box) return;
        if (box.SlotCull is not null)
        {
            box.SlotCull = null;
            _culledSlots.Remove(box);
        }
        ReleaseTranslationSlot(box);
        if (box.Paragraph is { LiveTextSlotId: > 0 } livePara)
        {
            _visualSlots.FreeTextSlot(livePara.LiveTextSlotId);
            livePara.LiveTextSlotId = 0;
            livePara.LiveTextSlotGeneration = 0;
            box.LiveTextQueued = false;
        }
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

    void ReleaseTranslationSlot(RenderBox box)
    {
        if (box.TranslationSlot == 0) return;
        _visualSlots.Free(box.TranslationSlot);
        box.TranslationSlot = 0;
        box.TranslationSerial = 0;
        _activeVisualSlotCount--;
    }

    // 只允许宿主逐帧使用槽表的平面叶子。快照、场景树及普通离线 DisplayList 仍录制绝对矩阵。
    static bool IsTranslationLeaf(RenderBox b) =>
        b.Kind == BoxKind.Container && b.AnimatedLeaf is null && b.HasBox && b.Element.ChildCount == 0 && !b.Element.HasVisualSlotOrOverride
        && b.Before is null && b.After is null && b.Marker is null && !b.HasParentPerspective && !IsParentPreserve3D(b)
        && b.TranslationBasis is { IsAnimatedSample: true, Opacity: 1f, Visibility: CssVisibility.Visible, Display: not CssDisplay.Contents } s
        && s.Transform.Functions is { Count: 1 } functions
        && functions[0].Kind is CssTransformFunctionKind.Translate or CssTransformFunctionKind.TranslateX or CssTransformFunctionKind.TranslateY
        && s.Translate.IsNone && s.Rotate.IsNone && s.Scale.IsNone && s.Perspective < 0
        && s.TransformStyle != CssTransformStyle.Preserve3d && s.Filter.IsNone && s.BackdropFilter.IsNone
        && s.ClipPath.Kind == CssClipPathKind.None && s.MaskImage.IsNone && s.MixBlendMode == CssBlendMode.Normal;

    bool CanRecordTranslation(RenderBox b)
    {
        if (!_incremental || !ReuseRootDisplayListBuffer || _buildLayerTree || _dc is null || _suppress != 0
            || b.EffectsInvisible || b.HasPerspectiveTransform || !IsTranslationLeaf(b)) return false;
        // 祖先图层的范围可能由子元素的墨迹决定，不能保留旧的离屏层边界。
        for (var p = b.Element.Parent; p is not null; p = p.Parent)
        {
            if (p.Render is not { Style: { } s } parent || parent.HasPerspectiveTransform || parent.HasParentPerspective
                || s.Opacity != 1f || !s.Filter.IsNone || !s.BackdropFilter.IsNone || !s.MaskImage.IsNone
                || s.MixBlendMode != CssBlendMode.Normal || s.TransformStyle == CssTransformStyle.Preserve3d) return false;
        }
        return true;
    }

    void RecordTranslation(RenderBox box)
    {
        uint id = box.TranslationSlot;
        if (id == 0)
        {
            box.TranslationSlot = id = _visualSlots.Allocate(out _);
            _activeVisualSlotCount++;
        }
        ref var slot = ref _visualSlots.GetRef(id);
        slot.Transform = box.Transform;
        slot.Flags = VisualSlotFlags.AffineOnly | VisualSlotFlags.HasTransform;
        _dc!.PushVisualSlot(id, slot.Generation, box.Border, canNeedLayer: false);
        box.TranslationSerial = _visualPaintSerial;
    }

    bool TryReuseTranslationFrame()
    {
        if (_compositeChanged.Count == 0 || !_incremental || !ReuseRootDisplayListBuffer || _buildLayerTree
            || _frame.IsEmpty || _visualPaintSerial == 0 || _escapeDirty || _has3DHits || _backdrops.Count != 0
            || _scrollInkMixed || _scrollbarVisualChanged || LastFrameScrolled || _shiftCandidate is not null) return false;

        return RefreshRecordedTranslations();
    }

    bool RefreshRecordedTranslations()
    {
        // 先检查整批，再更新。未录制的元素可能从裁剪区外移入，必须重建绘制列表和命中表。
        foreach (var b in _compositeChanged)
        {
            if (b.TranslationSerial != _visualPaintSerial || b.Cached2DHitSpace is null || !IsTranslationLeaf(b)
                || !b.Element.IsAttached || !ReferenceEquals(b.Element.Root, _root)) return false;
            if (!b.TryRefreshTranslation(_scale)) EnsureEffects(b);
            if (b.EffectsInvisible || b.HasPerspectiveTransform) return false;
        }
        foreach (var b in _compositeChanged)
        {
            _visualSlots.GetRef(b.TranslationSlot).Transform = b.Transform;
            var inverse = b.InverseTransform;
            b.Cached2DHitSpace!.UpdateInverse2D(in inverse, true);
        }
        _visualSlots.TouchVersion();
        ApplyCompositeChanges(preparedTranslations: true);
        _recordedElements.Clear();
        _recordedUnits = _reusedUnits = 0;
        // CSS 仍经过样式采样，不计入 BindVisual 的零样式纯合成统计。
        return true;
    }

    /// <summary>
    /// 纯合成 + 动态文本联合旁路快路径（design/39 D83）：当一帧有且仅有合成槽（<see cref="VisualProps"/>）
    /// 和/或单行定宽动态文本槽（<see cref="LiveTextSlotData"/>）发生变化时，跳过 StylePass、LayoutPass、
    /// PaintPass 重录与整页命中表重建，以 O(K) 原地更新槽表与损伤区域，直接复用上一帧 <see cref="Frame"/>。
    /// 若任一动态文本换行/溢出/改变布局尺寸，或曾被视口剔除的合成槽元素移入视口，立即回退标准管线保证像素一致。
    /// </summary>
    bool TryRunPureCompositePass(UIRoot root, List<Element>? dirtyComposite, List<Element>? dirtyLiveText, long frameStartTicks)
    {
        LastPureCompositeRejectReason = null;
        bool hasComposite = dirtyComposite is { Count: > 0 };
        bool hasLiveText = dirtyLiveText is { Count: > 0 };
        if (!hasComposite && !hasLiveText) { LastPureCompositeRejectReason = "empty-dirty"; return false; }
        if (_frame.IsEmpty || _visualPaintSerial == 0) { LastPureCompositeRejectReason = "empty-frame"; return false; }
        // 滚动偏移已在 BeginFrame 中推进，但要到 LayoutPass 才更新几何和 _scrollRepaint。
        // 此时复用旧帧会让持续播放的合成动画一直挡住滚动和 ScrollIntoView。
        if (_scrollManager is { HasGeometryWork: true }) { LastPureCompositeRejectReason = "scroll-geometry"; return false; }

        var rootEl = root.RootElement;
        var nonCompositeDirty = (rootEl.DirtyFlags | rootEl.DescendantDirtyFlags) & ~(ElementDirtyFlags.Composite | ElementDirtyFlags.LiveText);
        if (nonCompositeDirty != ElementDirtyFlags.None) { LastPureCompositeRejectReason = $"dirty={nonCompositeDirty}"; return false; }
        if (_fullRestyle || _viewportChanged || _forceRepaint || _scrollRepaint || _scrollInkMixed
            || _scrollbarVisualChanged || _viewportRestyle || _fontMetricsRestyle
            || _engine.InputGeneration != _resolvedInputGeneration
            || root.HasPendingAfterLayout
            // 只有本帧到期的 CSS 动画 / 过渡需要标准帧来采样。已结束（保持填充）或仍在延迟阶段的记录
            // 本帧不产生样式变化；延迟结束时由唤醒定时器请求的那一帧会在这里被拒绝并正常采样。
            || _animationsDue)
        {
            LastPureCompositeRejectReason = $"flags: full={_fullRestyle},vp={_viewportChanged},force={_forceRepaint},scroll={_scrollRepaint},animDue={_animationsDue},anim={_cssAnimations.Count},afterLayout={root.HasPendingAfterLayout}";
            return false;
        }

        // 预检 1：所有待更新的存活合成槽元素必须已拥有合法 VisualSlotId 与 2D HitSpace，且无 3D 透视/背景滤镜复杂度
        int validCount = 0;
        if (hasComposite)
        {
            for (int i = 0; i < dirtyComposite!.Count; i++)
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
        }

        // 预检 2：所有待更新的存活动态文本必须已拥有合法 LiveTextSlotId，无标记/选区/生成内容干扰
        int validLiveTextCount = 0;
        if (hasLiveText)
        {
            if (_markers.Count != 0 || _generated.Count != 0 || (_root?.Selection is { HasSelection: true }))
            {
                LastPureCompositeRejectReason = "live-text-env";
                return false;
            }
            for (int i = 0; i < dirtyLiveText!.Count; i++)
            {
                var e = dirtyLiveText[i];
                if (!e.IsAttached || !ReferenceEquals(e.Root, root)) continue;
                if (e is not TextElement te || te.Children.Count != 0 || te.ContentSpan.IsEmpty)
                {
                    LastPureCompositeRejectReason = "live-text-invalid";
                    return false;
                }
                if (te.Render is not { HasBox: true, Paragraph: { LiveTextSlotId: > 0, HasRareState: false, FixedInlineSize: false, IsEmpty: false } para, Style: { } style } box
                    || !ReferenceEquals(para.LastBuiltStyle, style)
                    || box.HasPerspectiveTransform
                    || box.BackdropFilter is not null)
                {
                    LastPureCompositeRejectReason = "live-text-no-slot";
                    return false;
                }
                validLiveTextCount++;
            }
        }

        if (validCount == 0 && validLiveTextCount == 0)
        {
            if (hasComposite)
            {
                for (int i = 0; i < dirtyComposite!.Count; i++)
                {
                    var e = dirtyComposite[i];
                    e.ClearDirty(ElementDirtyFlags.Composite);
                    if (e.Render is { } b) b.CompositeQueued = false;
                }
            }
            if (hasLiveText)
            {
                for (int i = 0; i < dirtyLiveText!.Count; i++)
                {
                    var e = dirtyLiveText[i];
                    e.ClearDirty(ElementDirtyFlags.LiveText);
                    if (e.Render is { } b) b.LiveTextQueued = false;
                }
            }
            LastFramePureComposite = true;
            return true;
        }

        bool trackDamage = _incremental && !SuppressDamageTracking && !_damageAll;
        bool decomposeDamage = trackDamage && (validCount + validLiveTextCount) <= MaxDamageRects * 2;
        if (trackDamage)
        {
            _damage = Rect.Empty;
            _damageRects.Clear();
        }

        // 先执行动态文本槽原位更新：若任一文本换行或需要重新排版，立即回退到标准 Layout + Paint 管线。
        if (validLiveTextCount > 0)
        {
            for (int i = 0; i < dirtyLiveText!.Count; i++)
            {
                if (dirtyLiveText[i] is not TextElement te || !te.IsAttached || !ReferenceEquals(te.Root, root)) continue;
                var box = te.Render!;
                var para = box.Paragraph!;
                var style = box.Style!;
                bool sizeContained = (style.Contain & (CssContain.Layout | CssContain.Size)) == (CssContain.Layout | CssContain.Size);
                var slot = _visualSlots.GetTextSlot(para.LiveTextSlotId);
                if (!para.Layout.TryUpdateLiveTextSlotFast(
                        te.ContentSpan,
                        box.ContentWidth,
                        box.ContentWidth + TextParagraph.WidthSlack,
                        para.LiveTextOrigin,
                        slot,
                        out bool widthChanged))
                {
                    LastPureCompositeRejectReason = "live-text-fast-miss";
                    return false;
                }
                if (widthChanged && !sizeContained)
                {
                    LastPureCompositeRejectReason = "live-text-width-changed";
                    return false;
                }
                if (trackDamage)
                {
                    var r = InkInRoot(box);
                    if (decomposeDamage) AddDamage(r);
                    else if (r.Width > 0 && r.Height > 0) _damage = Union(_damage, r);
                }
            }
        }

        var cull = new Rect(0, 0, Math.Max(1, _viewport.Width), Math.Max(1, _viewport.Height));
        _compositeParents.Clear();
        Element? singleParent = null;
        bool multiParent = false;

        if (validCount > 0)
        for (int i = 0; i < dirtyComposite!.Count; i++)
        {
            var e = dirtyComposite[i];
            if (!e.IsAttached || !ReferenceEquals(e.Root, root)) continue;
            var box = e.Render!;
            var oldInk = box.Ink;
            bool needCullCheck = box.VisualRecordedPaintSerial != _visualPaintSerial;

            // 1. 更新 VisualSlotTable 与 RenderBox 矩阵缓存
            WriteVisualSlot(box, box.VisualSlotId);

            // 2. 原地更新 2D HitSpace 逆矩阵（零分配、不重建 _hits）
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

            // 3. 更新元素墨迹（已同步 VisualMatrix，跳过重复 EnsureEffects 与 WriteVisualSlot）
            FinishInk(box, box.ContentInk, visualSynced: true);
            var newInk = box.Ink;

            // 若新旧墨迹完全落在非单调父容器边框盒内，父及祖先墨迹数学上严格不变，跳过 RecomputeInkUpward。
            var parent = e.Parent;
            bool parentInvariant = parent?.Render is { HasBox: true, Kind: BoxKind.Container, Style: { Display: not CssDisplay.Contents } } pbox
                && pbox.MonotonicChildAxis == RenderBox.MonotonicNone
                && _inlineFilterAtomics.Count == 0
                && ContainsRect(pbox.Border, oldInk)
                && ContainsRect(pbox.Border, newInk);

            if (!parentInvariant && parent is not null)
            {
                if (!multiParent)
                {
                    if (singleParent is null) singleParent = parent;
                    else if (!ReferenceEquals(singleParent, parent))
                    {
                        multiParent = true;
                        _compositeParents.Add(singleParent);
                        _compositeParents.Add(parent);
                    }
                }
                else _compositeParents.Add(parent);
            }

            // 4. 收集损伤与视口剔除守卫
            if (trackDamage && !decomposeDamage && !needCullCheck && parentInvariant)
            {
                var pr = InkInRoot(parent!.Render!);
                if (pr.Width > 0 && pr.Height > 0) _damage = Union(_damage, pr);
            }
            else if (trackDamage || needCullCheck)
            {
                if (trackDamage && !needCullCheck)
                {
                    // 用 oldInk 映射到根空间（无需在修改前额外调用一次 InkInRoot）
                    var rOld = !_effectsSeen && _stretchSpaceCount == 0 ? oldInk
                        : IsParentPreserve3D(box) ? InkInRoot(box) : MapDamageToRoot(parent, oldInk);
                    if (decomposeDamage) AddDamage(rOld);
                    else if (rOld.Width > 0 && rOld.Height > 0) _damage = Union(_damage, rOld);
                }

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

                // 收集变化后的根空间墨迹作为新损伤
                if (trackDamage)
                {
                    if (decomposeDamage) AddDamage(newRootInk);
                    else if (newRootInk.Width > 0 && newRootInk.Height > 0) _damage = Union(_damage, newRootInk);
                }
            }
        }

        // 6. 祖先的离屏图层（opacity、滤镜、混合、mask、3D）按录制时的墨迹定界：内容移出该范围 -> 回退标准 PaintPass 按新墨迹重录。
        // 重录时取新旧范围的并集，来回运动很快就全部落在范围内。旧墨迹已计入 _damage，由标准绘制继续累加。
        bool fits = true;
        if (!multiParent)
        {
            if (singleParent is not null) fits = RecomputeInkUpward(singleParent, checkLayers: true);
        }
        else
        {
            foreach (var cp in _compositeParents) fits &= RecomputeInkUpward(cp, checkLayers: true);
            _compositeParents.Clear();
        }
        if (!fits)
        {
            LastPureCompositeRejectReason = "layer-outgrown";
            return false;
        }

        // 7. 槽内录制时在视口外被剔除的后代，随槽移动露出来了 -> 回退标准 PaintPass 录制它们。
        if (_culledSlots.Count != 0 && RevealsCulledContent(cull))
        {
            LastPureCompositeRejectReason = "culled-content-entered";
            return false;
        }

        if (hasComposite)
        {
            for (int i = 0; i < dirtyComposite!.Count; i++)
            {
                var e = dirtyComposite[i];
                e.ClearDirty(ElementDirtyFlags.Composite);
                if (e.Render is { } b) b.CompositeQueued = false;
            }
        }
        if (hasLiveText)
        {
            for (int i = 0; i < dirtyLiveText!.Count; i++)
            {
                var e = dirtyLiveText[i];
                e.ClearDirty(ElementDirtyFlags.LiveText);
                if (e.Render is { } b) b.LiveTextQueued = false;
            }
        }

        _visualSlots.TouchVersion();
        _frameVersion++;

        if (trackDamage && _backdrops.Count != 0)
        {
            RemapBackdrops();
            ExpandBackdropDamage();
        }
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

    long _denseTextPaintSerial;

    /// <summary>一个文本变宽或有其他元素换色，不应让同批所有等宽文本重新测量、计算墨迹和失效祖先缓存。</summary>
    int FallbackDirtyLiveTextToLayoutPaint(List<Element> dirtyLiveText)
    {
        bool reuse = _incremental && ReuseRootDisplayListBuffer && !_buildLayerTree && !_forceParagraphRebuild
            && !_effectsSeen && _markers.Count == 0 && _generated.Count == 0
            && _root is { Selection.HasSelection: false };
        bool track = reuse && !_damageAll && !SuppressDamageTracking;
        bool coalesce = dirtyLiveText.Count > MaxDamageRects * 2;
        Rect damage = default;
        bool updated = false;
        int localLayouts = 0;
        int misses = 0;
        if (reuse && coalesce) _denseTextPaintSerial = _paintSerial;
        for (int i = 0; i < dirtyLiveText.Count; i++)
        {
            var e = dirtyLiveText[i];
            if (e.Render is { } b) b.LiveTextQueued = false;
            if (reuse && misses < 8 && ReferenceEquals(e.Root, _root)
                && e.DirtyFlags == ElementDirtyFlags.LiveText && e is TextElement text && text.ChildCount == 0
                && text.Render is { HasBox: true, Layout.IsDirty: false, HasEffects: false, Style: { } style,
                    Paragraph: { LiveTextSlotId: > 0, HasRareState: false, FixedInlineSize: false, IsEmpty: false } para } box
                && ReferenceEquals(para.LastBuiltStyle, style))
            {
                bool kept = TryKeepLiveTextMetrics(para, text.ContentSpan, out bool widthChanged);
                if (!kept)
                {
                    // 比例字体的数字经常改变宽度。纯文本已整形完毕，单项容器能在原位排好时只需重录，
                    // 仍由 LayoutPass 统一对齐像素、更新绝对几何与命中，样式变化照常触发重新排版。
                    if (widthChanged && coalesce && box.Kind == BoxKind.Paragraph
                        && e.Parent is { ChildCount: 1, Render.Layout: { IsDirty: false } parent }
                        && ReferenceEquals(box.Layout.Parent, parent)
                        && (style.Contain & (CssContain.Layout | CssContain.Size)) == 0)
                    {
                        if (_layoutEngine.TryRelayoutCleanParent(box.Layout))
                        {
                            // 文字的 LiveText 标志已经沿树传播。趁盒还在缓存里直接登记旧墨迹和祖先，
                            // 免去为同一批叶子再传播 Overlay、遍历失效路径、收集损伤各一次。
                            DamageBox(box);
                            InvalidateCache(box);
                            MarkInkDirty(box);
                            localLayouts++;
                            misses = 0;
                            continue;
                        }
                        box.Layout.MarkDirty();
                    }
                    goto Relayout;
                }
                // 保留 LiveText 到 ClearAllFlags。即使本轮样式重算没有差异，仍须呈现本轮更新并计算损伤。
                updated = true;
                misses = 0;
                if (track)
                {
                    var ink = InkInRoot(box);
                    if (!coalesce) AddDamage(ink);
                    else if (ink.Width > 0 && ink.Height > 0) damage = Union(damage, ink);
                }
                continue;
            }
        Relayout:
            // 连续失配时停止试排，让其余文本只在布局阶段整形一次。
            misses++;
            if (!coalesce || !e.IsAttached) e.ClearDirty(ElementDirtyFlags.LiveText);
            if (e.IsAttached) e.MarkDirty(ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
        }
        if (updated) _visualSlots.TouchVersion();
        if (coalesce && track) AddDamage(damage);
        return localLayouts;
    }

    bool TryKeepLiveTextMetrics(TextParagraph para, ReadOnlySpan<char> text, out bool widthChanged)
    {
        widthChanged = false;
        var layout = para.Layout;
        if (text.IsEmpty || text.Length > 256 || layout.IsShared
            || layout.Style.WhiteSpace != AwAUI.Text.WhiteSpace.NoWrap
            || layout.Style.TextIndent != 0 || layout.Style.TextIndentPercent != 0
            || !string.IsNullOrEmpty(layout.Style.Ellipsis) || layout.LineCount != 1 || layout.DidExceedMaxLines)
            return false;

        // nowrap 单行的最小、最大固有宽度相同。纯合成预检可能已写过槽和 Width，
        // 这里用原分段的固有宽度校验，并同步刷新段落的字形和命中数据，供后续重录及选择使用。
        float intrinsic = layout.MaxIntrinsicWidth, height = layout.Height;
        float baseline = layout.FirstBaseline, maxWidth = layout.MaxWidth;
        if (!layout.TryUpdateTextOnlyFastAscii(text)) return false;
        widthChanged = layout.MaxIntrinsicWidth != intrinsic;
        if (widthChanged) return false;
        layout.Layout(maxWidth);
        if (layout.LineCount != 1 || layout.DidExceedMaxLines || layout.Width != intrinsic
            || layout.Height != height || layout.FirstBaseline != baseline)
            return false;
        var slot = _visualSlots.GetTextSlot(para.LiveTextSlotId);
        var bounds = slot.LocalBounds.Offset(slot.Origin.X, slot.Origin.Y);
        return layout.TryWriteLiveTextSlot(para.LiveTextOrigin, slot)
            && slot.LocalBounds.Offset(slot.Origin.X, slot.Origin.Y).Equals(bounds);
    }

    /// <summary>标准绘制帧结束时清理残留的动态文本脏标志。</summary>
    static void ClearLiveTextQueueFlags(List<Element> dirtyLiveText)
    {
        for (int i = 0; i < dirtyLiveText.Count; i++)
        {
            var e = dirtyLiveText[i];
            e.ClearDirty(ElementDirtyFlags.LiveText);
            if (e.Render is { } b) b.LiveTextQueued = false;
        }
    }
}
