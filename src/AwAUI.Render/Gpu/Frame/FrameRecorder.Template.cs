using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics.Text;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu.Frame;

// 纯合成 / 动态文本稳态帧编译模板（design/39）：
// 当同一份不可变根 DisplayList 连续多帧以整窗单区域呈现、且仅 VisualSlotTable 中的合成槽矩阵与 LiveTextSlotData
// 字形发生变化时，首帧记录静态实例段（背景、卡片、轨道、静态文字、裁剪形状）与动态槽位指令，后续帧以单次 memcpy
// 复用全部静态 GPU 实例，仅原地刷新动态槽位与动态文本字形，跳过 DisplayList 递归解释与裁剪/样式重复求值。
// 任意条件变化（新 DisplayList、尺寸/缩放/LCD 改变、图集淘汰、半透明图层、旋转/错切、新字形光栅化或跨页）立即
// 无损回退标准 RecordArea 路径。
internal sealed partial class FrameRecorder
{
    enum TemplateStepKind : byte
    {
        StaticRun = 0,
        VisualQuad = 1,
        LiveText = 2,
    }

    struct TemplateStep
    {
        public TemplateStepKind Kind;
        public bool AntiAlias;
        public bool IsRoundRect;
        public bool HasSafeCore;

        // StaticRun
        public int StaticOffset;
        public int StaticCount;

        // Dynamic VisualQuad / LiveText
        public uint SlotId;
        public uint SlotGen;
        public Matrix3x2 ParentCtm;
        public Matrix3x2 InnerCtm;
        public PixelRect ClipBounds;
        public int ClipShapeW;
        public float SafeL, SafeT, SafeR, SafeB;

        // VisualQuad shape & premultiplied color
        public RoundRect Shape;
        public Vector4 PremulColor;
    }

    // 模板缓存键与烘焙数据
    DisplayList? _lastFullList;
    DisplayList? _tplList;
    // 双缓冲槽会原地刷新命令及资源，列表引用相同不代表仍是烘焙时的那一帧。
    uint _tplRevision;
    PixelRect _tplTarget;
    PixelRect _tplArea;
    Color? _tplClear;
    double _tplScale;
    LcdPixelGeometry _tplLcdGeometry;
    bool _tplTargetStartedOpaque;
    AtlasPage? _tplAtlasPage;
    int _tplAtlasGen = -1;
    long _tplAtlasEvictions = -1;
    GpuPipelineKind _tplPipeline;
    bool _tplHasClearOp;
    GpuQuadInstance _tplClearInstance;
    PixelRect _tplClearBounds;
    GpuClipShape[] _tplClips = Array.Empty<GpuClipShape>();
    GpuQuadInstance[] _tplStaticInstances = Array.Empty<GpuQuadInstance>();
    TemplateStep[] _tplSteps = Array.Empty<TemplateStep>();
    bool _tplValid;
    bool _tplSolid;

    // 烘焙过程瞬态状态（仅在 _bakingTemplate == true 时使用）
    bool _bakingTemplate;
    bool _bakeAborted;
    int _bakeStaticStart;
    bool _bakeInVisualSlot;
    int _bakeSlotStartInstances;
    int _bakeSlotEndInstances;
    int _bakeSlotPrimCount;
    uint _bakeSlotId;
    uint _bakeSlotGen;
    Matrix3x2 _bakeSlotParentCtm;
    Matrix3x2 _bakeSlotPostPushCtm;
    ClipInfo? _bakeSlotClip;
    TemplateStep _bakePendingVisualStep;
    readonly List<TemplateStep> _bakeSteps = new();
    readonly List<(int Start, int Count)> _bakeStaticRanges = new();

    /// <summary>清空编译帧模板缓存（设备资源失效或激进内存回收时调用）。</summary>
    internal void InvalidateTemplate()
    {
        _tplValid = false;
        _tplList = null;
        _lastFullList = null;
        _tplAtlasPage = null;
        _tplClips = Array.Empty<GpuClipShape>();
        _tplStaticInstances = Array.Empty<GpuQuadInstance>();
        _tplSteps = Array.Empty<TemplateStep>();
    }

    bool CanUseTemplateForCall(DisplayList list, PixelRect target, ReadOnlySpan<PixelRect> areas, Color? clear, VisualSlotTable? visualSlots) =>
        visualSlots is not null
        && areas.Length == 1
        && !areas[0].IsEmpty
        && !target.IsEmpty
        && !list.HasBackdrop
        && RasterContext.WorkBudgetOverride is null;

    bool MatchesBakedTemplate(DisplayList list, PixelRect target, PixelRect area, Color? clear, double scale) =>
        _tplValid
        && ReferenceEquals(list, _tplList) && list.CommandRevision == _tplRevision
        && _tplTarget.Equals(target)
        && _tplArea.Equals(area)
        && Nullable.Equals(_tplClear, clear)
        && _tplScale.Equals(scale)
        && _tplLcdGeometry == _lcdGeometry
        && _tplTargetStartedOpaque == _targetStartedOpaque
        && (_tplAtlasPage is null || (_tplAtlasPage.Generation == _tplAtlasGen && _atlas.Evictions == _tplAtlasEvictions));

    void BeginTemplateBake()
    {
        _bakingTemplate = true;
        _bakeAborted = false;
        _bakeStaticStart = 0;
        _bakeInVisualSlot = false;
        _bakeSlotPrimCount = 0;
        _bakeSlotClip = null;
        _bakeSteps.Clear();
        _bakeStaticRanges.Clear();
    }

    void BakeFlushStatic(int upToInstance)
    {
        int count = upToInstance - _bakeStaticStart;
        if (count > 0)
        {
            _bakeStaticRanges.Add((_bakeStaticStart, count));
            _bakeSteps.Add(new TemplateStep { Kind = TemplateStepKind.StaticRun, StaticCount = count });
        }
        _bakeStaticStart = upToInstance;
    }

    void BakeEnterVisualSlot(in PushVisualSlotCmd cmd, in Matrix3x2 parentCtm, ClipInfo clip)
    {
        if (!_bakingTemplate || _bakeAborted) return;
        if (_bakeInVisualSlot || clip.HasMask || _state.Opacity < 1f || _layers.Count != 0
            || !IsPositiveScaleTranslate(parentCtm))
        {
            _bakeAborted = true;
            return;
        }
        int inst = _graph.InstanceCount;
        BakeFlushStatic(inst);
        _bakeInVisualSlot = true;
        _bakeSlotStartInstances = inst;
        _bakeSlotEndInstances = inst;
        _bakeSlotPrimCount = 0;
        _bakeSlotId = cmd.SlotId;
        _bakeSlotGen = cmd.Generation;
        _bakeSlotParentCtm = parentCtm;
        _bakeSlotPostPushCtm = _state.Ctm;
        _bakeSlotClip = clip;
    }

    void BakeNoteVisualPrimitive(in RoundRect shape, bool isRoundRect, in PaintData paint, object? brush, bool aa, int instBefore, int instAfter)
    {
        if (!_bakingTemplate || _bakeAborted || !_bakeInVisualSlot) return;
        if (_bakeSlotPrimCount != 0
            || instBefore != _bakeSlotStartInstances
            || instAfter != instBefore + 1
            || brush is not null
            || paint.BlendMode != BlendMode.SrcOver
            || _state.Opacity < 1f
            || !ReferenceEquals(_state.Clip, _bakeSlotClip)
            || !Matrix3x2.Invert(_bakeSlotPostPushCtm, out var invPost))
        {
            _bakeAborted = true;
            return;
        }
        var innerCtm = _state.Ctm * invPost;
        var clip = _bakeSlotClip!;
        _bakePendingVisualStep = new TemplateStep
        {
            Kind = TemplateStepKind.VisualQuad,
            AntiAlias = aa,
            IsRoundRect = isRoundRect,
            HasSafeCore = clip.HasSafeCore,
            SlotId = _bakeSlotId,
            SlotGen = _bakeSlotGen,
            ParentCtm = _bakeSlotParentCtm,
            InnerCtm = innerCtm,
            ClipBounds = clip.Bounds,
            ClipShapeW = clip.ShapeIndex >= 0 ? clip.ShapeIndex + 1 : 0,
            SafeL = clip.SafeL,
            SafeT = clip.SafeT,
            SafeR = clip.SafeR,
            SafeB = clip.SafeB,
            Shape = shape,
            PremulColor = GradientLuts.Premultiply(paint.Color),
        };
        _bakeSlotPrimCount = 1;
        _bakeSlotEndInstances = instAfter;
    }

    void BakeExitVisualSlot()
    {
        if (!_bakingTemplate) return;
        if (!_bakeAborted && _bakeInVisualSlot)
        {
            if (_bakeSlotPrimCount == 1 && _graph.InstanceCount == _bakeSlotEndInstances)
            {
                _bakeSteps.Add(_bakePendingVisualStep);
                _bakeStaticStart = _graph.InstanceCount;
            }
            else
            {
                _bakeAborted = true;
            }
        }
        _bakeInVisualSlot = false;
        _bakeSlotClip = null;
    }

    void BakeBeforeLiveTextSlot(in DrawLiveTextSlotCmd cmd, bool aa)
    {
        if (!_bakingTemplate || _bakeAborted) return;
        var clip = _state.Clip;
        if (_bakeInVisualSlot || clip.HasMask || _state.Opacity < 1f || _layers.Count != 0
            || !IsPositiveScaleTranslate(_state.Ctm))
        {
            _bakeAborted = true;
            return;
        }
        BakeFlushStatic(_graph.InstanceCount);
        _bakeSteps.Add(new TemplateStep
        {
            Kind = TemplateStepKind.LiveText,
            AntiAlias = aa,
            HasSafeCore = clip.HasSafeCore,
            SlotId = cmd.SlotId,
            SlotGen = cmd.Generation,
            ParentCtm = _state.Ctm,
            ClipBounds = clip.Bounds,
            ClipShapeW = clip.ShapeIndex >= 0 ? clip.ShapeIndex + 1 : 0,
            SafeL = clip.SafeL,
            SafeT = clip.SafeT,
            SafeR = clip.SafeR,
            SafeB = clip.SafeB,
        });
    }

    void BakeAfterLiveTextSlot()
    {
        if (!_bakingTemplate || _bakeAborted) return;
        _bakeStaticStart = _graph.InstanceCount;
    }

    void FinishTemplateBake(DisplayList list, PixelRect target, PixelRect area, Color? clear, double scale)
    {
        _bakingTemplate = false;
        // 若有局部清屏（Replace 单独占 Ops[0]），主体绘制批在 Ops[1]，其余场景主体批在 Ops[0]
        bool hasClearOp = clear.HasValue && _target.Ops.Count == 2
            && _target.Ops[0] is DrawFrameOp clearOp && clearOp.Blend == GpuBlendState.Replace && clearOp.Count == 1 && clearOp.First == 0;
        DrawFrameOp? mainOp = hasClearOp
            ? _target.Ops[1] as DrawFrameOp
            : (_target.Ops.Count == 1 ? _target.Ops[0] as DrawFrameOp : null);

        if (_bakeAborted || _bakeInVisualSlot || _bakeSteps.Count == 0
            || _budgetReported || _pendingPaths.Count != 0 || PathMasksRasterized != 0
            || _graph.NeedsReorder || _graph.Layers.Count != 0 || _graph.DstCopyOpCount != 0
            || _graph.RenderLayerOpCount != 0 || _graph.PerspectiveInstanceCount != 0
            || _graph.CircleCount != 0 || _graph.ExternalSurfaces.Count != 0
            || mainOp is not { } op
            || op.Pipeline is not (GpuPipelineKind.QuadFast or GpuPipelineKind.Quad)
            || op.Blend != GpuBlendState.PremultipliedOver
            || !op.Lut.IsEmpty || op.Clip is not null || op.CopyOp is not null
            || (!op.Coverage.IsEmpty && op.Coverage is not AtlasPage))
        {
            _bakeSteps.Clear();
            _bakeStaticRanges.Clear();
            return;
        }

        BakeFlushStatic(_graph.InstanceCount);

        var srcInstances = _graph.Instances;
        _tplHasClearOp = hasClearOp;
        if (hasClearOp)
        {
            _tplClearInstance = srcInstances[0];
            _tplClearBounds = ((DrawFrameOp)_target.Ops[0]).Bounds;
            // Static range 0 starts at 0 which includes clear instance 0; shift it past index 0
            if (_bakeStaticRanges.Count > 0 && _bakeStaticRanges[0].Start == 0)
            {
                var r0 = _bakeStaticRanges[0];
                _bakeStaticRanges[0] = (1, r0.Count - 1);
                if (_bakeSteps[0].Kind == TemplateStepKind.StaticRun)
                    _bakeSteps[0] = new TemplateStep { Kind = TemplateStepKind.StaticRun, StaticCount = r0.Count - 1 };
            }
        }

        int totalStatic = 0;
        for (int i = 0; i < _bakeStaticRanges.Count; i++)
            totalStatic += _bakeStaticRanges[i].Count;

        var staticBuf = totalStatic > 0 ? new GpuQuadInstance[totalStatic] : Array.Empty<GpuQuadInstance>();
        int dstOff = 0;
        int rangeIdx = 0;
        var steps = _bakeSteps.ToArray();
        // 静态实例和清屏随模板不变。动态槽可能在烘焙时不可见，须独立检查每个槽的所有输出。
        _tplSolid = _supportsSolidQuads && _graph.CanUseSolidQuads();
        for (int i = 0; i < steps.Length; i++)
        {
            if (steps[i].Kind == TemplateStepKind.StaticRun)
            {
                var (start, count) = _bakeStaticRanges[rangeIdx++];
                if (count > 0)
                    srcInstances.Slice(start, count).CopyTo(staticBuf.AsSpan(dstOff, count));
                steps[i].StaticOffset = dstOff;
                dstOff += count;
            }
            else if (steps[i].ClipShapeW != 0 || !(steps[i].Kind == TemplateStepKind.LiveText
                || (steps[i].Kind == TemplateStepKind.VisualQuad && steps[i].AntiAlias)))
            {
                _tplSolid = false;
            }
        }

        var clipsSpan = _graph.ClipShapes;
        _tplClips = clipsSpan.Length > 0 ? clipsSpan.ToArray() : Array.Empty<GpuClipShape>();
        _tplStaticInstances = staticBuf;
        _tplSteps = steps;
        _tplList = list;
        _tplRevision = list.CommandRevision;
        _tplTarget = target;
        _tplArea = area;
        _tplClear = clear;
        _tplScale = scale;
        _tplLcdGeometry = _lcdGeometry;
        _tplTargetStartedOpaque = _targetStartedOpaque;
        _tplAtlasPage = op.Coverage is AtlasPage covPage ? covPage : null;
        _tplAtlasGen = _tplAtlasPage?.Generation ?? -1;
        _tplAtlasEvictions = _atlas.Evictions;
        _tplPipeline = op.Pipeline;
        _tplValid = true;
        _bakeSteps.Clear();
        _bakeStaticRanges.Clear();
    }

    bool TryReplayTemplate(VisualSlotTable visualSlots)
    {
        var atlasPage = _tplAtlasPage;
        if (atlasPage is not null)
        {
            if (atlasPage.Generation != _tplAtlasGen || _atlas.Evictions != _tplAtlasEvictions)
            {
                _tplValid = false;
                return false;
            }
            atlasPage.Touch(_frame, 64);
        }

        if (_tplClips.Length > 0)
            _graph.CopyClipShapes(_tplClips);

        int mainFirst = 0;
        if (_tplHasClearOp)
        {
            int clearIdx = _graph.Add(in _tplClearInstance);
            _target.Ops.Add(_graph.RentDrawOp(clearIdx, 1, default, default, null, GpuBlendState.Replace, bounds: _tplClearBounds));
            mainFirst = 1;
        }

        var steps = _tplSteps;
        var staticInstances = _tplStaticInstances;
        var window = _tplArea;

        for (int sIdx = 0; sIdx < steps.Length; sIdx++)
        {
            ref readonly var step = ref steps[sIdx];
            switch (step.Kind)
            {
                case TemplateStepKind.StaticRun:
                    _graph.AppendStaticInstancesContiguous(staticInstances.AsSpan(step.StaticOffset, step.StaticCount));
                    break;

                case TemplateStepKind.VisualQuad:
                {
                    if (!visualSlots.TryGet(step.SlotId, step.SlotGen, out var slot))
                        return false;
                    if ((slot.Flags & VisualSlotFlags.Invisible) != 0 || slot.Opacity <= 0f)
                        break;
                    if ((slot.Flags & VisualSlotFlags.HasClipRect) != 0)
                        return false;
                    if ((slot.Flags & VisualSlotFlags.HasOpacity) != 0 && slot.Opacity < 1f)
                        return false;

                    var ctm = (slot.Flags & VisualSlotFlags.HasTransform) != 0
                        ? step.InnerCtm * slot.Transform * step.ParentCtm
                        : step.InnerCtm * step.ParentCtm;
                    if (!IsPositiveScaleTranslate(ctm))
                        return false;

                    float sx = ctm.M11, sy = ctm.M22, tx = ctm.M31, ty = ctm.M32;
                    var r = step.Shape.Rect;
                    float dl = r.Left * sx + tx;
                    float dt = r.Top * sy + ty;
                    float dr = r.Right * sx + tx;
                    float db = r.Bottom * sy + ty;
                    var cb = step.ClipBounds;
                    int ax0 = Math.Max((int)MathF.Floor(dl), cb.X);
                    int ay0 = Math.Max((int)MathF.Floor(dt), cb.Y);
                    int ax1 = Math.Min((int)MathF.Ceiling(dr), cb.Right);
                    int ay1 = Math.Min((int)MathF.Ceiling(db), cb.Bottom);
                    if (ax1 <= ax0 || ay1 <= ay0) break;

                    ref var dst = ref _graph.ReserveUninit(out _);
                    dst.Bounds = new Vector4(ax0, ay0, ax1, ay1);
                    dst.Shape = new Vector4(dl, dt, dr, db);
                    if (step.IsRoundRect)
                    {
                        dst.RadiiX = new Vector4(step.Shape.TopLeft.Width, step.Shape.TopRight.Width, step.Shape.BottomRight.Width, step.Shape.BottomLeft.Width) * sx;
                        dst.RadiiY = new Vector4(step.Shape.TopLeft.Height, step.Shape.TopRight.Height, step.Shape.BottomRight.Height, step.Shape.BottomLeft.Height) * sy;
                        dst.Kinds = new QuadKinds
                        {
                            Shape = QuadShape.RoundRect,
                            Paint = step.AntiAlias ? QuadPaint.Solid : (QuadPaint.Solid | QuadPaint.Aliased),
                        };
                    }
                    else
                    {
                        dst.RadiiX = default;
                        dst.RadiiY = default;
                        dst.Kinds = new QuadKinds
                        {
                            Shape = QuadShape.Rect,
                            Paint = step.AntiAlias ? QuadPaint.Solid : (QuadPaint.Solid | QuadPaint.Aliased),
                        };
                    }
                    dst.Color = step.PremulColor;
                    dst.Paint0 = default;
                    dst.Paint1 = default;
                    dst.Extra = default;
                    dst.Texture = default;
                    bool insideSafe = step.HasSafeCore && ax0 >= step.SafeL && ay0 >= step.SafeT && ax1 <= step.SafeR && ay1 <= step.SafeB;
                    dst.Clip = step.ClipShapeW != 0 && !insideSafe ? new Vector4(0f, 0f, 0f, step.ClipShapeW) : default;
                    _instancePixels += (long)(ax1 - ax0) * (ay1 - ay0);
                    break;
                }

                case TemplateStepKind.LiveText:
                {
                    if (!visualSlots.TryGetTextSlot(step.SlotId, step.SlotGen, out var lt))
                        return false;
                    if (lt.Face is not { } face || lt.Count <= 0)
                        break;
                    if (!TryEmitTemplateLiveText(in step, face, lt, atlasPage))
                        return false;
                    break;
                }
            }
        }

        if (_tplSolid) _graph.ConfirmSolidRun(mainFirst);
        int mainCount = _graph.InstanceCount - mainFirst;
        if (mainCount > 0)
        {
            var coverage = atlasPage is not null ? new CoverageSource(atlasPage) : default;
            var op = _graph.RentDrawOp(mainFirst, mainCount, coverage, default, null, GpuBlendState.PremultipliedOver,
                pipeline: _tplPipeline, bounds: window);
            _target.Ops.Add(op);
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    bool TryEmitTemplateLiveText(in TemplateStep step, FontFace face, LiveTextSlotData lt, AtlasPage? expectedPage)
    {
        if (expectedPage is null || !lt.Paint.IsSolid || lt.Paint.BlendMode != BlendMode.SrcOver || face.Metrics.UnitsPerEm <= 0)
            return false;

        ColorGlyphTables colorTables;
        if (ReferenceEquals(_lastColorFace, face))
            colorTables = _lastColorTables!;
        else
        {
            colorTables = ColorGlyphTables.Get(face);
            _lastColorFace = face;
            _lastColorTables = colorTables;
        }
        if (colorTables.HasOpenTypeColorTables)
            return false;

        if (!GlyphRasterizer.TryPlan(face, lt.Size, lt.RunFlags, step.ParentCtm, step.AntiAlias, in lt.Paint, out var plan, out bool visible))
            return false;
        if (!visible) return true;
        if (CanDrawLcd(plan.Style, in lt.Paint, step.AntiAlias))
            return false;

        var bucket = LookupGlyphBucket(face, lt.Variation, plan.SizeBucket, plan.Style, plan.BoldBucket);
        var fastMasks = bucket.Masks;
        var bounds = step.ClipBounds;
        float scale = plan.Scale;
        float tx = lt.Origin.X * scale + plan.TranslateX;
        float dy = lt.Origin.Y * scale + plan.TranslateY;
        if (!(Math.Abs(dy) < 1e7f)) return true;
        int iy = (int)MathF.Floor(dy + 0.5f);

        var premulColor = GradientLuts.Premultiply(lt.Paint.Color);
        if (premulColor.W <= 0f) return true;

        var kinds = new QuadKinds { Shape = QuadShape.Mask, Paint = QuadPaint.Solid };
        int clipShapeW = step.ClipShapeW;
        var glyphs = lt.Glyphs;
        var xs = lt.Xs;
        int count = lt.Count;

        for (int i = 0; i < count; i++)
        {
            float dx = xs[i] * scale + tx;
            if (!(Math.Abs(dx) < 1e7f)) continue;
            float fx = MathF.Floor(dx);
            int ix = (int)fx;
            int sub = (int)((dx - fx) * GlyphKey.SubpixelSteps + 0.5f);
            if (sub >= GlyphKey.SubpixelSteps) { ix++; sub = 0; }

            ushort gid = glyphs[i];
            GlyphMask? mask = gid < GlyphCache.FaceFastBucket.FastGlyphLimit ? fastMasks[(gid << 2) | sub] : bucket.LookupHigh(gid, sub);
            if (mask is not null)
            {
                _glyphCache.RecordFastHit(mask);
            }
            else
            {
                var key = new GlyphKey(face, lt.Variation, gid, plan.SizeBucket, (byte)sub, plan.Style, plan.BoldBucket);
                if (_glyphCache.TryGet(key, out mask))
                {
                    bucket.Store(mask);
                }
                else
                {
                    if (GlyphRasterizer.IsCulled(plan, ix, iy, bounds)) continue;
                    mask = _glyphRasterizer.Rasterize(key);
                    _glyphCache.Add(mask);
                    bucket.Store(mask);
                    GlyphsRasterized++;
                }
            }
            if (mask.TooLarge) return false;
            if (mask.IsEmpty) continue;

            int left = ix + mask.Left, top = iy + mask.Top;
            int rx0 = Math.Max(left, bounds.X);
            int ry0 = Math.Max(top, bounds.Y);
            int rx1 = Math.Min(left + mask.Width, bounds.Right);
            int ry1 = Math.Min(top + mask.Height, bounds.Bottom);
            if (rx1 <= rx0 || ry1 <= ry0) continue;

            if (!GlyphSlot(mask, out var slot)) continue;
            if (!ReferenceEquals(slot.Page, expectedPage))
                return false; // 字形落到其他图集页，回退标准路径重新合批

            ref var dst = ref _graph.ReserveUninit(out _);
            dst.Bounds = new Vector4(rx0, ry0, rx1, ry1);
            dst.Shape = default;
            dst.RadiiX = default;
            dst.RadiiY = default;
            dst.Color = premulColor;
            dst.Paint0 = default;
            dst.Paint1 = default;
            dst.Extra = default;
            dst.Texture = new Vector4(slot.X - left, slot.Y - top, 0f, 0f);
            bool insideSafe = step.HasSafeCore && rx0 >= step.SafeL && ry0 >= step.SafeT && rx1 <= step.SafeR && ry1 <= step.SafeB;
            dst.Clip = clipShapeW != 0 && !insideSafe ? new Vector4(0f, 0f, 0f, clipShapeW) : default;
            dst.Kinds = kinds;
            _instancePixels += (long)(rx1 - rx0) * (ry1 - ry0);
        }
        return true;
    }
}
